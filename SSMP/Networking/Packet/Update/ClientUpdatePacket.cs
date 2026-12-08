using System.Collections.Generic;
using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Specialization of the update packet for server to client communication.
/// </summary>
internal class ClientUpdatePacket : UpdatePacket<ClientUpdatePacketId> {
    internal override (ClientUpdatePacketId Player, ClientUpdatePacketId Save, ClientUpdatePacketId Hit) DirectUpdateIds =>
        (ClientUpdatePacketId.PlayerUpdate, ClientUpdatePacketId.CoopSaveUpdate, ClientUpdatePacketId.CoopHitUpdate);

    protected override bool IsConnectionData(ClientUpdatePacketId id) => id is
        ClientUpdatePacketId.Slice or
        ClientUpdatePacketId.SliceAck or
        ClientUpdatePacketId.ChatMessage or
        ClientUpdatePacketId.PlayerDisconnect or
        ClientUpdatePacketId.PlayerSetting or
        ClientUpdatePacketId.PlayerConnect or
        ClientUpdatePacketId.ServerClientDisconnect or
        ClientUpdatePacketId.ServerSettingsUpdated;

    /// <inheritdoc />
    protected override bool MayHoldReliableData(ClientUpdatePacketId packetId) =>
        packetId != ClientUpdatePacketId.PlayerUpdate;

    protected override void OnReadResend(ushort sequence, Dictionary<ClientUpdatePacketId, IPacketData> data) {
        if (data.TryGetValue(ClientUpdatePacketId.PlayerRoom, out var value) &&
            value is PacketDataCollection<ClientPlayerRoom> rooms) {
            foreach (ClientPlayerRoom room in rooms.DataInstances) {
                room.OriginalOffset = ReceivedSequenceWindow.SequenceOffset(sequence, Sequence);
            }
        }
        if (data.TryGetValue(ClientUpdatePacketId.PlayerMapUpdate, out var mapData) &&
            mapData is PacketDataCollection<PlayerMapUpdate> icons) {
            foreach (PlayerMapUpdate icon in icons.DataInstances) {
                icon.OriginalOffset = ReceivedSequenceWindow.SequenceOffset(sequence, Sequence);
            }
        }
    }

    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ClientUpdatePacketId packetId) {
        switch (packetId) {
            case ClientUpdatePacketId.Slice:
                return new SliceData();
            case ClientUpdatePacketId.SliceAck:
                return new SliceAckData();
            case ClientUpdatePacketId.ServerClientDisconnect:
                return new ServerClientDisconnect();
            case ClientUpdatePacketId.PlayerConnect:
                return new PacketDataCollection<PlayerConnect>();
            case ClientUpdatePacketId.PlayerDisconnect:
                return new PacketDataCollection<ClientPlayerDisconnect>();
            case ClientUpdatePacketId.PlayerEnterScene:
                return new PacketDataCollection<ClientPlayerEnterScene>();
            case ClientUpdatePacketId.PlayerAlreadyInScene:
                return new ClientPlayerAlreadyInScene();
            case ClientUpdatePacketId.PlayerLeaveScene:
                return new PacketDataCollection<ClientPlayerLeaveScene>();
            case ClientUpdatePacketId.PlayerRoom:
                return new PacketDataCollection<ClientPlayerRoom>();
            case ClientUpdatePacketId.PlayerUpdate:
                return new PacketDataCollection<PlayerUpdate>();
            case ClientUpdatePacketId.PlayerMapUpdate:
                return new PacketDataCollection<PlayerMapUpdate>();
            case ClientUpdatePacketId.SceneHostTransfer:
                return new HostTransfer();
            case ClientUpdatePacketId.PlayerSetting:
                return new PacketDataCollection<ClientPlayerSettingUpdate>();
            case ClientUpdatePacketId.ServerSettingsUpdated:
                return new ServerSettingsUpdate();
            case ClientUpdatePacketId.ChatMessage:
                return new PacketDataCollection<ChatMessage>();
            case ClientUpdatePacketId.SemiPersistentReset:
                return new PacketDataCollection<GenericClientData>();
            case ClientUpdatePacketId.BattleSceneUpdate:
                return new PacketDataCollection<BattleSceneUpdate>();
            case ClientUpdatePacketId.BossRoomUpdate:
                return new PacketDataCollection<BossRoomUpdate>();
            case ClientUpdatePacketId.CoopSaveUpdate:
                return new PacketDataCollection<CoopSaveUpdate>();
            case ClientUpdatePacketId.CoopHitUpdate:
                return new PacketDataCollection<CoopHitUpdate>();
            case ClientUpdatePacketId.CoopCheckUpdate:
                return new PacketDataCollection<CoopCheckUpdate>();
            default:
                return new EmptyData();
        }
    }
}
