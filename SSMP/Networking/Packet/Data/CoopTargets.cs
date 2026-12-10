namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Where an update of a co-op save goes, besides the ID of one player: <see cref="CoopSaveUpdate"/>,
/// <see cref="CoopHitUpdate"/> and <see cref="CoopCheckUpdate"/> go through the server to the player they name.
/// </summary>
internal static class CoopTargets {
    /// <summary>
    /// The target of an update that goes to every other player on the server, which the server copies to each of them.
    /// A save shared by more than two players tells all of its other players the same thing with one update rather than
    /// one per player. No player ever gets this ID (see NetServerClient.GetId).
    /// </summary>
    public const ushort Everyone = ushort.MaxValue;

    /// <summary>
    /// The target of an update that only the scene host's game takes (CoopSave.SendToSceneHost), and of a blow on a
    /// creature that every game runs by itself from a game that is not the scene host's (CoopHits.SendBlow): the
    /// server sends it to the scene host of the sender's room, whose game passes a blow on to the others as it takes it
    /// (CoopHits.PassOnBlow). Where the sender is the scene host there, which their game did not know yet, or nobody
    /// else there is, a blow goes to every other player in the room, as a blow of the scene host's player, and any
    /// other update to nobody. No player ever gets this ID (see NetServerClient.GetId).
    /// </summary>
    public const ushort SceneHost = ushort.MaxValue - 1;
}
