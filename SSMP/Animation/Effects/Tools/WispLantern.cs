using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The glow of the lantern that a player wears: the haze around them and the faint wisps that drift about them, shown
/// on their character. Only the look goes. The character has none of the lantern itself, which looks for enemies near
/// the hero and sends its wisps at them; the copies of those come from the wearer's game as the other things of their
/// tools do (see <see cref="ToolCopyRules.WornSpawns"/>). The glow is a look of the player, said with every update of
/// theirs while it is on (see <see cref="ILook"/>).
/// </summary>
internal class WispLantern : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly WispLantern Instance = new();

    /// <summary>
    /// The lantern of the local hero, which every hero has under it, whether it is worn or not, looked for once a hero.
    /// </summary>
    private static HeroWispLantern? _lantern;

    /// <summary>
    /// Whether the glow of the local hero's lantern was on when it was last asked for, for the log.
    /// </summary>
    private static bool _on;

    /// <summary>
    /// Where the haze and the drifting wisps are under the hero, and whether the drifting wisps are switched on there,
    /// which the lantern only plays and stops: read from the local hero's lantern the first time, the same on every
    /// hero, so that a glow is taken away from a character also when there is no local hero.
    /// </summary>
    private static (string Haze, string Drift, bool DriftOn)? _parts;

    /// <summary>
    /// Nothing but that the glow of the local hero's lantern is on, which the haze says, as the lantern switches it on
    /// and off with the drifting wisps: as the lantern is worn or taken off, as the hero comes into a room, and as the
    /// game clears the effects around the hero away and brings them back.
    /// </summary>
    public byte[]? LocalLook() {
        if (_lantern == null && HeroController.SilentInstance is { } hero) {
            _lantern = hero.GetComponentInChildren<HeroWispLantern>(true);
        }

        var on = _lantern != null && _lantern.haze.activeInHierarchy;
        if (on != _on) {
            _on = on;
            Logger.Info($"[Tools] This player's wisp lantern glow goes {(on ? "on" : "off")}");
        }

        return on ? [] : null;
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (!Glows(playerObject)) {
            Switch(playerObject, true);
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (Glows(playerObject)) {
            Switch(playerObject, false);
        }
    }

    /// <summary>
    /// Whether the glow is on, on the character of another player.
    /// </summary>
    private static bool Glows(GameObject playerObject) {
        var haze = _parts is { } parts ? playerObject.transform.Find(parts.Haze) : null;
        return haze != null && haze.gameObject.activeSelf;
    }

    /// <summary>
    /// Switches the glow on the character of another player the way the lantern switches its own
    /// (HeroWispLantern.ToggleLanternEffects), on copies of the local hero's haze and drifting wisps at the same places
    /// under the character.
    /// </summary>
    private static void Switch(GameObject playerObject, bool on) {
        if (PartsOfTheGlow() is not { } parts) {
            Logger.Warn(
                $"[Tools] There is no lantern on the local hero to show the glow of '{playerObject.name}' with"
            );
            return;
        }

        var hazeCopy = on
            ? HeroCopies.PartOn(playerObject, parts.Haze, out _)
            : playerObject.transform.Find(parts.Haze)?.gameObject;
        if (hazeCopy != null) {
            if (on) {
                TeammateEffects.FaintEachTime(hazeCopy);
            }

            hazeCopy.SetActive(on);
        }

        // A copy is made switched off, and is on as the local hero's is
        var driftCopy = on
            ? HeroCopies.PartOn(playerObject, parts.Drift, out _)
            : playerObject.transform.Find(parts.Drift)?.gameObject;
        if (driftCopy != null && driftCopy.TryGetComponent<ParticleSystem>(out var particles)) {
            if (on) {
                TeammateEffects.FaintEachTime(driftCopy);
                driftCopy.SetActive(parts.DriftOn);
                particles.Play(true);
            } else {
                particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        Logger.Info($"[Tools] The wisp lantern glow of '{playerObject.name}' goes {(on ? "on" : "off")}");
    }

    /// <summary>
    /// Where the haze and the drifting wisps are under the hero (see <see cref="_parts"/>), or null while that was
    /// never read and there is no local hero with a lantern to read it from.
    /// </summary>
    private static (string Haze, string Drift, bool DriftOn)? PartsOfTheGlow() {
        if (_parts != null) {
            return _parts;
        }

        var hero = HeroController.SilentInstance;
        var lantern = hero != null ? hero.GetComponentInChildren<HeroWispLantern>(true) : null;
        if (hero == null || lantern == null) {
            return null;
        }

        _parts = (PathOf(lantern.haze.transform, hero.transform), PathOf(lantern.idlePt.transform, hero.transform),
            lantern.idlePt.gameObject.activeSelf);
        return _parts;
    }

    /// <summary>
    /// The path of a part of the hero under the hero.
    /// </summary>
    private static string PathOf(Transform part, Transform hero) {
        var path = part.name;
        for (var step = part.parent; step != null && step != hero; step = step.parent) {
            path = $"{step.name}/{path}";
        }

        return path;
    }
}
