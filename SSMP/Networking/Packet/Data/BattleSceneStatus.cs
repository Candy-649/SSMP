namespace SSMP.Networking.Packet.Data;

/// <summary>
/// The state of the battle in an arena.
/// </summary>
internal enum BattleSceneStatus : byte {
    /// <summary>
    /// A player who is not the scene host walked into the arena and asks the scene host to start the battle.
    /// </summary>
    StartRequest,

    /// <summary>
    /// The battle runs on the scene host.
    /// </summary>
    Running,

    /// <summary>
    /// The scene host just won the battle, so the players in the room win it too.
    /// </summary>
    Won,

    /// <summary>
    /// The scene host had already won the battle before, so there is nothing to fight.
    /// </summary>
    AlreadyWon,

    /// <summary>
    /// The arena is not active for the scene host, so its battle can't run.
    /// </summary>
    Unavailable,

    /// <summary>
    /// The fight of an arena that counts as a boss waits for a player who is not in it yet, while the player who gets
    /// this stands in it.
    /// </summary>
    Waiting,

    /// <summary>
    /// The player finished the talk before the fight of an arena that counts as a boss.
    /// </summary>
    TalkDone
}
