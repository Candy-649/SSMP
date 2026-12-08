using System;
using System.Collections.Generic;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;

namespace SSMP.Networking;

internal sealed class DirectUpdateQueue<TPacket, TId>
    where TPacket : UpdatePacket<TId>, new()
    where TId : Enum {
    internal const int FramesPerTurn = 8;
    private readonly Queue<TPacket> _movement = new();
    private readonly Queue<TPacket> _hostSave = new();
    private readonly Queue<TPacket> _ordered = new();
    private TPacket? _lastBarrier;
    private TPacket? _movementBarrier;
    private readonly LengthCountingPacket _counter = new();
    private static readonly int EmptyLength = MeasureEmptyFrame();

    public int Count => _ordered.Count + _movement.Count + _hostSave.Count;
    public int MovementCount => _movement.Count;
    public void EnqueueBarrier(TPacket packet, bool holdsMovement = true) {
        while (_hostSave.Count > 0) _ordered.Enqueue(_hostSave.Dequeue());
        _ordered.Enqueue(_lastBarrier = packet);
        if (holdsMovement) _movementBarrier = packet;
    }

    private static int MeasureEmptyFrame() {
        var raw = new Packet.Packet();
        new TPacket().CreatePacket(raw);
        return raw.Length;
    }

    public TPacket Dequeue(bool reserveBulk) {
        if (_movement.Count > 0) return _movement.Dequeue();
        if (_hostSave.Count > 0 && (_ordered.Count == 0 || reserveBulk && _lastBarrier == null)) {
            return _hostSave.Dequeue();
        }
        var packet = _ordered.Dequeue();
        if (packet == _lastBarrier) _lastBarrier = null;
        if (packet == _movementBarrier) _movementBarrier = null;
        return packet;
    }

    public void Clear() {
        _movement.Clear();
        _hostSave.Clear();
        _ordered.Clear();
        _lastBarrier = null;
        _movementBarrier = null;
    }

    public void ChangeEpoch(ulong epoch) {
        _lastBarrier = null;
        _movementBarrier = null;
        _movement.Clear();
        _hostSave.Clear();
        var count = _ordered.Count;
        while (count-- > 0) {
            var packet = _ordered.Dequeue();
            packet.ChangeQuickEpoch(epoch);
            if (packet.HasPayload) EnqueueBarrier(packet);
        }
    }

    public void Schedule(TPacket source, int limit) {
        var data = source.SendingData;
        var (player, save, hit) = source.DirectUpdateIds;
        data.TryGetValue(save, out var saves);
        data.TryGetValue(hit, out var hits);
        if (data.Count == 1 && !source.HasExtras && _movementBarrier == null && data.TryGetValue(player, out var only)) {
            QueueMovement(source, player, only, limit);
            return;
        }
        var tiedToPlayer = source.HasExtras;
        var before = false;
        var after = source.HasExtras;
        foreach (var (id, value) in data) {
            if (id.Equals(save) || id.Equals(hit) || id.Equals(player)) continue;
            if (Comparer<TId>.Default.Compare(id, save) < 0) before = true;
            else after = true;
            if (value is not (PacketDataCollection<BattleSceneUpdate> or PacketDataCollection<BossRoomUpdate> or
                    PacketDataCollection<CoopCheckUpdate> or ChatMessage or PacketDataCollection<ChatMessage>)) {
                tiedToPlayer = true;
            }
        }

        var quickControl = saves is RawPacketDataCollection collection &&
                           collection.DataInstances.Exists(item => item is CoopSaveUpdate {
                               Kind: CoopSaveUpdateKind.QuickSession, Bytes.Length: 0
                           });
        if (data.TryGetValue(player, out var movement)) {
            if (!tiedToPlayer && !quickControl && _movementBarrier == null) {
                data.Remove(player);
                var realtime = new TPacket { QuickEpoch = source.QuickEpoch };
                realtime.SendingData.Add(player, movement);
                QueueMovement(realtime, player, movement, limit);
            } else {
                before = true;
            }
        }

        // Room entry/leave and the final room declaration are interpreted together at dispatch.
        if (source.ContainsResentData || before && after && tiedToPlayer && (saves != null || hits != null)) {
            EnqueueBarrier(source);
            return;
        }

        data.Remove(save);
        data.Remove(hit);
        source.OrderedWithCoopEvents = saves?.IsReliable == true || hits?.IsReliable == true ||
                                       movement != null && _movementBarrier != null;
        TPacket? suffix = null;
        if (before && after && (saves != null || hits != null)) {
            foreach (var id in new List<TId>(data.Keys)) {
                if (Comparer<TId>.Default.Compare(id, hit) <= 0) continue;
                suffix ??= new TPacket { QuickEpoch = source.QuickEpoch, OrderedWithCoopEvents = source.OrderedWithCoopEvents };
                suffix.SendingData.Add(id, data[id]);
                data.Remove(id);
            }
        }
        if (before && source.HasPayload) EnqueueBarrier(source);
        if (saves != null || hits != null) {
            var events = new Dictionary<TId, IPacketData>(2);
            if (saves != null) events.Add(save, saves);
            if (hits != null) events.Add(hit, hits);
            QueueEvents(source.QuickEpoch, events, save, hit, limit);
        }
        if (!before && source.HasPayload) EnqueueBarrier(source);
        if (suffix != null) EnqueueBarrier(suffix);
        if (Count == 0) _ordered.Enqueue(source);
    }

    private void QueueMovement(TPacket source, TId player, IPacketData data, int limit) {
        if (data is not PacketDataCollection<PlayerUpdate> players || players.DataInstances.Count <= 1) {
            _movement.Enqueue(source);
            return;
        }
        var frameBytes = EmptyLength + (source.QuickEpoch == 0 ? 0 : sizeof(ulong)) + sizeof(ushort);
        var bytes = frameBytes;
        var start = 0;
        for (var i = 0; i < players.DataInstances.Count; i++) {
            var size = Measure(players.DataInstances[i]);
            if (i > start && bytes + size > limit) {
                QueueRange(start, i - start);
                start = i;
                bytes = frameBytes;
            }
            bytes += size;
        }
        if (start == 0) _movement.Enqueue(source);
        else QueueRange(start, players.DataInstances.Count - start);

        void QueueRange(int index, int count) {
            var frame = new TPacket { QuickEpoch = source.QuickEpoch };
            var group = new PacketDataCollection<PlayerUpdate>();
            group.DataInstances.AddRange(players.DataInstances.GetRange(index, count));
            frame.SendingData.Add(player, group);
            _movement.Enqueue(frame);
        }
    }

    private int Measure(IPacketData item) {
        _counter.Reset();
        try {
            item.WriteData(_counter);
            return _counter.Length;
        } catch (Exception) {
            // Isolate a bad record so the regular writer can diagnose it and still send its neighbours.
            return ushort.MaxValue;
        }
    }

    private enum EventLane { Combat, HostSave, Ordered, SavePart, QuickControl }

    private static EventLane LaneFor(IPacketData item) => item switch {
        CoopHitUpdate or CoopSaveUpdate {
            Kind: CoopSaveUpdateKind.CreatureDeath or CoopSaveUpdateKind.OwnCreature
            or CoopSaveUpdateKind.BossFight
        } => EventLane.Combat,
        CoopSaveUpdate { Kind: CoopSaveUpdateKind.HostSave, PartCount: > 0, Bytes.Length: > 0 } => EventLane.HostSave,
        CoopSaveUpdate { Kind: CoopSaveUpdateKind.WorldState } or CoopSaveUpdate {
            Kind: CoopSaveUpdateKind.QuickSession, Bytes.Length: > 0
        } => EventLane.SavePart,
        CoopSaveUpdate { Kind: CoopSaveUpdateKind.QuickSession } => EventLane.QuickControl,
        _ => EventLane.Ordered
    };

    private void QueueEvents(ulong epoch, Dictionary<TId, IPacketData> events, TId save, TId hit, int limit) {
        var emptyBytes = EmptyLength + (epoch == 0 ? 0 : sizeof(ulong));
        TPacket? frame = null;
        var frameBytes = 0;
        var lane = EventLane.Ordered;
        var forwarding = typeof(TId) == typeof(ClientUpdatePacketId);
        void Append(TId id, IPacketData item) {
            var nextLane = LaneFor(item);
            var bytes = Measure(item);
            var hasCollection = frame != null && frame.SendingData.ContainsKey(id);
            // On forwarding, a second save/hit sort inside a newly cut frame could exchange different senders' slots.
            if (frame == null || lane != nextLane || forwarding && !hasCollection ||
                frameBytes + bytes + (hasCollection ? 0 : sizeof(ushort)) > limit) {
                frame = new TPacket { QuickEpoch = epoch };
                lane = nextLane;
                if (lane == EventLane.HostSave) _hostSave.Enqueue(frame);
                else if (lane == EventLane.Combat) _ordered.Enqueue(frame);
                else EnqueueBarrier(frame, holdsMovement: lane == EventLane.QuickControl);
                frameBytes = emptyBytes;
            }

            if (!frame.SendingData.TryGetValue(id, out var entries)) {
                entries = item is CoopHitUpdate ? new PacketDataCollection<CoopHitUpdate>() :
                    new PacketDataCollection<CoopSaveUpdate>();
                frame.SendingData.Add(id, entries);
                frameBytes += sizeof(ushort);
            }
            ((RawPacketDataCollection) entries).DataInstances.Add(item);
            frameBytes += bytes;
        }

        PacketManager.UnpackOrderedUpdates(events, save, hit, forwarding,
            (Action<TId, IPacketData>) Append, static (append, id, item) => append(id, item));
    }
}
