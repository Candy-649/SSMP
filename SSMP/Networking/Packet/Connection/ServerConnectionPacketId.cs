namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Enumeration of packet IDs for connection-phase packets for client-to-server communication.
/// </summary>
/// <remarks>
/// These packets carry the handshake. Their head is one byte for up to eight kinds, as it was while a second kind
/// carried the large payloads of addons.
/// </remarks>
internal enum ServerConnectionPacketId {
    /// <summary>
    /// Information about the client that the server can use to determine whether to accept the connection.
    /// </summary>
    ClientInfo = 0,
}
