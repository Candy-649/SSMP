using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Packet that contains connection information for server to client communication.
/// </summary>
internal class ClientConnectionPacket : BasePacket<ClientConnectionPacketId> {
    internal void SetServerInfo(ServerInfo info) {
        SetSendingPacketData(ClientConnectionPacketId.ServerInfo, info);
        if (info.ConnectionResult == ServerConnectionResult.Accepted) {
            SetSendingPacketData(ClientConnectionPacketId.RoomTargets, new EmptyData());
            SetSendingPacketData(ClientConnectionPacketId.AuthoritativeHostSaves, new EmptyData());
        }
    }

    public override bool ReadPacket(Packet packet) {
        if (!base.ReadPacket(packet)) {
            return false;
        }

        var data = GetPacketData();
        if (data.TryGetValue(ClientConnectionPacketId.ServerInfo, out var raw)) {
            ((ServerInfo) raw).SupportsRoomTargets = data.Remove(ClientConnectionPacketId.RoomTargets);
            ((ServerInfo) raw).AuthoritativeHostSaves = data.Remove(ClientConnectionPacketId.AuthoritativeHostSaves);
        }
        return true;
    }

    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ClientConnectionPacketId packetId) {
        return packetId switch {
            ClientConnectionPacketId.ServerInfo => new ServerInfo(),
            ClientConnectionPacketId.ChunkAddonData => new ChunkAddonData(),
            _ => new EmptyData()
        };
    }
}
