using System.Collections;
using System.Diagnostics.CodeAnalysis;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.SilkSkills;

/// <summary>
/// Effect class for the Sharp Dark Silk Skill.
/// </summary>
internal class SharpDart : BaseSilkSkill {
    /// <summary>
    /// The path of the volt particles under the hero.
    /// </summary>
    private const string VoltParticlesPath = "Effects/Silk Charge Particles Zap";

    /// <summary>
    /// If this instance of sharp dart is for the volt filament variant.
    /// </summary>
    public bool Volt = false;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var isShaman = crestType == CrestType.Shaman;
        MonoBehaviourUtil.Instance.StartCoroutine(PlayEffect(playerObject, isShaman));
    }

    /// <summary>
    /// Plays the sharp dart effect.
    /// </summary>
    /// <param name="playerObject">The player using the skill.</param>
    /// <param name="isShaman">Whether the shaman crest effects should be used.</param>
    private IEnumerator PlayEffect(GameObject playerObject, bool isShaman) {
        // Set up damager
        if (TryGetDamager(playerObject, out var damager)) {
            SetDamageHeroStateCalculated(damager, ServerSettings.SharpDartDamage, Volt, isShaman);
            damager.SetActive(true);

            var rune = damager.FindGameObjectInChildren("Shaman Rune");
            if (rune) {
                rune.SetActive(false);
                rune.SetActive(isShaman);
            }
        }

        // Play dash burst
        if (TryGetDashBurst(playerObject, out var dashBurst)) {
            dashBurst.SetActive(false);
            dashBurst.SetActive(true);
        }

        var fsm = GetSkillFsm();

        // Play sound effects
        PlayHornetAttackSound(playerObject);

        var chargeAntic = fsm.GetAction<PlayAudioEvent>("Silk Charge Begin", 5);
        if (chargeAntic != null) AudioUtil.PlayAudio(chargeAntic, playerObject);
        
        // Play volt effects
        if (Volt) {
            var voltNoise = fsm.GetFirstAction<PlayAudioEvent>("Silk Charge Zap FX");
            AudioUtil.PlayAudio(voltNoise, playerObject);

            if (TryGetParticles(playerObject, out var particles)) {
                particles.SetActive(false);
                particles.SetActive(true);
            }
        }

        // Brief pause for ending sound
        yield return new WaitForSeconds(0.2f);

        var chargeFull = fsm.GetAction<PlayAudioEvent>("Silk Charge Start", 12);
        if (chargeFull != null) AudioUtil.PlayAudio(chargeFull, playerObject);
    }

    /// <summary>
    /// Attempts to get the dash burst effect.
    /// </summary>
    /// <param name="playerObject">The player using the skill.</param>
    /// <param name="dashBurst">The effect, if found.</param>
    /// <returns>True if the effect was found, otherwise false.</returns>
    private static bool TryGetDashBurst(GameObject playerObject, [MaybeNullWhen(false)] out GameObject dashBurst) {
        dashBurst = SkillPart(playerObject, "Silk Charge DashBurst", out _);
        
        if (dashBurst) {
            dashBurst.transform.localScale = new Vector3(0.75f, 0.75f, 0.75f);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Attempts to get the damage object.
    /// </summary>
    /// <param name="playerObject">The player using the skill.</param>
    /// <param name="damager">The damager, if found.</param>
    /// <returns>True if the damager was found, otherwise false.</returns>
    private static bool TryGetDamager(GameObject playerObject, [MaybeNullWhen(false)] out GameObject damager) {
        // Find or create effect
        damager = SkillPart(playerObject, "Silk Charge Damager", out var created);
        if (!damager) {
            return false;
        }

        if (!created) {
            return true;
        }

        // Set up effect if created
        var delay = damager.AddComponent<DeactivateAfterDelay>();
        delay.time = 0.3f;

        damager.DestroyGameObjectInChildren("Worm Worrier");

        damager.DestroyComponentsInChildren<HeroShamanRuneEffect>();

        damager.FindGameObjectInChildren("Shaman Rune")?
            .DestroyGameObjectInChildren("Shaman Rune Camera Bloom");

        return true;
    }

    /// <summary>
    /// Attempts to get the volt particles.
    /// </summary>
    /// <param name="playerObject">The player using the skill.</param>
    /// <param name="particles">The particles, if found.</param>
    /// <returns>True if the particles were found, otherwise false.</returns>
    private static bool TryGetParticles(GameObject playerObject, [MaybeNullWhen(false)] out GameObject particles) {
        particles = HeroCopies.PartOn(playerObject, VoltParticlesPath, out var made);
        if (particles == null) {
            return false;
        }

        if (!made) {
            return true;
        }

        TeammateEffects.FaintEachTime(particles);

        // Set up components
        if (particles.TryGetComponent<ParticleSystem>(out var system)) {
            var emission = system.emission;
            emission.enabled = true;
        }

        var delay = particles.AddComponent<DeactivateAfterDelay>();
        delay.time = 0.3f;

        return true;
    }
}
