using System.Collections.Generic;
using GlobalSettings;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The brew that speeds the hero up for a while. The burst of drinking it is a moment, which only sounds; that it is on
/// is a look of the player, said with every update of theirs while it is, with whether it is poisoned (see
/// <see cref="ILook"/>): the particles around them, the trail of a poisoned one and the flashing. Said once as it was
/// drunk, it went on on their character for as long as a brew lasts, also when the game took it off them before that,
/// as when they died, and a player who came into the room saw none of it.
/// </summary>
internal class FleaBrew : BaseAttackTool, ILook {
    /// <summary>
    /// Cached modified versions of the poisoned flea brew trail that hurt the local player, one for each character of
    /// another player, which wears what that player wears (see HeroCopies).
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject> HurtingPoisonTrails = new();

    /// <summary>
    /// Cached modified versions of the poisoned flea brew trail that do not hurt the local player, one for each
    /// character of another player. Each brew spawns its trail from one of the two for as long as it lasts, so setting
    /// up a single one for every brew changed the trails of brews still running: of another remote player, or from
    /// before PvP was turned off.
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject> HarmlessPoisonTrails = new();

    /// <summary>
    /// The particles and the flash of the brews that are on, by the character of the player.
    /// </summary>
    private static readonly Dictionary<int, (GameObject? Particles, SpriteFlash.FlashHandle Flash)> Brews = [];

    /// <summary>
    /// Whether the local hero's brew was on when it was last asked for, and whether it is poisoned, as the pouch had it
    /// when it was drunk: the pouch comes on or off at a bench, or with all tools, and both end the brew.
    /// </summary>
    private static bool _on;

    /// <inheritdoc cref="_on"/>
    private static bool _poisoned;

    /// <summary>
    /// Instance of the effect class.
    /// </summary>
    public static readonly FleaBrew Instance = new();

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var fsm = HeroController.instance.toolsFSM;
        if (fsm != null) {
            var audio = fsm.GetFirstAction<PlayAudioEvent>("Flea Brew Burst");
            AudioUtil.PlayAudio(audio, playerObject);
        }
    }

    /// <summary>
    /// Whether the local hero's brew is poisoned, while it is on.
    /// </summary>
    public byte[]? LocalLook() {
        var hero = HeroController.SilentInstance;
        var on = hero != null && hero.IsUsingQuickening;
        if (on && !_on) {
            _poisoned = HasPoison();
        }

        _on = on;
        return on ? [(byte) (_poisoned ? 1 : 0)] : null;
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        var id = playerObject.GetInstanceID();
        if (Brews.ContainsKey(id)) {
            return;
        }

        var hc = HeroController.instance;
        var isPoison = EffectIsPoisoned(info);

        // Stays until the player's brew ends
        var localPrefab = isPoison ? hc.quickeningPoisonEffectPrefab : hc.quickeningEffectPrefab;
        var particles = EffectUtils.SpawnGlobalPoolObject(localPrefab.gameObject, playerObject.transform, 0f, true);
        if (particles != null) {
            TeammateEffects.Faint(particles, false);

            // Set up poison clouds
            if (isPoison) {
                SetPoisonTrail(playerObject, particles, ShouldDoDamage && ServerSettings.IsPvpEnabled);
            }
        }

        var handle = default(SpriteFlash.FlashHandle);
        if (playerObject.TryGetComponent<SpriteFlash>(out var flash)) {
            var color = isPoison ? Gameplay.PoisonPouchHeroTintColour : new Color(1f, 0.85f, 0.47f, 1f);
            handle = flash.Flash(
                color,
                0.7f,
                0.2f,
                0.01f,
                0.22f,
                0f,
                repeating: true,
                0,
                1,
                requireExplicitCancel: true
            );
        }

        Brews[id] = (particles, handle);
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!Brews.Remove(playerObject.GetInstanceID(), out var brew)) {
            return;
        }

        if (playerObject.TryGetComponent<SpriteFlash>(out var flash)) {
            flash.CancelRepeatingFlash(brew.Flash);
        }

        if (brew.Particles != null) {
            Object.Destroy(brew.Particles);
        }
    }

    /// <summary>
    /// Has the poisoned Flea Brew particles of a remote player spawn a copy of the poison trail: marked as that
    /// player's attack, without the poison that the trail leaves on creatures, and hurting the local player only with
    /// PvP on. The poison of the trail is the drinker's own: it reaches the creatures of the other games only through
    /// the ticks that the drinker's game tells them of (D75), as every game runs its creatures as its own and none runs
    /// a creature for the others, so the copy's trail carries none. The particles are made for this player alone, so
    /// the trail they spawn is theirs to change.
    /// </summary>
    /// <param name="playerObject">The character of the player who drank the brew.</param>
    /// <param name="particles">The poisoned Flea Brew particle spawner.</param>
    /// <param name="hurtsPlayers">Whether the trail hurts the local player.</param>
    private void SetPoisonTrail(GameObject playerObject, GameObject particles, bool hurtsPlayers) {
        // Find the prefab spawner
        var spawnerObj = particles.FindGameObjectInChildren("Trail Spawner");
        if (!spawnerObj) return;

        if (!spawnerObj.TryGetComponent<SpawnRepeatingSmart>(out var spawner)) {
            return;
        }

        // Set up a modified version of the prefab
        var trails = hurtsPlayers ? HurtingPoisonTrails : HarmlessPoisonTrails;
        if (!trails.TryGetValue(playerObject, out var trail) || !trail) {
            var prefab = spawner.prefab;
            if (!prefab) return;

            trail = MakePoisonTrail(prefab, particles.transform, hurtsPlayers);
            if (!trail) return;

            trails[playerObject] = trail;
        }

        // Set the damage every time the brew is used, as the damage amount can change
        if (hurtsPlayers) {
            var damager = trail.FindGameObjectInChildren("damager");
            if (damager) {
                SetDamageHeroState(damager, true, ServerSettings.PoisonBrewDamage);
            }
        }

        // Set the spawner's prefab
        spawner.prefab = trail;
    }

    /// <summary>
    /// Makes a modified version of the poisoned flea brew trail for remote players (see <see cref="SetPoisonTrail"/>).
    /// </summary>
    /// <param name="prefab">The trail of the game.</param>
    /// <param name="parent">Where to make it.</param>
    /// <param name="hurtsPlayers">Whether it hurts the local player.</param>
    /// <returns>The modified trail, or null if it could not be made.</returns>
    private GameObject? MakePoisonTrail(GameObject prefab, Transform parent, bool hurtsPlayers) {
        var trail = EffectUtils.SpawnGlobalPoolObject(prefab, parent, 0);
        if (!trail) return null;

        trail.SetActive(false);
        trail.name = hurtsPlayers ? "Hornet Poison Trail Hurting" : "Hornet Poison Trail Harmless";

        // Each piece of the trail is made of this one, which is kept for the player's next brews, and is drawn as faint
        // as the choice is when it comes out
        TeammateEffects.FaintEachTime(trail);
        trail.AddComponentIfNotPresent<RemoteAttackComponent>();

        // The poison on creatures is counted in the game of the player who drank the brew, whose own trail leaves
        // it on them there
        foreach (var tagDamager in trail.GetComponentsInChildren<TagDamager>(true)) {
            Object.DestroyImmediate(tagDamager);
        }

        // Re-add recycler so that it de-spawns
        // Since this is a new object, it won't override the other pool
        var recycler = trail.AddComponent<AutoRecycleSelf>();
        recycler.afterEvent = GlobalEnums.AfterEvent.TIME;
        recycler.timeToWait = 1.1f;

        var damager = trail.FindGameObjectInChildren("damager");
        if (damager) {
            SetDamageHeroState(damager, hurtsPlayers, ServerSettings.PoisonBrewDamage);
            if (hurtsPlayers) {
                damager.layer = 17;
            }
        }

        return trail;
    }
}
