namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Enumeration of packet IDs for connection-phase packets for server-to-client communication.
/// </summary>
/// <remarks>
/// These packets carry the handshake. Their head is one byte for up to eight kinds, as it was while a second kind
/// carried the large payloads of addons.
/// </remarks>
internal enum ClientConnectionPacketId {
    /// <summary>
    /// Information about the server meant for the client detailing whether the connection was accepted.
    /// </summary>
    ServerInfo = 0,
}
