using System;
using System.Collections.Generic;
using SSMP.Logging;
using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Abstract base class for the update packet.
/// </summary>
/// <typeparam name="TPacketId"></typeparam>
internal abstract class UpdatePacket<TPacketId> : BasePacket<TPacketId> where TPacketId : Enum {
    /// <summary>
    /// The sequence number of this packet.
    /// </summary>
    public ushort Sequence { get; set; }

    public long ReceivedOrder { get; set; }
    internal ulong QuickEpoch { get; set; }

    internal abstract (TPacketId Player, TPacketId Save, TPacketId Hit) DirectUpdateIds { get; }
    internal Dictionary<TPacketId, IPacketData> SendingData => NormalPacketData;
    internal bool HasExtras => AddonPacketData.Count != 0 || ContainsResentData;
    internal bool OrderedWithCoopEvents { get; set; }
    internal bool HasPayload => NormalPacketData.Count != 0 || HasExtras;

    internal bool HasCoopEvents {
        get {
            foreach (var data in NormalPacketData.Values) {
                if (data is PacketDataCollection<CoopSaveUpdate> { DataInstances.Count: > 0 } or
                    PacketDataCollection<CoopHitUpdate> { DataInstances.Count: > 0 }) {
                    return true;
                }
            }

            return false;
        }
    }

    protected abstract bool IsConnectionData(TPacketId id);

    internal bool CrossesQuickLoad(TPacketId id, IPacketData data) =>
        IsConnectionData(id) || data is CoopSaveUpdate { Kind: CoopSaveUpdateKind.QuickSession };

    private Dictionary<TPacketId, IPacketData> KeepConnectionData(Dictionary<TPacketId, IPacketData> entries) {
        var kept = new Dictionary<TPacketId, IPacketData>();
        foreach (var (id, data) in entries) {
            if (IsConnectionData(id)) {
                kept.Add(id, data);
            } else if (data is PacketDataCollection<CoopSaveUpdate> saves) {
                var control = new PacketDataCollection<CoopSaveUpdate>();
                control.DataInstances.AddRange(saves.DataInstances.FindAll(item => CrossesQuickLoad(id, item)));
                if (control.DataInstances.Count > 0) {
                    kept.Add(id, control);
                }
            }
        }
        return kept;
    }

    internal void ChangeQuickEpoch(ulong epoch) {
        var kept = KeepConnectionData(NormalPacketData);
        NormalPacketData.Clear();
        foreach (var (id, value) in kept) {
            NormalPacketData.Add(id, value);
        }
        if (_resendPacketData != null) {
            foreach (var sequence in new List<ushort>(_resendPacketData.Keys)) {
                var controls = KeepConnectionData(_resendPacketData[sequence]);
                if (controls.Count > 0) {
                    _resendPacketData[sequence] = controls;
                } else {
                    _resendPacketData.Remove(sequence);
                }
            }
        }
        AddonPacketData.Clear();
        _resendAddonPacketData = null;
        QuickEpoch = epoch;
    }

    /// <summary>
    /// The acknowledgement number of this packet.
    /// </summary>
    public ushort Ack { get; set; }

    /// <summary>
    /// Bit i acknowledges sequence number (Ack - i - 1).
    /// </summary>
    public ulong AckField { get; set; }

    /// <summary>
    /// What the numbering of the packets with ordered reliable data says (see <see cref="ReliableNumbering"/>).
    /// </summary>
    public NumberingFlags Numbering { get; private set; }

    /// <summary>
    /// The number of this packet among the packets of its sender that carry reliable data, when
    /// <see cref="Numbering"/> says it is one of them; in a packet without reliable data that went through the
    /// numbering, the number of the last one that its sender sent.
    /// </summary>
    public ushort ReliableNumber { get; private set; }

    /// <summary>
    /// The number of the last packet with reliable data that the sender of this one took in from the other side, in
    /// the order they were sent, when <see cref="Numbering"/> says the packet went through the numbering.
    /// </summary>
    public ushort ReliableAck { get; private set; }

    /// <summary>
    /// Whether <see cref="ReadPacket"/> read the headers of this packet, its numbering among them, but not the rest of
    /// it. On a transport whose packets with reliable data are numbered, it is still taken in by its number, so that
    /// what came after it does not wait for it, and nothing of it is handled (UpdateManager.TakeInOrder).
    /// </summary>
    public bool OnlyHeadersRead { get; private set; }

    /// <summary>
    /// Where the numbering of reliable data is in the packet that <see cref="CreatePacket"/> made last, counted from
    /// its start, so that it can be written there once it is known (see <see cref="ReliableNumbering.Stamp"/>).
    /// </summary>
    public int ReliableHeaderAt { get; private set; }

    /// <summary>
    /// Resend packet data indexed by sequence number it originates from.
    /// </summary>
    private Dictionary<ushort, Dictionary<TPacketId, IPacketData>>? _resendPacketData;

    /// <summary>
    /// Resend addon packet data indexed by sequence number it originates from.
    /// </summary>
    private Dictionary<ushort, Dictionary<byte, AddonPacketData>>? _resendAddonPacketData;

    public bool ContainsResentData =>
        _resendPacketData is { Count: > 0 } || _resendAddonPacketData is { Count: > 0 };

    /// <summary>
    /// How many packets in a row the data that this one sends again was lost with.
    /// </summary>
    internal int ResendGeneration { get; private set; }

    public IOrderedStateUpdate LatestOrderedState(TPacketId id, IOrderedStateUpdate update) {
        if (FindLatestStateResend(id, out var sequence) is { } resent) {
            resent.OriginalOrder = ReceivedOrder + ReceivedSequenceWindow.SequenceOffset(sequence, Sequence);
            return resent;
        }

        update.OriginalOrder = ReceivedOrder;
        return update;
    }

    private IOrderedStateUpdate? FindLatestStateResend(TPacketId id, out ushort sequence) {
        sequence = Sequence;
        if (NormalPacketData.ContainsKey(id) || _resendPacketData == null) {
            return null;
        }

        IOrderedStateUpdate? latest = null;
        var latestOffset = int.MinValue;
        foreach (var (source, data) in _resendPacketData) {
            if (!data.TryGetValue(id, out var value) || value is not IOrderedStateUpdate ordered) {
                continue;
            }

            var offset = ReceivedSequenceWindow.SequenceOffset(source, Sequence);
            if (offset > latestOffset) {
                latest = ordered;
                latestOffset = offset;
                sequence = source;
            }
        }

        return latest;
    }

    /// <summary>
    /// Write header info into the given packet (sequence number, acknowledgement number and ack field).
    /// </summary>
    /// <param name="packet">The packet to write the header info into.</param>
    private void WriteHeaders(Packet packet) {
        packet.Write(Sequence);
        packet.Write(Ack);
        packet.Write(AckField);

        // Written as nothing here and filled in once the packet is made, when it is known whether it carries reliable
        // data at all (UpdateManager.CreateAndSendPacket)
        ReliableHeaderAt = packet.Length;
        packet.Write((byte) NumberingFlags.None);
        packet.Write((ushort) 0);
        packet.Write((ushort) 0);
    }

    /// <summary>
    /// Read header info from the given packet (sequence number, acknowledgement number and ack field).
    /// </summary>
    /// <param name="packet">The packet to read header info from.</param>
    private void ReadHeaders(Packet packet) {
        Sequence = packet.ReadUShort();
        Ack = packet.ReadUShort();
        AckField = packet.ReadULong();
        Numbering = (NumberingFlags) packet.ReadByte();
        ReliableNumber = packet.ReadUShort();
        ReliableAck = packet.ReadUShort();
    }

    /// <inheritdoc />
    public override void CreatePacket(Packet packet) {
        WriteHeaders(packet);

        base.CreatePacket(packet);

        if (_resendPacketData is { Count: > 0 } packetResends) {
            WriteResends(packet, packetResends, WritePacketData);
        } else {
            packet.Write((ushort) 0);
        }

        if (_resendAddonPacketData is { Count: > 0 } addonResends) {
            WriteResends(packet, addonResends, WriteAddonDataDict);
        } else {
            packet.Write((ushort) 0);
        }

        if (QuickEpoch != 0) {
            packet.Write(QuickEpoch);
        }

        // The length goes in front of everything, which moves the numbering of reliable data along with the rest
        var unprefixed = packet.Length;
        packet.WriteLength();
        ReliableHeaderAt += packet.Length - unprefixed;
    }

    private void WriteResends<TData>(
        Packet packet,
        Dictionary<ushort, TData> resends,
        Func<Packet, TData, bool> writeData
    ) {
        var resendCount = System.Math.Min(resends.Count, ushort.MaxValue);
        if (resendCount < resends.Count) {
            Logger.Error("Length of resend packet data dictionary does not fit in ushort");
        }

        packet.Write((ushort) resendCount);
        foreach (var (sequence, data) in resends) {
            if (resendCount-- == 0) {
                break;
            }

            packet.Write(sequence);
            writeData(packet, data);
            ContainsReliableData = true;
        }
    }

    /// <inheritdoc />
    public override bool ReadPacket(Packet packet) {
        // TODO: maybe get rid of exception catching in packet reading and rely on bool return values for all
        // packet reading methods (including Packet class)
        try {
            ReadHeaders(packet);
        } catch (Exception e) {
            WarnUnreadable("its headers", e);
            return false;
        }

        if (!base.ReadPacket(packet)) {
            OnlyHeadersRead = true;
            return false;
        }

        try {
            // Read the length of the resend data
            var resendLength = packet.ReadUShort();

            while (resendLength-- > 0) {
                // Read the sequence number of the packet it was lost from
                var seq = packet.ReadUShort();

                // Create a new dictionary for the packet data and read the data from the packet into it
                var packetData = new Dictionary<TPacketId, IPacketData>();
                ReadPacketData(packet, packetData);
                OnReadResend(seq, packetData);

                // Input the data into the resend dictionary keyed by its sequence number
                (_resendPacketData ??= new())[seq] = packetData;
            }

            // Read the length of the addon resend data
            resendLength = packet.ReadUShort();

            while (resendLength-- > 0) {
                // Read the sequence number of the packet it was lost from
                var seq = packet.ReadUShort();

                // Create a new dictionary for the addon data and read the data from the packet into it
                var addonDataDict = new Dictionary<byte, AddonPacketData>();
                ReadAddonDataDict(packet, addonDataDict);

                // Input the dictionary into the resend dictionary keyed by its sequence number
                (_resendAddonPacketData ??= new())[seq] = addonDataDict;
            }
            QuickEpoch = packet.RemainingBytes switch {
                0 => 0,
                sizeof(ulong) => packet.ReadULong(),
                _ => throw new FormatException("Invalid quick-load epoch trailer")
            };
        } catch (Exception e) {
            WarnUnreadable("its resent data", e);
            OnlyHeadersRead = true;
            return false;
        }

        // Received updates are consumed once, so only resends need a merged copy.
        if (!ContainsResentData) {
            CachedAllPacketData = NormalPacketData;
            CachedAllAddonData = AddonPacketData;
            IsAllPacketDataCached = true;
        }

        return true;
    }

    protected virtual void OnReadResend(ushort sequence, Dictionary<TPacketId, IPacketData> data) { }

    /// <summary>
    /// Set the reliable packet data contained in the lost packet as resend data in this one.
    /// </summary>
    /// <param name="lostPacket">The update packet instance that was lost.</param>
    public void SetLostReliableData(UpdatePacket<TPacketId> lostPacket) {
        ResendGeneration = System.Math.Max(
            ResendGeneration,
            lostPacket.ContainsResentData ? lostPacket.ResendGeneration + 1 : 1
        );
        var current = lostPacket.QuickEpoch == QuickEpoch;
        var normal = lostPacket.NormalPacketData;
        KeepReliableData(lostPacket.Sequence, current ? normal : KeepConnectionData(normal));
        if (lostPacket._resendPacketData != null) {
            foreach (var (sequence, data) in lostPacket._resendPacketData) {
                KeepReliableData(sequence, current ? data : KeepConnectionData(data));
            }
        }

        if (!current) {
            return;
        }
        KeepReliableAddonData(lostPacket.Sequence, lostPacket.AddonPacketData);
        if (lostPacket._resendAddonPacketData != null) {
            foreach (var (sequence, addons) in lostPacket._resendAddonPacketData) {
                KeepReliableAddonData(sequence, addons);
            }
        }
    }

    private void KeepReliableData(ushort sequence, Dictionary<TPacketId, IPacketData> data) {
        foreach (var entry in data) {
            var id = entry.Key;
            var value = entry.Value;
            if (!value.IsReliable) {
                continue;
            }
            if (value.DropReliableDataIfNewerExists && NormalPacketData.TryGetValue(id, out var newer)) {
                if (value is not PacketDataCollection<ClientPlayerRoom> rooms ||
                    newer is not PacketDataCollection<ClientPlayerRoom> currentRooms) {
                    continue;
                }
                var remaining = new PacketDataCollection<ClientPlayerRoom>();
                foreach (ClientPlayerRoom room in rooms.DataInstances) {
                    if (!currentRooms.DataInstances.Exists(item => ((ClientPlayerRoom) item).Id == room.Id)) {
                        remaining.DataInstances.Add(room);
                    }
                }
                if (remaining.DataInstances.Count == 0) {
                    continue;
                }
                value = remaining;
            }

            var resends = _resendPacketData ??= new();
            if (!resends.TryGetValue(sequence, out var original)) {
                resends[sequence] = original = new();
            }
            original.TryAdd(id, value);
        }
    }

    private void KeepReliableAddonData(ushort sequence, Dictionary<byte, AddonPacketData> addons) {
        foreach (var (id, addon) in addons) {
            var data = CopyReliableDataDict(
                addon.PacketData, key => AddonPacketData.TryGetValue(id, out var current) && current.PacketData.ContainsKey(key)
            );
            if (data.Count == 0) {
                continue;
            }

            var resends = _resendAddonPacketData ??= new();
            if (!resends.TryGetValue(sequence, out var original)) {
                resends[sequence] = original = new();
            }
            if (!original.TryGetValue(id, out var kept)) {
                original[id] = kept = addon.GetEmptyCopy();
            }
            foreach (var (key, value) in data) {
                kept.PacketData.TryAdd(key, value);
            }
        }
    }

    /// <summary>
    /// Copy all reliable data in the given dictionary of lost packet data into a new dictionary.
    /// </summary>
    /// <param name="lostPacketData">The dictionary containing all packet data from a lost packet.</param>
    /// <param name="reliabilityCheck">Function that checks whether for a given key there is newer data
    /// available. If it returns true, lost data will be dropped.</param>
    /// <typeparam name="TKey">The key parameter of the dictionaries to copy.</typeparam>
    /// <returns>A new dictionary containing only the reliable data.</returns>
    private Dictionary<TKey, IPacketData> CopyReliableDataDict<TKey>(
        Dictionary<TKey, IPacketData> lostPacketData,
        Func<TKey, bool> reliabilityCheck
    ) {
        // Create a new dictionary of packet data in which we store all reliable data
        var reliablePacketData = new Dictionary<TKey, IPacketData>();

        foreach (var keyDataPair in lostPacketData) {
            var key = keyDataPair.Key;
            var data = keyDataPair.Value;

            // Check if the packet data is supposed to be reliable
            if (!data.IsReliable) {
                continue;
            }

            // Check whether we can drop it since a newer version of that data already exists
            if (data.DropReliableDataIfNewerExists && reliabilityCheck(key)) {
                continue;
            }

            reliablePacketData[key] = data;
        }

        return reliablePacketData;
    }

    /// <inheritdoc />
    protected override void CacheAllPacketData() {
        base.CacheAllPacketData();

        void AddResendData<TKey>(
            Dictionary<TKey, IPacketData> dataDict,
            Dictionary<TKey, IPacketData> cachedData
        ) {
            foreach (var packetIdDataPair in dataDict) {
                // Get the ID and the data itself
                var packetId = packetIdDataPair.Key;
                var packetData = packetIdDataPair.Value;

                // Check whether for this ID there already exists data
                if (cachedData.TryGetValue(packetId, out var existingPacketData)) {
                    // If the existing data is a PacketDataCollection, we can simply add all the data instance to it
                    // If not, we simply discard the resent data, since it is older
                    if (existingPacketData is RawPacketDataCollection existingPacketDataCollection
                        && packetData is RawPacketDataCollection packetDataCollection) {
                        existingPacketDataCollection.DataInstances.AddRange(packetDataCollection.DataInstances);
                    }
                } else {
                    // If no data exists for this ID, we can simply set the resent data for that key
                    cachedData[packetId] = packetData;
                }
            }
        }

        // Iteratively add the resent packet data, but make sure to merge it with existing data
        if (_resendPacketData != null) {
            foreach (var resentPacketData in _resendPacketData.Values) {
                AddResendData(resentPacketData, CachedAllPacketData!);
            }
        }

        // Iteratively add the resent addon data, but make sure to merge it with existing data
        if (_resendAddonPacketData != null) {
            foreach (var resentAddonData in _resendAddonPacketData.Values) {
                foreach (var addonIdDataPair in resentAddonData) {
                    var addonId = addonIdDataPair.Key;
                    var addonPacketData = addonIdDataPair.Value;

                    if (CachedAllAddonData!.TryGetValue(addonId, out var existingAddonPacketData)) {
                        AddResendData(addonPacketData.PacketData, existingAddonPacketData.PacketData);
                    } else {
                        CachedAllAddonData[addonId] = addonPacketData;
                    }
                }
            }
        }

        IsAllPacketDataCached = true;
    }

    /// <summary>
    /// Drops what was taken in before, by the sequence numbers taken in so far, which it adds to: resends of a packet
    /// that arrived itself or that an earlier packet sent again, and the reliable data of this packet when it arrives
    /// a second time or after a resend of it. Without the second, a resend that was itself sent again, or a packet
    /// that came late, had its reliable data taken in twice.
    /// </summary>
    public void DropDeliveredData(SequenceHistory delivered) {
        if ((Numbering & NumberingFlags.Numbered) == 0 && delivered.Mark(Sequence) == SequenceMark.Seen) {
            DropReliable(NormalPacketData);
            foreach (var addon in AddonPacketData.Values) {
                DropReliable(addon.PacketData);
            }
        }

        if (!ContainsResentData) {
            return;
        }

        var resent = new HashSet<ushort>();
        if (_resendPacketData != null) {
            resent.UnionWith(_resendPacketData.Keys);
        }
        if (_resendAddonPacketData != null) {
            resent.UnionWith(_resendAddonPacketData.Keys);
        }

        foreach (var sequence in resent) {
            if (delivered.Mark(sequence) == SequenceMark.Seen) {
                _resendPacketData?.Remove(sequence);
                _resendAddonPacketData?.Remove(sequence);
            }
        }
    }

    private static void DropReliable<TKey>(Dictionary<TKey, IPacketData> data) where TKey : notnull {
        List<TKey>? reliable = null;
        foreach (var (key, value) in data) {
            if (value.IsReliable) {
                (reliable ??= []).Add(key);
            }
        }

        if (reliable == null) {
            return;
        }

        foreach (var key in reliable) {
            data.Remove(key);
        }
    }
}

/// <summary>
/// What the numbering of the packets with reliable data says in an update packet (see
/// <see cref="ReliableNumbering"/>).
/// </summary>
[Flags]
internal enum NumberingFlags : byte {
    /// <summary>
    /// A packet that did not go through the numbering, such as a slice.
    /// </summary>
    None = 0,

    /// <summary>
    /// The packet carries reliable data, and <see cref="UpdatePacket{TPacketId}.ReliableNumber"/> numbers it.
    /// </summary>
    Numbered = 1,

    /// <summary>
    /// The packet went through the numbering: <see cref="UpdatePacket{TPacketId}.ReliableAck"/> names the last packet
    /// with reliable data that the sender took in from the other side, in order (0 before any, as they are numbered
    /// from 1), and in a packet without reliable data, <see cref="UpdatePacket{TPacketId}.ReliableNumber"/> names the
    /// last one that the sender sent.
    /// </summary>
    TookIn = 2,

    /// <summary>
    /// The sender asks for the packets with reliable data after <see cref="UpdatePacket{TPacketId}.ReliableAck"/>
    /// again: a later one arrived before them, or the other side said a while ago that it sent more than the sender
    /// took in.
    /// </summary>
    AsksAgain = 4
}

/// <summary>
/// The numbering shared by reliable Steam updates and by legacy UDP updates that carry co-op events.
///
/// Such a transport still loses what it had not delivered when its link is opened anew
/// (UpdateManager.RenewStalledLink): on 10-17 the link went quiet for 21 s and was opened anew, and about 30 kB of
/// reliable data that the host had sent in that time never arrived, the death of the host's player among it, which
/// never showed on the other player's screen (USER "三令五申死掉要走可靠通道了", "你该修的是走可靠通道那一整批，
/// 断线重连该怎么办"). So each side numbers the packets it sends with reliable data, keeps them until the other side
/// says it took them in, sends them again when they may be lost, and takes in what arrives in the order it was sent,
/// each one once (UpdateManager.TakeInOrder). Every packet says how far the numbering of its sender went, so that a
/// side that lost the last ones before nothing more with reliable data came still asks for them.
/// </summary>
internal static class ReliableNumbering {
    /// <summary>
    /// Writes the numbering of reliable data into a packet as it is sent, where
    /// <see cref="UpdatePacket{TPacketId}.ReliableHeaderAt"/> says it goes.
    /// </summary>
    /// <param name="raw">The packet as it is sent.</param>
    /// <param name="at">Where the numbering goes in it.</param>
    /// <param name="flags">What the numbering says.</param>
    /// <param name="number">The number of the packet among those with reliable data.</param>
    /// <param name="ack">The number of the last packet with reliable data taken in from the other side.</param>
    public static void Stamp(byte[] raw, int at, NumberingFlags flags, ushort number, ushort ack) {
        raw[at] = (byte) flags;
        raw[at + 1] = (byte) number;
        raw[at + 2] = (byte) (number >> 8);
        raw[at + 3] = (byte) ack;
        raw[at + 4] = (byte) (ack >> 8);
    }
}
