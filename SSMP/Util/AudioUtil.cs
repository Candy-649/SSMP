using System;
using System.Collections.Generic;
using GlobalSettings;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Static class proving utilities regarding audio.
/// </summary>
internal static class AudioUtil {
    /// <summary>
    /// The clips of the game by their names and lengths, as they were last looked through.
    /// </summary>
    private static readonly Dictionary<(string Name, int Samples), AudioClip> Clips = new();

    /// <summary>
    /// The loaded clip of a name and a length, which tells those of one name apart, or null.
    /// </summary>
    public static AudioClip? FindClip(string name, int samples) {
        if (!Clips.TryGetValue((name, samples), out var clip) || clip == null) {
            foreach (var loaded in Resources.FindObjectsOfTypeAll<AudioClip>()) {
                Clips[(loaded.name, loaded.samples)] = loaded;
            }

            Clips.TryGetValue((name, samples), out clip);
        }

        return clip != null ? clip : null;
    }

    /// <summary>
    /// Get an audio source relative to the given GameObject.
    /// </summary>
    /// <param name="gameObject">The GameObject to get an audio source relative to.</param>
    /// <returns>The instantiated audio source component.</returns>
    public static AudioSource GetAudioSourceObject(GameObject gameObject) {
        var prefab = Audio.DefaultAudioSourcePrefab;
        if (prefab == null) {
            throw new Exception("DefaultAudioSourcePrefab is null, cannot spawn audio source");
        }

        return prefab.Spawn(gameObject.transform.position);
    }

    /// <summary>
    /// Adds an audio source to an object that is heard from where the object is, as the game's own sounds are.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="like">Whose positional settings it has, or null for the game's default audio source.</param>
    /// <returns>The audio source, which plays nothing yet.</returns>
    public static AudioSource AddPositionalSource(GameObject gameObject, AudioSource? like = null) {
        var source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;

        var prefab = like != null ? like : Audio.DefaultAudioSourcePrefab;
        if (prefab != null) {
            source.outputAudioMixerGroup = prefab.outputAudioMixerGroup;
            source.spatialBlend = prefab.spatialBlend;
            source.rolloffMode = prefab.rolloffMode;
            source.minDistance = prefab.minDistance;
            source.maxDistance = prefab.maxDistance;
            source.dopplerLevel = prefab.dopplerLevel;
            if (prefab.rolloffMode == AudioRolloffMode.Custom) {
                source.SetCustomCurve(
                    AudioSourceCurveType.CustomRolloff,
                    prefab.GetCustomCurve(AudioSourceCurveType.CustomRolloff)
                );
            }
        }

        return source;
    }

    /// <summary>
    /// Play the given audio event positionally at the given player object's position with a random clip from the
    /// random audio clip action. And destroy it after it is done playing.
    /// </summary>
    /// <param name="playAudioEvent">The PlayAudioEvent instance from an FSM.</param>
    /// <param name="getRandomAudioClipFromTable">The action to get a random audio clip from.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(
        PlayAudioEvent playAudioEvent,
        GetRandomAudioClipFromTable getRandomAudioClipFromTable,
        GameObject playerObject
    ) {
        var randomAudioClipTable = getRandomAudioClipFromTable.Table.value as RandomAudioClipTable;
        if (randomAudioClipTable == null) {
            Logger.Warn("Random audio clip table is null");
            return;
        }

        var audioClip = randomAudioClipTable.SelectClip(getRandomAudioClipFromTable.ForcePlay.value);
        
        PlayAudioEventWithClipAtPlayerObject(playAudioEvent, audioClip, playerObject);
    }

    /// <summary>
    /// Play the given audio event positionally at the given player object's position. And destroy it after it is done
    /// playing.
    /// </summary>
    /// <param name="playAudioEvent">The PlayAudioEvent instance from an FSM.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(PlayAudioEvent playAudioEvent, GameObject playerObject) {
        var audioClip = playAudioEvent.audioClip.value as AudioClip;
        if (audioClip == null) {
            Logger.Warn("Audio clip for PlayAudioEvent is null");
            return;
        }
        
        PlayAudioEventWithClipAtPlayerObject(playAudioEvent, audioClip, playerObject);
    }

    /// <summary>
    /// Play the given audio event positionally at the given player object's position with the given audio clip.
    /// And destroy it after it is done playing.
    /// </summary>
    /// <param name="playAudioEvent">The PlayAudioEvent instance from an FSM.</param>
    /// <param name="audioClip">The audio clip to play.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    private static void PlayAudioEventWithClipAtPlayerObject(
        PlayAudioEvent playAudioEvent,
        AudioClip audioClip, 
        GameObject playerObject
    ) {
        var audioEvent = new AudioEvent {
            Clip = audioClip,
            PitchMin = playAudioEvent.pitchMin.value,
            PitchMax = playAudioEvent.pitchMax.value,
            Volume = playAudioEvent.volume.value
        };

        var position = playerObject.transform.position;

        if (playAudioEvent.audioPlayerPrefab.IsNone) {
            audioEvent.SpawnAndPlayOneShot(position);
        } else {
            audioEvent.SpawnAndPlayOneShot(
                playAudioEvent.audioPlayerPrefab.value as AudioSource, 
                position
            );
        }
    }

    /// <summary>
    /// Play a random audio clip from the given FSM action positionally at the given player object's position.
    /// </summary>
    /// <param name="playAudioClip">The action instance from an FSM.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(
        PlayRandomAudioClipTableV2 playAudioClip,
        GameObject playerObject
    ) {
        var audioClipTable = playAudioClip.Table.value as RandomAudioClipTable;
        if (audioClipTable == null) {
            Logger.Warn("Audio clip table for PlayRandomAudioClipTableV2 is null");
            return;
        }

        var position = playerObject.transform.position;

        if (playAudioClip.AudioPlayerPrefab.Value) {
            audioClipTable.SpawnAndPlayOneShot(
                playAudioClip.AudioPlayerPrefab.value as AudioSource, 
                position,
                playAudioClip.ForcePlay.value
            );
        } else {
            audioClipTable.SpawnAndPlayOneShot(position, playAudioClip.ForcePlay.value);
        }
    }

    /// <summary>
    /// Play a random audio clip from the given FSM action positionally at the given player object's position.
    /// </summary>
    /// <param name="playAudioClip">The action instance from an FSM.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(
        PlayRandomAudioClipTableV3 playAudioClip,
        GameObject playerObject
    ) {
        var audioClipTable = playAudioClip.Table.value as RandomAudioClipTable;
        if (audioClipTable == null) {
            Logger.Warn("Audio clip table for PlayRandomAudioClipTableV3 is null");
            return;
        }

        var position = playerObject.transform.position;

        if (playAudioClip.AudioPlayerPrefab.Value) {
            audioClipTable.SpawnAndPlayOneShot(
                playAudioClip.AudioPlayerPrefab.value as AudioSource,
                position,
                playAudioClip.ForcePlay.value
            );
        } else {
            audioClipTable.SpawnAndPlayOneShot(position, playAudioClip.ForcePlay.value);
        }
    }

    /// <summary>
    /// Play a random audio clip from the given FSM action positionally at the given player object's position.
    /// </summary>
    /// <param name="playAudioClip">The action instance from an FSM.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(
        PlayRandomAudioClipTable playAudioClip,
        GameObject playerObject
    ) {
        var audioClipTable = playAudioClip.Table.value as RandomAudioClipTable;
        if (audioClipTable == null) {
            Logger.Warn("Audio clip table for PlayRandomAudioClipTableV2 is null");
            return;
        }

        var position = playerObject.transform.position;

        if (playAudioClip.AudioPlayerPrefab.Value) {
            audioClipTable.SpawnAndPlayOneShot(
                playAudioClip.AudioPlayerPrefab.value as AudioSource,
                position
            );
        } else {
            audioClipTable.SpawnAndPlayOneShot(position);
        }
    }

    /// <summary>
    /// Play the audio from a <see cref="AudioPlayerOneShotSingle"/> action relative to the given player object.
    /// </summary>
    /// <param name="action">The audio player action.</param>
    /// <param name="playerObject">The game object for the player.</param>
    /// <param name="pitch">The pitch to play it at, for an action whose own goes by the local hero, or null for the
    /// action's.</param>
    public static void PlayAudio(
        AudioPlayerOneShotSingle action,
        GameObject playerObject,
        float? pitch = null
    ) {
        var clip = action.audioClip.value as AudioClip;
        if (clip == null) {
            return;
        }

        var audioSource = GetAudioSourceObject(playerObject);

        audioSource.pitch = pitch ?? UnityEngine.Random.Range(action.pitchMin.value, action.pitchMax.value);
        audioSource.volume = action.volume.value;
        
        audioSource.PlayOneShot(clip);
    }

    /// <summary>
    /// Play the audio from a <see cref="PlayAudioEventRandom"/> action relative to the given player object.
    /// </summary>
    /// <param name="action">The audio player action.</param>
    /// <param name="playerObject">The game object for the player.</param>
    public static void PlayAudio(
        PlayAudioEventRandom action,
        GameObject playerObject
    ) {
        var clips = action.audioClipsArray;
        if (clips == null || clips.Length == 0) {
            return;
        }

        var audioSource = GetAudioSourceObject(playerObject);

        audioSource.pitch = UnityEngine.Random.Range(action.pitchMin.value, action.pitchMax.value);
        audioSource.volume = action.volume.value;

        audioSource.PlayOneShot(clips.GetRandomElement());
    }

    /// <summary>
    /// Play the given audio event positionally at the given player object's position with the given audio clip.
    /// And destroy it after it is done playing.
    /// </summary>
    /// <param name="audioClip">The audio clip to play.</param>
    /// <param name="playerObject">The player object to play the audio at.</param>
    public static void PlayAudio(
        AudioClip audioClip,
        GameObject playerObject
    ) {
        var audioEvent = new AudioEvent {
            Clip = audioClip,
            PitchMin = 1,
            PitchMax = 1,
            Volume = 1
        };

        var position = playerObject.transform.position;

        audioEvent.SpawnAndPlayOneShot(position);
    }
}
