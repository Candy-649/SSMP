using System.Collections;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The burst of the plasmium phial as the hero goes over into its state: at the frame of its clip that the game waits
/// for, the hero's whole sprite flashes blue ("Lifeblood State Burst" of the hero's Tool Attacks, flashHealBlue). The
/// burst itself shows on the character already (see ToolCopyRules); the flash now too (the user, 12-17).
/// </summary>
internal class BlueHealthBurst : AnimationEffect {
    /// <summary>
    /// The clip of the burst.
    /// </summary>
    private const string ClipName = "Blue Health Over Burst";

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (!playerObject.TryGetComponent<SpriteFlash>(out var flash)) {
            return;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(FlashAtTrigger(playerObject, flash));
    }

    /// <summary>
    /// Flashes a character blue at the first frame of its clip of the burst with an event, as the game's state waits
    /// for that frame.
    /// </summary>
    private static IEnumerator FlashAtTrigger(GameObject playerObject, SpriteFlash flash) {
        var animator = playerObject.GetComponent<tk2dSpriteAnimator>();
        var clip = animator != null ? animator.CurrentClip : null;
        if (clip != null && clip.name == ClipName && clip.fps > 0f) {
            for (var i = 0; i < clip.frames.Length; i++) {
                if (clip.frames[i].triggerEvent) {
                    yield return new WaitForSeconds(i / clip.fps);
                    break;
                }
            }
        }

        if (flash != null) {
            flash.flashHealBlue();
        }
    }
}
