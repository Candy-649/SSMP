using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Org.BouncyCastle.Tls;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Logging;
using SSMP.Networking.Chunk;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Connection;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.SteamRelay;
using SSMP.Util;

namespace SSMP.Networking.Client;

/// <summary>
/// The networking client that manages the UDP client for sending and receiving data. This only
/// manages client side networking, e.g. sending to and receiving from the server.
/// </summary>
internal class NetClient : INetClient {
    /// <summary>
    /// The packet manager instance.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// The client update manager for this net client.
    /// </summary>
    public ClientUpdateManager UpdateManager { get; }

    internal event Action<ulong, IEnumerable<ushort>>? QuickEpochChanged;

    internal void BeginQuickEpoch(ulong id, IEnumerable<ushort> participants) {
        UpdateManager.RestoringQuickWorld = true;
        QuickEpochChanged?.Invoke(id, participants);
        UpdateManager.BeginQuickEpoch(id);
    }
    public DirectJoinDiagnostics? DirectJoin => UpdateManager.DirectJoin;

    /// <summary>
    /// Event that is called when the client connects to a server.
    /// </summary>
    public event Action<ServerInfo>? ConnectEvent;

    /// <summary>
    /// Event that is called when the client fails to connect to a server.
    /// </summary>
    public event Action<ConnectionFailedResult>? ConnectFailedEvent;

    /// <summary>
    /// Event that is called when the client disconnects from a server.
    /// </summary>
    public event Action? DisconnectEvent;

    /// <summary>
    /// Event that is called when the client times out from a connection.
    /// </summary>
    public event Action? TimeoutEvent;

    /// <summary>
    /// The connection status of the client.
    /// </summary>
    public ClientConnectionStatus ConnectionStatus { get; private set; } = ClientConnectionStatus.NotConnected;

    /// <summary>
    /// The update packets that came while the connection was being made, with their slices taken out, which are handled
    /// once the server accepts it (see HandleUpdatePacket). Used under the connection lock.
    /// </summary>
    private readonly List<ClientUpdatePacket> _cameBeforeAccepted = [];

    /// <inheritdoc />
    public bool IsConnected => ConnectionStatus == ClientConnectionStatus.Connected;
    internal bool AuthoritativeHostSaves { get; private set; }

    /// <summary>
    /// The encrypted transport instance for handling encrypted connections.
    /// </summary>
    private TransportConnection? _connection;

    private sealed class TransportConnection(NetClient client, IEncryptedTransport transport) {
        public readonly IEncryptedTransport Transport = transport;
        public int Generation;
        public bool Ready;
        public void Receive(byte[] buffer, int length) => client.OnReceiveData(this, buffer, length);
        public void ReceiveServerInfo(ServerInfo info) => client.OnServerInfoReceived(this, info);
        public void ConnectTimedOut() => client.HandleConnectFailed(
            new ConnectionFailedResult { Reason = ConnectionFailedReason.TimedOut }, this
        );
        public void UpdateTimedOut() => client.OnUpdateTimedOut(this);
    }

    /// <summary>
    /// Chunk sender instance for sending large amounts of data.
    /// </summary>
    private readonly ChunkSender _chunkSender;

    /// <summary>
    /// Chunk receiver instance for receiving large amounts of data.
    /// </summary>
    private readonly ChunkReceiver _chunkReceiver;

    /// <summary>
    /// The client connection manager responsible for handling sending and receiving connection data.
    /// </summary>
    private readonly ClientConnectionManager _connectionManager;

    /// <summary>
    /// Byte array containing received data that was not included in a packet object yet.
    /// </summary>
    private byte[]? _leftoverData;

    /// <summary>
    /// Lock object for synchronizing connection state changes.
    /// </summary>
    private readonly object _connectionLock = new();
    private bool _disconnecting;
    private int _generation;

    /// <summary>
    /// Construct the net client with the given packet manager.
    /// </summary>
    /// <param name="packetManager">The packet manager instance.</param>
    public NetClient(PacketManager packetManager) {
        _packetManager = packetManager;

        // Create initial update manager with default settings (will be recreated if needed in Connect)
        UpdateManager = new ClientUpdateManager();

        // Create chunk sender/receiver with delegates to the update manager
        _chunkSender = new ChunkSender(UpdateManager.SetSliceData);
        _chunkReceiver = new ChunkReceiver(UpdateManager.SetSliceAckData);
        UpdateManager.EnqueueChunkPacketAction = _chunkSender.EnqueuePacket;
        _connectionManager = new ClientConnectionManager(_packetManager, _chunkSender, _chunkReceiver);
        EnterPreAuthChunkMode();
    }

    /// <summary>
    /// Starts establishing a connection with the given host on the given port.
    /// </summary>
    /// <param name="address">The address to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="username">The username to connect with.</param>
    /// <param name="authKey">The authentication key to use.</param>
    /// <param name="addonData">A list of addon data that the client has.</param>
    /// <param name="transport">The transport to use.</param>
    /// <param name="reportDirectJoin">Whether to collect diagnostics for a manual UDP connection.</param>
    public bool Connect(
        string address,
        int port,
        string username,
        string authKey,
        List<AddonData> addonData,
        IEncryptedTransport transport,
        bool reportDirectJoin = false
    ) {
        var connection = new TransportConnection(this, transport);
        var directJoin = reportDirectJoin ? DirectJoinDiagnostics.ForAddress(address) : null;
        TransportConnection? disconnectExisting = null;

        // Prevent multiple simultaneous connection attempts
        lock (_connectionLock) {
            if (_disconnecting) {
                Logger.Warn("Connection teardown still in progress, ignoring connection request");
                return false;
            }

            switch (ConnectionStatus) {
                case ClientConnectionStatus.Connecting:
                    Logger.Warn("Connection attempt already in progress, ignoring duplicate request");
                    return false;
                case ClientConnectionStatus.Connected:
                    disconnectExisting = _connection;
                    break;
                case ClientConnectionStatus.NotConnected:
                default:
                    BeginConnection(connection, directJoin);
                    break;
            }
        }

        if (disconnectExisting != null) {
            Logger.Warn("Already connected, disconnecting first");
            if (!InternalDisconnect(shouldFireEvent: false, expected: disconnectExisting)) {
                return false;
            }

            lock (_connectionLock) {
                if (_disconnecting || ConnectionStatus != ClientConnectionStatus.NotConnected) {
                    Logger.Warn("Connection attempt already in progress, ignoring duplicate request");
                    return false;
                }

                BeginConnection(connection, directJoin);
            }
        }

        // Start a new thread for establishing the connection, otherwise Unity will hang
        new Thread(() => {
            try {
                if (!ReferenceEquals(Volatile.Read(ref _connection), connection)) {
                    return;
                }

                transport.Connect(address, port);

                lock (_connectionLock) {
                    if (ReferenceEquals(_connection, connection)) {
                        UpdateManager.Transport = transport;
                        directJoin?.HandshakeCompleted(
                            transport is ITransportFragmentation { HandlesFragmentation: true }
                        );
                        UpdateManager.SupportsRoomTargets = false;
                        UpdateManager.Reset();
                        UpdateManager.StartUpdates();
                        _chunkSender.Start();
                        EnterPreAuthChunkMode();

                        UpdateManager.TimeoutEvent += connection.ConnectTimedOut;

                        _connectionManager.StartConnection(username, authKey, addonData);
                        return;
                    }
                }

                transport.Disconnect();
            } catch (TlsTimeoutException) {
                Logger.Info("DTLS connection timed out");
                HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.TimedOut }, connection);
            } catch (SocketException e) {
                Logger.Error($"Failed to connect due to SocketException:\n{e}");
                HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.SocketException }, connection);
            } catch (Exception e) when (e is IOException) {
                Logger.Error($"Failed to connect due to IOException:\n{e}");
                HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.IOException }, connection);
            } catch (Exception e) {
                Logger.Error($"Unexpected error during connection:\n{e}");
                HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.IOException }, connection);
            }
        }) { IsBackground = true }.Start();
        return true;
    }

    private void BeginConnection(TransportConnection connection, DirectJoinDiagnostics? directJoin) {
        ConnectionStatus = ClientConnectionStatus.Connecting;
        AuthoritativeHostSaves = false;
        connection.Generation = ++_generation;
        _connection = connection;
        UpdateManager.DirectJoin = directJoin;
        _packetManager.RegisterClientConnectionPacketHandler<ServerInfo>(
            ClientConnectionPacketId.ServerInfo, connection.ReceiveServerInfo
        );
        connection.Transport.DataReceivedEvent += connection.Receive;
    }

    /// <summary>
    /// Disconnect from the current server.
    /// </summary>
    public void Disconnect() => InternalDisconnect();

    /// <summary>
    /// Dispose of the network client and its owned disposable resources.
    /// </summary>
    public void Dispose() {
        InternalDisconnect(shouldFireEvent: false);
        _chunkSender.Dispose();
    }

    /// <summary>
    /// Internal disconnect implementation that transitions the connection state first and performs blocking teardown
    /// outside the connection lock.
    /// </summary>
    /// <param name="shouldFireEvent">Whether to fire DisconnectEvent. Set to false when cleaning up an old connection
    /// before immediately starting a new one.</param>
    /// <param name="expected">Limits teardown to the connection that failed, when supplied.</param>
    /// <param name="failure">The failed attempt to report once teardown finishes.</param>
    private bool InternalDisconnect(
        bool shouldFireEvent = true, TransportConnection? expected = null, ConnectionFailedResult? failure = null
    ) {
        TransportConnection? connection;

        lock (_connectionLock) {
            if (ConnectionStatus == ClientConnectionStatus.NotConnected ||
                expected != null && !ReferenceEquals(_connection, expected) ||
                failure != null && ConnectionStatus != ClientConnectionStatus.Connecting) {
                return false;
            }

            ConnectionStatus = ClientConnectionStatus.NotConnected;
            _disconnecting = true;
            connection = _connection;
            _connection = null;
            _packetManager.DeregisterClientConnectionPacketHandler(ClientConnectionPacketId.ServerInfo);
            if (failure != null) {
                failure.DirectJoin = DirectJoin;
            }
            UpdateManager.DirectJoin = null;
            _leftoverData = null;
            _cameBeforeAccepted.Clear();
        }

        try {
            UpdateManager.StopUpdates();
            _chunkSender.Stop();
            _chunkReceiver.Reset();
            EnterPreAuthChunkMode();

            if (connection != null) {
                UpdateManager.TimeoutEvent -= connection.ConnectTimedOut;
                UpdateManager.TimeoutEvent -= connection.UpdateTimedOut;
                connection.Transport.DataReceivedEvent -= connection.Receive;
                connection.Transport.Disconnect();
            }
        } catch (Exception e) {
            Logger.Error($"Error in NetClient.InternalDisconnect: {e}");
        } finally {
            _packetManager.EndClientSession();
            lock (_connectionLock) {
                _disconnecting = false;
            }
        }

        // Fire DisconnectEvent on main thread for all disconnects (internal or explicit)
        // This provides a consistent notification for observers to clean up resources
        if (shouldFireEvent && connection != null) {
            ThreadUtil.RunActionOnMainThread(() => {
                if (Volatile.Read(ref _generation) != connection.Generation) {
                    return;
                }

                try {
                    DisconnectEvent?.Invoke();
                } catch (Exception e) {
                    Logger.Error($"Error in DisconnectEvent: {e}");
                }

                if (failure != null && Volatile.Read(ref _generation) == connection.Generation) {
                    ConnectFailedEvent?.Invoke(failure);
                }
            });
        }

        return true;
    }

    /// <summary>
    /// Callback method for when the DTLS client receives data. This will update the update manager that we have
    /// received data, handle packet creation from raw data, handle login responses, and forward received packets to
    /// the packet manager.
    /// </summary>
    /// <param name="connection">The connection whose transport received the bytes.</param>
    /// <param name="buffer">Byte array containing the received bytes.</param>
    /// <param name="length">The number of bytes in the <paramref name="buffer"/>.</param>
    private void OnReceiveData(TransportConnection connection, byte[] buffer, int length) {
        lock (_connectionLock) {
            if (ReferenceEquals(_connection, connection)) {
                ReceivePackets(connection, buffer, length);
            }
        }
    }

    private void ReceivePackets(TransportConnection connection, byte[] buffer, int length) {
        var packets = PacketManager.HandleReceivedData(buffer, length, ref _leftoverData);

        foreach (var packet in packets) {
            if (!ReferenceEquals(_connection, connection)) {
                return;
            }

            List<ClientUpdatePacket> inOrder;
            try {
                var clientUpdatePacket = new ClientUpdatePacket();
                if (clientUpdatePacket.ReadPacket(packet)) {
                    if (clientUpdatePacket.ContainsResentData) {
                        DirectJoin?.NoteReceivedResend();
                    }

                    // Route all transports through UpdateManager for sequence/ACK tracking
                    // UpdateManager will skip UDP-specific logic for Steam transports
                    UpdateManager.OnReceivePacket<ClientUpdatePacket, ClientUpdatePacketId>(clientUpdatePacket);
                } else if (!UpdateManager.TakesInUnreadable(clientUpdatePacket)) {
                    // If ReadPacket returns false, we received a malformed packet, which we simply ignore for now
                    continue;
                }

                // In the order the server sent them, each one once: a packet with reliable data that arrived before
                // one sent earlier waits for it (UpdateManager.TakeInOrder)
                inOrder = UpdateManager.TakeInOrder<ClientUpdatePacket, ClientUpdatePacketId>(clientUpdatePacket);
            } catch (Exception e) {
                Logger.Error($"Error processing incoming packet: {e}");
                continue;
            }

            foreach (var clientUpdatePacket in inOrder) {
                if (!ReferenceEquals(_connection, connection)) {
                    return;
                }

                try {
                    HandleUpdatePacket(clientUpdatePacket);
                } catch (Exception e) {
                    Logger.Error($"Error processing incoming packet: {e}");
                }
            }
        }
    }

    /// <summary>
    /// Takes in an update packet from the server, in its turn, under the connection lock.
    /// </summary>
    /// <param name="clientUpdatePacket">The packet.</param>
    private void HandleUpdatePacket(ClientUpdatePacket clientUpdatePacket) {
        // Counted for the smoothing of positions, which tells from it a connection gone quiet from things that stopped
        LinkWatch.TookInFromServer();

        // First check for slice or slice ack data and handle it separately by passing it onto either the chunk
        // sender or chunk receiver
        var packetData = clientUpdatePacket.GetPacketData();

        if (packetData.Remove(ClientUpdatePacketId.Slice, out var sliceData)) {
            _chunkReceiver.ProcessReceivedData((SliceData) sliceData);
        }

        if (packetData.Remove(ClientUpdatePacketId.SliceAck, out var sliceAckData)) {
            _chunkSender.ProcessReceivedData((SliceAckData) sliceAckData);
        }

        // Then the packet manager handles the rest of the packet data once the server accepted the connection: what came
        // while the connection was still being made is kept until then, and handled first, in the order it came. The
        // server sent it for this connection and its packets are acknowledged already, so it is never sent again: it
        // used to be dropped, as a host's word that they were ready was, sent as this player joined, who then waited
        // in the waiting room for it forever (USER 10-25)
        if (_connection is not { } connection) {
            return;
        }

        if (!connection.Ready) {
            _cameBeforeAccepted.Add(clientUpdatePacket);
            return;
        }

        _packetManager.HandleClientUpdatePacket(clientUpdatePacket, UpdateManager.QuickEpoch);
    }

    private void OnServerInfoReceived(TransportConnection connection, ServerInfo serverInfo) {
        if (serverInfo.ConnectionResult == ServerConnectionResult.Accepted) {
            lock (_connectionLock) {
                if (!ReferenceEquals(_connection, connection) || ConnectionStatus != ClientConnectionStatus.Connecting) {
                    return;
                }

                Logger.Debug("Connection to server accepted");
                UpdateManager.TimeoutEvent -= connection.ConnectTimedOut;
                UpdateManager.TimeoutEvent += connection.UpdateTimedOut;
                UpdateManager.SupportsRoomTargets = serverInfo.SupportsRoomTargets;
                AuthoritativeHostSaves = serverInfo.AuthoritativeHostSaves;
                UpdateManager.MarkAccepted();
                ConnectionStatus = ClientConnectionStatus.Connected;
                EnterPostAuthChunkMode();
                if (connection.Transport is SteamRelayTransport relay) {
                    relay.AllowDirect(UpdateManager.ReplayUnacknowledgedOnNextAck);
                }
            }

            ThreadUtil.RunActionOnMainThread(() => {
                if (!ReferenceEquals(Volatile.Read(ref _connection), connection)) {
                    return;
                }

                try {
                    ConnectEvent?.Invoke(serverInfo);
                } catch (Exception e) {
                    Logger.Error($"Error in ConnectEvent: {e}");
                }

                lock (_connectionLock) {
                    if (!ReferenceEquals(_connection, connection)) {
                        return;
                    }

                    connection.Ready = true;
                    foreach (var packet in _cameBeforeAccepted) {
                        _packetManager.HandleClientUpdatePacket(packet, UpdateManager.QuickEpoch);
                    }
                    _cameBeforeAccepted.Clear();
                }
            });
            return;
        }

        // A host that turned this game away for its addons and named no version of the mod among its own runs one from
        // before the check of the version, which counted the version that this game sent as an addon it doesn't have.
        // Taken out of the host's addons either way, as it isn't one
        if (serverInfo.ConnectionResult == ServerConnectionResult.InvalidAddons &&
            ModVersion.TakeFrom(serverInfo.AddonData) == null) {
            Logger.Info($"The host runs a version of the mod older than this one ({ModVersion.Short})");
            HandleConnectFailed(
                new ConnectionFailedMessageResult {
                    Reason = ConnectionFailedReason.Other,
                    Message = ModVersion.HostOlder()
                }, connection
            );
            return;
        }

        // Connection rejected
        ConnectionFailedResult result = serverInfo.ConnectionResult == ServerConnectionResult.InvalidAddons
            ? new ConnectionInvalidAddonsResult {
                Reason = ConnectionFailedReason.InvalidAddons,
                AddonData = serverInfo.AddonData
            }
            : new ConnectionFailedMessageResult {
                Reason = ConnectionFailedReason.Other,
                Message = serverInfo.ConnectionRejectedMessage
            };

        HandleConnectFailed(result, connection);
    }

    /// <summary>
    /// Callback method for when the client times out while connected.
    /// </summary>
    private void OnUpdateTimedOut(TransportConnection connection) {
        ThreadUtil.RunActionOnMainThread(() => {
            if (ReferenceEquals(Volatile.Read(ref _connection), connection)) {
                TimeoutEvent?.Invoke();
            }
        });
    }

    /// <summary>
    /// Handles a failed connection with the given result.
    /// </summary>
    /// <param name="result">The connection failed result containing failure details.</param>
    /// <param name="connection">The connection that failed.</param>
    private void HandleConnectFailed(ConnectionFailedResult result, TransportConnection connection) {
        InternalDisconnect(expected: connection, failure: result);
    }

    /// <summary>
    /// Configures chunk handling for the pre-authentication phase.
    /// </summary>
    /// <remarks>
    /// Before the server accepts the connection, the client only allows small chunks
    /// required for the connection handshake. Addon chunk traffic is disabled because
    /// addon packet IDs are not valid until authentication succeeds.
    /// </remarks>
    private void EnterPreAuthChunkMode() {
        _chunkReceiver.MaxAllowedChunkSize = ConnectionManager.MaxPreAuthChunkSize;
        _connectionManager.AllowAddonChunks = false;
    }

    /// <summary>
    /// Configures chunk handling for the post-authentication phase.
    /// </summary>
    /// <remarks>
    /// After the server accepts the connection, normal chunk limits are restored and
    /// addon chunk traffic is enabled because addon packet IDs have been assigned.
    /// </remarks>
    private void EnterPostAuthChunkMode() {
        _chunkReceiver.MaxAllowedChunkSize = ConnectionManager.MaxChunkSize;
        _connectionManager.AllowAddonChunks = true;
    }

    /// <inheritdoc />
    public IClientAddonNetworkSender<TPacketId> GetNetworkSender<TPacketId>(
        ClientAddon addon
    ) where TPacketId : Enum {
        ValidateAddon(addon);

        // Check whether there already is a network sender for the given addon
        if (addon.NetworkSender != null) {
            if (addon.NetworkSender is not IClientAddonNetworkSender<TPacketId> addonNetworkSender) {
                throw new InvalidOperationException(
                    "Cannot request network senders with differing generic parameters"
                );
            }

            return addonNetworkSender;
        }

        // Otherwise create one, store it and return it
        var newAddonNetworkSender = new ClientAddonNetworkSender<TPacketId>(this, addon);
        addon.NetworkSender = newAddonNetworkSender;

        return newAddonNetworkSender;
    }

    /// <summary>
    /// Validates that an addon is non-null and has requested network access.
    /// </summary>
    private static void ValidateAddon(ClientAddon addon) {
        if (addon == null) {
            throw new ArgumentNullException(nameof(addon));
        }

        if (!addon.NeedsNetwork) {
            throw new InvalidOperationException("Addon has not requested network access through property");
        }
    }

    /// <inheritdoc />
    public IClientAddonNetworkReceiver<TPacketId> GetNetworkReceiver<TPacketId>(
        ClientAddon addon,
        Func<TPacketId, IPacketData> packetInstantiator
    ) where TPacketId : Enum {
        ValidateAddon(addon);

        if (packetInstantiator == null) {
            throw new ArgumentNullException(nameof(packetInstantiator));
        }

        ClientAddonNetworkReceiver<TPacketId>? networkReceiver = null;

        // Check whether an existing network receiver exists
        if (addon.NetworkReceiver == null) {
            networkReceiver = new ClientAddonNetworkReceiver<TPacketId>(addon, _packetManager);
            addon.NetworkReceiver = networkReceiver;
        } else if (addon.NetworkReceiver is not IClientAddonNetworkReceiver<TPacketId>) {
            throw new InvalidOperationException(
                "Cannot request network receivers with differing generic parameters"
            );
        }

        networkReceiver?.AssignAddonPacketInfo(packetInstantiator);

        return (addon.NetworkReceiver as IClientAddonNetworkReceiver<TPacketId>)!;
    }
}
