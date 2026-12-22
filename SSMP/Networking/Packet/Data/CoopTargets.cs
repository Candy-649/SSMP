namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Who what happens in the world of a player's game goes to (<see cref="IMadeInOrder.TargetId"/>), besides the ID of
/// one player. The game that sends it says so, and the server goes by nothing else (ServerManager.PassOn): it once went
/// by the kind, and the end of a film was not in its list of those that go to everybody, so a player between two loads
/// of the room never heard of it (12-05).
/// </summary>
internal static class CoopTargets {
    /// <summary>
    /// Every other player on the server, wherever they are. A save shared by more than two players tells all of its
    /// other players the same thing with one update rather than one per player.
    /// </summary>
    public const ushort Everyone = ushort.MaxValue;

    /// <summary>
    /// The scene host of the sender's room alone (CoopSave.SendToSceneHost), which the server knows and the sender may
    /// not. Where the sender is the scene host there, which their game did not know yet, or nobody else there is, it
    /// goes to nobody.
    /// </summary>
    public const ushort SceneHost = ushort.MaxValue - 1;

    /// <summary>
    /// The other players in the room of the scene that the update names (<see cref="IMadeInOrder.Scene"/>).
    /// </summary>
    public const ushort Room = ushort.MaxValue - 2;

    /// <summary>
    /// The scene host of the sender's room alone, or where there is no other the players in the sender's room: a blow
    /// on a creature that every game runs by itself, from a game that does not run it (CoopHits.SendBlow). The scene
    /// host's game passes it on to the others as it takes it (CoopHits.PassOnBlow); where the sender is the scene host
    /// there, which their game did not know yet, it goes to every other player as a blow of the scene host's player.
    /// </summary>
    public const ushort SceneHostElseRoom = ushort.MaxValue - 3;

    /// <summary>
    /// Whether a target is the ID of one player: no player ever gets one of those above (see NetServerClient.GetId).
    /// </summary>
    public static bool IsPlayer(ushort target) => target < SceneHostElseRoom;
}
