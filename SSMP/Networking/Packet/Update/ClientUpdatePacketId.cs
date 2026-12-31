namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Enumeration of packet IDs for the update packet for server to client communication.
///
/// The head of a packet has a bit for each of them, in this order, and is as long as there are many of them (see
/// BasePacket). Two games of different versions have to read each other's packets for as long as it takes to tell the
/// player so (see ModVersion), so an ID that nothing sends any more stays, and a new one goes to the end.
/// </summary>
internal enum ClientUpdatePacketId {
    /// <summary>
    /// Indicates slice data from a chunk for large data transfer.
    /// </summary>
    Slice = 0,

    /// <summary>
    /// Indicates the acknowledgement for a slice from a chunk for large data transfer.
    /// </summary>
    SliceAck = 1,

    /// <summary>
    /// Indicating that a client has connected.
    /// </summary>
    PlayerConnect = 2,

    /// <summary>
    /// Indicating that a client is disconnecting.
    /// </summary>
    PlayerDisconnect = 3,

    /// <summary>
    /// Indicating the client is (forcefully) disconnected from the server.
    /// </summary>
    ServerClientDisconnect = 4,

    /// <summary>
    /// Notify that a player has entered the current scene.
    /// </summary>
    PlayerEnterScene = 5,

    /// <summary>
    /// Notify that a player is already in the scene we just entered.
    /// </summary>
    PlayerAlreadyInScene = 6,

    /// <summary>
    /// Notify that a player has left the current scene.
    /// </summary>
    PlayerLeaveScene = 7,

    /// <summary>
    /// Update of realtime player values.
    /// </summary>
    PlayerUpdate = 8,

    /// <summary>
    /// Update of player map position.
    /// </summary>
    PlayerMapUpdate = 9,
    
    /// <summary>
    /// Notify that the player becomes scene host of their current scene.
    /// </summary>
    SceneHostTransfer = 13,

    /// <summary>
    /// Notify that a player has died.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    PlayerDeath = 14,

    /// <summary>
    /// Notify that a player has changed settings (such as team or skin).
    /// </summary>
    PlayerSetting = 15,

    /// <summary>
    /// Notify that the gameplay settings have updated.
    /// </summary>
    ServerSettingsUpdated = 16,

    /// <summary>
    /// Player sent chat message.
    /// </summary>
    ChatMessage = 17,
    
    /// <summary>
    /// Value in the save file has updated.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    SaveUpdate = 18,

    /// <summary>
    /// Notify that a player rested at a bench or died, which respawns semi-persistent objects such as enemies.
    /// Unused: nothing sends it; it keeps the head of a packet as it is.
    /// </summary>
    SemiPersistentReset = 19,

    /// <summary>
    /// The state of an arena in the current scene changed, or a player asks the scene host to start its battle.
    /// </summary>
    BattleSceneUpdate = 20,

    /// <summary>
    /// Something happened in a room whose gates are closed by an FSM, such as a boss room.
    /// </summary>
    BossRoomUpdate = 21,

    /// <summary>
    /// An update of a two-player save from another player.
    /// </summary>
    CoopSaveUpdate = 22,

    /// <summary>
    /// A hit of another player in a two-player save, which the game replays.
    /// </summary>
    CoopHitUpdate = 23,

    /// <summary>
    /// A comparison of the state of the room between the games of the two players of a two-player save.
    /// </summary>
    CoopCheckUpdate = 24,

    /// <summary>
    /// The room another player is in now, or none while they are between rooms.
    /// </summary>
    PlayerRoom = 25,
}
