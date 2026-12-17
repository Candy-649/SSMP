using System.Collections.Generic;
using GlobalSettings;
using SSMP.Internals;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The taunt with the rings, which the game shows another way while the pollip pouch is worn: the poison's flash in
/// place of the plain one, the venom about the hero through the taunt and a spurt of poison (the hero's Silk Specials,
/// "Taunt Antic Rings" and "Taunt Rings", by the pouch). The clip goes with whether the pouch is worn, which the parts
/// of the taunt go by on the character (see PartsByClips; USER 12-17 "都加").
/// </summary>
internal class TauntRings : AnimationEffect, INotedBeforeClip {
    /// <summary>
    /// Whether the player of each character wore the pouch at their last taunt with the rings, by the character.
    /// </summary>
    private static readonly Dictionary<int, bool> Poisoned = new();

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        return [(byte) (Gameplay.PoisonPouchTool.IsEquipped ? 1 : 0)];
    }

    /// <inheritdoc/>
    public void Note(GameObject playerObject, byte[]? effectInfo) {
        Poisoned[playerObject.GetInstanceID()] = effectInfo is [not 0, ..];
    }

    /// <inheritdoc/>
    /// <remarks>The parts go by the clip (see PartsByClips), by what was noted as it came.</remarks>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
    }

    /// <summary>
    /// Whether the player of a character wore the pouch at their last taunt with the rings.
    /// </summary>
    public static bool IsPoisoned(GameObject playerObject) {
        return Poisoned.TryGetValue(playerObject.GetInstanceID(), out var poisoned) && poisoned;
    }
}
