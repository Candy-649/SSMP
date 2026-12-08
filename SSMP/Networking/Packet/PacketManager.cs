using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Logging;
using SSMP.Networking.Packet.Connection;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;

namespace SSMP.Networking.Packet;

/// <summary>
/// Delegate for client packet handlers.
/// </summary>
internal delegate void ClientPacketHandler(IPacketData packet);

/// <summary>
/// Generic client packet handler delegate that has a IPacketData implementation as parameter.
/// </summary>
/// <typeparam name="TPacketData">The type of the packet data that is passed as parameter.</typeparam>
public delegate void GenericClientPacketHandler<in TPacketData>(TPacketData packet) where TPacketData : IPacketData;

/// <summary>
/// Packet handler that only has the client ID as parameter and does not use the packet data.
/// </summary>
internal delegate void EmptyServerPacketHandler(ushort id);

/// <summary>
/// Packet handler for the server that has the client ID and packet data as parameters.
/// </summary>
internal delegate void ServerPacketHandler(ushort id, IPacketData packet);

/// <summary>
/// Generic server packet handler delegate that has a IPacketData implementation and client ID as parameter.
/// </summary>
/// <typeparam name="TPacketData">The type of the packet data that is passed as parameter.</typeparam>
public delegate void GenericServerPacketHandler<in TPacketData>(ushort id, TPacketData packet)
    where TPacketData : IPacketData;

/// <summary>
/// Manages packets that are received by the given NetClient.
/// </summary>
internal class PacketManager(IPacketHandlerRegistryDispatcher? clientDispatcher = null) {
    #region Standard Packet Registries

    /// <summary>
    /// Calls a client's handler with the data that arrived, made once (see PacketHandlerRegistry.Execute).
    /// </summary>
    private static readonly Action<ClientPacketHandler, ushort, IPacketData> InvokeClientHandler =
        (handler, _, data) => handler(data);

    /// <summary>
    /// Calls a server's handler with the ID of the client that sent the data and the data, made once.
    /// </summary>
    private static readonly Action<ServerPacketHandler, ushort, IPacketData> InvokeServerHandler =
        (handler, clientId, data) => handler(clientId, data);

    private readonly PacketHandlerRegistry<ClientUpdatePacketId, ClientPacketHandler> _clientUpdateRegistry = new(
        "client update", clientDispatcher ?? ClientPacketHandlerRegistryDispatcher.Instance
    );

    private readonly PacketHandlerRegistry<ClientConnectionPacketId, ClientPacketHandler> _clientConnectionRegistry =
        new(
            "client connection", ClientPacketHandlerRegistryDispatcher.Instance
        );

    private readonly PacketHandlerRegistry<ServerUpdatePacketId, ServerPacketHandler> _serverUpdateRegistry = new(
        "server update", ServerPacketHandlerRegistryDispatcher.Instance
    );

    private readonly PacketHandlerRegistry<ServerConnectionPacketId, ServerPacketHandler> _serverConnectionRegistry =
        new(
            "server connection", ServerPacketHandlerRegistryDispatcher.Instance
        );

    #endregion

    #region Addon Packet Registries (Nested Dictionaries)

    // Addon packet handlers are organized as a two-level structure:
    //  - The outer Dictionary is keyed by addonId (byte).
    //  - For each addonId, a PacketHandlerRegistry<byte, ...> is used as the inner registry,
    //    keyed by the addon-specific packetId (byte).
    // This preserves the (addonId, packetId) addressing model while reusing PacketHandlerRegistry
    // for handler management within each addon.

    private readonly Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>> _clientAddonUpdateRegistries =
        new();

    private readonly Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>>
        _clientAddonConnectionRegistries = new();

    private readonly Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>> _serverAddonUpdateRegistries =
        new();

    private readonly Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>>
        _serverAddonConnectionRegistries = new();

    #endregion


    #region Packet Unpacking Helper

    /// <summary>
    /// Unpacks a dictionary of packet data and executes the given action for each.
    /// </summary>
    /// <param name="packetDataDict">The dictionary of packet data.</param>
    /// <param name="state">The state passed to each handler invocation.</param>
    /// <param name="handlerAction">The action to execute for each packet data.</param>
    private static void UnpackPacketDataDict<TPacketId, TState>(
        Dictionary<TPacketId, IPacketData> packetDataDict,
        TState state,
        Action<TState, TPacketId, IPacketData> handlerAction
    ) where TPacketId : notnull {
        foreach (var packetDataPair in packetDataDict) {
            var packetId = packetDataPair.Key;
            var packetData = packetDataPair.Value;

            // Check if this is a collection and if so, execute the handler for each instance in it
            if (packetData is RawPacketDataCollection rawPacketDataCollection) {
                foreach (var dataInstance in rawPacketDataCollection.DataInstances) {
                    handlerAction(state, packetId, dataInstance);
                }
            } else {
                handlerAction(state, packetId, packetData);
            }
        }
    }

    private static void UnpackOrderedUpdates<TPacketId, TState>(
        Dictionary<TPacketId, IPacketData> packetData,
        TPacketId saveId,
        TPacketId hitId,
        bool groupByPlayerId,
        TState state,
        Action<TState, TPacketId, IPacketData> handler
    ) where TPacketId : notnull {
        if (!packetData.ContainsKey(saveId) || !packetData.ContainsKey(hitId)) {
            UnpackPacketDataDict(packetData, state, handler);
            return;
        }

        var items = new List<(TPacketId Id, IPacketData Data)>();
        UnpackPacketDataDict(packetData, items, static (list, id, data) => list.Add((id, data)));

        var places = items.Select((item, index) => (Index: index, Event: item.Data as ICoopEvent))
            .Where(place => place.Event != null)
            .GroupBy(place => groupByPlayerId ? place.Event!.PlayerId : 0);
        foreach (var sender in places) {
            var firstOrder = sender.First().Event!.Order;
            var ordered = sender.OrderBy(place => unchecked((int) (place.Event!.Order - firstOrder)))
                .Select(place => items[place.Index])
                .ToArray();
            var i = 0;
            foreach (var place in sender) {
                items[place.Index] = ordered[i++];
            }
        }

        foreach (var (id, data) in items) {
            handler(state, id, data);
        }
    }

    #endregion

    #region Client-related update packet handling

    public void HandleClientUpdatePacket(ClientUpdatePacket packet, QuickEpochFence fence) {
        var packetData = packet.GetPacketData();
        if (packet.ContainsResentData && packetData.TryGetValue(ClientUpdatePacketId.PlayerRoom, out var roomData) &&
            roomData is PacketDataCollection<ClientPlayerRoom> rooms) {
            SceneReentryOrder.OrderRooms(rooms.DataInstances, static room => ((ClientPlayerRoom) room).OriginalOffset);
        }

        UnpackOrderedUpdates(
            packetData,
            ClientUpdatePacketId.CoopSaveUpdate,
            ClientUpdatePacketId.CoopHitUpdate,
            groupByPlayerId: true,
            (Registry: _clientUpdateRegistry, Packet: packet, Fence: fence, Reentries: FindSceneReentries(packetData)),
            static (state, id, data) => {
                if (data is ClientPlayerEnterScene entry && state.Reentries?.ContainsValue(entry) == true) {
                    return;
                }

                // Which packet it came in, handed to whoever applies it. Positions are what this is for: an older
                // one arriving after a newer one is visible on the screen, as the other player snapping backwards
                // over ground they had already covered.
                if (data is PlayerUpdate playerUpdate) {
                    playerUpdate.ReceivedSequence = state.Packet.Sequence;
                    playerUpdate.ReceivedOrder = state.Packet.ReceivedOrder;
                } else if (data is PlayerMapUpdate icon) {
                    icon.OriginalOrder = state.Packet.ReceivedOrder + icon.OriginalOffset;
                } else if (data is ClientPlayerRoom room) {
                    room.OriginalOrder = state.Packet.ReceivedOrder + room.OriginalOffset;
                } else if (data is IOrderedStateUpdate ordered) {
                    data = state.Packet.LatestOrderedState(id, ordered);
                }

                var guard = state.Packet.CrossesQuickLoad(id, data) ? null : state.Fence;
                state.Registry.Execute(id, 0, data, InvokeClientHandler, guard, state.Packet.QuickEpoch);
                if (data is ClientPlayerLeaveScene leave &&
                    state.Reentries?.TryGetValue(leave, out var reentry) == true) {
                    state.Registry.Execute(
                        ClientUpdatePacketId.PlayerEnterScene, 0, reentry, InvokeClientHandler,
                        state.Fence, state.Packet.QuickEpoch
                    );
                }
            }
        );

        if (fence.Value != packet.QuickEpoch) {
            return;
        }
        foreach (var pair in packet.GetAddonPacketData()) {
            HandleClientAddonPacket(
                pair.Key, pair.Value.PacketData, _clientAddonUpdateRegistries, "client addon update"
            );
        }
    }

    private static Dictionary<ClientPlayerLeaveScene, ClientPlayerEnterScene>? FindSceneReentries(
        Dictionary<ClientUpdatePacketId, IPacketData> packetData
    ) {
        if (!packetData.TryGetValue(ClientUpdatePacketId.PlayerEnterScene, out var entries) ||
            entries is not RawPacketDataCollection entered ||
            !packetData.TryGetValue(ClientUpdatePacketId.PlayerLeaveScene, out var leaves) ||
            leaves is not RawPacketDataCollection left ||
            !packetData.TryGetValue(ClientUpdatePacketId.PlayerRoom, out var rooms) ||
            rooms is not RawPacketDataCollection currentRooms) {
            return null;
        }

        Dictionary<ClientPlayerLeaveScene, ClientPlayerEnterScene>? reentries = null;
        foreach (ClientPlayerEnterScene entry in entered.DataInstances) {
            var room = currentRooms.DataInstances.FindLast(data => ((ClientPlayerRoom) data).Id == entry.Id)
                as ClientPlayerRoom;
            if (room == null || room.SceneName != entry.SceneName) {
                continue;
            }

            var departure = left.DataInstances.FindLast(data =>
                data is ClientPlayerLeaveScene leave && leave.Id == entry.Id &&
                SceneReentryOrder.EnterFollowsLeave(entry.SceneName, leave.SceneName, room.SceneName)
            ) as ClientPlayerLeaveScene;
            if (departure != null) {
                (reentries ??= new())[departure] = entry;
            }
        }

        return reentries;
    }

    private void RegisterClientUpdatePacketHandler(ClientUpdatePacketId packetId, ClientPacketHandler handler) =>
        _clientUpdateRegistry.Register(packetId, handler);

    public void RegisterClientUpdatePacketHandler(ClientUpdatePacketId packetId, Action handler) =>
        RegisterClientUpdatePacketHandler(packetId, _ => handler());

    public void RegisterClientUpdatePacketHandler<T>(
        ClientUpdatePacketId packetId,
        GenericClientPacketHandler<T> handler
    )
        where T : IPacketData => RegisterClientUpdatePacketHandler(packetId, iPacket => handler((T) iPacket));

    public void DeregisterClientUpdatePacketHandler(ClientUpdatePacketId packetId) =>
        _clientUpdateRegistry.Deregister(packetId);

    #endregion

    #region Client-related connection packet handling

    public void HandleClientConnectionPacket(ClientConnectionPacket packet) {
        UnpackPacketDataDict(
            packet.GetPacketData(),
            _clientConnectionRegistry,
            static (registry, id, data) => registry.Execute(id, 0, data, InvokeClientHandler)
        );

        foreach (var pair in packet.GetAddonPacketData()) {
            HandleClientAddonPacket(
                pair.Key, pair.Value.PacketData, _clientAddonConnectionRegistries, "client addon connection"
            );
        }
    }

    private void RegisterClientConnectionPacketHandler(
        ClientConnectionPacketId packetId,
        ClientPacketHandler handler
    ) =>
        _clientConnectionRegistry.Register(packetId, handler);

    public void RegisterClientConnectionPacketHandler(ClientConnectionPacketId packetId, Action handler) =>
        RegisterClientConnectionPacketHandler(packetId, _ => handler());

    public void RegisterClientConnectionPacketHandler<T>(
        ClientConnectionPacketId packetId,
        GenericClientPacketHandler<T> handler
    )
        where T : IPacketData => RegisterClientConnectionPacketHandler(packetId, iPacket => handler((T) iPacket));

    public void DeregisterClientConnectionPacketHandler(ClientConnectionPacketId packetId) =>
        _clientConnectionRegistry.Deregister(packetId);

    #endregion

    #region Server-related update packet handling

    public void HandleServerUpdatePacket(ushort id, ServerUpdatePacket packet, QuickEpochFence fence) {
        var entries = packet.GetPacketData();
        var movementAfterEntry = entries.ContainsKey(ServerUpdatePacketId.PlayerEnterScene)
            ? entries.GetValueOrDefault(ServerUpdatePacketId.PlayerUpdate) as PlayerUpdate
            : null;
        UnpackOrderedUpdates(
            entries,
            ServerUpdatePacketId.CoopSaveUpdate,
            ServerUpdatePacketId.CoopHitUpdate,
            groupByPlayerId: false,
            (Registry: _serverUpdateRegistry, ClientId: id, Fence: fence, Packet: packet, Movement: movementAfterEntry),
            static (state, packetId, data) => {
                if (data is PlayerUpdate movement) {
                    if (state.Movement != null) return;
                    movement.ReceivedOrder = state.Packet.ReceivedOrder;
                } else if (data is IOrderedStateUpdate ordered) {
                    data = state.Packet.LatestOrderedState(packetId, ordered);
                }

                var guard = state.Packet.CrossesQuickLoad(packetId, data) ? null : state.Fence;
                state.Registry.Execute(
                    packetId, state.ClientId, data, InvokeServerHandler, guard, state.Packet.QuickEpoch
                );
                if (packetId == ServerUpdatePacketId.PlayerEnterScene && state.Movement is { } sameFrame) {
                    sameFrame.ReceivedOrder = state.Packet.ReceivedOrder;
                    state.Registry.Execute(ServerUpdatePacketId.PlayerUpdate, state.ClientId, sameFrame,
                        InvokeServerHandler, state.Fence, state.Packet.QuickEpoch);
                }
            }
        );

        if (fence.Value != packet.QuickEpoch) {
            return;
        }
        foreach (var pair in packet.GetAddonPacketData()) {
            HandleServerAddonPacket(
                id, pair.Key, pair.Value.PacketData, _serverAddonUpdateRegistries, "server addon update"
            );
        }
    }

    private void RegisterServerUpdatePacketHandler(ServerUpdatePacketId packetId, ServerPacketHandler handler) =>
        _serverUpdateRegistry.Register(packetId, handler);

    public void RegisterServerUpdatePacketHandler(ServerUpdatePacketId packetId, EmptyServerPacketHandler handler) =>
        RegisterServerUpdatePacketHandler(packetId, (id, _) => handler(id));

    public void RegisterServerUpdatePacketHandler<T>(
        ServerUpdatePacketId packetId,
        GenericServerPacketHandler<T> handler
    )
        where T : IPacketData => RegisterServerUpdatePacketHandler(packetId, (id, iPacket) => handler(id, (T) iPacket));

    public void DeregisterServerUpdatePacketHandler(ServerUpdatePacketId packetId) =>
        _serverUpdateRegistry.Deregister(packetId);

    #endregion

    #region Server-related connection packet handling

    public void HandleServerConnectionPacket(ushort id, ServerConnectionPacket packet) {
        UnpackPacketDataDict(
            packet.GetPacketData(),
            (Registry: _serverConnectionRegistry, ClientId: id),
            static (state, packetId, data) => state.Registry.Execute(packetId, state.ClientId, data, InvokeServerHandler)
        );

        foreach (var pair in packet.GetAddonPacketData()) {
            HandleServerAddonPacket(
                id, pair.Key, pair.Value.PacketData, _serverAddonConnectionRegistries, "server addon connection"
            );
        }
    }

    private void RegisterServerConnectionPacketHandler(
        ServerConnectionPacketId packetId,
        ServerPacketHandler handler
    ) =>
        _serverConnectionRegistry.Register(packetId, handler);

    public void RegisterServerConnectionPacketHandler(
        ServerConnectionPacketId packetId,
        EmptyServerPacketHandler handler
    ) =>
        RegisterServerConnectionPacketHandler(packetId, (id, _) => handler(id));

    public void RegisterServerConnectionPacketHandler<T>(
        ServerConnectionPacketId packetId,
        GenericServerPacketHandler<T> handler
    )
        where T : IPacketData =>
        RegisterServerConnectionPacketHandler(packetId, (id, iPacket) => handler(id, (T) iPacket));

    public void DeregisterServerConnectionPacketHandler(ServerConnectionPacketId packetId) =>
        _serverConnectionRegistry.Deregister(packetId);

    #endregion

    #region Client Addon Helpers

    private static void HandleClientAddonPacket(
        byte addonId,
        Dictionary<byte, IPacketData> packetDataDict,
        Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>> registryDict,
        string registryName
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            Logger.Warn($"There is no {registryName} handler registry for addon ID {addonId}");
            return;
        }

        UnpackPacketDataDict(
            packetDataDict,
            registry,
            static (state, packetId, data) => state.Execute(packetId, 0, data, InvokeClientHandler)
        );
    }

    private static void HandleClientAddonPacketSingle(
        byte addonId,
        byte packetId,
        IPacketData packetData,
        Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>> registryDict,
        string registryName
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            Logger.Warn($"There is no {registryName} handler registry for addon ID {addonId}");
            return;
        }

        registry.Execute(packetId, handler => handler(packetData));
    }

    private static void RegisterClientAddonHandler(
        byte addonId,
        byte packetId,
        ClientPacketHandler handler,
        Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>> registryDict,
        string nameType
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            registry = new PacketHandlerRegistry<byte, ClientPacketHandler>(
                $"client addon {nameType} (Addon {addonId})", ClientPacketHandlerRegistryDispatcher.Instance
            );
            registryDict[addonId] = registry;
        }

        registry.Register(packetId, handler);
    }

    private static void DeregisterClientAddonHandler(
        byte addonId,
        byte packetId,
        Dictionary<byte, PacketHandlerRegistry<byte, ClientPacketHandler>> registryDict
    ) {
        if (registryDict.TryGetValue(addonId, out var registry)) {
            if (!registry.Deregister(packetId)) {
                throw new InvalidOperationException("Could not remove nonexistent addon packet handler");
            }
        } else {
            throw new InvalidOperationException(
                "Could not remove nonexistent addon packet handler (Registry not found)"
            );
        }
    }

    #endregion

    #region Server Addon Helpers

    private static void HandleServerAddonPacket(
        ushort clientId,
        byte addonId,
        Dictionary<byte, IPacketData> packetDataDict,
        Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>> registryDict,
        string registryName
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            Logger.Warn($"There is no {registryName} handler registry for addon ID {addonId}");
            return;
        }

        UnpackPacketDataDict(
            packetDataDict,
            (Registry: registry, ClientId: clientId),
            static (state, packetId, data) => state.Registry.Execute(packetId, state.ClientId, data, InvokeServerHandler)
        );
    }

    private static void HandleServerAddonPacketSingle(
        ushort clientId,
        byte addonId,
        byte packetId,
        IPacketData packetData,
        Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>> registryDict,
        string registryName
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            Logger.Warn($"There is no {registryName} handler registry for addon ID {addonId}");
            return;
        }

        registry.Execute(packetId, handler => handler(clientId, packetData));
    }

    private static void RegisterServerAddonHandler(
        byte addonId,
        byte packetId,
        ServerPacketHandler handler,
        Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>> registryDict,
        string nameType
    ) {
        if (!registryDict.TryGetValue(addonId, out var registry)) {
            registry = new PacketHandlerRegistry<byte, ServerPacketHandler>(
                $"server addon {nameType} (Addon {addonId})", ServerPacketHandlerRegistryDispatcher.Instance
            );
            registryDict[addonId] = registry;
        }

        registry.Register(packetId, handler);
    }

    private static void DeregisterServerAddonHandler(
        byte addonId,
        byte packetId,
        Dictionary<byte, PacketHandlerRegistry<byte, ServerPacketHandler>> registryDict
    ) {
        if (registryDict.TryGetValue(addonId, out var registry)) {
            if (!registry.Deregister(packetId)) {
                throw new InvalidOperationException("Could not remove nonexistent addon packet handler");
            }
        } else {
            throw new InvalidOperationException(
                "Could not remove nonexistent addon packet handler (Registry not found)"
            );
        }
    }

    #endregion

    #region Client Addon Public Methods

    public void RegisterClientAddonUpdatePacketHandler(byte addonId, byte packetId, ClientPacketHandler handler) =>
        RegisterClientAddonHandler(addonId, packetId, handler, _clientAddonUpdateRegistries, "update");

    public void DeregisterClientAddonUpdatePacketHandler(byte addonId, byte packetId) =>
        DeregisterClientAddonHandler(addonId, packetId, _clientAddonUpdateRegistries);

    public void EndClientSession() {
        _clientUpdateRegistry.EndSession();
        _clientConnectionRegistry.EndSession();
        foreach (var registry in _clientAddonUpdateRegistries.Values) {
            registry.EndSession(clearHandlers: true);
        }
        _clientAddonUpdateRegistries.Clear();
        foreach (var registry in _clientAddonConnectionRegistries.Values) {
            registry.EndSession();
        }
    }

    public void HandleClientAddonPacketSingle(byte addonId, byte packetId, IPacketData packetData) =>
        HandleClientAddonPacketSingle(
            addonId, packetId, packetData, _clientAddonUpdateRegistries, "client addon update"
        );

    public void RegisterClientAddonConnectionPacketHandler(byte addonId, byte packetId, ClientPacketHandler handler) =>
        RegisterClientAddonHandler(addonId, packetId, handler, _clientAddonConnectionRegistries, "connection");

    public void DeregisterClientAddonConnectionPacketHandler(byte addonId, byte packetId) =>
        DeregisterClientAddonHandler(addonId, packetId, _clientAddonConnectionRegistries);

    public void ClearClientAddonConnectionPacketHandlers() => _clientAddonConnectionRegistries.Clear();

    #endregion

    #region Server Addon Public Methods

    public void RegisterServerAddonUpdatePacketHandler(byte addonId, byte packetId, ServerPacketHandler handler) =>
        RegisterServerAddonHandler(addonId, packetId, handler, _serverAddonUpdateRegistries, "update");

    public void DeregisterServerAddonUpdatePacketHandler(byte addonId, byte packetId) =>
        DeregisterServerAddonHandler(addonId, packetId, _serverAddonUpdateRegistries);

    public void HandleServerAddonPacketSingle(ushort clientId, byte addonId, byte packetId, IPacketData packetData) =>
        HandleServerAddonPacketSingle(
            clientId, addonId, packetId, packetData, _serverAddonUpdateRegistries, "server addon update"
        );

    public void RegisterServerAddonConnectionPacketHandler(byte addonId, byte packetId, ServerPacketHandler handler) =>
        RegisterServerAddonHandler(addonId, packetId, handler, _serverAddonConnectionRegistries, "connection");

    public void DeregisterServerAddonConnectionPacketHandler(byte addonId, byte packetId) =>
        DeregisterServerAddonHandler(addonId, packetId, _serverAddonConnectionRegistries);

    #endregion

    /// <summary>
    /// Parses the raw bytes into a list of packets.
    /// </summary>
    /// <param name="data">The raw data buffer.</param>
    /// <param name="length">The valid length of the data.</param>
    /// <param name="leftoverData">Reference to leftover data buffer.</param>
    /// <returns>List of parsed packets.</returns>
    public static List<Packet> HandleReceivedData(byte[] data, int length, ref byte[]? leftoverData) {
        return ByteArrayToPackets(data, length, ref leftoverData);
    }

    /// <summary>
    /// Converts a byte array into a list of Packets, handling fragmentation/leftovers.
    /// </summary>
    private static List<Packet> ByteArrayToPackets(byte[] data, int length, ref byte[]? leftoverData) {
        var packets = new List<Packet>();
        var readPosition = 0;

        // Prepend leftover data if any
        if (leftoverData != null) {
            // Create a new buffer combining leftover + new data
            // This is unavoidable allocation for stream reassembly
            var combined = new byte[leftoverData.Length + length];
            Array.Copy(leftoverData, 0, combined, 0, leftoverData.Length);
            Array.Copy(data, 0, combined, leftoverData.Length, length);

            data = combined;
            length = combined.Length;
            leftoverData = null;
        }

        while (readPosition < length) {
            // We need at least 2 bytes for the length
            if (length - readPosition < 2) {
                leftoverData = new byte[length - readPosition];
                Array.Copy(data, readPosition, leftoverData, 0, leftoverData.Length);
                break;
            }

            // Read packet length (ushort) from little-endian encoded stream
            // Use explicit little-endian conversion to avoid dependence on system endianness.
            var packetLengthValue = BitConverter.IsLittleEndian
                ? BitConverter.ToUInt16(data, readPosition)
                // Manual little-endian decode: low byte first, then high byte
                : (ushort) (data[readPosition] | (data[readPosition + 1] << 8));
            var packetLength = (int) packetLengthValue;

            // Sanity check against allocation attacks or corruption.
            // If the length reads as invalid, we imply that protocol framing is lost (e.g. we are reading garbage as
            // length).
            // In this case, we cannot safely find the next packet in the stream, so we must discard the rest of the
            // buffer.
            if (packetLength == 0) {
                Logger.Warn(
                    $"Invalid packet length read: {packetLength}. Discarding buffer to prevent processing garbage."
                );
                break;
            }

            if (length - readPosition < 2 + packetLength) {
                // Incomplete packet
                leftoverData = new byte[length - readPosition];
                Array.Copy(data, readPosition, leftoverData, 0, leftoverData.Length);
                break;
            }

            // We have a full packet. 
            // Copy data to ensure packet owns its buffer and is safe from reuse
            var packetData = new byte[packetLength];
            Array.Copy(data, readPosition + 2, packetData, 0, packetLength);
            packets.Add(new Packet(packetData, 0, packetLength));

            readPosition += 2 + packetLength;
        }

        return packets;
    }
}
