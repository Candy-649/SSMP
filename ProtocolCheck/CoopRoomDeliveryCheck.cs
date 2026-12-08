extern alias production;

using production::SSMP.Game.Client;
using production::SSMP.Game.Client.Save;
using production::SSMP.Game.Settings;
using production::SSMP.Networking;
using production::SSMP.Networking.Client;
using production::SSMP.Networking.Packet;
using production::SSMP.Networking.Packet.Connection;
using production::SSMP.Networking.Packet.Data;
using production::SSMP.Networking.Packet.Update;
using production::SSMP.Networking.Server;

namespace ProtocolCheck;

internal static partial class CoopEventOrderCheck {
    private static void CheckRoomDelivery() {
        CheckRoomHandshake();
        var truncated = new Packet([255, 255, 3, 0, 1, 0]);
        try {
            new CoopHitUpdate().ReadData(truncated);
            throw new InvalidOperationException("Decoded an incomplete recipient list.");
        } catch (InvalidDataException) {
            Require(truncated.RemainingBytes == 2, "The decoder consumed a truncated route.");
        }
        foreach (var count in new[] { 2, 3, 4 }) {
            foreach (var supports in new[] { false, true }) {
                foreach (var legacyUdp in new[] { false, true }) {
                    ForwardRoomEvents(count, supports, legacyUdp);
                }
            }
        }

        var online = new Dictionary<ushort, int> { [Sender] = 1, [0] = 1, [2] = 1 };
        Require(CoopTargets.Resolve(online, Sender, CoopTargets.Everyone, [Sender, 0, 0, 9, CoopTargets.Everyone])
                .SequenceEqual(new ushort[] { 0 }), "Only unique, connected, explicit peers may receive a room event.");
        Require(CoopTargets.Resolve(online, Sender, CoopTargets.Everyone, []).Count == 0,
            "An empty list must not become a broadcast.");
        CheckRoomQuickLoad();
        CheckSearchReplacement(interveningHit: false, flushRound: false, roomTargets: [1, 2, 3]);
        CheckSearchReplacement(interveningHit: true, flushRound: false, roomTargets: [1, 2, 3]);
        Console.WriteLine("Room fan-out passed: 2/3/4 players, membership changes, both host formats and transports.");
    }

    private static void CheckRoomHandshake() {
        var accepted = new ServerInfo {
            ConnectionResult = ServerConnectionResult.Accepted, AddonOrder = [3],
            ServerSettingsUpdate = new ServerSettingsUpdate { ServerSettings = new ServerSettings() }, PlayerInfos = []
        };
        var oldHost = new ClientConnectionPacket();
        oldHost.SetSendingPacketData(ClientConnectionPacketId.ServerInfo, accepted);
        var newHost = new ClientConnectionPacket();
        newHost.SetServerInfo(accepted);

        var previous = Encode(oldHost);
        var current = Encode(newHost);
        Require(previous[0] == 1 && current[0] == 13 && previous.AsSpan(1).SequenceEqual(current.AsSpan(1)),
            "The host capabilities must only set spare bits in the old connection header.");
        Require(!Decode(previous).SupportsRoomTargets && Decode(current).SupportsRoomTargets,
            "A new client must use the capability of the current server.");
        var roomTargetsOnly = (byte[]) current.Clone();
        roomTargetsOnly[0] = 5;
        Require(!Decode(previous).AuthoritativeHostSaves && !Decode(roomTargetsOnly).AuthoritativeHostSaves &&
                Decode(current).AuthoritativeHostSaves, "A legacy server must not authorize empty-slot recovery.");
        var oldReader = new Packet(current);
        Require((oldReader.ReadByte() & 3) == 1, "The old reader should only see ServerInfo.");
        var oldInfo = new ServerInfo();
        oldInfo.ReadData(oldReader);
        Require(oldInfo.ConnectionResult == ServerConnectionResult.Accepted && oldInfo.AddonOrder.Single() == 3 &&
                oldReader.ReadByte() == 0 && oldReader.RemainingBytes == 0, "The old reader lost packet alignment.");

        static byte[] Encode(ClientConnectionPacket connection) {
            var raw = new Packet();
            connection.CreatePacket(raw);
            return raw.ToArray();
        }

        static ServerInfo Decode(byte[] bytes) {
            var connection = new ClientConnectionPacket();
            Require(connection.ReadPacket(new Packet(bytes)), "Cannot decode connection packet.");
            return (ServerInfo) connection.GetPacketData()[ClientConnectionPacketId.ServerInfo];
        }
    }

    private static void ForwardRoomEvents(int count, bool supports, bool legacyUdp) {
        var members = Enumerable.Range(1, count - 1).Select(i => (ushort) i).ToArray();
        var players = members.Append((ushort) 20).ToDictionary(id => id,
            id => new ClientPlayerData { Id = id, Username = $"p{id}", IsInLocalScene = true });
        var wire = new CapturingTransport(legacyUdp);
        var client = new ClientUpdateManager { Transport = wire, SupportsRoomTargets = supports };
        var initial = CoopRoomMembers.Snapshot(members.Append(members[0]).Append((ushort) 99), players);
        Require(initial.SequenceEqual(members), "Unverified peers, stale IDs or duplicates entered the room snapshot.");
        client.SetCoopHitUpdate(new CoopHitUpdate { Path = "hit", Hit = [10, 11] }, initial);
        Flush(client);
        players[1].IsInLocalScene = false;
        client.SetCoopHitUpdate(new CoopHitUpdate { Path = "direct", TargetId = 1 });
        var later = CoopRoomMembers.Snapshot(members, players, except: 2);
        Require(later.SequenceEqual(members.Where(id => id > 2)), "Leave and except must both remove recipients.");
        client.SetCoopSaveUpdate(new CoopSaveUpdate { ObjectPath = "death", Bytes = [50] }, initial);
        client.SetCoopSaveUpdate(new CoopSaveUpdate { ObjectPath = "next" }, later);
        Flush(client);

        var packets = new PacketManager();
        var ingress = new ServerUpdateManager { Transport = new CapturingTransport(legacyUdp) };
        var links = members.ToDictionary(id => id, _ => new CapturingTransport(legacyUdp));
        var egress = links.ToDictionary(pair => pair.Key, pair => new ServerUpdateManager { Transport = pair.Value });
        var uploads = new List<string>();
        packets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate, (id, update) => {
            if (update.Path == "hit") {
                Require(update.Hit.SequenceEqual(new byte[] { 10, 11 }), "Hit body changed.");
            }
            foreach (var target in Targets(update, update.Path)) {
                update.PlayerId = id;
                egress[target].AddCoopHitUpdateData(update, target);
            }
        });
        packets.RegisterServerUpdatePacketHandler<CoopSaveUpdate>(ServerUpdatePacketId.CoopSaveUpdate, (id, update) => {
            if (update.ObjectPath == "death") {
                Require(update.Bytes.SequenceEqual(new byte[] { 50 }), "Save body changed.");
            }
            foreach (var target in Targets(update, update.ObjectPath)) {
                update.PlayerId = id;
                egress[target].AddCoopSaveUpdateData(update, target);
            }
        });

        if (legacyUdp && supports) {
            OnUplink(wire.Frames[1]);
            Require(uploads.Count == 0, "A later room event must wait for the missing upload.");
            var kept = (System.Collections.IEnumerable) FindField(client, "_keptToSendAgain").GetValue(client)!;
            foreach (var frame in kept) {
                SetField(frame, "_sentAt", DateTime.UtcNow.AddSeconds(-6));
            }
            wire.Frames.Clear();
            Flush(client);
        }
        foreach (var frame in OvertakeAndDuplicate(wire.Frames)) {
            OnUplink(frame);
        }

        void OnUplink(byte[] frame) {
            foreach (var packet in Read<ServerUpdatePacket, ServerUpdatePacketId>(frame)) {
                ingress.OnReceivePacket<ServerUpdatePacket, ServerUpdatePacketId>(packet);
                foreach (var ready in ingress.TakeInOrder<ServerUpdatePacket, ServerUpdatePacketId>(packet)) {
                    packets.HandleServerUpdatePacket(Sender, ready, ingress.QuickEpoch);
                }
            }
        }
        var copies = supports ? 1 : members.Length;
        Require(uploads.SequenceEqual(Enumerable.Repeat("hit", copies).Append("direct")
                .Concat(Enumerable.Repeat("death", copies)).Concat(later.Select(_ => "next"))),
            "Unexpected uplink body count or event order.");

        foreach (var target in members) {
            var delivered = new List<string>();
            var dispatch = new PendingDispatcher();
            var recipientPackets = new PacketManager(dispatch);
            recipientPackets.RegisterClientUpdatePacketHandler<CoopHitUpdate>(ClientUpdatePacketId.CoopHitUpdate,
                hit => Delivered(hit, hit.Path));
            recipientPackets.RegisterClientUpdatePacketHandler<CoopSaveUpdate>(ClientUpdatePacketId.CoopSaveUpdate,
                save => Delivered(save, save.ObjectPath));
            Flush(egress[target]);
            var recipient = new ClientUpdateManager { Transport = new CapturingTransport(legacyUdp) };
            foreach (var frame in OvertakeAndDuplicate(links[target].Frames)) {
                Receive(recipient, recipientPackets, frame);
            }
            dispatch.Drain();
            var expected = new List<string> { "hit" };
            if (target == 1) expected.Add("direct");
            expected.Add("death");
            if (later.Contains(target)) expected.Add("next");
            Require(delivered.SequenceEqual(expected), $"Wrong delivery for {target} in a {count}-player room.");

            void Delivered(CoopEvent update, string name) {
                Require(update.PlayerId == Sender && update.TargetId == target && update.RoomTargets == null,
                    "Each downlink must use the ordinary authenticated, single-recipient format.");
                delivered.Add(name);
            }
        }

        List<ushort> Targets(CoopEvent update, string name) {
            uploads.Add(name);
            if (supports && members.Length > 1 && name is "hit" or "death") {
                Require(update.RoomTargets?.SequenceEqual(members) == true, "Enqueued room snapshot changed.");
            } else {
                Require(update.RoomTargets == null, "Unexpected multi-recipient encoding.");
            }
            return CoopTargets.Resolve(players, Sender, update.TargetId, update.RoomTargets);
        }
    }

    private static void CheckRoomQuickLoad() {
        var wire = new CapturingTransport(false);
        var sender = new ClientUpdateManager { Transport = wire, SupportsRoomTargets = true };
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { ObjectPath = "before" }, [1, 2]);
        sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "before" }, [1, 2]);
        Flush(sender);
        var stale = Read<ServerUpdatePacket, ServerUpdatePacketId>(wire.Frames.Single()).Single();
        wire.Frames.Clear();
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { ObjectPath = "pending" }, [1, 2]);
        sender.BeginQuickEpoch(7);
        sender.RestoringQuickWorld = true;
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { ObjectPath = "during" }, [1, 2]);
        sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "during" }, [1, 2]);
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.QuickSession, ObjectPath = "control" });
        sender.RestoringQuickWorld = false;
        sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "after" }, [1, 2]);
        Flush(sender);
        var seen = new List<string>();
        var packets = new PacketManager();
        packets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate,
            (_, hit) => seen.Add(hit.Path));
        packets.RegisterServerUpdatePacketHandler<CoopSaveUpdate>(ServerUpdatePacketId.CoopSaveUpdate,
            (_, save) => seen.Add(save.ObjectPath));
        var packet = Read<ServerUpdatePacket, ServerUpdatePacketId>(wire.Frames.Single()).Single();
        packets.HandleServerUpdatePacket(Sender, stale, sender.QuickEpoch);
        packets.HandleServerUpdatePacket(Sender, packet, sender.QuickEpoch);
        Require(seen.SequenceEqual(["control", "after"]), "Room events crossed the quick-load epoch.");
    }
}
