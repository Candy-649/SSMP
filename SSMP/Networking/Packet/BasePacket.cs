using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Logging;
using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet;

/// <summary>
/// Abstract base class for the packets containing structured packet data.
/// </summary>
/// <typeparam name="TPacketId">The enum type for packet IDs in this packet.</typeparam>
internal abstract class BasePacket<TPacketId> where TPacketId : Enum {
    // ReSharper disable once StaticMemberInGenericType
    /// <summary>
    /// Every packet ID, in the order of their values, which is the order of the bits of the flag in front of the data
    /// and of the data after it. Asked of the enum once: each time costs a new array and every value boxed, and it was
    /// asked for every packet that was read or written.
    /// </summary>
    private static readonly TPacketId[] PacketIds = (TPacketId[]) Enum.GetValues(typeof(TPacketId));

    // TODO: refactor these dictionaries into a class that contains them for readability
    /// <summary>
    /// Normal non-resend packet data.
    /// </summary>
    protected readonly Dictionary<TPacketId, IPacketData> NormalPacketData;

    /// <summary>
    /// The combination of normal and resent packet data cached in case it needs to be queried multiple times.
    /// </summary>
    protected Dictionary<TPacketId, IPacketData>? CachedAllPacketData;

    /// <summary>
    /// Whether the dictionary containing all packet data is cached already or needs to be calculated first.
    /// </summary>
    protected bool IsAllPacketDataCached;

    /// <summary>
    /// Whether this packet contains data that needs to be reliable.
    /// </summary>
    public bool ContainsReliableData { get; protected set; }

    /// <summary>
    /// Construct the update packet with the given raw packet instance to read from.
    /// </summary>
    protected BasePacket() {
        NormalPacketData = new Dictionary<TPacketId, IPacketData>();
    }

    /// <summary>
    /// Write the given dictionary of normal or resent packet data into the given raw packet instance.
    /// </summary>
    /// <param name="packet">The packet to write into.</param>
    /// <param name="packetData">Dictionary of packet data to write.</param>
    /// <returns>true if any of the data written was reliable; otherwise false.</returns>
    protected bool WritePacketData(
        Packet packet,
        Dictionary<TPacketId, IPacketData> packetData
    ) {
        return WritePacketData(
            packet,
            packetData,
            PacketIds,
            (byte) PacketIds.Length
        );
    }

    /// <summary>
    /// Write the given dictionary of packet data into the given raw packet instance.
    /// </summary>
    /// <param name="packet">The packet to write into.</param>
    /// <param name="packetData">The dictionary containing packet data to write in the packet.</param>
    /// <param name="keys">All possible keys in the dictionary, in the order of the bits of the flag.</param>
    /// <param name="keySpaceSize">The exact size of the key space.</param>
    /// <typeparam name="TKey">Dictionary key parameter and enumerator parameter.</typeparam>
    /// <returns>true if any of the data written was reliable; otherwise false.</returns>
    private bool WritePacketData<TKey>(
        Packet packet,
        Dictionary<TKey, IPacketData> packetData,
        TKey[] keys,
        byte keySpaceSize
    ) {
        // Keep track of the bit flag in an unsigned long, which is the largest integer implicit type allowed
        ulong idFlag = 0;
        // Also keep track of the value of the current bit in an unsigned long
        ulong currentTypeValue = 1;

        foreach (var key in keys) {
            // Update the bit in the flag if the current value is included in the dictionary
            if (key != null && packetData.ContainsKey(key)) {
                idFlag |= currentTypeValue;
            }

            // Always increase the current bit
            currentTypeValue *= 2;
        }

        // Based on the size of the values space, we cast to the smallest primitive that can hold the flag
        // and write it to the packet
        if (keySpaceSize <= 8) {
            packet.Write((byte) idFlag);
        } else if (keySpaceSize <= 16) {
            packet.Write((ushort) idFlag);
        } else if (keySpaceSize <= 32) {
            packet.Write((uint) idFlag);
        } else if (keySpaceSize <= 64) {
            packet.Write(idFlag);
        }

        // Let each individual piece of packet data write themselves into the packet
        // and keep track of whether any of them need to be reliable
        var containsReliableData = false;
        // We loop over the possible IDs in the order from the given array to make it
        // consistent between server and client
        foreach (var key in keys) {
            if (key != null && packetData.TryGetValue(key, out var iPacketData)) {
                iPacketData.WriteData(packet);

                if (iPacketData.IsReliable) {
                    containsReliableData = true;
                }
            }
        }

        return containsReliableData;
    }

    /// <summary>
    /// Read raw data from the given packet into the given packet data dictionary.
    /// </summary>
    /// <param name="packet">The raw packet instance to read from.</param>
    /// <param name="packetData">The dictionary of packet data to write the read data into.</param>
    protected void ReadPacketData(
        Packet packet,
        Dictionary<TPacketId, IPacketData> packetData
    ) {
        // Figure out the size of the packet ID enum
        var packetIdSize = (byte) PacketIds.Length;

        // Read the byte flag representing which packets are included in this update
        // The number of bytes we read is dependent on the size of the enum
        ulong dataPacketIdFlag = 0;
        if (packetIdSize <= 8) {
            dataPacketIdFlag = packet.ReadByte();
        } else if (packetIdSize <= 16) {
            dataPacketIdFlag = packet.ReadUShort();
        } else if (packetIdSize <= 32) {
            dataPacketIdFlag = packet.ReadUInt();
        } else if (packetIdSize <= 64) {
            dataPacketIdFlag = packet.ReadULong();
        }

        // Keep track of value of current bit
        ulong currentTypeValue = 1;

        foreach (var packetId in PacketIds) {
            // If this bit was set in our flag, we add the type to the list
            if ((dataPacketIdFlag & currentTypeValue) != 0) {
                var iPacketData = InstantiatePacketDataFromId(packetId);
                iPacketData.ReadData(packet);

                packetData[packetId] = iPacketData;
            }

            // Increase the value of current bit
            currentTypeValue *= 2;
        }
    }

    /// <summary>
    /// Takes the data that cannot be written into a packet out of this one, and says what it was. Only that is lost:
    /// the rest of what was to be sent still goes.
    /// </summary>
    /// <returns>The IDs of the data taken out.</returns>
    internal List<TPacketId> DropUnwritableData() {
        var dropped = new List<TPacketId>();
        foreach (var pair in new List<KeyValuePair<TPacketId, IPacketData>>(NormalPacketData)) {
            try {
                pair.Value.WriteData(new Packet());
            } catch (Exception) {
                NormalPacketData.Remove(pair.Key);
                dropped.Add(pair.Key);
            }
        }

        if (dropped.Count > 0) {
            CachedAllPacketData = null;
        }

        return dropped;
    }

    /// <summary>
    /// Moves the later half of what happened in the worlds of the players' games (see <see cref="IMadeInOrder"/>) out
    /// of this packet, which came to more than a packet holds, into the next. All that was in such a packet was lost,
    /// much of it reliable (the partner's log of 12-26, 22:35:50.580).
    /// </summary>
    /// <param name="next">The packet that goes out after this one.</param>
    /// <returns>Whether there was a later half.</returns>
    internal bool MoveLaterHalfTo(BasePacket<TPacketId> next) {
        // By the numbers that each player's game gave its own, which is the order that the other side takes them in
        var middles = NormalPacketData.Values.OfType<RawPacketDataCollection>()
            .SelectMany(kind => kind.DataInstances.OfType<IMadeInOrder>())
            .GroupBy(made => made.PlayerId, made => made.Order)
            .Where(orders => orders.Count() > 1)
            .ToDictionary(orders => orders.Key, orders => orders.OrderBy(order => order).ElementAt(orders.Count() / 2));

        bool IsLater(IPacketData data) => data is IMadeInOrder made &&
            middles.TryGetValue(made.PlayerId, out var middle) && made.Order >= middle;

        foreach (var pair in NormalPacketData) {
            if (pair.Value is not RawPacketDataCollection kind || !kind.DataInstances.Exists(IsLater)) {
                continue;
            }

            if (!next.NormalPacketData.TryGetValue(pair.Key, out var there)) {
                there = (IPacketData) Activator.CreateInstance(kind.GetType());
                next.NormalPacketData[pair.Key] = there;
            }

            // Ahead of what was moved there before, which is later still
            ((RawPacketDataCollection) there).DataInstances.InsertRange(0, kind.DataInstances.FindAll(IsLater));
            kind.DataInstances.RemoveAll(IsLater);
        }

        return middles.Count > 0;
    }

    /// <summary>
    /// Create a raw packet out of the data contained in this class by writing to the given packet.
    /// </summary>
    /// <param name="packet">The packet instance to write the data to.</param>
    public virtual void CreatePacket(Packet packet) {
        // Write the normal packet data into the packet and keep track of whether this packet contains reliable data
        // now
        ContainsReliableData = WritePacketData(packet, NormalPacketData);

        // Where older builds wrote the data of their addons, the count of it, which is none. Kept, as the connection
        // packets carry the handshake, and the update packets carry those in slices, which a build from before has to
        // read to be turned away by the check of the version (see ModVersion)
        packet.Write(NoAddonData);
    }

    /// <summary>
    /// Read the raw packet contents into easy to access dictionaries.
    /// </summary>
    /// <param name="packet">The packet instance to read the data from.</param>
    /// <returns>False if the packet cannot be successfully read due to malformed data; otherwise true.</returns>
    public virtual bool ReadPacket(Packet packet) {
        try {
            // Read the normal packet data from the packet
            ReadPacketData(packet, NormalPacketData);

            // The count of addon data, which is none
            packet.ReadByte();
        } catch (Exception e) {
            WarnUnreadable("its data", e);
            return false;
        }

        return true;
    }

    /// <summary>
    /// When an unreadable packet was last reported, and how many have gone unreported since.
    /// </summary>
    private static DateTime _unreadableToldAt = DateTime.MinValue;

    /// <summary>
    /// How many unreadable packets have gone unreported since the last report.
    /// </summary>
    private static int _unreadableUntold;

    /// <summary>
    /// Says that a packet that arrived could not be read and was dropped whole, reliable data and all - at most once
    /// every few seconds, with how many more there were. Said only to the debug log, a link that dropped every packet
    /// this way looked in the log exactly like one that carried nothing at all.
    /// </summary>
    /// <param name="what">What of the packet could not be read.</param>
    /// <param name="e">Why.</param>
    internal static void WarnUnreadable(string what, Exception e) {
        var now = DateTime.UtcNow;
        if ((now - _unreadableToldAt).TotalSeconds < 5) {
            _unreadableUntold++;
            return;
        }

        var more = _unreadableUntold > 0 ? $" ({_unreadableUntold} more since the last one said)" : "";
        _unreadableToldAt = now;
        _unreadableUntold = 0;
        Logger.Warn($"A packet that arrived was dropped, because {what} could not be read{more}:\n{e}");
    }

    /// <summary>
    /// Tries to get packet data that is going to be sent with the given packet ID.
    /// </summary>
    /// <param name="packetId">The packet ID to try and get.</param>
    /// <param name="packetData">Variable to store the retrieved data in. Null if this method returns false.</param>
    /// <returns>true if the packet data exists and will be stored in the packetData variable; otherwise
    /// false.</returns>
    public bool TryGetSendingPacketData(TPacketId packetId, out IPacketData packetData) {
        return NormalPacketData.TryGetValue(packetId, out packetData);
    }

    /// <summary>
    /// Sets the given packetData with the given packet ID for sending.
    /// </summary>
    /// <param name="packetId">The packet ID to set data for.</param>
    /// <param name="packetData">The packet data to set.</param>
    public void SetSendingPacketData(TPacketId packetId, IPacketData packetData) {
        NormalPacketData[packetId] = packetData;
    }

    /// <summary>
    /// Get all the packet data contained in this packet, normal and resent data.
    /// </summary>
    /// <returns>A dictionary containing packet IDs mapped to packet data.</returns>
    public Dictionary<TPacketId, IPacketData> GetPacketData() {
        if (!IsAllPacketDataCached) {
            CacheAllPacketData();
        }

        // After the above conditional caching, we know that the cached packet data variable is non-null
        // Compiler doesn't however, therefore the null-forgiving operator
        return CachedAllPacketData!;
    }

    /// <summary>
    /// Computes all packet data (normal and resent data), caches it and sets a boolean indicating that this cache is
    /// now available.
    /// </summary>
    protected virtual void CacheAllPacketData() {
        // Construct a new dictionary for all the data
        CachedAllPacketData = new Dictionary<TPacketId, IPacketData>();

        // Iteratively add the normal packet data
        foreach (var packetIdDataPair in NormalPacketData) {
            CachedAllPacketData.Add(packetIdDataPair.Key, packetIdDataPair.Value);
        }
    }

    /// <summary>
    /// The count of addon data that every packet writes after its own data where older builds wrote the data of their
    /// addons, as one byte.
    /// </summary>
    private const byte NoAddonData = 0;

    /// <summary>
    /// Get an instantiation of IPacketData for the given packet ID.
    /// </summary>
    /// <param name="packetId">The packet ID to get an instance for.</param>
    /// <returns>A new instance of IPacketData.</returns>
    protected abstract IPacketData InstantiatePacketDataFromId(TPacketId packetId);
}
