using System;
using SSMP.Logging;
using SSMP.Networking.Chunk;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Connection;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Networking.Client;

/// <summary>
/// Client-side manager for handling connection-phase traffic.
/// </summary>
internal class ClientConnectionManager : ConnectionManager {
    /// <summary>
    /// The client-side chunk sender used to handle sending chunks.
    /// </summary>
    private readonly ChunkSender _chunkSender;

    /// <summary>
    /// The client-side chunk received used to receive chunks.
    /// </summary>
    private readonly ChunkReceiver _chunkReceiver;

    /// <summary>
    /// Event that is called when server info is received from the server we are trying to connect to.
    /// </summary>
    public event Action<ServerInfo>? ServerInfoReceivedEvent;

    /// <summary>
    /// Construct the connection manager with the given packet manager and chunk sender, and receiver instances.
    /// Will register handlers for handshake traffic.
    /// </summary>
    public ClientConnectionManager(
        PacketManager packetManager,
        ChunkSender chunkSender,
        ChunkReceiver chunkReceiver
    ) : base(packetManager) {
        _chunkSender = chunkSender;
        _chunkReceiver = chunkReceiver;

        packetManager.RegisterClientConnectionPacketHandler<ServerInfo>(
            ClientConnectionPacketId.ServerInfo,
            OnServerInfoReceived
        );
        _chunkReceiver.ChunkReceivedEvent += OnChunkReceived;
    }

    /// <summary>
    /// Start establishing the connection to the server with the given information.
    /// </summary>
    /// <param name="username">The username of the player.</param>
    /// <param name="authKey">The authentication key of the player.</param>
    public void StartConnection(string username, string authKey) {
        // Create the connection packet that will be chunk-transported to the server.
        var connectionPacket = new ServerConnectionPacket();

        // Set the client info data in the connection packet, with the version of the mod, which the host checks (see
        // ModVersion), and KnightInSilksong where this game runs it, which a host may ask for (see KnightMod)
        connectionPacket.SetSendingPacketData(
            ServerConnectionPacketId.ClientInfo, new ClientInfo {
                Username = username,
                AuthKey = authKey,
                NamedVersions = [ModVersion.AsNamedVersion(), ..KnightMod.AsNamedVersions()]
            }
        );

        // Create the raw packet from the connection packet
        var packet = new Packet.Packet();
        connectionPacket.CreatePacket(packet);

        // All transports use ChunkSender for connection packets.
        _chunkSender.EnqueuePacket(packet);
    }

    /// <summary>
    ///     Callback method for when server info is received from the server.
    /// </summary>
    /// <param name="serverInfo">The server info instance received from the server.</param>
    private void OnServerInfoReceived(ServerInfo serverInfo) {
        Logger.Debug($"ServerInfo received, connection accepted: {serverInfo.ConnectionResult}");

        ServerInfoReceivedEvent?.Invoke(serverInfo);
    }

    /// <summary>
    /// Callback method for when a new connection-phase chunk is received from the server.
    /// </summary>
    /// <param name="packet">The raw packet that contains the data from the chunk.</param>
    private void OnChunkReceived(Packet.Packet packet) {
        // Create the connection packet instance and try to read it
        var connectionPacket = new ClientConnectionPacket();
        if (!connectionPacket.ReadPacket(packet)) {
            Logger.Debug("Received malformed connection packet chunk from server");
            return;
        }

        if (!connectionPacket.GetPacketData().ContainsKey(ClientConnectionPacketId.ServerInfo)) {
            Logger.Debug("Received unexpected connection chunk packet with no supported payload");
            return;
        }

        PacketManager.HandleClientConnectionPacket(connectionPacket);
    }
}
