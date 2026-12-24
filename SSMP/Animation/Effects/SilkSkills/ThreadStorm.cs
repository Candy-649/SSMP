using System.Diagnostics.CodeAnalysis;
using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.SilkSkills;

/// <summary>
/// Effect class for the Thread Storm Silk Skill.
///
/// The storm is out while the character plays the storm, as the player's own storm is: it comes out with that clip and
/// goes as the character starts any other, the clip of its end or what cut it short. It went by a time of its own
/// before, 0.65 s after the last word that the player kept it going, and outlived the storm in the player's own game:
/// still drawing creatures to its edge there, it held a creature that the player's own game saw go on (USER 12-04
/// "而且如果我真的在灵丝风暴，我这边的蕾丝也应该停住啊"). It keeps drawing creatures to its edge while it is out (USER 10-06).
/// </summary>
internal class ThreadStorm : BaseSilkSkill {
    /// <summary>
    /// The path of the storm under the character of a player.
    /// </summary>
    private const string StormPath = "Special Attacks/Sphere Ball";

    /// <summary>
    /// The path of the storm's rune of the shaman's crest under the hero.
    /// </summary>
    private const string ShamanRunePath = StormPath + "/Shaman Rune";

    /// <summary>
    /// The clip that the character plays for as long as its storm is out.
    /// </summary>
    private const string StormClip = "AirSphere Attack";

    /// <summary>
    /// The clip that the character starts as its storm ends by itself, rather than being cut short, at which the game
    /// plays the sound of its end.
    /// </summary>
    private const string StormEndClip = "AirSphere End";

    /// <inheritdoc/>
    /// <remarks>
    /// The storm stays round the player for as long as they storm. Its clip change lost on the way, it never showed in
    /// the other game, which put only the clip right (USER 11-03, 我朋友说有几次我灵丝风暴，她没看到我的丝).
    /// </remarks>
    public override bool HoldsWhileClipPlays => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Only while the character plays the storm: a word of it that came after the storm was over in the player's game,
    /// as the character went on to another clip, brings nothing out.
    /// </remarks>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var animator = playerObject.GetComponent<tk2dSpriteAnimator>();
        if (animator == null || animator.CurrentClip?.name != StormClip) {
            return;
        }

        // Out already: the player kept it going
        var storm = playerObject.transform.Find(StormPath);
        if (storm != null && storm.gameObject.activeSelf) {
            PlayStormExtension(playerObject, storm.gameObject, false);
            return;
        }

        PlayStormSetup(playerObject, IsVolt(effectInfo), crestType == CrestType.Shaman);
    }

    /// <summary>
    /// Takes the storm of the character of another player away as the player starts another clip than the storm,
    /// whether or not their figure shows it, as their own storm goes then. The sound of its end plays only as it ends
    /// by itself, as in the game, which plays none as the storm is cut short.
    /// </summary>
    /// <param name="playerObject">The character.</param>
    /// <param name="id">The ID of the player, for the log.</param>
    /// <param name="clipName">The name of the clip that the player started.</param>
    public static void OnCharacterClip(GameObject playerObject, ushort id, string clipName) {
        if (clipName == StormClip) {
            return;
        }

        var storm = playerObject.transform.Find(StormPath);
        if (storm == null || !storm.gameObject.activeSelf) {
            return;
        }

        var shown = DescribeStorm(storm.gameObject);
        ForceStop(storm.gameObject);
        if (clipName == StormEndClip) {
            var endAudio = GetSkillFsm().GetFirstAction<PlayAudioEvent>("A Sphere End");
            AudioUtil.PlayAudio(endAudio, playerObject);
        }

        Logger.Info($"[Parts] Player {id} starts '{clipName}': '{StormPath}' goes, as it was: {shown}");
    }

    /// <summary>
    /// What the storm on a character shows, for the log: whether its ball is switched on and was drawn, which frame of
    /// which clip it plays, how large and how see-through it is, and the same of its threads. The log said that the
    /// storm came out each time where the friend saw none of it (USER 12-05 "灵丝风暴是很明显的一个白圈，但是她那边只有她
    /// 炸开的，没有环绕在我周围的", "那场两次风暴她都没看到"), and nothing in it told a storm drawn from one that was not.
    /// </summary>
    /// <param name="storm">The storm object.</param>
    private static string DescribeStorm(GameObject storm) {
        if (storm.FindGameObjectInChildren("Ball") is not { } ball) {
            return "it has no ball";
        }

        var text = new System.Text.StringBuilder($"the ball {(ball.activeInHierarchy ? "on" : "off")}");
        if (ball.TryGetComponent<MeshRenderer>(out var renderer)) {
            text.Append(
                $", {(renderer.enabled ? "drawing" : "not drawing")}, {(renderer.isVisible ? "seen" : "unseen")}, " +
                $"tint alpha {TintAlpha(renderer):0.00}"
            );
        }

        if (ball.TryGetComponent<tk2dSprite>(out var sprite)) {
            text.Append($", sprite '{sprite.CurrentSprite?.name}' alpha {sprite.color.a:0.00}");
        }

        if (ball.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
            text.Append(
                $", clip '{animator.CurrentClip?.name}' frame {animator.CurrentFrame} " +
                $"{(animator.Playing ? "playing" : "stopped")}"
            );
        }

        text.Append($", scale {ball.transform.lossyScale.x:0.00}");
        if (ball.FindGameObjectInChildren("thread_sphere_effect_basic") is { } threads &&
            threads.TryGetComponent<SpriteRenderer>(out var threadRenderer)) {
            text.Append(
                $"; the threads {(threads.activeInHierarchy ? "on" : "off")}, " +
                $"{(threadRenderer.isVisible ? "seen" : "unseen")}, sprite '{threadRenderer.sprite?.name}' " +
                $"alpha {threadRenderer.color.a:0.00}, tint alpha {TintAlpha(threadRenderer):0.00}"
            );
        }

        return text.ToString();
    }

    /// <summary>
    /// The alpha that a renderer multiplies its picture with: set on it alone (see TeammateEffects), or its material's.
    /// </summary>
    private static float TintAlpha(Renderer renderer) {
        var id = Shader.PropertyToID("_Color");
        if (renderer.HasPropertyBlock()) {
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            if (block.HasColor(id)) {
                return block.GetColor(id).a;
            }
        }

        return renderer.sharedMaterial != null && renderer.sharedMaterial.HasProperty(id)
            ? renderer.sharedMaterial.GetColor(id).a
            : 1f;
    }

    /// <summary>
    /// Starts the loop of the Thread Storm attack from its beginning, as it comes out and each time the player keeps it
    /// going.
    /// </summary>
    /// <param name="playerObject">The player object that used the attack.</param>
    /// <param name="threadStorm">The thread storm effect object.</param>
    /// <param name="initial">Whether the extension is part of the original animation.</param>
    private static void PlayStormExtension(GameObject playerObject, GameObject threadStorm, bool initial) {
        // Restart animation
        var animator = threadStorm.GetComponentInChildren<tk2dSpriteAnimator>();
        if (animator == null) {
            ForceStop(threadStorm);
            return;
        }

        animator.PlayFromFrame("AirSphere", 0);

        // Scale up
        var damager = threadStorm.FindGameObjectInChildren("Ball");
        if (!initial && damager != null) {
            damager.transform.localScale = new Vector3(1.9f, 1.9f, 1);
            AnimateScaleReset(damager);
        }

        // Play audio
        var fsm = GetSkillFsm();
        var extendAudio = fsm.GetFirstAction<AudioPlaySimple>("Extend");
        if (extendAudio.oneShotClip.Value is AudioClip clip) {
            AudioUtil.PlayAudio(clip, playerObject);
        }
    }

    /// <summary>
    /// Initializes and activates the Thread Storm attack, setting up sub-effects.
    /// </summary>
    /// <param name="playerObject">The player object that used the attack.</param>
    /// <param name="isVolt">Whether the volt filament effect should be enabled.</param>
    /// <param name="isShaman">Whether the shaman crest effect should be displayed.</param>
    private void PlayStormSetup(GameObject playerObject, bool isVolt, bool isShaman) {
        if (!TryGetThreadStorm(playerObject, out var threadStorm)) {
            return;
        }

        threadStorm.SetActive(true);
        threadStorm.transform.localScale = Vector3.one;

        // Set volt filament effect
        var damager = threadStorm.FindGameObjectInChildren("Ball");
        var voltObject = damager?.FindGameObjectInChildren("thread_sphere_effect_zap");

        if (voltObject) {
            voltObject.SetActive(false);
            voltObject.SetActive(isVolt);
        }

        // Enable shaman crest effect
        var shamanRune = threadStorm.FindGameObjectInChildren("Shaman Rune");
        if (shamanRune) {
            shamanRune.SetActive(isShaman);
        }

        // Play antic noise
        PlayHornetAttackSound(playerObject);

        // Set the damager
        if (damager) {
            damager.transform.localScale = new Vector3(0.8f, 0.8f, 1);
            AnimateScaleReset(damager);

            SetDamageHeroStateCalculated(damager, ServerSettings.ThreadStormDamage, isVolt, isShaman);
            damager.SetActive(true);
        } else {
            Logger.Warn("Unable to set damager for Thread Storm");
        }

        // Play the main effect
        PlayStormExtension(playerObject, threadStorm, true);
    }

    /// <summary>
    /// Animates the thread storm scale back to default.
    /// </summary>
    /// <param name="ball">The "ball" child on the thread storm object.</param>
    private static void AnimateScaleReset(GameObject ball) {
        ball.transform.ScaleTo(MonoBehaviourUtil.Instance, new Vector3(1.7f, 1.7f, 1), 0.1f);
    }

    /// <summary>
    /// Forces the thread storm to stop.
    /// </summary>
    /// <param name="threadStorm">The thread storm effect's object.</param>
    private static void ForceStop(GameObject threadStorm) {
        var audio = threadStorm.GetComponent<AudioSource>();
        audio.Stop();
        threadStorm.SetActive(false);
    }

    /// <summary>
    /// Gets or creates the Thread Storm effect.
    /// </summary>
    /// <param name="playerObject">The object of the player that used the attack.</param>
    /// <param name="threadStorm">The found or created Thread Storm effect object.</param>
    /// <returns>True if threadStorm was found or created, otherwise false.</returns>
    private static bool TryGetThreadStorm(
        GameObject playerObject,
        [MaybeNullWhen(false)] out GameObject threadStorm
    ) {
        // Find or create effect
        threadStorm = SkillPart(playerObject, "Sphere Ball", out var created);
        if (!threadStorm) {
            return false;
        }

        if (!created) {
            return true;
        }

        // Remove components that could interfere
        threadStorm.DestroyComponent<PlayMakerFSM>();
        threadStorm.DestroyComponent<ToolEquipChecker>();
        threadStorm.DestroyComponent<EventRegister>();

        // Play looping silk audio
        if (threadStorm.TryGetComponent<AudioSource>(out var audio)) {
            audio.playOnAwake = true;
        }

        // Set up shaman crest effects: the particles that the game's rune effect lets out, which is taken off every
        // copy (see HeroCopies.Quiet) and is read from the hero's own part
        var shamanRune = threadStorm.FindGameObjectInChildren("Shaman Rune");
        var heroRune = HeroCopies.PartOfTheHero(ShamanRunePath);
        if (shamanRune && heroRune != null && heroRune.TryGetComponent<HeroShamanRuneEffect>(out var runeEffect)) {
            var preParticles = runeEffect.runeSpawnEffect;
            if (preParticles != null) {
                var postParticles = EffectUtils.SpawnGlobalPoolObject(
                    preParticles,
                    shamanRune.transform,
                    0,
                    true
                );
                if (postParticles) {
                    postParticles.transform.localScale = new Vector3(3.5f, 3.5f, 1);
                }
            }
        }

        threadStorm.SetActive(false);
        threadStorm.SetActive(true);

        return true;
    }
}
