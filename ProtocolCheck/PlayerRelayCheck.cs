extern alias production;

using production::SSMP.Animation;
using production::SSMP.Game.Server;
using production::SSMP.Math;
using production::SSMP.Networking.Client;
using production::SSMP.Networking.Packet;
using production::SSMP.Networking.Packet.Data;
using production::SSMP.Networking.Packet.Update;
using production::SSMP.Networking.Server;
using static ProtocolCheck.CoopEventOrderCheck;

namespace ProtocolCheck;

internal static class PlayerRelayCheck {
    public static void Run() {
        foreach (var legacy in new[] { true, false }) {
            foreach (var start in new ushort[] { 100, ushort.MaxValue }) {
                CheckMovement(legacy, start);
            }
        }
        CheckSceneAndEpoch();
        CheckConnectionAndIcon();
        Console.WriteLine("Player relay passed: reordered and wrapped frames, independent fields, mixed events, " +
                          "scene entry resends and quick-load epochs.");
    }

    private static void CheckMovement(bool legacy, ushort start) {
        var relay = new Relay(legacy, start);
        var old = relay.Send(sender => {
            sender.UpdatePlayerPosition(new(1, 0), new(1, 0));
            sender.UpdatePlayerScale(true);
            sender.UpdatePlayerMapPosition(new(3, 0));
            sender.UpdatePlayerClipChange(AnimationClip.Idle, 0, null, 1, 0, null);
            sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "hit" });
        });
        var recent = relay.Send(sender => sender.UpdatePlayerPosition(new(2, 0), new(7, 0)));
        relay.Deliver(recent);
        relay.Deliver(old);
        var merged = relay.FlushMovement();
        Require(merged.Position.X == 2 && merged.Velocity.X == 7 && merged.Scale && merged.MapPosition.X == 3,
            "A late frame overwrote pending position or lost its independent facing/map fields.");
        Require(merged.AnimationInfos.Count == 1 && merged.HasUpdate(PlayerUpdateType.ClipState) &&
                relay.ForwardedHits == 1, "An old position suppressed a co-carried animation, clip state or hit.");
        Require(relay.Player.Position!.X == 2 && relay.Player.MapPosition!.X == 3 && relay.Player.Scale,
            "The server's join snapshot diverged from the forwarded state.");

        var late = relay.Send(sender => {
            sender.UpdatePlayerScale(true);
            sender.UpdatePlayerMapPosition(new(8, 0));
            sender.UpdatePlayerPosition(new(5, 0), Vector2.Zero);
        });
        var newer = relay.Send(sender => {
            sender.UpdatePlayerScale(false);
            sender.UpdatePlayerMapPosition(new(9, 0));
        });
        relay.Deliver(newer);
        relay.FlushMovement();
        relay.Deliver(late);
        var partial = relay.FlushMovement();
        Require(partial.HasUpdate(PlayerUpdateType.Position) && partial.Position.X == 5 &&
                !partial.HasUpdate(PlayerUpdateType.Scale | PlayerUpdateType.MapPosition) &&
                !relay.Player.Scale && relay.Player.MapPosition?.X == 9,
            "Already forwarded facing/map fields were reissued or blocked an independent position.");

        var stale = relay.Send(sender => sender.UpdatePlayerPosition(new(6, 0), Vector2.Zero));
        relay.Deliver(relay.Send(sender => sender.UpdatePlayerPosition(new(7, 0), Vector2.Zero)));
        relay.FlushMovement();
        relay.Deliver(stale);
        Require(relay.Accepted == PlayerUpdateType.None && relay.Player.Position?.X == 7,
            "An entirely stale position was offered to the next outgoing frame.");
    }

    private static void CheckSceneAndEpoch() {
        var relay = new Relay(true, 90);
        var oldRoom = relay.Send(sender => {
            sender.UpdatePlayerPosition(new(1, 0), Vector2.Zero);
            sender.UpdatePlayerScale(false);
            sender.UpdatePlayerMapPosition(new(3, 0));
        });
        var entry = relay.Send(sender => sender.SetEnterSceneData("B", new(6, 0), true, 1));
        var moved = relay.Send(sender => sender.UpdatePlayerPosition(new(7, 0), Vector2.Zero));
        relay.Deliver(moved);
        relay.FlushMovement();

        var lostEntry = Read<ServerUpdatePacket, ServerUpdatePacketId>(entry).Single();
        relay.Deliver(relay.Send(sender => {
            sender.ResendReliableData(lostEntry);
            sender.UpdatePlayerMapPosition(new(8, 0));
        }));
        relay.Deliver(oldRoom);
        Require(relay.Player.CurrentScene == "B" && relay.Player.RoomsEntered == 1 &&
                relay.Player.Position!.X == 7 && relay.Player.Scale && relay.Player.MapPosition!.X == 8 &&
                relay.Accepted == PlayerUpdateType.None,
            "The entry resend replaced newer movement or admitted data from the previous room.");

        relay.Deliver(relay.Send(sender => {
            sender.SetEnterSceneData("C", new(9, 0), false, 2);
            sender.UpdatePlayerPosition(new(0, 0), Vector2.Zero);
            sender.UpdatePlayerMapPosition(new(10, 0));
        }));
        Require(relay.Player.Position?.X == 9 && !relay.Player.Scale && relay.Player.MapPosition?.X == 10 &&
                relay.Accepted == PlayerUpdateType.MapPosition,
            "The entry baseline or map sample was lost when movement shared the entry packet.");

        relay.Deliver(relay.Send(sender => {
            sender.UpdatePlayerScale(true);
            sender.UpdatePlayerPosition(new(15, 0), Vector2.Zero);
            sender.UpdatePlayerAnimation(AnimationClip.Idle);
        }));
        relay.Deliver(relay.Send(sender => sender.SetEnterSceneData("D", new(16, 0), false, 3)));
        var atEntry = relay.FlushMovement();
        Require(atEntry.HasUpdate(PlayerUpdateType.Animation) &&
                !atEntry.HasUpdate(PlayerUpdateType.Position | PlayerUpdateType.Scale | PlayerUpdateType.MapPosition),
            "A queued old-room sample was sent alongside the scene entry, or its animation was lost.");

        var beforeLoad = relay.Send(sender => sender.UpdatePlayerPosition(new(11, 0), Vector2.Zero));
        relay.ChangeEpoch(42);
        Require(relay.Player.Position == null && relay.Player.MapPosition == null, "Quick-load kept cached positions.");
        relay.Deliver(beforeLoad);
        Require(relay.Player.Position == null, "The previous epoch repopulated the cleared snapshot.");
        relay.Deliver(relay.Send(sender => sender.UpdatePlayerPosition(new(12, 0), Vector2.Zero)));
        Require(relay.Player.Position?.X == 12, "Fresh movement after quick-load was discarded.");
    }

    private static void CheckConnectionAndIcon() {
        var relay = new Relay(true, 200);
        var hide = relay.Send(sender => sender.UpdatePlayerMapIcon(false));
        relay.Deliver(relay.Send(sender => {
            sender.UpdatePlayerMapIcon(true);
            sender.UpdatePlayerPosition(new(20, 0), Vector2.Zero);
        }));
        var lostHide = Read<ServerUpdatePacket, ServerUpdatePacketId>(hide).Single();
        relay.Deliver(relay.Send(sender => sender.ResendReliableData(lostHide)));
        Require(relay.Player.HasMapIcon, "An older visibility resend hid the current icon.");

        var reconnected = new Relay(true, 0);
        reconnected.Deliver(reconnected.Send(sender => sender.UpdatePlayerPosition(new(1, 0), Vector2.Zero)));
        Require(reconnected.Player.Id == relay.Player.Id && reconnected.Player.Position?.X == 1 &&
                !reconnected.Player.HasMapIcon && relay.Player.Position?.X == 20,
            "A new connection reusing the same player ID inherited the previous connection's state.");
    }

    private sealed class Relay {
        private readonly CapturingTransport _uplink;
        private readonly CapturingTransport _downlink;
        private readonly ClientUpdateManager _sender;
        private readonly ServerUpdateManager _server;
        private readonly PacketManager _packets = new();
        internal ServerPlayerData Player { get; } = new(12, "", "", "", null!);
        internal PlayerUpdateType Accepted { get; private set; }
        internal int ForwardedHits { get; private set; }

        internal Relay(bool legacy, ushort sequence) {
            _uplink = new CapturingTransport(legacy);
            _downlink = new CapturingTransport(legacy);
            _sender = new ClientUpdateManager { Transport = _uplink };
            _server = new ServerUpdateManager { Transport = _downlink };
            SetField(_sender, "_localSequence", sequence);
            _packets.RegisterServerUpdatePacketHandler<PlayerUpdate>(ServerUpdatePacketId.PlayerUpdate, (id, update) => {
                Accepted = Player.ApplyUpdate(update);
                if (Accepted != PlayerUpdateType.None) _server.QueuePlayerUpdate(id, update, Accepted);
            });
            _packets.RegisterServerUpdatePacketHandler<ServerPlayerEnterScene>(ServerUpdatePacketId.PlayerEnterScene,
                (id, entry) => {
                    if (Player.EnterScene(entry, out var superseded)) {
                        _server.AddPlayerRoomData(id, entry.NewSceneName, superseded);
                    }
                });
            _packets.RegisterServerUpdatePacketHandler<PlayerMapUpdate>(ServerUpdatePacketId.PlayerMapUpdate,
                (_, icon) => Player.ApplyMapIcon(icon));
            _packets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate, (id, hit) => {
                hit.PlayerId = id;
                _server.AddCoopHitUpdateData(hit);
            });
        }

        internal byte[] Send(Action<ClientUpdateManager> write) {
            write(_sender);
            Flush(_sender);
            return _uplink.Frames[^1];
        }

        internal void Deliver(byte[] wire) {
            var packet = Read<ServerUpdatePacket, ServerUpdatePacketId>(wire).Single();
            _server.OnReceivePacket<ServerUpdatePacket, ServerUpdatePacketId>(packet);
            foreach (var ready in _server.TakeInOrder<ServerUpdatePacket, ServerUpdatePacketId>(packet)) {
                _packets.HandleServerUpdatePacket(Player.Id, ready, _server.QuickEpoch);
            }
        }

        internal PlayerUpdate FlushMovement() {
            Flush(_server);
            var data = Read<ClientUpdatePacket, ClientUpdatePacketId>(_downlink.Frames[^1]).Single().GetPacketData();
            if (data.TryGetValue(ClientUpdatePacketId.CoopHitUpdate, out var hits)) {
                ForwardedHits += ((PacketDataCollection<CoopHitUpdate>) hits).DataInstances.Count;
            }
            return (PlayerUpdate) ((PacketDataCollection<PlayerUpdate>) data[ClientUpdatePacketId.PlayerUpdate])
                .DataInstances.Single();
        }

        internal void ChangeEpoch(ulong epoch) {
            _sender.BeginQuickEpoch(epoch);
            _server.BeginQuickEpoch(epoch);
            Player.ResetSpatialState();
        }
    }

    private static void Require(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
}
