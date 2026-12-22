using System.IO;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// What an animated thing plays, as a look of the hero says it with every update (see <see cref="ILook"/>): how many
/// clips it started so far, counted round, so that the copy of it starts each clip once however often it is said; the
/// clip; how far into it the thing is, so that a copy that hears of it late starts there; and how fast it plays.
/// </summary>
internal readonly struct ClipPlay {
    /// <summary>
    /// The least time that a clip is started from, in seconds: tk2dSpriteAnimator.Play leaves a clip that plays already
    /// as it is when it is to start from 0, so a clip that its player started over while it still played would go on.
    /// </summary>
    private const float NotTheStart = 0.0001f;

    /// <summary>
    /// How many clips the thing started so far, counted round.
    /// </summary>
    public readonly byte Count;

    /// <summary>
    /// The name of the clip, or nothing for none.
    /// </summary>
    public readonly string Clip;

    /// <summary>
    /// How far into the clip the thing is, in seconds.
    /// </summary>
    public readonly float Time;

    /// <summary>
    /// How many frames of the clip it plays in a second.
    /// </summary>
    private readonly float _fps;

    private ClipPlay(byte count, string clip, float time, float fps) {
        Count = count;
        Clip = clip;
        Time = time;
        _fps = fps;
    }

    /// <summary>
    /// What an animator of the local hero's plays now.
    /// </summary>
    /// <param name="animator">The animator, or null for a thing without one, which plays nothing.</param>
    /// <param name="count">How many clips it started so far, counted round.</param>
    public static ClipPlay Of(tk2dSpriteAnimator? animator, byte count) {
        // The time in the clip is worked out from the clip, which an animator that played nothing yet has none of
        return animator != null && animator.CurrentClip is { } clip
            ? new ClipPlay(count, clip.name ?? "", animator.ClipTimeSeconds, animator.ClipFps)
            : new ClipPlay(count, "", 0f, 0f);
    }

    /// <summary>
    /// Writes it to a look.
    /// </summary>
    public void Write(BinaryWriter writer) {
        writer.Write(Count);
        writer.Write(Clip);
        writer.Write(Time);
        writer.Write(_fps);
    }

    /// <summary>
    /// Reads it from a look.
    /// </summary>
    public static ClipPlay Read(BinaryReader reader) {
        return new ClipPlay(reader.ReadByte(), reader.ReadString(), reader.ReadSingle(), reader.ReadSingle());
    }

    /// <summary>
    /// Starts the clip on the animator of a copy, from where the thing is in it.
    /// </summary>
    /// <returns>Whether it was started: not when the thing plays none, or the copy has none of that name.</returns>
    public bool PlayOn(tk2dSpriteAnimator animator) {
        var clip = Clip.Length > 0 ? animator.GetClipByName(Clip) : null;
        if (clip == null) {
            return false;
        }

        animator.Play(clip, Mathf.Max(WithinClip(clip, Time, _fps), NotTheStart), _fps);
        return true;
    }

    /// <summary>
    /// A time into a clip, kept on the last frame of a clip that plays once: the game shows the first frame of the clip
    /// for a time past its end until the next update of the animator.
    /// </summary>
    /// <param name="clip">The clip.</param>
    /// <param name="time">The time into it, in seconds.</param>
    /// <param name="fps">How many of its frames play in a second, or 0 for as many as the clip says.</param>
    public static float WithinClip(tk2dSpriteAnimationClip clip, float time, float fps = 0f) {
        fps = fps > 0f ? fps : clip.fps;
        return clip.wrapMode == tk2dSpriteAnimationClip.WrapMode.Once && fps > 0f && clip.frames.Length > 0
            ? Mathf.Min(time, (clip.frames.Length - 0.01f) / fps)
            : time;
    }
}
