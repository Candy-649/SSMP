using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// A particle system, or a sound that lasts, that the games of the others have a copy of (see <see cref="KnightLook"/>
/// and <see cref="Game.Client.MinigameMirror"/>). Said of it are whether it is out, how many times it started, by which
/// a copy starts over as it does, however many words of it get lost on the way, and how strongly it goes.
/// </summary>
internal sealed class LastingPiece {
    /// <summary>
    /// The particle system, or null for a sound.
    /// </summary>
    private readonly ParticleSystem? _particles;

    /// <summary>
    /// The sound, or null for a particle system.
    /// </summary>
    private readonly AudioSource? _sound;

    /// <summary>
    /// How far in it was as it was last asked.
    /// </summary>
    private float _time;

    /// <summary>
    /// How many times it started so far, counted round.
    /// </summary>
    public byte Starts { get; private set; }

    public LastingPiece(ParticleSystem particles) {
        _particles = particles;
    }

    public LastingPiece(AudioSource sound) {
        _sound = sound;
    }

    /// <summary>
    /// Whether it is out now: particles that are given off, or a sound that plays. Particles that come once are out
    /// until the last of them is gone, as they are given off for a moment alone, whose word can get lost.
    /// </summary>
    /// <param name="strength">How many particles it gives off in a second, for one that gives off steadily, or how loud
    /// it sounds.</param>
    public bool IsOut(out float strength) {
        strength = 0f;
        if (_sound is not null) {
            if (_sound == null || !_sound.isPlaying) {
                return false;
            }

            CountStart(_sound.loop, _sound.time);
            strength = _sound.volume;
            return true;
        }

        if (_particles == null) {
            return false;
        }

        var goesRound = _particles.main.loop;
        CountStart(goesRound, _particles.time);
        var emission = _particles.emission;
        strength = emission.rateOverTimeMultiplier;
        return emission.enabled && (goesRound ? _particles.isEmitting : _particles.IsAlive(false)) &&
               (strength > 0f || emission.rateOverDistanceMultiplier > 0f || emission.burstCount > 0);
    }

    /// <summary>
    /// Counts a start of what doesn't go round once it is less far in than before.
    /// </summary>
    private void CountStart(bool goesRound, float time) {
        if (!goesRound && time < _time) {
            Starts++;
        }

        _time = time;
    }

    /// <summary>
    /// Has a copy of a particle system give off from the start. Particles that are out already go on.
    /// </summary>
    /// <param name="copy">The copy (see <see cref="HeroCopies.PictureOf"/>).</param>
    public static void Start(ParticleSystem copy) {
        copy.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        copy.Play(false);
    }
}
