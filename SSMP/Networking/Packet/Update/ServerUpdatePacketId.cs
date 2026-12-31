namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Enumeration of packet IDs for the update packet for client to server communication.
///
/// The head of a packet has a bit for each of them, in this order, and is as long as there are many of them (see
/// BasePacket). Two games of different versions have to read each other's packets for as long as it takes to tell the
/// player so (see ModVersion), so an ID that nothing sends any more stays, and a new one goes to the end.
/// </summary>
public enum ServerUpdatePacketId {
    /// <summary>
    /// Indicates slice data from a chunk for large data transfer.
    /// </summary>
    Slice = 0,

    /// <summary>
    /// Indicates the acknowledgement for a slice from a chunk for large data transfer.
    /// </summary>
    SliceAck = 1,

    /// <summary>
    /// Indicating that a client is disconnecting.
    /// </summary>
    PlayerDisconnect = 2,

    /// <summary>
    /// Update of realtime player values.
    /// </summary>
    PlayerUpdate = 3,

    /// <summary>
    /// Update of player map position.
    /// </summary>
    PlayerMapUpdate = 4,
    
    /// <summary>
    /// Notify that the player has entered a new scene.
    /// </summary>
    PlayerEnterScene = 8,

    /// <summary>
    /// Notify that the player has left their current scene.
    /// </summary>
    PlayerLeaveScene = 9,

    /// <summary>
    /// Notify that a player has died.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    PlayerDeath = 10,

    /// <summary>
    /// Player sent chat message.
    /// </summary>
    ChatMessage = 11,
    
    /// <summary>
    /// Value in the save file has updated.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    SaveUpdate = 12,
    
    /// <summary>
    /// Server settings are updated.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    ServerSettings = 13,
 
    /// <summary>
    /// Player settings are update for the local player.
    /// </summary>
    PlayerSetting = 14,

    /// <summary>
    /// Notify that the player rested at a bench or died, which respawns semi-persistent objects such as enemies.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    SemiPersistentReset = 15,

    /// <summary>
    /// The state of an arena in the current scene changed, or the player asks the scene host to start its battle.
    /// </summary>
    BattleSceneUpdate = 16,

    /// <summary>
    /// Something happened in a room whose gates are closed by an FSM, such as a boss room.
    /// </summary>
    BossRoomUpdate = 17,

    /// <summary>
    /// An update of a two-player save for another player.
    /// </summary>
    CoopSaveUpdate = 18,

    /// <summary>
    /// A hit of the player in a two-player save, which the game of the other player replays.
    /// </summary>
    CoopHitUpdate = 19,

    /// <summary>
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    SceneResyncRequest = 20,

    /// <summary>
    /// A comparison of the state of the room between the games of the two players of a two-player save, for the other
    /// player.
    /// </summary>
    CoopCheckUpdate = 21
}
