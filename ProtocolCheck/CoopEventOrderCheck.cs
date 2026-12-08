extern alias production;

using System.Reflection;
using production::SSMP.Api.Addon;
using production::SSMP.Game.Client.Save;
using production::SSMP.Networking;
using production::SSMP.Networking.Client;
using production::SSMP.Networking.Packet;
using production::SSMP.Networking.Packet.Data;
using production::SSMP.Networking.Packet.Update;
using production::SSMP.Networking.Server;
using production::SSMP.Networking.Transport.Common;
using production::SSMP.Util;

namespace ProtocolCheck;

internal static partial class CoopEventOrderCheck {
    private const ushort Sender = 12;
    private const ushort OtherSender = 20;

    public static void Run() {
        foreach (var legacy in new[] { false, true }) {
            ForwardHitHitDeath(legacy, splitAtSource: false);
            ForwardHitHitDeath(legacy, splitAtSource: true);
        }
        CheckRoomDelivery();
        DispatchMixedSenders();
        RetransmitLegacyGap();
        CheckSearchRoundVariables();
        CheckSearchWaits();
        CheckSearchReplacement(interveningHit: false, flushRound: false);
        CheckSearchReplacement(interveningHit: false, flushRound: true);
        CheckSearchReplacement(interveningHit: true, flushRound: false);

        var version = ModVersion.AsAddon();
        Require(version.Version != ModVersion.Short && version.Version.Length <= Addon.MaxVersionLength,
            "The wire change must be visible to old and new connection handshakes.");
        Require(ModVersion.TakeFrom([version]) == ModVersion.HandshakeVersion,
            "The version received in the handshake must match the version used for acceptance.");

        Console.WriteLine("Co-op event order passed: both dispatchers, hit-hit-death across packets, " +
                          "sender identity, wrap, Steam duplicates, legacy UDP retransmission and search compaction.");
    }

    private static void CheckSearchRoundVariables() {
        var search = new CreatureSearchRound<string>("find", 1, uint.MaxValue);
        search.RecordLoopStep("find", "ray");
        search.RecordLoopStep("ray", "find");
        var reads = 0;
        IEnumerable<string> ReadVariables(string state) {
            reads++;
            return [state, "shared"];
        }

        search.Collect("ray", ReadVariables);
        for (var i = 0; i < 990; i++) {
            search.Visit("find", "ray", ReadVariables);
            search.Visit("ray", "find", ReadVariables);
        }

        search.Collect("cancel", ReadVariables);
        Require(reads == 3 && search.Rounds == 992 && search.Worked.SetEquals(["find", "ray", "cancel", "shared"]),
            "Search compaction must collect each state's variables once and keep the exit data.");
        Require(search.CanContinue(1, uint.MaxValue, "find", "ray") &&
                !search.CanContinue(2, uint.MaxValue, "find", "ray") && !search.CanContinue(1, 0, "find", "ray"),
            "A new frame or interleaved event must end a search's silent steps.");
        Require(!search.CanContinue(1, uint.MaxValue, "ray", "wait") &&
                !search.CanContinue(1, uint.MaxValue, "find", "find"),
            "A previously unseen transition must be published, even when it leads to a known search state.");
        search.Ended = true;
        Require(!search.CanContinue(1, uint.MaxValue, "find", "ray"),
            "A completed search cannot start suppressing steps again.");
    }

    private static void CheckSearchWaits() {
        foreach (var type in new[] { "Wait", "WaitRandom", "RandomWait", "NextFrameEvent", "WaitForHeroInPosition" }) {
            Require(CreatureSearchAction.CanWait(type), $"{type} must end silent searching before entering its state.");
        }

        Require(CreatureSearchAction.CanWait("SendEvent", delay: 0.1f) &&
                CreatureSearchAction.CanWait("SendEvent", variableDelay: true) &&
                CreatureSearchAction.CanWait("SendEvent", repeats: true),
            "Delayed, variable-delay and repeating events must end silent searching.");
        Require(!CreatureSearchAction.CanWait("SendEvent") && !CreatureSearchAction.CanWait("RayCast2d"),
            "An immediate event or a ray cast can stay in an observed search loop.");
    }

    private static void CheckSearchReplacement(bool interveningHit, bool flushRound, ushort[]? roomTargets = null) {
        var wire = new CapturingTransport(legacy: false);
        var sender = new ClientUpdateManager { Transport = wire, SupportsRoomTargets = roomTargets != null };
        SetField(sender, "_coopOrder", uint.MaxValue - 2);

        sender.SetCoopSaveUpdate(SearchStep("first"), roomTargets);
        sender.SetCoopSaveUpdate(SearchStep("retry"), roomTargets);
        var retryOrder = sender.CoopEventOrder;
        if (flushRound) {
            Flush(sender);
        }

        if (interveningHit) {
            sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "hit" });
        }

        Require(sender.TryTakeBackCoopSaveUpdates(1, retryOrder) != interveningHit,
            "Only a search with no intervening co-op event may take back its pending step.");
        sender.SetCoopSaveUpdate(SearchStep("exit"), roomTargets);
        Flush(sender);

        var events = new List<(uint Order, string Name)>();
        var packets = new PacketManager();
        var epoch = new QuickEpochFence();
        packets.RegisterServerUpdatePacketHandler<CoopSaveUpdate>(ServerUpdatePacketId.CoopSaveUpdate, (_, save) =>
            events.Add((save.Order, save.ObjectPath)));
        packets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate, (_, hit) =>
            events.Add((hit.Order, hit.Path)));
        foreach (var bytes in wire.Frames) {
            foreach (var packet in Read<ServerUpdatePacket, ServerUpdatePacketId>(bytes)) {
                packets.HandleServerUpdatePacket(Sender, packet, epoch);
            }
        }

        var expected = new List<(uint, string)> { (uint.MaxValue - 1, "first") };
        if (interveningHit || flushRound) {
            expected.Add((uint.MaxValue, "retry"));
        }

        if (interveningHit) {
            expected.Add((0, "hit"));
        }

        expected.Add((interveningHit ? 1u : 0u, "exit"));
        Require(events.SequenceEqual(expected), "Search replacement must preserve event order, gaps and flushed steps.");

        static CoopSaveUpdate SearchStep(string name) => new() {
            Kind = CoopSaveUpdateKind.OwnCreature, ObjectPath = name
        };
    }

    private static void ForwardHitHitDeath(bool legacy, bool splitAtSource) {
        var uplink = new CapturingTransport(legacy);
        var downlink = new CapturingTransport(legacy);
        var sender = new ClientUpdateManager { Transport = uplink };
        var server = new ServerUpdateManager { Transport = downlink };
        var recipient = new ClientUpdateManager { Transport = new CapturingTransport(legacy) };
        var serverPackets = new PacketManager();
        var dispatcher = new PendingDispatcher();
        var clientPackets = new PacketManager(dispatcher);
        var expected = new (ushort, uint, string)[] {
            (Sender, uint.MaxValue - 1, "hit1"),
            (Sender, uint.MaxValue, "hit2"),
            (Sender, 0, "death")
        };
        var seenByServer = new List<(ushort, uint, string)>();
        var seenByRecipient = new List<(ushort, uint, string)>();

        serverPackets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate, (id, hit) => {
            seenByServer.Add((id, hit.Order, hit.Path));
            hit.PlayerId = id;
            server.AddCoopHitUpdateData(hit);
            Flush(server);
        });
        serverPackets.RegisterServerUpdatePacketHandler<CoopSaveUpdate>(
            ServerUpdatePacketId.CoopSaveUpdate, (id, save) => {
                seenByServer.Add((id, save.Order, save.ObjectPath));
                save.PlayerId = id;
                server.AddCoopSaveUpdateData(save);
                Flush(server);
            }
        );
        Capture(clientPackets, seenByRecipient);

        SetField(sender, "_coopOrder", uint.MaxValue - 2);
        SetField(sender, "_lastReliableSent", (ushort) (ushort.MaxValue - 1));
        SetField(server, "_lastReliableTaken", (ushort) (ushort.MaxValue - 1));
        SetField(server, "_lastReliableSent", (ushort) (ushort.MaxValue - 1));
        SetField(recipient, "_lastReliableTaken", (ushort) (ushort.MaxValue - 1));

        sender.SetCoopHitUpdate(new CoopHitUpdate { PlayerId = Sender, Path = "hit1" });
        sender.SetCoopHitUpdate(new CoopHitUpdate { PlayerId = OtherSender, Path = "hit2" });
        if (splitAtSource) {
            Flush(sender);
        }
        if (legacy && splitAtSource) {
            sender.SetChatMessage("chat");
            Flush(sender);
        }
        sender.SetCoopSaveUpdate(new CoopSaveUpdate {
            PlayerId = OtherSender,
            Kind = CoopSaveUpdateKind.CreatureDeath,
            ObjectPath = "death"
        });
        Flush(sender);

        var chatSeen = 0;
        serverPackets.RegisterServerUpdatePacketHandler<ChatMessage>(
            ServerUpdatePacketId.ChatMessage, (_, _) => chatSeen++
        );
        if (legacy && splitAtSource) {
            var chat = Read<ServerUpdatePacket, ServerUpdatePacketId>(uplink.Frames[1]).Single();
            Require((chat.Numbering & NumberingFlags.Numbered) == 0, "Legacy chat should keep its own reliability.");
        }

        foreach (var wire in OvertakeAndDuplicate(uplink.Frames)) {
            var packet = Read<ServerUpdatePacket, ServerUpdatePacketId>(wire).Single();
            server.OnReceivePacket<ServerUpdatePacket, ServerUpdatePacketId>(packet);
            foreach (var ready in server.TakeInOrder<ServerUpdatePacket, ServerUpdatePacketId>(packet)) {
                serverPackets.HandleServerUpdatePacket(Sender, ready, server.QuickEpoch);
            }
        }

        Require(seenByServer.SequenceEqual(expected), $"Server changed order, legacy={legacy}, split={splitAtSource}.");
        Require(chatSeen == (legacy && splitAtSource ? 1 : 0), "Legacy ordinary delivery must still deduplicate.");
        Require(downlink.Frames.Count == 3, "Forwarding should have split all three events across updates.");

        foreach (var wire in OvertakeAndDuplicate(downlink.Frames)) {
            Receive(recipient, clientPackets, wire);
        }
        dispatcher.Drain();

        Require(seenByRecipient.SequenceEqual(expected),
            $"Recipient changed order, legacy={legacy}, split={splitAtSource}.");
    }

    private static void DispatchMixedSenders(int directLimit = 0) {
        var wire = new CapturingTransport(legacy: false) { ActiveDatagramLimit = directLimit };
        var server = new ServerUpdateManager { Transport = wire };
        var recipient = new ClientUpdateManager { Transport = new CapturingTransport(legacy: false) };
        var dispatcher = new PendingDispatcher();
        var clientPackets = new PacketManager(dispatcher);
        var seen = new List<(ushort Player, uint Order, string Event)>();
        Capture(clientPackets, seen);

        server.AddCoopHitUpdateData(new CoopHitUpdate { PlayerId = Sender, Order = uint.MaxValue - 1, Path = "hit1" });
        server.AddCoopSaveUpdateData(new CoopSaveUpdate { PlayerId = OtherSender, Order = 3, ObjectPath = "save" });
        server.AddCoopHitUpdateData(new CoopHitUpdate { PlayerId = Sender, Order = uint.MaxValue, Path = "hit2" });
        server.AddCoopHitUpdateData(new CoopHitUpdate { PlayerId = OtherSender, Order = 50, Path = "hit" });
        server.AddCoopSaveUpdateData(new CoopSaveUpdate {
            PlayerId = Sender, Order = 0, Kind = CoopSaveUpdateKind.CreatureDeath, ObjectPath = "death"
        });
        Flush(server);
        foreach (var bytes in OvertakeAndDuplicate(wire.Frames)) Receive(recipient, clientPackets, bytes);
        dispatcher.Drain();

        Require(seen.Where(item => item.Player == Sender).Select(item => item.Event).SequenceEqual(["hit1", "hit2", "death"]),
            "A mixed forwarded packet put death before its hits.");
        Require(seen.Where(item => item.Player == OtherSender).Select(item => item.Event).SequenceEqual(["save", "hit"]),
            "The recipient must sort within each sender's independent counter.");
        Require(seen[0].Player == OtherSender, "Reordering one sender must preserve the other sender's slots.");
    }

    private static void RetransmitLegacyGap() {
        var outbound = new CapturingTransport(legacy: true);
        var sender = new ServerUpdateManager { Transport = outbound };
        var recipient = new ClientUpdateManager { Transport = new CapturingTransport(legacy: true) };
        var dispatcher = new PendingDispatcher();
        var clientPackets = new PacketManager(dispatcher);
        var seen = new List<(ushort, uint, string)>();
        Capture(clientPackets, seen);

        sender.AddCoopHitUpdateData(new CoopHitUpdate { PlayerId = Sender, Order = 1, Path = "hit" });
        Flush(sender);
        sender.AddCoopSaveUpdateData(new CoopSaveUpdate {
            PlayerId = Sender, Order = 2, Kind = CoopSaveUpdateKind.CreatureDeath, ObjectPath = "death"
        });
        Flush(sender);

        Receive(recipient, clientPackets, outbound.Frames[1]);
        dispatcher.Drain();
        Require(seen.Count == 0, "The death must wait for the missing hit.");

        var kept = (System.Collections.IEnumerable) FindField(sender, "_keptToSendAgain").GetValue(sender)!;
        foreach (var frame in kept) {
            SetField(frame, "_sentAt", DateTime.UtcNow.AddSeconds(-6));
        }
        outbound.Frames.Clear();
        Flush(sender);

        foreach (var wire in outbound.Frames) {
            Receive(recipient, clientPackets, wire);
        }
        dispatcher.Drain();
        Require(seen.SequenceEqual([(Sender, 1u, "hit"), (Sender, 2u, "death")]),
            "Replaying the missing UDP packet must release the later event once.");
    }

    private static void Capture(PacketManager manager, List<(ushort, uint, string)> seen) {
        manager.RegisterClientUpdatePacketHandler<CoopHitUpdate>(
            ClientUpdatePacketId.CoopHitUpdate, hit => seen.Add((hit.PlayerId, hit.Order, hit.Path))
        );
        manager.RegisterClientUpdatePacketHandler<CoopSaveUpdate>(
            ClientUpdatePacketId.CoopSaveUpdate, save => seen.Add((save.PlayerId, save.Order, save.ObjectPath))
        );
    }

    private static void Receive(ClientUpdateManager recipient, PacketManager manager, byte[] wire) {
        foreach (var packet in Read<ClientUpdatePacket, ClientUpdatePacketId>(wire)) {
            recipient.OnReceivePacket<ClientUpdatePacket, ClientUpdatePacketId>(packet);
            foreach (var ready in recipient.TakeInOrder<ClientUpdatePacket, ClientUpdatePacketId>(packet)) {
                manager.HandleClientUpdatePacket(ready, recipient.QuickEpoch);
            }
        }
    }

    private static IEnumerable<byte[]> OvertakeAndDuplicate(List<byte[]> frames) =>
        frames.AsEnumerable().Reverse().SelectMany(frame => new[] { frame, frame });

    internal static IEnumerable<TPacket> Read<TPacket, TId>(byte[] wire)
        where TPacket : UpdatePacket<TId>, new()
        where TId : Enum {
        byte[]? leftover = null;
        var packets = PacketManager.HandleReceivedData(wire, wire.Length, ref leftover);
        Require(leftover == null && packets.Count > 0, "The complete wire data must contain framed update packets.");
        foreach (var raw in packets) {
            var packet = new TPacket();
            Require(packet.ReadPacket(raw), "The real update packet must round-trip over its wire format.");
            yield return packet;
        }
    }

    internal static void Flush(object manager) => manager.GetType().BaseType!
        .GetMethod("CreateAndSendPacket", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, null);

    internal static void SetField(object target, string name, object value) => FindField(target, name).SetValue(target, value);

    private static FieldInfo FindField(object target, string name) {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = target.GetType();
        return type.GetField(name, Flags) ?? type.BaseType!.GetField(name, Flags)!;
    }

    private static void Require(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class PendingDispatcher : IPacketHandlerRegistryDispatcher {
        private readonly Queue<Action> _actions = new();

        public void Dispatch(Action action) => _actions.Enqueue(action);

        public void Drain() {
            while (_actions.TryDequeue(out var action)) {
                action();
            }
        }
    }

    internal sealed class CapturingTransport(bool legacy) : IReliableTransport, IDirectDatagramTransport {
        public int ActiveDatagramLimit { get; set; }
        public List<bool> ReliableWrites { get; } = [];
        public Action? AfterWrite { get; set; }
        public List<byte[]> Frames { get; } = [];
        public bool RequiresReliability => legacy;
        public bool RequiresSequencing => legacy;
        public int? Ping => null;
        public int MaxPacketSize => ushort.MaxValue;

        public event Action<byte[], int>? DataReceivedEvent {
            add { }
            remove { }
        }

        public void Connect(string address, int port) { }
        public void Disconnect() { }

        public void Send(byte[] buffer, int offset, int length) => Capture(buffer, offset, length, false);
        public void SendReliable(byte[] buffer, int offset, int length) => Capture(buffer, offset, length, true);

        private void Capture(byte[] buffer, int offset, int length, bool reliable) {
            Frames.Add(buffer.AsSpan(offset, length).ToArray());
            ReliableWrites.Add(reliable);
            AfterWrite?.Invoke();
        }
    }
}
