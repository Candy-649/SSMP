using System;
using System.Collections.Generic;
using System.IO;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The sounds that the Knight of a player makes once, like the cry of a spell or a blow into the ground: each is said
/// to the others as it starts, by its clip, and heard there from where the character of that player is. The sounds that
/// last go with what is drawn of him (see <see cref="KnightLook"/>).
/// </summary>
internal class KnightSounds : AnimationEffect {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays for every player.
    /// </summary>
    public static readonly KnightSounds Instance = new();

    /// <summary>
    /// The name of what the mod of the Knight lets out to play a sound in the room, and of what its newer builds play
    /// the cries and the blows into the ground of his spells from, under Hornet.
    /// </summary>
    private const string SpeakerName = "Audio Player Actor", SpellSpeakerName = "Knight Spell Audio";

    /// <summary>
    /// The hook that hears his sounds, which stays for as long as the game runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// The clips of the game by their names and lengths, as they were last looked through.
    /// </summary>
    private static readonly Dictionary<(string Name, int Samples), AudioClip> Clips = new();

    /// <summary>
    /// Sends the effect info of a sound to the other players, or null before the local player is watched.
    /// </summary>
    private static Action<byte[]>? _send;

    /// <summary>
    /// What he let out last to play a sound in the room.
    /// </summary>
    private static GameObject? _speaker;

    /// <summary>
    /// Starts listening to the Knight of the local player, in a game that runs the mod.
    /// </summary>
    /// <param name="send">Sends the effect info of a sound to the other players.</param>
    public static void Watch(Action<byte[]> send) {
        if (_send == null && LocalKnight.ControllerType != null) {
            Hooks.Add(
                typeof(AudioSource), nameof(AudioSource.PlayOneShot),
                new Action<Action<AudioSource, AudioClip, float>, AudioSource, AudioClip, float>(OnPlayOneShot),
                typeof(AudioClip), typeof(float)
            );
        }

        _send = send;
    }

    /// <summary>
    /// Called as the Knight of the local player lets out a thing, which can be there to play a sound.
    /// </summary>
    /// <param name="original">What the thing is made of.</param>
    /// <param name="thing">The thing.</param>
    public static void OnSpawn(GameObject original, GameObject thing) {
        if (original == KnightMod.Loaded![SpeakerName]) {
            _speaker = thing;
        }
    }

    /// <summary>
    /// Called as anything plays a sound once: one of the local player's Knight is said.
    /// </summary>
    private static void OnPlayOneShot(
        Action<AudioSource, AudioClip, float> orig,
        AudioSource self,
        AudioClip clip,
        float volumeScale
    ) {
        orig(self, clip, volumeScale);
        if (LocalKnight.Body == null || clip == null ||
            self.gameObject != _speaker && !KnightLook.IsHis(self.gameObject) && self.name != SpellSpeakerName) {
            return;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(clip.name);
        writer.Write(clip.samples);
        writer.Write(Mathf.FloatToHalf(self.volume * volumeScale));
        writer.Write(Mathf.FloatToHalf(self.pitch));
        _send!(stream.ToArray());
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (!KnightLook.Shows(playerObject)) {
            return;
        }

        using var reader = new BinaryReader(new MemoryStream(effectInfo!));
        if (Find(reader.ReadString(), reader.ReadInt32()) is not { } clip) {
            return;
        }

        var source = AudioUtil.GetAudioSourceObject(playerObject);
        source.volume = Mathf.HalfToFloat(reader.ReadUInt16());
        source.pitch = Mathf.HalfToFloat(reader.ReadUInt16());
        source.PlayOneShot(clip);
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <summary>
    /// The clip of a name and a length, which tells those of one name of the two games apart.
    /// </summary>
    private static AudioClip? Find(string name, int samples) {
        if (!Clips.ContainsKey((name, samples))) {
            foreach (var loaded in Resources.FindObjectsOfTypeAll<AudioClip>()) {
                Clips[(loaded.name, loaded.samples)] = loaded;
            }
        }

        return Clips.TryGetValue((name, samples), out var clip) ? clip : null;
    }
}
