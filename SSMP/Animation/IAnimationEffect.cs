using SSMP.Game.Settings;
using SSMP.Internals;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// Interface containing methods for handling animation effects that complement player animation.
/// </summary>
internal interface IAnimationEffect {
    /// <summary>
    /// Plays the animation effect for the given player object and with additional byte data array.
    /// </summary>
    /// <param name="playerObject">The GameObject representing the player.</param>
    /// <param name="crestType">The type of crest the player is using.</param>
    /// <param name="effectInfo">A byte array containing effect info.</param>
    void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo);

    /// <summary>
    /// Get the effect info corresponding to this effect.
    /// </summary>
    /// <returns>A byte array containing effect info.</returns>
    byte[]? GetEffectInfo();

    /// <summary>
    /// Set the server settings so we can access it while playing the animation.
    /// </summary>
    /// <param name="serverSettings">The <see cref="ServerSettings"/> instance.</param>
    void SetServerSettings(ServerSettings serverSettings);
}

/// <summary>
/// An effect whose clip has parts that go by what comes with the clip (see PartsByClips): it notes it before the clip
/// brings them out, as some come out the moment the clip starts, before the effect itself plays.
/// </summary>
internal interface INotedBeforeClip {
    /// <summary>
    /// Notes what came with the clip of a character.
    /// </summary>
    /// <param name="playerObject">The character.</param>
    /// <param name="effectInfo">What came with the clip.</param>
    void Note(GameObject playerObject, byte[]? effectInfo);
}
