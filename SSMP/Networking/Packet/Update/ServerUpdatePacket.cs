using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Specialization of the update packet for client to server communication.
/// </summary>
internal class ServerUpdatePacket : UpdatePacket<ServerUpdatePacketId> {
    internal override (ServerUpdatePacketId Player, ServerUpdatePacketId Save, ServerUpdatePacketId Hit) DirectUpdateIds =>
        (ServerUpdatePacketId.PlayerUpdate, ServerUpdatePacketId.CoopSaveUpdate, ServerUpdatePacketId.CoopHitUpdate);

    protected override bool IsConnectionData(ServerUpdatePacketId id) => id is
        ServerUpdatePacketId.Slice or
        ServerUpdatePacketId.SliceAck or
        ServerUpdatePacketId.ChatMessage or
        ServerUpdatePacketId.PlayerDisconnect or
        ServerUpdatePacketId.PlayerSetting or
        ServerUpdatePacketId.ServerSettings;

    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ServerUpdatePacketId packetId) {
        switch (packetId) {
            case ServerUpdatePacketId.Slice:
                return new SliceData();
            case ServerUpdatePacketId.SliceAck:
                return new SliceAckData();
            case ServerUpdatePacketId.PlayerUpdate:
                return new PlayerUpdate();
            case ServerUpdatePacketId.PlayerMapUpdate:
                return new PlayerMapUpdate();
            case ServerUpdatePacketId.PlayerEnterScene:
                return new ServerPlayerEnterScene();
            case ServerUpdatePacketId.PlayerLeaveScene:
                return new ServerPlayerLeaveScene();
            case ServerUpdatePacketId.ChatMessage:
                return new ChatMessage();
            case ServerUpdatePacketId.ServerSettings:
                return new ServerSettingsUpdate();
            case ServerUpdatePacketId.PlayerSetting:
                return new ServerPlayerSettingUpdate();
            case ServerUpdatePacketId.BattleSceneUpdate:
                return new PacketDataCollection<BattleSceneUpdate>();
            case ServerUpdatePacketId.BossRoomUpdate:
                return new PacketDataCollection<BossRoomUpdate>();
            case ServerUpdatePacketId.CoopSaveUpdate:
                return new PacketDataCollection<CoopSaveUpdate>();
            case ServerUpdatePacketId.CoopHitUpdate:
                return new PacketDataCollection<CoopHitUpdate>();
            case ServerUpdatePacketId.CoopCheckUpdate:
                return new PacketDataCollection<CoopCheckUpdate>();
            default:
                return new EmptyData();
        }
    }
}
