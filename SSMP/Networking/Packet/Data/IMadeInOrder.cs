namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Data of what happens in the world of a player's game: the state of an arena, a step of a room, an update of a
/// two-player save, a hit and a comparison of a room. The games of the other players take it in the order that the
/// sender's game made it, whatever its kind (see PacketManager.InMadeOrder).
/// </summary>
internal interface IMadeInOrder {
    /// <summary>
    /// The ID of the player whose game made it, which the server fills in for the players who receive it.
    /// </summary>
    ushort PlayerId { get; }

    /// <summary>
    /// The number of it among all that the sender's game queued of what happens in its world, which it gives each as it
    /// queues it (ClientUpdateManager.QueueInOrder).
    /// </summary>
    uint Order { get; set; }
}
