namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Data of what happens in the world of a player's game: the state of an arena, a step of a room, an update of a
/// two-player save, a hit and a comparison of a room. The games of the other players take it in the order that the
/// sender's game made it, whatever its kind (see PacketManager.InMadeOrder), and the server passes each on to whom it
/// names (ServerManager.PassOn).
/// </summary>
internal interface IMadeInOrder : IPacketData {
    /// <summary>
    /// The ID of the player whose game made it, which the server fills in for the players who receive it.
    /// </summary>
    ushort PlayerId { get; set; }

    /// <summary>
    /// Who it goes to: the ID of a player, or one of <see cref="CoopTargets"/>.
    /// </summary>
    ushort TargetId { get; }

    /// <summary>
    /// The name of the scene of the room that it is of, which <see cref="CoopTargets.Room"/> goes by.
    /// </summary>
    string Scene { get; }

    /// <summary>
    /// The number of it among all that the sender's game queued of what happens in its world, which it gives each as it
    /// queues it (ClientUpdateManager.QueueInOrder).
    /// </summary>
    uint Order { get; set; }
}
