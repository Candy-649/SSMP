using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The maggots of another player, shown on their character.
///
/// A maggoted hero has maggots dripping off them and a tint that comes and goes, which the game makes anew on the hero
/// as they become maggoted (HeroController.SetIsMaggoted) rather than switching on a part of the hero, so the other
/// players never saw it: one could not tell whether the other had to go and wash it off (USER 11-06, "我看不到我朋友有没有
/// 中蛆，就是中蛆状态身上会有掉下来蛆的特效"). It is a look of the player, said with every update of theirs while they are
/// maggoted (see <see cref="ILook"/>), and their character drips and is tinted the same way. What the screen of the
/// maggoted player shows and the sound it hears stay theirs.
/// </summary>
internal class Maggoted : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly Maggoted Instance = new();

    /// <summary>
    /// How long the copy of the dripping maggots stays after its player stopped being maggoted, in seconds, so that
    /// the drops that fell already land.
    /// </summary>
    private const float Settle = 2f;

    /// <summary>
    /// The dripping maggots and the tint that comes and goes on the characters of maggoted players, by the instance ID
    /// of the character.
    /// </summary>
    private static readonly Dictionary<int, (GameObject? Maggots, SpriteFlash.FlashHandle Tint)> Shown = new();

    /// <summary>
    /// Whether the local hero was maggoted when it was last asked for, for the log.
    /// </summary>
    private static bool _on;

    /// <summary>
    /// Nothing but that the local hero is maggoted.
    /// </summary>
    public byte[]? LocalLook() {
        var hero = HeroController.SilentInstance;
        var on = hero != null && hero.cState.isMaggoted;
        if (on != _on) {
            _on = on;
            Logger.Info(
                $"[Maggots] The local player {(on ? "became" : "is no longer")} maggoted, which the other players see"
            );
        }

        return on ? [] : null;
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        var id = playerObject.GetInstanceID();
        if (!Shown.TryGetValue(id, out var shown)) {
            shown.Maggots = EffectUtils.SpawnGlobalPoolObject(
                HeroController.instance.maggotEffectPrefab.gameObject,
                playerObject.transform,
                0f,
                true
            );
            if (shown.Maggots != null) {
                shown.Maggots.GetComponent<PlayParticleEffects>().PlayParticleSystems();
            }

            Shown[id] = shown;
        }

        // Again when another flash of the character took it off
        if (playerObject.TryGetComponent<SpriteFlash>(out var flash) && !flash.IsFlashing(true, shown.Tint)) {
            Shown[id] = (shown.Maggots, flash.FlashingMaggot());
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!Shown.Remove(playerObject.GetInstanceID(), out var shown)) {
            return;
        }

        if (playerObject.TryGetComponent<SpriteFlash>(out var flash)) {
            flash.CancelRepeatingFlash(shown.Tint);
        }

        if (shown.Maggots != null) {
            shown.Maggots.GetComponent<PlayParticleEffects>().StopParticleSystems();
            Object.Destroy(shown.Maggots, Settle);
        }
    }
}
