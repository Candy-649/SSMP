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

    /// <summary>
    /// Whether this packet was taken in after one that its sender sent later (see UpdateManager.TakeInOrder), so that
    /// where it says its player is was over by then (see PlayerUpdate.LeaveOutPlace).
    /// </summary>
    public bool CameLate { get; set; }

    /// <summary>
    /// The acknowledgement number of this packet.
    /// </summary>
    public ushort Ack { get; set; }

    /// <summary>
    /// An array containing booleans that indicate whether sequence number (Ack - x) is also acknowledged
    /// for the x-th value in the array.
    /// </summary>
    public bool[] AckField { get; private set; } = new bool[ConnectionManager.AckSize];

    /// <summary>
    /// What the numbering of the packets with reliable data says in this packet, on a transport that keeps them
    /// reliable itself rather than this mod (see <see cref="ReliableNumbering"/>).
    /// </summary>
    public NumberingFlags Numbering { get; private set; }

    /// <summary>
    /// How many times the sender of this packet has opened the link anew, from 0 again after a while (see
    /// <see cref="ReliableNumbering.OnceMore"/>).
    /// </summary>
    public byte TimesOpenedAnew { get; private set; }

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
    private readonly Dictionary<ushort, Dictionary<TPacketId, IPacketData>> _resendPacketData = new();

    /// <summary>
    /// The count of addon data sent again that every update packet writes after the data it sends again, where older
    /// builds wrote it, as two bytes.
    /// </summary>
    private const ushort NoResentAddonData = 0;

    /// <summary>
    /// Write header info into the given packet (sequence number, acknowledgement number and ack field).
    /// </summary>
    /// <param name="packet">The packet to write the header info into.</param>
    private void WriteHeaders(Packet packet) {
        packet.Write(Sequence);
        packet.Write(Ack);

        ulong ackFieldInt = 0;
        ulong currentFieldValue = 1;
        for (var i = 0; i < ConnectionManager.AckSize; i++) {
            if (AckField[i]) {
                ackFieldInt |= currentFieldValue;
            }

            currentFieldValue *= 2;
        }

        packet.Write(ackFieldInt);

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

        // Reuse the AckField array if it's already allocated with the correct size.
        // This avoids allocating a new bool array on every single received packet, greatly reducing GC pressure.
        if (AckField.Length != ConnectionManager.AckSize) {
            AckField = new bool[ConnectionManager.AckSize];
        }

        var ackFieldInt = packet.ReadULong();
        ulong currentFieldValue = 1;
        for (var i = 0; i < ConnectionManager.AckSize; i++) {
            AckField[i] = (ackFieldInt & currentFieldValue) != 0;

            currentFieldValue *= 2;
        }

        (Numbering, TimesOpenedAnew) = ReliableNumbering.ReadFlags(packet.ReadByte());
        ReliableNumber = packet.ReadUShort();
        ReliableAck = packet.ReadUShort();
    }

    /// <inheritdoc />
    public override void CreatePacket(Packet packet) {
        WriteHeaders(packet);

        base.CreatePacket(packet);

        // Put the length of the resend data as an ushort in the packet
        var resendLength = (ushort) _resendPacketData.Count;
        if (_resendPacketData.Count > ushort.MaxValue) {
            resendLength = ushort.MaxValue;

            Logger.Error("Length of resend packet data dictionary does not fit in ushort");
        }

        packet.Write(resendLength);

        // Add each entry of lost data to resend to the packet
        foreach (var seqPacketDataPair in _resendPacketData) {
            var seq = seqPacketDataPair.Key;
            var packetData = seqPacketDataPair.Value;

            // Make sure to not put more resend data in the packet than we specified
            if (resendLength-- == 0) {
                break;
            }

            // First write the sequence number it belongs to
            packet.Write(seq);

            // Then write the reliable packet data and note that this packet now contains reliable data
            WritePacketData(packet, packetData);
            ContainsReliableData = true;
        }

        // Where older builds wrote the addon data that they sent again, its count, which is none, kept for the same
        // reason as the count of addon data (see BasePacket.CreatePacket)
        packet.Write(NoResentAddonData);

        // The length goes in front of everything, which moves the numbering of reliable data along with the rest
        var unprefixed = packet.Length;
        packet.WriteLength();
        ReliableHeaderAt += packet.Length - unprefixed;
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

                // Input the data into the resend dictionary keyed by its sequence number
                _resendPacketData[seq] = packetData;
            }

            // The count of addon data sent again, which is none
            packet.ReadUShort();
        } catch (Exception e) {
            WarnUnreadable("its resent data", e);
            OnlyHeadersRead = true;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Has the reliable data of a packet that was lost go again in this one: its own by its number, and what it sent
    /// again of packets lost before it still by the numbers of those, by which the other side knows what it took
    /// already (see <see cref="DropTakenData"/>).
    /// </summary>
    /// <param name="lostPacket">The update packet instance that was lost.</param>
    public void SetLostReliableData(UpdatePacket<TPacketId> lostPacket) {
        _resendPacketData[lostPacket.Sequence] = CopyReliableDataDict(
            lostPacket.NormalPacketData, NormalPacketData.ContainsKey
        );
        foreach (var earlier in lostPacket._resendPacketData) {
            _resendPacketData[earlier.Key] = CopyReliableDataDict(earlier.Value, NormalPacketData.ContainsKey);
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
            Dictionary<TKey, IPacketData> cachedData,
            Dictionary<TKey, IPacketData>? ownData
        ) {
            foreach (var packetIdDataPair in dataDict) {
                // Get the ID and the data itself
                var packetId = packetIdDataPair.Key;
                var packetData = packetIdDataPair.Value;

                // Check whether for this ID there already exists data
                if (cachedData.TryGetValue(packetId, out var existingPacketData)) {
                    // If the existing data is a PacketDataCollection, we can simply add all the data instance to it
                    // If not, the resent data is newer than what an older lost packet resent, and older than what
                    // this packet has itself
                    if (existingPacketData is RawPacketDataCollection existingPacketDataCollection
                        && packetData is RawPacketDataCollection packetDataCollection) {
                        existingPacketDataCollection.DataInstances.AddRange(packetDataCollection.DataInstances);
                    } else if (ownData?.ContainsKey(packetId) != true) {
                        cachedData[packetId] = packetData;
                    }
                } else {
                    // If no data exists for this ID, we can simply set the resent data for that key
                    cachedData[packetId] = packetData;
                }
            }
        }

        // Add the resent data the oldest first, merged with what is there: a collection takes the resent instances in
        // the order they were made, and of what is not one, the newest is kept, as the data of this packet itself is
        // kept over all of them. The losses are found in no order (see ReliabilityManager), and the first one walked
        // was kept: two answers to which room a player entered, lost in a row on a link that this mod sends again
        // itself, kept the older room and left the newer one never settled (review of 2aa4f49, 12-06)
        foreach (var seq in OldestFirst(_resendPacketData)) {
            AddResendData(_resendPacketData[seq], CachedAllPacketData!, NormalPacketData);
        }

        IsAllPacketDataCached = true;
    }

    /// <summary>
    /// The sequence numbers of the lost packets whose data this one sends again, the oldest first.
    /// </summary>
    /// <param name="resent">The resent data by the sequence number of the packet it was lost in.</param>
    private static ushort[] OldestFirst<T>(Dictionary<ushort, T> resent) {
        // Most packets send nothing again, and make no garbage for it
        if (resent.Count == 0) {
            return [];
        }

        var sequences = new ushort[resent.Count];
        resent.Keys.CopyTo(sequences, 0);
        Array.Sort(sequences, (a, b) => a == b ? 0 : SequenceNumbers.IsGreaterThan(a, b) ? 1 : -1);
        return sequences;
    }

    /// <summary>
    /// Drops the reliable data of a packet that arrived which was taken already, and notes the rest as taken: what is
    /// taken for lost goes again, and all of it may come, only late, in the packet that it was in first and in each that
    /// sent it again.
    /// </summary>
    /// <param name="taken">The sequence numbers of the packets whose reliable data was taken, whichever packet brought
    /// it (see UpdateManager.TakenKept).</param>
    public void DropTakenData(HashSet<ushort> taken) {
        if (!taken.Add(Sequence)) {
            foreach (var id in new List<TPacketId>(NormalPacketData.Keys)) {
                if (NormalPacketData[id].IsReliable) {
                    NormalPacketData.Remove(id);
                }
            }
        }

        foreach (var sequence in OldestFirst(_resendPacketData)) {
            if (!taken.Add(sequence)) {
                _resendPacketData.Remove(sequence);
            }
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
    /// Nothing: a packet that did not go through the numbering, like a slice, or one on a transport that this mod keeps
    /// reliable itself.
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
/// The numbering of the packets that carry reliable data, on a transport that keeps what it carries reliable itself,
/// like Steam's relay, where this mod does no acknowledging and sending again of its own.
///
/// Such a transport still loses what it had not delivered when its link is opened anew
/// (UpdateManager.RenewStalledLink): on 10-17 the link went quiet for 21 s and was opened anew, and about 30 kB of
/// reliable data that the host had sent in that time never arrived, the death of the host's player among it, which
/// never showed on the other player's screen (the user). So each side numbers the packets it sends with reliable data,
/// keeps them until the other side says it took them in, sends them again when they may be lost, and takes in what
/// arrives in the order it was sent, each one once (UpdateManager.TakeInOrder). Every packet says how far the numbering
/// of its sender went, so that a side that lost the last ones before nothing more with reliable data came still asks
/// for them.
/// </summary>
internal static class ReliableNumbering {
    /// <summary>
    /// How many bits of their byte the <see cref="NumberingFlags"/> take. The rest of it says how many times the sender
    /// has opened the link anew.
    /// </summary>
    private const int FlagBits = 3;

    /// <summary>
    /// Writes the numbering of reliable data into a packet as it is sent, where
    /// <see cref="UpdatePacket{TPacketId}.ReliableHeaderAt"/> says it goes.
    /// </summary>
    /// <param name="raw">The packet as it is sent.</param>
    /// <param name="at">Where the numbering goes in it.</param>
    /// <param name="flags">What the numbering says.</param>
    /// <param name="timesOpenedAnew">How many times this side has opened the link anew (see
    /// <see cref="OnceMore"/>).</param>
    /// <param name="number">The number of the packet among those with reliable data.</param>
    /// <param name="ack">The number of the last packet with reliable data taken in from the other side.</param>
    public static void Stamp(
        byte[] raw,
        int at,
        NumberingFlags flags,
        byte timesOpenedAnew,
        ushort number,
        ushort ack
    ) {
        raw[at] = (byte) ((int) flags | timesOpenedAnew << FlagBits);
        raw[at + 1] = (byte) number;
        raw[at + 2] = (byte) (number >> 8);
        raw[at + 3] = (byte) ack;
        raw[at + 4] = (byte) (ack >> 8);
    }

    /// <summary>
    /// Reads what <see cref="Stamp"/> wrote into the byte of the flags.
    /// </summary>
    public static (NumberingFlags Flags, byte TimesOpenedAnew) ReadFlags(byte read) =>
        ((NumberingFlags) (read & ((1 << FlagBits) - 1)), (byte) (read >> FlagBits));

    /// <summary>
    /// How many times a side has opened the link anew once it has done so once more, from 0 again after the most that
    /// is left for it beside the flags: 31, of which a minute with nothing coming, after which the connection ends, sees
    /// 7.
    /// </summary>
    public static byte OnceMore(byte timesOpenedAnew) => (byte) ((timesOpenedAnew + 1) & (byte.MaxValue >> FlagBits));
}
