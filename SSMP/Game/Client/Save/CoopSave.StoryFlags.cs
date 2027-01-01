using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The story state of a checked two-player save: the flags of the player data that tell where the story of the world
/// is, like where characters went and which ways the story opened, as tools/coop_story_flags.py sorts them. When one
/// of them changes in the game of one player, the save of the partner gets it at once, and the latest change wins. The
/// check of the saves takes the flags that differ from the save that was played longer since both players last played
/// together, which is the one that went on while the other player was away.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The embedded list of flags of the player data that hold the story state.
    /// </summary>
    private const string StoryFlagsFilePath = "SSMP.Resource.coop-story-flags.json";

    /// <summary>
    /// How often the story flags are compared with the known ones, in seconds.
    /// </summary>
    private const float StoryFlagInterval = 0.5f;

    /// <summary>
    /// How often, in seconds, the play time that both players played together is written to the marker, so that a
    /// crash loses little of it.
    /// </summary>
    private const float CheckedPlayTimeSaveInterval = 60f;

    /// <summary>
    /// The fields of the player data that hold the story state, loaded when first needed.
    /// </summary>
    private static FieldInfo[]? _storyFields;

    /// <summary>
    /// The indices of the fields in <see cref="_storyFields"/> by name.
    /// </summary>
    private static readonly Dictionary<string, int> StoryFieldIndices = new(StringComparer.Ordinal);

    /// <summary>
    /// The names of the story flags that record something done for good, like the win of an arena or a furnishing of
    /// the shared house, which a check keeps if either save has them: a boolean that is set, or another flag that is
    /// not 0.
    /// </summary>
    private static readonly HashSet<string> StoryRecordNames = new(StringComparer.Ordinal);

    /// <summary>
    /// The values of the story fields as both games last knew them, or null before a check made both saves agree.
    /// </summary>
    private int[]? _knownStoryValues;

    /// <summary>
    /// The boss scenes that the local save had unlocked when they were last compared, or null before the check.
    /// The list only ever grows, so the partner is sent what is new and both saves end up with the union.
    /// </summary>
    private List<string>? _knownBossScenes;

    /// <summary>
    /// When the story flags are compared next.
    /// </summary>
    private float _nextStoryFlagTime;

    /// <summary>
    /// The play time of the local save that the current check compares, or null before the check needs it.
    /// </summary>
    private float? _checkPlayTime;

    /// <summary>
    /// Whether the play time that the current check compares counts from when both players last played together,
    /// rather than from the start of the save.
    /// </summary>
    private bool _checkPlayTimeSinceTogether;

    /// <summary>
    /// The values of the story fields that both games agree on in the current check: the ones that the local save
    /// sent, with the ones that the check and the partner changed since. Null before the local save sent them.
    /// </summary>
    private int[]? _agreedStoryValues;

    /// <summary>
    /// When the play time that both players played together is written to the marker next.
    /// </summary>
    private float _nextCheckedPlayTimeSave;

    /// <summary>
    /// How many story flags the current check found different in both saves.
    /// </summary>
    private int _differentStoryFlags;

    /// <summary>
    /// The username of the member whose save the current check took the story flags that differ from, or null if they
    /// came from the local save.
    /// </summary>
    private string? _storyFlagsFrom;

    /// <summary>
    /// Forgets the story flags that both games know, for a new session.
    /// </summary>
    private void ResetStoryFlags() {
        _knownStoryValues = null;
        _knownBossScenes = null;
        _nextStoryFlagTime = 0f;
        ResetDepartures();
    }

    /// <summary>
    /// The boss scenes that the local save has unlocked, which BossScene.IsUnlockedSelf looks its own name up in.
    /// </summary>
    private static List<string> GetBossScenes() {
        return PlayerData.instance?.unlockedBossScenes ?? [];
    }

    /// <summary>
    /// Unlocks the boss scenes of the partner that the local save lacks. Unlocking only ever adds, so the union
    /// of both saves is right and nothing has to be taken away.
    /// </summary>
    /// <returns>How many the local save did not have.</returns>
    private int AddBossScenes(List<string> names) {
        if (names.Count == 0 || PlayerData.instance is not { } playerData) {
            return 0;
        }

        playerData.unlockedBossScenes ??= [];
        var added = 0;
        foreach (var scene in names) {
            if (scene.Length == 0 || playerData.unlockedBossScenes.Contains(scene)) {
                continue;
            }

            playerData.unlockedBossScenes.Add(scene);
            // The partner has it, so the tick does not send it back to them
            _knownBossScenes?.Add(scene);
            added++;
        }

        return added;
    }

    /// <summary>
    /// Takes the story flags that the check made both saves agree on as the ones that both games know. A flag that the
    /// local player changed after the local save sent its story flags differs from them, so it goes to the partner.
    /// </summary>
    private void RememberStoryFlags() {
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return;
        }

        var fields = GetStoryFields();
        _knownStoryValues = new int[fields.Length];
        for (var i = 0; i < fields.Length; i++) {
            _knownStoryValues[i] = _agreedStoryValues != null && i < _agreedStoryValues.Length
                ? _agreedStoryValues[i]
                : ReadStoryValue(fields[i], playerData);
        }
    }

    /// <summary>
    /// Remembers the play time of the local save while both players play it together, from which the next check counts
    /// how long each save was played.
    /// </summary>
    private void UpdateCheckedPlayTime(CoopSaveMarker marker) {
        if (PlayerData.instance == null) {
            return;
        }

        marker.CheckedPlayTime = PlayerData.instance.playTime;
        if (Time.unscaledTime >= _nextCheckedPlayTimeSave) {
            _nextCheckedPlayTimeSave = Time.unscaledTime + CheckedPlayTimeSaveInterval;
            SaveMarkers();
        }
    }

    /// <summary>
    /// Sends the story flags that changed in the local save to the other members every now and then.
    /// </summary>
    private void UpdateStoryFlags() {
        if (Time.unscaledTime >= _nextStoryFlagTime) {
            _nextStoryFlagTime = Time.unscaledTime + StoryFlagInterval;
            SendStoryFlags();
        }
    }

    /// <summary>
    /// Sends the story flags that changed in the local save to the other members.
    /// </summary>
    /// <param name="asTimePassed">Whether the passing of time made them so, of which the flags that it rolls go by
    /// themselves (see <see cref="OnTimeRolls"/>).</param>
    private void SendStoryFlags(bool asTimePassed = false) {
        var playerData = PlayerData.instance;
        if (playerData == null || _knownStoryValues == null) {
            return;
        }

        try {
            // Before the flags are compared: a character's leaving that a player has not had yet never goes out
            SendDepartureReadiness();
            HoldDepartures("a look at the story flags");

            var fields = GetStoryFields();
            CoopSaveUpdate? update = null, rolls = null;
            for (var i = 0; i < fields.Length && i < _knownStoryValues.Length; i++) {
                var value = ReadStoryValue(fields[i], playerData);
                if (value == _knownStoryValues[i]) {
                    continue;
                }

                _knownStoryValues[i] = value;
                CoopSaveUpdate word;
                if (asTimePassed && RolledByTime.Contains(fields[i].Name)) {
                    _madeByTime[fields[i].Name] = value;
                    word = rolls ??= new CoopSaveUpdate { Kind = CoopSaveUpdateKind.TimeRolls };
                } else {
                    word = update ??= new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldChange };
                }

                word.FlagNames.Add(fields[i].Name);
                word.FlagValues.Add(value);
            }

            // Boss scenes that this save unlocked since the last look. They only ever get added
            var unlocked = GetBossScenes();
            if (_knownBossScenes == null) {
                _knownBossScenes = new List<string>(unlocked);
            } else {
                foreach (var scene in unlocked) {
                    if (!_knownBossScenes.Contains(scene)) {
                        _knownBossScenes.Add(scene);
                        update ??= new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldChange };
                        update.Names.Add(scene);
                    }
                }
            }

            if (update != null) {
                SendToMembers(update);
                Logger.Info(
                    $"Sent {update.FlagNames.Count} story flags{DescribeFlags(update)} and {update.Names.Count} boss " +
                    $"scenes to {GetCheckedNames()}"
                );
            }

            if (rolls != null) {
                SendToMembers(rolls);
                Logger.Info($"Sent what time rolled{DescribeFlags(rolls)} to {GetCheckedNames()}");
            }
        } catch (Exception e) {
            PartSteps.Tell("send the story flags of the co-op save", e);
        }
    }

    /// <summary>
    /// The flags of the player data that a change of the world carries, with their values, for the log: " (name=value,
    /// ...)", or nothing if it carries none.
    /// </summary>
    private static string DescribeFlags(CoopSaveUpdate update) {
        if (update.FlagNames.Count == 0) {
            return "";
        }

        const int most = 20;
        var named = update.FlagNames.Take(most).Select(
            (name, i) => i < update.FlagValues.Count ? $"{name}={update.FlagValues[i]}" : name
        );
        var more = update.FlagNames.Count > most ? $", and {update.FlagNames.Count - most} more" : "";
        return $" ({string.Join(", ", named)}{more})";
    }

    /// <summary>
    /// How long after a room came in its FSMs that test story flags are written down, in seconds: they test them in
    /// their first states, a frame or two in.
    /// </summary>
    private const float StoryReadersLogDelay = 2f;

    /// <summary>
    /// Writes down, a moment after a room of a two-player save came in, each FSM of it that tests a story flag, what
    /// those flags are here and the state it is in: what the room made of the flags as the player came in. A flag that
    /// came from the partner only after that is not looked at again by such a room until it is entered again (the user,
    /// 10-21: a monster's slams heard in the room next to where the partner had killed it, cause not found).
    /// </summary>
    private void OnStorySceneChanged(UnityEngine.SceneManagement.Scene scene) {
        if (GetCurrentMarker() == null) {
            return;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(LogStoryReaders(scene));
    }

    /// <inheritdoc cref="OnStorySceneChanged"/>
    private static IEnumerator LogStoryReaders(UnityEngine.SceneManagement.Scene scene) {
        var at = Time.unscaledTime + StoryReadersLogDelay;
        while (Time.unscaledTime < at) {
            yield return null;
        }

        if (!scene.IsValid() || !scene.isLoaded) {
            yield break;
        }

        try {
            LogStoryReadersNow(scene);
        } catch (Exception e) {
            Logger.Warn($"Could not write down what tests the story flags in '{scene.name}': {e.Message}");
        }
    }

    /// <inheritdoc cref="OnStorySceneChanged"/>
    private static void LogStoryReadersNow(UnityEngine.SceneManagement.Scene scene) {
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return;
        }

        var fields = GetStoryFields();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var tested = new List<string>();
        foreach (var fsm in RoomParts.All<PlayMakerFSM>(scene)) {
            if (fsm.FsmStates == null) {
                continue;
            }

            names.Clear();
            tested.Clear();
            foreach (var state in fsm.FsmStates) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action is PlayerDataBoolTest { boolName.Value: { } name } && names.Add(name) &&
                        StoryFieldIndices.TryGetValue(name, out var index) && index < fields.Length) {
                        tested.Add($"{name}={ReadStoryValue(fields[index], playerData)}");
                    }
                }
            }

            if (tested.Count > 0) {
                Logger.Info(
                    $"[Story] '{ScenePath.Get(fsm.transform)}' ({fsm.FsmName}) is in '{fsm.ActiveStateName}' " +
                    $"{StoryReadersLogDelay:0} s after '{scene.name}' came in, testing {string.Join(", ", tested)}"
                );
            }
        }
    }

    /// <summary>
    /// Takes the story flags among the given names as known by both games, after the partner set them or while they go
    /// to the partner another way, so that the story flags don't send them.
    /// </summary>
    private void RememberStoryValues(List<string> names) {
        var playerData = PlayerData.instance;
        if ((_knownStoryValues == null && _agreedStoryValues == null) || playerData == null) {
            return;
        }

        var fields = GetStoryFields();
        foreach (var name in names) {
            if (!StoryFieldIndices.TryGetValue(name, out var index)) {
                continue;
            }

            var value = ReadStoryValue(fields[index], playerData);
            if (_knownStoryValues != null && index < _knownStoryValues.Length) {
                _knownStoryValues[index] = value;
            }

            if (_agreedStoryValues != null && index < _agreedStoryValues.Length) {
                _agreedStoryValues[index] = value;
            }
        }
    }

    /// <summary>
    /// The story flags of the local save with their values, for a check.
    /// </summary>
    private static List<(string Name, int Value)> GetStoryEntries() {
        var entries = new List<(string Name, int Value)>();
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return entries;
        }

        foreach (var field in GetStoryFields()) {
            entries.Add((field.Name, ReadStoryValue(field, playerData)));
        }

        return entries;
    }

    /// <summary>
    /// How long the local save was played for the current check: since both players last played it together, or since
    /// its start if they never did. It stays the same for the whole check, so that both games compare the same times.
    /// </summary>
    private float GetCheckPlayTime() {
        if (_checkPlayTime is { } checkPlayTime) {
            return checkPlayTime;
        }

        // The host's story wins every check: a co-op save follows the host's world (the user's rule of 2026-10-11)
        if (IsHosting?.Invoke() == true) {
            _checkPlayTimeSinceTogether = false;
            _checkPlayTime = float.MaxValue;
            return float.MaxValue;
        }

        var playTime = PlayerData.instance != null ? PlayerData.instance.playTime : 0f;
        var checkedPlayTime = GetMarker(_sessionSlot)?.CheckedPlayTime;
        _checkPlayTimeSinceTogether = checkedPlayTime != null;
        // A save that went back to an older state, like after a crash, counts as played less than none
        _checkPlayTime = checkedPlayTime is { } together ? playTime - together : playTime;
        return _checkPlayTime.Value;
    }

    /// <summary>
    /// Compares the story flags that the saves of the members sent with the ones that the local save sent, for a check,
    /// so that every game compares the same values. The flags that differ are taken from the save that was played
    /// longest since the players last played together, or from the save with the largest key of those that were played
    /// equally long, so every game chooses the same save. A boolean that a saved object of the world sets stays set if
    /// any save has that object, since the check gives it to every save, and so does a record of something done for
    /// good, like an arena that any player won. A record of another type, like the paint of the shared house, keeps
    /// what a save has if the chosen one has none. Flags that changed live during the check are newer than all the
    /// saves and stay as they are.
    /// </summary>
    /// <param name="states">The parts of the world progress of each member of the round.</param>
    /// <returns>How many story flags changed in the local save.</returns>
    private int AddStoryFlags(List<(ClientPlayerData Member, List<CoopSaveUpdate> Parts)> states) {
        var playerData = PlayerData.instance;
        var fields = GetStoryFields();
        var marker = GetCurrentMarker();

        // The local save goes first, and a member's save takes over by being played longer, or as long with a larger key
        var winner = -1;
        var winnerTime = GetCheckPlayTime();
        var winnerKey = LocalKey;
        for (var i = 0; i < states.Count; i++) {
            var time = states[i].Parts.Count > 0 ? states[i].Parts[0].PlayTime : 0f;
            var key = GetMemberKey(marker, states[i].Member);
            if (time > winnerTime || (time.Equals(winnerTime) && string.CompareOrdinal(key, winnerKey) > 0)) {
                winner = i;
                winnerTime = time;
                winnerKey = key;
            }
        }

        _storyFlagsFrom = winner >= 0 ? states[winner].Member.Username : null;
        var worldItemFlags = GetWorldItemFlags(states.SelectMany(state => state.Parts).ToList());

        // What each member's save sent, by the name of the flag, and the names in the order they came in
        var memberValues = new List<Dictionary<string, int>>(states.Count);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, parts) in states) {
            var values = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var part in parts) {
                for (var i = 0; i < part.FlagNames.Count && i < part.FlagValues.Count; i++) {
                    values[part.FlagNames[i]] = part.FlagValues[i];
                    if (seen.Add(part.FlagNames[i])) {
                        names.Add(part.FlagNames[i]);
                    }
                }
            }

            memberValues.Add(values);
        }

        _differentStoryFlags = 0;
        var changes = new CoopSaveUpdate();

        // Flags that only ever get added, like a flea that either player saved, stay set from any save rather than
        // following the host's, as they do when a save joins (CoopHostSync)
        var addedFlags = GetHostSyncData()?.Fields.TryGetValue("or", out var orNames) == true
            ? new HashSet<string>(orNames, StringComparer.Ordinal)
            : [];
        foreach (var name in names) {
            if (!StoryFieldIndices.TryGetValue(name, out var index) || _flagSequences.ContainsKey(name)) {
                continue;
            }

            var hasSent = _agreedStoryValues != null && index < _agreedStoryValues.Length;
            var localValue = hasSent ? _agreedStoryValues![index] : ReadStoryValue(fields[index], playerData);
            if (memberValues.All(values => !values.TryGetValue(name, out var memberValue) || memberValue == localValue)) {
                continue;
            }

            _differentStoryFlags++;
            var value = winner >= 0 && memberValues[winner].TryGetValue(name, out var winnerValue)
                ? winnerValue
                : localValue;
            if (fields[index].FieldType == typeof(bool) &&
                (worldItemFlags.Contains(name) || StoryRecordNames.Contains(name) || addedFlags.Contains(name))) {
                value = 1;
            } else if (value == 0 && StoryRecordNames.Contains(name)) {
                // What the save with the largest key of those that have one says, which every game chooses alike
                var recordKey = localValue != 0 ? LocalKey : null;
                value = localValue;
                for (var i = 0; i < states.Count; i++) {
                    var key = GetMemberKey(marker, states[i].Member);
                    if (memberValues[i].TryGetValue(name, out var memberValue) && memberValue != 0 &&
                        (recordKey == null || string.CompareOrdinal(key, recordKey) > 0)) {
                        recordKey = key;
                        value = memberValue;
                    }
                }
            }

            if (hasSent) {
                _agreedStoryValues![index] = value;
            }

            // A flag that keeps the value of the local save keeps what the local player changed since, which goes to
            // the others after the check
            if (value != localValue && ReadStoryValue(fields[index], playerData) != value) {
                changes.FlagNames.Add(name);
                changes.FlagValues.Add(value);
            }
        }

        return changes.FlagNames.Count > 0 ? ApplyInteractionFlags(changes) : 0;
    }

    /// <summary>
    /// The booleans of the player data that the saved objects of the world in either save set, for a check, which gives
    /// those objects to both saves.
    /// </summary>
    private HashSet<string> GetWorldItemFlags(List<CoopSaveUpdate> parts) {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        GetWorldBools();
        foreach (var (scene, id) in _sentWorldItems) {
            if (_worldPlayerData!.TryGetValue(GetItemKey(scene, id), out var names)) {
                flags.UnionWith(names);
            }
        }

        foreach (var part in parts) {
            for (var i = 0; i < part.ItemIds.Count && i < part.ItemScenes.Count; i++) {
                if (_worldPlayerData!.TryGetValue(GetItemKey(part.ItemScenes[i], part.ItemIds[i]), out var names)) {
                    flags.UnionWith(names);
                }
            }
        }

        return flags;
    }

    /// <summary>
    /// Gets the fields of the player data that hold the story state, loading their list the first time.
    /// </summary>
    internal static FieldInfo[] GetStoryFields() {
        if (_storyFields != null) {
            return _storyFields;
        }

        var fields = new List<FieldInfo>();
        var storyFlags = FileUtil.LoadObjectFromEmbeddedJson<CoopStoryFlags>(StoryFlagsFilePath);
        if (storyFlags == null) {
            Logger.Warn("Could not load the story flags for two-player saves");
        } else {
            AddStoryFields(fields, storyFlags.Bools, type => type == typeof(bool));
            AddStoryFields(fields, storyFlags.Ints, type => type == typeof(int));
            AddStoryFields(fields, storyFlags.Floats, type => type == typeof(float));
            AddStoryFields(fields, storyFlags.Strings, type => type == typeof(string));
            AddStoryFields(fields, storyFlags.Enums, type => type.IsEnum);
            StoryRecordNames.Clear();
            StoryRecordNames.UnionWith(storyFlags.Records);
        }

        _storyFields = fields.ToArray();
        StoryFieldIndices.Clear();
        for (var i = 0; i < _storyFields.Length; i++) {
            StoryFieldIndices[_storyFields[i].Name] = i;
        }

        return _storyFields;
    }

    /// <summary>
    /// Adds the fields of the player data with the given names and a fitting type to the story fields.
    /// </summary>
    private static void AddStoryFields(List<FieldInfo> fields, List<string> names, Func<Type, bool> isType) {
        foreach (var name in names) {
            var field = GetPlayerDataField(name);
            if (field == null || !isType(field.FieldType) || BossRoomCoop.IsHeroStateName(name)) {
                Logger.Warn($"The story flag '{name}' of two-player saves isn't a field of the player data that can sync");
                continue;
            }

            fields.Add(field);
        }
    }

    /// <summary>
    /// The scenes of the game, by whose place in this list a story field that names one syncs: 0 for none.
    /// </summary>
    private static List<string> StoryScenes => _storyScenes ??=
        ["", ..SceneTeleportMap.GetTeleportMap().Keys.OrderBy(name => name, StringComparer.Ordinal)];

    /// <inheritdoc cref="StoryScenes"/>
    private static List<string>? _storyScenes;

    /// <summary>
    /// Reads a story field as a number: 1 or 0 for booleans, the number of an enum value, and that of a scene.
    /// </summary>
    internal static int ReadStoryValue(FieldInfo field, PlayerData playerData) {
        return field.GetValue(playerData) switch {
            bool flag => flag ? 1 : 0,
            int number => number,
            float number => (int) number,
            string scene => StoryScenes.IndexOf(scene),
            Enum value => Convert.ToInt32(value),
            _ => 0
        };
    }
}
