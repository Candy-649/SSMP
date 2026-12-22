using System;
using System.Collections.Generic;
using SSMP.Internals;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects;

/// <summary>
/// The particles on the hero that the game starts and stops without switching anything on or off, like the smoke of a
/// shot or the spatter of a syringe, for the tools that show them, and the dust of sliding down a wall. Each is watched
/// on the local hero, and a copy of it on the character of the player it belongs to starts and stops with it. Which of
/// them give off is a look of the player, said with every update of theirs while any does (see <see cref="ILook"/>), so
/// a copy stops giving off with the first update that no longer says it does.
/// </summary>
internal class HeroChildParticles : ILook {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> shows for every player.
    /// </summary>
    public static readonly HeroChildParticles Instance = new();

    /// <summary>
    /// The watched particles, by their path under the hero. Their place in this list is what they are known by over the
    /// network.
    /// </summary>
    private static readonly string[] Paths = [
        "Tool Effects/WebShot Effects/Smoke S",
        "Tool Effects/WebShot Effects/Smoke W",
        "Tool Effects/WebShot Effects/Smoke Fail",
        "Tool Effects/Syringe Spatter",
        "Tool Effects/Syringe Spatter poison",
        "Tool Effects/RosaryCannon TurnShootEffect",
        "Tool Effects/Pt Extract M",
        "Tool Effects/Pt Extract B",
        "Tool Effects/Pt Extract Swamp",
        "Effects/Wallslide Dust"
    ];

    /// <summary>
    /// The watched particles that always play, which the game starts and stops by switching what they give off on and
    /// off instead, like the dust of sliding down a wall.
    /// </summary>
    private static readonly HashSet<string> ByEmission = new(StringComparer.Ordinal) { "Effects/Wallslide Dust" };

    /// <summary>
    /// The watched particles of the local hero, with their place in <see cref="Paths"/> and whether they always play
    /// (see <see cref="ByEmission"/>).
    /// </summary>
    private static readonly List<(byte Index, ParticleSystem Particles, bool ByEmission)> Watched = [];

    /// <summary>
    /// Starts watching the particles of the local hero, which may be a new hero or the same one again. This runs while
    /// the hero may still be being made, like <see cref="HeroChildEffects.Watch"/>.
    /// </summary>
    /// <param name="hero">The local hero.</param>
    public static void Watch(HeroController hero) {
        Watched.Clear();
        var heroTransform = hero.gameObject.transform;
        for (var i = 0; i < Paths.Length; i++) {
            var part = heroTransform.Find(Paths[i]);
            if (part == null || !part.TryGetComponent<ParticleSystem>(out var particles)) {
                Logger.Warn($"The hero has no particles '{Paths[i]}' to show to other players");
                continue;
            }

            Watched.Add(((byte) i, particles, ByEmission.Contains(Paths[i])));
        }
    }

    /// <inheritdoc/>
    public byte[]? LocalLook() {
        List<byte>? emitting = null;
        foreach (var (index, particles, byEmission) in Watched) {
            // Gone with a hero that is being made anew
            if (particles == null) {
                continue;
            }

            if (byEmission ? particles.emission.enabled : particles.isEmitting) {
                (emitting ??= []).Add(index);
            }
        }

        return emitting?.ToArray();
    }

    /// <inheritdoc/>
    public void Show(GameObject playerObject, byte[] info) {
        if (!playerObject.TryGetComponent<HeroParticlesShown>(out var shown)) {
            shown = playerObject.AddComponent<HeroParticlesShown>();
        }

        for (var i = 0; i < Paths.Length; i++) {
            var emitting = Array.IndexOf(info, (byte) i) >= 0;
            if (emitting != shown.Emitting[i]) {
                shown.Emitting[i] = emitting;
                Switch(playerObject, i, emitting);
            }
        }
    }

    /// <inheritdoc/>
    public void End(GameObject playerObject) {
        if (!playerObject.TryGetComponent<HeroParticlesShown>(out var shown)) {
            return;
        }

        for (var i = 0; i < Paths.Length; i++) {
            if (shown.Emitting[i]) {
                shown.Emitting[i] = false;
                Switch(playerObject, i, false);
            }
        }
    }

    /// <summary>
    /// Starts or stops the copy of the particles at a place in <see cref="Paths"/> on the character of another player
    /// giving off, made as they start when there is none yet.
    /// </summary>
    private static void Switch(GameObject playerObject, int index, bool emitting) {
        var path = Paths[index];
        var copy = emitting
            ? HeroCopies.PartOn(playerObject, path, out _)
            : playerObject.transform.Find(path)?.gameObject;
        if (copy == null || !copy.TryGetComponent<ParticleSystem>(out var particles)) {
            return;
        }

        // Particles that always play give off only while the player's own do
        if (ByEmission.Contains(path)) {
            if (!copy.activeSelf) {
                copy.SetActive(true);
            }

            if (!particles.isPlaying) {
                particles.Play(true);
            }

            var emission = particles.emission;
            emission.enabled = emitting;
            return;
        }

        // The particles of the hero are always on and only play when started, which the copy has to be as well
        if (!copy.activeSelf) {
            copy.SetActive(true);
            particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (emitting) {
            particles.Play(true);
        } else {
            particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }
    }

    /// <summary>
    /// Stops every copied particle on the character of another player, for a character that leaves the room.
    /// </summary>
    /// <param name="playerObject">The character of the other player.</param>
    public static void ResetCopies(GameObject playerObject) {
        foreach (var path in Paths) {
            var copy = playerObject.transform.Find(path);
            if (copy != null && copy.TryGetComponent<ParticleSystem>(out var particles)) {
                particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (ByEmission.Contains(path)) {
                    var emission = particles.emission;
                    emission.enabled = false;
                }
            }
        }

        if (playerObject.TryGetComponent<HeroParticlesShown>(out var shown)) {
            Array.Clear(shown.Emitting, 0, shown.Emitting.Length);
        }
    }

    /// <summary>
    /// How many particles are watched, for <see cref="HeroParticlesShown"/>.
    /// </summary>
    internal static int Count => Paths.Length;
}

/// <summary>
/// Which copies of the particles of the local hero give off on the character of another player, as that player last
/// said, for <see cref="HeroChildParticles"/>: each copy is started or stopped as that changes.
/// </summary>
internal class HeroParticlesShown : MonoBehaviour {
    /// <summary>
    /// Whether each copy gives off, by the place of its particles in the watched ones.
    /// </summary>
    [NonSerialized]
    public readonly bool[] Emitting = new bool[HeroChildParticles.Count];
}
