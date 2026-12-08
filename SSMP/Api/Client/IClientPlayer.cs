using SSMP.Game;
using SSMP.Internals;
using UnityEngine;

namespace SSMP.Api.Client;

/// <summary>
/// A class containing all the relevant data managed by the client about a player.
/// </summary>
public interface IClientPlayer {
    /// <summary>
    /// The ID of the player.
    /// </summary>
    ushort Id { get; }

    /// <summary>
    /// The username of the player.
    /// </summary>
    string Username { get; }

    /// <summary>
    /// Whether the player is in our local scene.
    /// </summary>
    bool IsInLocalScene { get; }

    /// <summary>
    /// The Unity game object for the player container. This container contains all player relevant
    /// game objects, such as the player object, effects, silk skills, animations etc.
    /// </summary>
    GameObject? PlayerContainer { get; }

    /// <summary>
    /// The Unity game object for the player object, or null while the player is not in the local scene: the objects
    /// are used again for whoever comes in next.
    /// </summary>
    GameObject? PlayerObject { get; }

    /// <summary>
    /// The current team of the player.
    /// </summary>
    Team Team { get; }

    /// <summary>
    /// What the player wears through skin mods, as text with a line for each part, empty for the game's own look.
    /// </summary>
    string Skin { get; }

    /// <summary>
    /// The type of crest the player is using.
    /// </summary>
    CrestType CrestType { get; }
}
