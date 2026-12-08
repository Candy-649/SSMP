extern alias production;

using production::SSMP.Game.Client.Save;
using production::SSMP.Math;
using production::SSMP.Networking;
using production::SSMP.Networking.Client;
using production::SSMP.Networking.Packet;
using production::SSMP.Networking.Packet.Data;
using production::SSMP.Networking.Packet.Update;
using production::SSMP.Networking.Server;
using production::SSMP.Networking.Transport.UDP;

namespace ProtocolCheck;

internal static partial class CoopEventOrderCheck {
    private const int DirectLimit = UdpMessageFraming.SingleDatagramPayloadLimit;

    public static void RunDirectScheduling() {
        CheckDirectMixedTraffic();
        DispatchMixedSenders(DirectLimit);
        CheckForwardedCombatOrder();
        CheckDirectBoundary();
        CheckAckDuringSend();
        CheckWorldProgressParts();
        CheckDirectBarriers();
        CheckDownstreamMovement();
        Console.WriteLine("Steam direct scheduling passed: real frames, byte limit, combat order, fair bulk, " +
                          "sequence wrap, ACK, replay, epoch, scene reentry and relay fallback.");
    }

    private static CoopSaveUpdate HostPart(int part) => new() {
        Kind = CoopSaveUpdateKind.HostSave, Key = 11, Part = (ushort) part, PartCount = 20,
        Bytes = Enumerable.Repeat((byte) part, 900).ToArray()
    };

    private static void CheckDirectMixedTraffic() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var sender = new ClientUpdateManager { Transport = wire };
        var other = new ServerUpdateManager { Transport = new CapturingTransport(false) };
        SetField(sender, "_localSequence", (ushort) (ushort.MaxValue - 1));
        SetField(sender, "_lastReliableSent", (ushort) (ushort.MaxValue - 1));
        SetField(other, "_lastReliableTaken", (ushort) (ushort.MaxValue - 1));
        SetField(sender, "_coopOrder", uint.MaxValue - 21);
        for (var i = 0; i < 20; i++) sender.SetCoopSaveUpdate(HostPart(i));
        sender.OnReceivePacket<ClientUpdatePacket, ClientUpdatePacketId>(new ClientUpdatePacket { Sequence = 79 });
        var packets = new PacketManager();
        var combat = new List<string>();
        var saved = new List<int>();
        packets.RegisterServerUpdatePacketHandler<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate,
            (_, h) => combat.Add(h.Path));
        packets.RegisterServerUpdatePacketHandler<CoopSaveUpdate>(ServerUpdatePacketId.CoopSaveUpdate, (_, s) => {
            if (s.Kind == CoopSaveUpdateKind.HostSave) {
                Require(s.Bytes.Length == 900 && s.Bytes.All(b => b == s.Part), "A save part changed on the wire.");
                saved.Add(s.Part);
            } else {
                combat.Add(s.Kind.ToString());
            }
        });

        var expected = new List<string>();
        for (var turn = 0; turn < 20; turn++) {
            sender.UpdatePlayerPosition(new Vector2(turn, 1), Vector2.Zero);
            for (var i = 0; i < 8; i++) {
                var name = $"hit{turn}/{i}";
                sender.SetCoopHitUpdate(new CoopHitUpdate { Path = name, Hit = new byte[650] });
                expected.Add(name);
            }
            sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.CreatureDeath });
            sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.OwnCreature });
            expected.AddRange(["CreatureDeath", "OwnCreature"]);
            var start = wire.Frames.Count;
            Flush(sender);
            var batch = wire.Frames.Skip(start).Select(b => Read<ServerUpdatePacket, ServerUpdatePacketId>(b).Single()).ToList();
            Require(batch.Count == 9 && !wire.ReliableWrites[start] && wire.ReliableWrites.Skip(start + 1).All(r => r),
                "The send turn must carry one independent movement and eight reliable writes.");
            Require(batch[0].GetPacketData().Count == 1 &&
                    batch[0].GetPacketData()[ServerUpdatePacketId.PlayerUpdate] is PlayerUpdate move && move.Position.X == turn,
                "The current movement must be first even under sustained save and combat load.");
            Require(batch[^1].GetPacketData()[ServerUpdatePacketId.CoopSaveUpdate] is PacketDataCollection<CoopSaveUpdate> part &&
                    ((CoopSaveUpdate) part.DataInstances.Single()).Part == turn, "The reserved save slot was lost.");
            Require(wire.Frames.Skip(start).All(b => b.Length <= DirectLimit), "A scheduled frame exceeds the UDP limit.");
        }
        for (var i = 0; i < 4; i++) Flush(sender);
        var frames = wire.Frames.Select(b => Read<ServerUpdatePacket, ServerUpdatePacketId>(b).Single()).ToList();
        for (var i = 0; i < frames.Count; i++) {
            Require(frames[i].Sequence == unchecked((ushort) (ushort.MaxValue - 1 + i)) && frames[i].Ack == 79,
                "Every split frame needs a fresh packet sequence and the current ACK.");
        }
        foreach (var group in frames.Chunk(9)) {
            foreach (var frame in Enumerable.Reverse(group).SelectMany(p => new[] { p, p })) {
                other.OnReceivePacket<ServerUpdatePacket, ServerUpdatePacketId>(frame);
                foreach (var ready in other.TakeInOrder<ServerUpdatePacket, ServerUpdatePacketId>(frame))
                    packets.HandleServerUpdatePacket(Sender, ready, other.QuickEpoch);
            }
        }
        Require(combat.SequenceEqual(expected) && saved.SequenceEqual(Enumerable.Range(0, 20)),
            "Reordered and duplicated writes must dispatch hits, deaths, phases and save parts once in order.");

        sender.ReplayUnacknowledgedOnNextAck();
        var ackWire = new CapturingTransport(false);
        var ackSender = new ServerUpdateManager { Transport = ackWire };
        SetField(ackSender, "_lastReliableTaken", unchecked((ushort) (frames[^1].ReliableNumber - 3)));
        Flush(ackSender);
        var ack = Read<ClientUpdatePacket, ClientUpdatePacketId>(ackWire.Frames.Single()).Single();
        sender.TakeInOrder<ClientUpdatePacket, ClientUpdatePacketId>(ack);
        var replayStart = wire.Frames.Count;
        sender.UpdatePlayerPosition(Vector2.Zero, Vector2.Zero);
        Flush(sender);
        var replay = wire.Frames.Skip(replayStart + 1).SelectMany(Read<ServerUpdatePacket, ServerUpdatePacketId>).ToList();
        var originals = frames.Where(f => (f.Numbering & NumberingFlags.Numbered) != 0).TakeLast(3).ToList();
        Require(!wire.ReliableWrites[replayStart] && wire.ReliableWrites.Skip(replayStart + 1).All(r => r) &&
                wire.Frames.Skip(replayStart).All(b => b.Length <= DirectLimit) &&
                replay.Select(p => (p.Sequence, p.ReliableNumber)).SequenceEqual(originals.Select(p => (p.Sequence, p.ReliableNumber))),
            "Movement must precede replay of just the unacknowledged original numbered frames.");
    }

    private static void CheckForwardedCombatOrder() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var server = new ServerUpdateManager { Transport = wire };
        server.AddCoopHitUpdateData(new CoopHitUpdate { PlayerId = Sender, Order = 40, Path = "hit" });
        server.AddCoopSaveUpdateData(new CoopSaveUpdate {
            PlayerId = Sender, Order = 41, Kind = CoopSaveUpdateKind.CreatureDeath, ObjectPath = "death"
        });
        server.AddCoopSaveUpdateData(new CoopSaveUpdate {
            PlayerId = OtherSender, Order = 3, Kind = CoopSaveUpdateKind.OwnCreature, ObjectPath = "phase"
        });
        Flush(server);
        var recipient = new ClientUpdateManager { Transport = new CapturingTransport(false) };
        var dispatcher = new PendingDispatcher();
        var handlers = new PacketManager(dispatcher);
        var seen = new List<(ushort Player, uint Order, string Name)>();
        Capture(handlers, seen);
        foreach (var bytes in OvertakeAndDuplicate(wire.Frames)) Receive(recipient, handlers, bytes);
        dispatcher.Drain();
        Require(seen.Select(item => item.Name).SequenceEqual(["hit", "phase", "death"]),
            "Cutting forwarded combat frames must preserve the original dispatch slots across different senders.");
    }

    private static void CheckDirectBoundary() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var sender = new ClientUpdateManager { Transport = wire };
        sender.BeginQuickEpoch(7);
        void SendPair(int extra) {
            sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldState, Scene = "山谷" });
            sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldState, Scene = new string('x', extra) });
            Flush(sender);
        }
        SendPair(0);
        var padding = DirectLimit - wire.Frames.Single().Length;
        SendPair(padding);
        Require(wire.Frames.Count == 2 && wire.Frames[1].Length == 1188, "The exact framed limit should fit.");
        SendPair(padding + 1);
        Require(wire.Frames.Count == 4 && wire.Frames.Skip(2).All(b => b.Length < DirectLimit),
            "One byte past the limit must split before transmitting, including UTF-8 and the epoch trailer.");
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldState, Scene = new string('x', 1400) });
        sender.UpdatePlayerPosition(Vector2.Zero, Vector2.Zero);
        Flush(sender);
        Require(wire.Frames[^2].Length < DirectLimit && wire.Frames[^1].Length > DirectLimit && wire.ReliableWrites[^1],
            "An indivisible large record must use the reliable relay without taking movement along.");
    }

    private static void CheckAckDuringSend() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var sender = new ClientUpdateManager { Transport = wire };
        sender.SetCoopSaveUpdate(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.QuickSession, ObjectPath = new string('a', 64), Scene = "Citadel_03",
            Amounts = [1800], Bytes = new byte[900]
        });
        sender.SetCoopSaveUpdate(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.QuickSession, Sequence = 1, ObjectPath = new string('a', 64), Scene = "Citadel_03",
            Amounts = [1800], Bytes = new byte[900]
        });
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.QuickSession, StateName = "commit" });
        wire.AfterWrite = () => sender.OnReceivePacket<ClientUpdatePacket, ClientUpdatePacketId>(
            new ClientUpdatePacket { Sequence = (ushort) (20 + wire.Frames.Count) });
        Flush(sender);
        var frames = wire.Frames.Select(b => Read<ServerUpdatePacket, ServerUpdatePacketId>(b).Single()).ToArray();
        var saves = frames.Select(p => (CoopSaveUpdate) ((RawPacketDataCollection)
            p.GetPacketData()[ServerUpdatePacketId.CoopSaveUpdate]).DataInstances.Single()).ToArray();
        Require(frames.Length == 3 && frames[1].Ack == 21 && frames[2].Ack == 22 &&
                saves[0].Bytes.Length == 900 && saves[1].Sequence == 1 && saves[2].StateName == "commit" &&
                wire.Frames.All(b => b.Length <= DirectLimit) && wire.ReliableWrites.All(r => r),
            "Quick parts and commit must stay in order, with current ACKs sampled between writes.");
    }

    private static void CheckWorldProgressParts() {
        var items = Enumerable.Range(0, 160).Select(i => (Scene: $"缝合镇{i}", Id: $"世界对象{i}")).ToList();
        var flags = Enumerable.Range(0, 32).Select(i => (Name: $"标记{i}", Value: i)).ToList();
        var parts = WorldStateParts.Build(["boss"], items, [("wish", 9)], flags, direct: true);
        Require(WorldStateParts.Build(["boss"], items, [("wish", 9)], flags, direct: false).Count == 4,
            "Other transports must keep the original 64-entry world progress parts.");
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var sender = new ClientUpdateManager { Transport = wire };
        sender.BeginQuickEpoch(9);
        for (var i = 0; i < parts.Count; i++) {
            parts[i].Part = (ushort) i;
            parts[i].PartCount = (ushort) parts.Count;
            sender.SetCoopSaveUpdate(parts[i]);
        }
        Flush(sender);
        Require(wire.Frames.All(b => b.Length <= DirectLimit), "Actual world progress frames must fit.");
        var restored = wire.Frames.SelectMany(Read<ServerUpdatePacket, ServerUpdatePacketId>)
            .SelectMany(p => ((RawPacketDataCollection) p.GetPacketData()[ServerUpdatePacketId.CoopSaveUpdate])
                .DataInstances.Cast<CoopSaveUpdate>()).ToArray();
        Require(restored.Length == parts.Count && restored.All(s => s.PartCount == parts.Count) &&
                restored.Select(s => (int) s.Part).SequenceEqual(Enumerable.Range(0, parts.Count)) &&
                restored.SelectMany(s => s.Records).SequenceEqual(["boss"]) &&
                restored.SelectMany(s => s.ItemScenes.Zip(s.ItemIds)).SequenceEqual(items) &&
                restored.SelectMany(s => s.WishNames.Zip(s.WishValues)).SequenceEqual([("wish", 9)]) &&
                restored.SelectMany(s => s.FlagNames.Zip(s.FlagValues)).SequenceEqual(flags),
            "World parts must reconstruct the same indexed objects, wishes and flags.");
    }

    private static void CheckDirectBarriers() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var sender = new ClientUpdateManager { Transport = wire };
        for (var i = 0; i < 20; i++) sender.SetCoopSaveUpdate(HostPart(i));
        sender.SetCoopSaveUpdate(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.QuickSession, Part = 1 });
        sender.SetCoopHitUpdate(new CoopHitUpdate { Path = "old" });
        Flush(sender);
        Require(wire.Frames.Count == 8, "The quick control must wait for preceding save pieces.");
        sender.BeginQuickEpoch(55);
        sender.UpdatePlayerPosition(Vector2.Zero, Vector2.Zero);
        Flush(sender);
        var after = wire.Frames.Skip(8).Select(b => Read<ServerUpdatePacket, ServerUpdatePacketId>(b).Single()).ToArray();
        Require(after.Length == 2 && after.All(p => p.QuickEpoch == 55) &&
                ((CoopSaveUpdate) ((RawPacketDataCollection) after[0].GetPacketData()[ServerUpdatePacketId.CoopSaveUpdate])
                    .DataInstances.Single()).Kind == CoopSaveUpdateKind.QuickSession &&
                after[1].GetPacketData().ContainsKey(ServerUpdatePacketId.PlayerUpdate),
            "The epoch change must discard queued world data and preserve the control before new movement.");

        for (var i = 0; i < 20; i++) sender.SetCoopSaveUpdate(HostPart(i));
        Flush(sender);
        wire.ActiveDatagramLimit = 0;
        sender.SetCoopHitUpdate(new CoopHitUpdate());
        sender.UpdatePlayerPosition(Vector2.Zero, Vector2.Zero);
        Flush(sender);
        var last = Read<ServerUpdatePacket, ServerUpdatePacketId>(wire.Frames[^1]).Single().GetPacketData();
        Require(wire.Frames.Count == 31 && last.ContainsKey(ServerUpdatePacketId.PlayerUpdate) &&
                last.ContainsKey(ServerUpdatePacketId.CoopHitUpdate), "Relay fallback must drain and resume original batching.");
    }

    private static void CheckDownstreamMovement() {
        var wire = new CapturingTransport(false) { ActiveDatagramLimit = DirectLimit };
        var server = new ServerUpdateManager { Transport = wire };
        for (ushort id = 0; id < 100; id++) {
            server.QueuePlayerUpdate(id, new PlayerUpdate { Position = new Vector2(id, 0) }, PlayerUpdateType.Position);
        }
        server.AddCoopHitUpdateData(new CoopHitUpdate());
        Flush(server);
        var ids = wire.Frames.SkipLast(1).SelectMany(b =>
            ((RawPacketDataCollection) Read<ClientUpdatePacket, ClientUpdatePacketId>(b).Single()
                .GetPacketData()[ClientUpdatePacketId.PlayerUpdate]).DataInstances.Cast<PlayerUpdate>().Select(p => p.Id));
        Require(wire.Frames.Count == 3 && wire.Frames.All(b => b.Length <= DirectLimit) &&
                ids.SequenceEqual(Enumerable.Range(0, 100).Select(i => (ushort) i)), "Forwarded players must fit whole per peer.");

        server.AddPlayerLeaveSceneData(4, "cave");
        server.AddPlayerEnterSceneData(4, "cave", Vector2.Zero, true, 0);
        server.AddPlayerRoomData(4, "cave", PlayerUpdateType.None);
        server.AddCoopHitUpdateData(new CoopHitUpdate());
        Flush(server);
        var last = Read<ClientUpdatePacket, ClientUpdatePacketId>(wire.Frames[^1]).Single().GetPacketData();
        Require(wire.Frames.Count == 4 && last.ContainsKey(ClientUpdatePacketId.PlayerEnterScene) &&
                last.ContainsKey(ClientUpdatePacketId.PlayerLeaveScene) && last.ContainsKey(ClientUpdatePacketId.PlayerRoom),
            "Same-frame scene reentry and room declaration must remain atomic.");
    }
}
