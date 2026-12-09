namespace SSMP.Game.Settings;

/// <summary>
/// How a player came into a game that someone else hosts.
/// </summary>
internal enum LastRoomWay {
    /// <summary>
    /// Through the Steam lobby of the host: an invite, the friends list, or a lobby of the list.
    /// </summary>
    Steam,

    /// <summary>
    /// With the lobby ID of the matchmaking server.
    /// </summary>
    LobbyId,

    /// <summary>
    /// With the address and the port of the host.
    /// </summary>
    Address
}

/// <summary>
/// The game that this player joined and lost the connection to, which the multiplayer menu offers to go back to with
/// one press (USER 12-09 "乙吧", then "改吧" to its place there: Ui.Component.LastRoomPanel), kept across a restart of
/// the game, as after a crash. It is written as the save of a joined game loads, and goes as soon as that game ends any
/// other way than by losing the connection: the player leaving it, or the host closing it. The player can forget it
/// too ("不回了").
/// </summary>
internal class LastRoom {
    /// <summary>
    /// How the player came in, which going back takes again.
    /// </summary>
    public LastRoomWay Way { get; set; }

    /// <summary>
    /// The Steam lobby that was joined, which going back takes when the host's Steam doesn't tell of another one.
    /// </summary>
    public ulong SteamLobby { get; set; }

    /// <summary>
    /// The Steam ID of the host of the Steam lobby.
    /// </summary>
    public ulong SteamHost { get; set; }

    /// <summary>
    /// The Steam name of the host as the lobby was joined, which Steam may not know any more after a restart of the
    /// game, for a host who isn't a friend.
    /// </summary>
    public string HostName { get; set; } = "";

    /// <summary>
    /// The lobby ID of the matchmaking server.
    /// </summary>
    public string LobbyId { get; set; } = "";

    /// <summary>
    /// The address of the host.
    /// </summary>
    public string Address { get; set; } = "";

    /// <summary>
    /// The port of the host.
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// The save slot that played in the game, which the save menu chooses on the way back.
    /// </summary>
    public int Slot { get; set; } = -1;

    /// <summary>
    /// Whether another way in is this one: the same host, for a Steam lobby, which the host opens anew with another ID
    /// after their game was closed.
    /// </summary>
    /// <param name="other">The other way in.</param>
    public bool IsWayOf(LastRoom? other) {
        return other != null && other.Way == Way && Way switch {
            LastRoomWay.Steam => other.SteamHost == SteamHost,
            LastRoomWay.LobbyId => other.LobbyId == LobbyId,
            _ => other.Address == Address && other.Port == Port
        };
    }
}
