using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// A look of the hero that other players see on that player's character for as long as it shows, like the hero being
/// hidden or the dust of running. The local player says every look that shows with every update of theirs, and says
/// none that does not (see <see cref="AnimationManager.SendLooks"/>), the way they say what their character plays: a
/// look that showed and is not in the newest update of theirs ends at once on their character, and one lost on the way
/// is put right by the next update that arrives. What one of them throws is told in the log by the one that asks them
/// all, and leaves the others as they are: none of them catches it for itself.
/// </summary>
internal interface ILook {
    /// <summary>
    /// The info of the local hero's look of this kind as it shows now, or null while it does not show.
    /// </summary>
    byte[]? LocalLook();

    /// <summary>
    /// Shows the look of this kind on the character of another player, or keeps it showing, with the info that the
    /// newest update of theirs carries.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    /// <param name="info">The info of the look.</param>
    void Show(GameObject playerObject, byte[] info);

    /// <summary>
    /// Ends at once the look of this kind on the character of another player, whose newest update does not carry it.
    /// Nothing happens when it does not show.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    void End(GameObject playerObject);
}

/// <summary>
/// The kinds of looks of the hero (see <see cref="ILook"/>), as they go over the network.
/// </summary>
internal enum LookKind : byte {
    /// <summary>
    /// A figure of the hero that the room shows in the hero's place, like a bed (see Effects.HeroRoomFigure).
    /// </summary>
    RoomFigure,

    /// <summary>
    /// The game hiding the hero, which a creature holding them does, and a room that has them (see Effects.HeroHidden).
    /// </summary>
    Hidden,

    /// <summary>
    /// Which particles on the hero give off, like the dust of sliding down a wall (see Effects.HeroChildParticles).
    /// </summary>
    Particles,

    /// <summary>
    /// The dust of running that runs under the hero, of which more than one can run at once (see Effects.HeroDust).
    /// </summary>
    RunDust,

    /// <summary>
    /// The needle that the harpoon throws: where it is and how it shows (see Effects.HeroHarpoon).
    /// </summary>
    Needle,

    /// <summary>
    /// What the ring that the harpoon struck shows of the hold while the player holds it (see Effects.HarpoonRingLook).
    /// </summary>
    HookedRing,

    /// <summary>
    /// The parts of the hero that stay on until the game switches them off, like the stand-in that a tool poses with,
    /// and what they play (see Effects.HeroChildEffects).
    /// </summary>
    Parts,

    /// <summary>
    /// The element that the needle took on from a tool (see Effects.Tools.ImbuedNail).
    /// </summary>
    NeedleElement,

    /// <summary>
    /// The glow of the lantern that the hero wears (see Effects.Tools.WispLantern).
    /// </summary>
    Lantern,

    /// <summary>
    /// The brew that speeds the hero up, and whether it is poisoned (see Effects.Tools.FleaBrew).
    /// </summary>
    Brew,

    /// <summary>
    /// The maggots that drip off the hero while they are maggoted (see Effects.Maggoted).
    /// </summary>
    Maggots,

    /// <summary>
    /// What the hero carries for a delivery, like the gravy dripping off it (see Effects.DeliveryLooks).
    /// </summary>
    Deliveries,

    /// <summary>
    /// The Knight, whom the player plays in Hornet's place with KnightInSilksong, and what he brings out (see
    /// Effects.KnightLook).
    /// </summary>
    Knight,
}
