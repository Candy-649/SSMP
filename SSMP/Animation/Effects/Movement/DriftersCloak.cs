using SSMP.Animation.Effects.Tools;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Movement;

/// <summary>
/// Class for the animation effect of Drifter's Cloak (slow fall, ride updrafts).
/// </summary>
internal class DriftersCloak : DamageAnimationEffect {

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        // Whether the sawtooth circlet is on as the game itself counts it, as the hero's own check of it does: not
        // while the tools are in their cutscene state, as all through a memory. Asked of by its name alone, it was on
        // in a memory, where the hero has no tools, and the others saw it there (the user, 12-05)
        return [
            (byte)(ToolItemManager.GetToolByName("Brolly Spike").IsEquipped ? 1 : 0)
        ];
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        // Get or create effect
        var effect = HeroCopies.PartOn(playerObject, "Effects/umbrella_inflate_effect", out var made);
        if (effect == null) {
            return;
        }

        // Set up a new one
        if (made) {
            effect.transform.localPosition = new Vector3(0, -0.24f, 0);
            effect.transform.localScale = Vector3.one;

            effect.DestroyGameObjectInChildren("umbrella_float_fx_burst0002");
        }

        // Refresh particles
        effect.SetActive(false);
        effect.SetActive(true);

        // Enable sawtooth circlet if appropriate
        if (effectInfo is [1]) {
            SawtoothCirclet.PlayCirclet(playerObject, ShouldDoDamage && ServerSettings.IsPvpEnabled, ServerSettings);
        }

    }
}
