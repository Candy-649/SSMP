using System;
using System.Collections;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The burst of a tool that keeps a blow off the hero, which the hero makes as it wakes and switches on each time it
/// keeps one off: the shield of the magnetite dice, and the shell of the deep pearl. The copy on the character of the
/// player whose blow it kept off is half as large and fainter, without the dark it draws around the edge of the view:
/// both throw shards far around the hero, for its own player's screen.
/// </summary>
internal abstract class ShieldBurst : AnimationEffect {
    /// <summary>
    /// The name of the copy under the character's effects, by which it is found again.
    /// </summary>
    protected abstract string CopyName { get; }

    /// <summary>
    /// The local hero's own burst, which the copy is made from.
    /// </summary>
    protected abstract GameObject? LocalBurst(HeroController hero);

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);
        var burst = effects.FindGameObjectInChildren(CopyName);
        if (burst == null) {
            var local = LocalBurst(HeroController.instance);
            if (local == null) {
                return;
            }

            burst = HeroCopies.Make(local, effects.transform);
            burst.name = CopyName;
            burst.transform.localPosition = new Vector3(0, 0, -0.02f);
            burst.transform.localScale = new Vector3(0.5f, 0.5f, 1);

            burst.DestroyComponent<CameraControlAnimationEvents>();
            foreach (var shaker in burst.GetComponentsInChildren<CameraShakeOnEnable>(true)) {
                shaker.enabled = false;
            }

            foreach (var vignette in burst.GetComponentsInChildren<Transform>(true)) {
                if (vignette != null && vignette.name == "Vignette Cutout") {
                    UnityEngine.Object.DestroyImmediate(vignette.gameObject);
                }
            }

            TeammateEffects.FaintEachTime(burst);
        }

        burst.SetActive(false);
        burst.SetActive(true);
    }

    /// <summary>
    /// Has an action run each time the local hero's burst is switched on, from the frame after this, by which the hero
    /// has made it.
    /// </summary>
    /// <param name="burstOf">The burst of a hero.</param>
    /// <param name="onTrigger">The action.</param>
    protected static void Hook(Func<HeroController, GameObject?> burstOf, Action onTrigger) {
        static IEnumerator DoHook(Func<HeroController, GameObject?> burstOf, Action onTrigger) {
            yield return null;

            var burst = burstOf(HeroController.instance);
            if (burst == null) {
                yield break;
            }

            burst.AddComponent<UnityMessageListener>().Enabled += onTrigger;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(DoHook(burstOf, onTrigger));
    }

    /// <summary>
    /// Stops what <see cref="Hook"/> had run.
    /// </summary>
    /// <param name="burstOf">The burst of a hero.</param>
    protected static void Unhook(Func<HeroController, GameObject?> burstOf) {
        var hero = HeroController.SilentInstance;
        if (hero == null || burstOf(hero) is not { } burst) {
            return;
        }

        burst.DestroyComponent<UnityMessageListener>();
    }
}

/// <summary>
/// The shield of the magnetite dice, which may keep a blow off the hero.
/// </summary>
internal class MagnetiteDice : ShieldBurst {
    /// <inheritdoc/>
    protected override string CopyName => "dice_shield_effect";

    /// <inheritdoc/>
    protected override GameObject? LocalBurst(HeroController hero) => BurstOf(hero);

    /// <summary>
    /// The dice's shield of a hero.
    /// </summary>
    private static GameObject? BurstOf(HeroController hero) => hero.spawnedLuckyDiceShieldEffect;

    /// <summary>
    /// Has an action run each time the dice keep a blow off the local hero.
    /// </summary>
    public static void Hook(Action onTrigger) => Hook(BurstOf, onTrigger);

    /// <summary>
    /// Stops what <see cref="Hook(Action)"/> had run.
    /// </summary>
    public static void Unhook() => Unhook(BurstOf);
}

/// <summary>
/// The shell of the deep pearl, which bursts as it takes a mask off a blow (HeroController.UseDeepPearl; USER 12-17
/// "都加").
/// </summary>
internal class DeepPearl : ShieldBurst {
    /// <inheritdoc/>
    protected override string CopyName => "pearl shield effect";

    /// <inheritdoc/>
    protected override GameObject? LocalBurst(HeroController hero) => BurstOf(hero);

    /// <summary>
    /// The pearl's shell of a hero.
    /// </summary>
    private static GameObject? BurstOf(HeroController hero) => hero.spawnedDeepPearlShieldEffect;

    /// <summary>
    /// Has an action run each time the pearl takes a mask off a blow to the local hero.
    /// </summary>
    public static void Hook(Action onTrigger) => Hook(BurstOf, onTrigger);

    /// <summary>
    /// Stops what <see cref="Hook(Action)"/> had run.
    /// </summary>
    public static void Unhook() => Unhook(BurstOf);
}
