using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using SSMP.Game.Client.Entity.Component;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Loads and provides read-only access to entity registry data at startup.
/// Matches game objects to their registered <see cref="EntityRegistryEntry"/> by name, FSM, and parent.
/// Thread-safe for concurrent reads after initialization.
/// </summary>
internal static class EntityRegistry {
    /// <summary>
    /// The file path of the embedded resource file for the entity registry.
    /// </summary>
    private const string EntityRegistryFilePath = "SSMP.Resource.entity-registry.json";

    /// <summary>
    /// List of all entity registry entries that are loaded from the embedded file.
    /// Read-only after static constructor completes. Concurrent reads are safe.
    /// </summary>
    private static readonly List<EntityRegistryEntry> Entries;

    /// <summary>
    /// The types of entity whose entry says that the local player's strikes and touches are played at once on the copy
    /// (see <see cref="EntityRegistryEntry.LocalFirst"/>).
    /// </summary>
    private static readonly HashSet<EntityType> LocalFirstTypes = [];

    /// <summary>
    /// The types of entity whose entry says that they fight the room's creatures beside the players (see
    /// <see cref="EntityRegistryEntry.FightsCreatures"/>).
    /// </summary>
    private static readonly HashSet<EntityType> FighterTypes = [];

    /// <summary>
    /// The types of entity whose entry says that they come out in every game where they are out in another (see
    /// <see cref="EntityRegistryEntry.ComesOutAsThere"/>), with those that fight the room's creatures.
    /// </summary>
    private static readonly HashSet<EntityType> ComingOutTypes = [];

    /// <summary>
    /// For each type of creature whose entry names one, the object above it that its state machines move (see
    /// <see cref="EntityRegistryEntry.CarriedBy"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, string> Carriers = new();

    /// <summary>
    /// For each type of entity whose entry names any, the FSMs that each game runs by itself (see
    /// <see cref="EntityRegistryEntry.EachGameFsms"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, HashSet<string>> EachGameFsms = new();

    /// <summary>
    /// For each type of entity whose entry names any, the FSMs that each game runs by itself for the hits of its own
    /// player only (see <see cref="EntityRegistryEntry.HitterGameFsms"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, HashSet<string>> HitterGameFsms = new();

    /// <summary>
    /// Every event that an entry names as one by which a part of its entity tells it that it grabbed the player (see
    /// <see cref="EntityRegistryEntry.GrabEvents"/>), by which an event that none names is told at once.
    /// </summary>
    private static readonly HashSet<string> AnyGrabEvents = new(StringComparer.Ordinal);

    /// <summary>
    /// Every event that an entry names as one with which its entity catches whoever touches what it watches (see
    /// <see cref="EntityRegistryEntry.CatchEvents"/>), by which an event that none names is told at once.
    /// </summary>
    private static readonly HashSet<string> AnyCatchEvents = new(StringComparer.Ordinal);

    /// <summary>
    /// For each type of entity whose entry names any, the FSMs that each game runs by itself from a state on, with that
    /// state (see <see cref="EntityRegistryEntry.EachGameFrom"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, string>> EachGameFrom = new();

    /// <summary>
    /// For each type of entity whose entry names any, the states of its FSMs where each player has a try of their own,
    /// by FSM and then by state, with the event of a success (see <see cref="EntityRegistryEntry.Tries"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, Dictionary<string, string>>> Tries = new();

    /// <summary>
    /// For each type of entity whose entry names any, the moves that the copy plays by itself, by FSM and then by the
    /// state each starts in, with every state of it, that one too (see <see cref="EntityRegistryEntry.RunsHere"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, Dictionary<string, HashSet<string>>>> RunsHere =
        new();

    /// <summary>
    /// For each type of entity whose entry names any, the events that a part of it struck by a player tells it, each
    /// with the event that frees the player it holds then (see <see cref="EntityRegistryEntry.StruckFree"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, string>> StruckFree = new();

    static EntityRegistry() {
        var loadedEntries = FileUtil.LoadObjectFromEmbeddedJson<List<EntityRegistryEntry>>(EntityRegistryFilePath)
                            ?? throw new InvalidDataException("Could not deserialize entries from embedded JSON.");

        Entries = GetValidEntries(loadedEntries);
    }

    /// <summary>
    /// Whether the local player's strikes and touches on the copy of an entity of the given type are played there at
    /// once by the copy's own FSMs (see <see cref="EntityRegistryEntry.LocalFirst"/>).
    /// </summary>
    public static bool IsLocalFirst(EntityType type) => LocalFirstTypes.Contains(type);

    /// <summary>
    /// Whether an entity of the given type fights the room's creatures beside the players (see
    /// <see cref="EntityRegistryEntry.FightsCreatures"/>).
    /// </summary>
    public static bool FightsCreatures(EntityType type) => FighterTypes.Contains(type);

    /// <summary>
    /// Whether an entity of the given type comes out in every game where it is out in another (see
    /// <see cref="EntityRegistryEntry.ComesOutAsThere"/>).
    /// </summary>
    public static bool ComesOutAsThere(EntityType type) => ComingOutTypes.Contains(type);

    /// <summary>
    /// The name of the object above a creature of the given type that its state machines move, if its entry names one
    /// (see <see cref="EntityRegistryEntry.CarriedBy"/>).
    /// </summary>
    public static bool TryGetCarrier(EntityType type, [NotNullWhen(true)] out string? carrier) {
        return Carriers.TryGetValue(type, out carrier);
    }

    /// <summary>
    /// Whether an FSM of an entity of the given type is one that each game runs by itself (see
    /// <see cref="EntityRegistryEntry.EachGameFsms"/>).
    /// </summary>
    public static bool IsEachGameFsm(EntityType type, string fsmName) {
        return EachGameFsms.TryGetValue(type, out var names) && names.Contains(fsmName);
    }

    /// <summary>
    /// Whether an FSM of an entity of the given type is one that each game runs by itself for the hits of its own player
    /// only (see <see cref="EntityRegistryEntry.HitterGameFsms"/>).
    /// </summary>
    public static bool IsHitterGameFsm(EntityType type, string fsmName) {
        return HitterGameFsms.TryGetValue(type, out var names) && names.Contains(fsmName);
    }

    /// <summary>
    /// Whether an FSM of an entity of the given type is run by each game by itself, whichever of the two kinds it is:
    /// none of what it does is sent, and the copy of a scene client runs it too.
    /// </summary>
    public static bool IsRunByEachGame(EntityType type, string fsmName) {
        return IsEachGameFsm(type, fsmName) || IsHitterGameFsm(type, fsmName);
    }

    /// <summary>
    /// Whether an event is one that the entry of any kind names as one by which a part of its entity tells it that it
    /// grabbed the player (see <see cref="EntityRegistryEntry.GrabEvents"/>).
    /// </summary>
    public static bool IsAnyGrabEvent(string eventName) => AnyGrabEvents.Contains(eventName);

    /// <summary>
    /// Whether an event is one by which a part of the given creature tells it that it grabbed the player, as the entry
    /// of its kind names it (see <see cref="EntityRegistryEntry.GrabEvents"/>).
    /// </summary>
    public static bool IsGrabEventOf(GameObject creature, string eventName) {
        return TryGetEntry(creature, out var entry) && entry.GrabEvents?.Contains(eventName) == true;
    }

    /// <summary>
    /// Whether an event is one that the entry of any kind names as one with which its entity catches whoever touches
    /// what it watches (see <see cref="EntityRegistryEntry.CatchEvents"/>).
    /// </summary>
    public static bool IsAnyCatchEvent(string eventName) => AnyCatchEvents.Contains(eventName);

    /// <summary>
    /// Whether an event is one with which the given creature catches whoever touches what it watches, as the entry of
    /// its kind names it (see <see cref="EntityRegistryEntry.CatchEvents"/>).
    /// </summary>
    public static bool IsCatchEventOf(GameObject creature, string eventName) {
        return TryGetEntry(creature, out var entry) && entry.CatchEvents?.Contains(eventName) == true;
    }

    /// <summary>
    /// Gets the state from which each game runs an FSM of an entity of the given type by itself, if it does (see
    /// <see cref="EntityRegistryEntry.EachGameFrom"/>).
    /// </summary>
    public static bool TryGetEachGameFrom(EntityType type, string fsmName, [NotNullWhen(true)] out string? stateName) {
        stateName = null;
        return EachGameFrom.TryGetValue(type, out var states) && states.TryGetValue(fsmName, out stateName);
    }

    /// <summary>
    /// Gets the states of an FSM of an entity of the given type where each player has a try of their own, with the
    /// event of a success out of each, if it has any (see <see cref="EntityRegistryEntry.Tries"/>).
    /// </summary>
    public static bool TryGetTries(
        EntityType type,
        string fsmName,
        [NotNullWhen(true)] out Dictionary<string, string>? states
    ) {
        states = null;
        return Tries.TryGetValue(type, out var machines) && machines.TryGetValue(fsmName, out states);
    }

    /// <summary>
    /// Gets the states of a move that the copy of an entity of the given type plays by itself, if the state of the FSM
    /// of the given name starts one, that state among them (see <see cref="EntityRegistryEntry.RunsHere"/>).
    /// </summary>
    public static bool TryGetRunHere(
        EntityType type,
        string fsmName,
        string stateName,
        [NotNullWhen(true)] out HashSet<string>? states
    ) {
        states = null;
        return RunsHere.TryGetValue(type, out var fsms) && fsms.TryGetValue(fsmName, out var moves) &&
               moves.TryGetValue(stateName, out states);
    }

    /// <summary>
    /// Gets the moves that the copy of an entity of the given type plays by itself in the FSM of the given name, by the
    /// state each starts in, with every state of it, that one too (see <see cref="EntityRegistryEntry.RunsHere"/>).
    /// </summary>
    public static bool TryGetRunsHere(
        EntityType type,
        string fsmName,
        [NotNullWhen(true)] out Dictionary<string, HashSet<string>>? moves
    ) {
        moves = null;
        return RunsHere.TryGetValue(type, out var fsms) && fsms.TryGetValue(fsmName, out moves);
    }

    /// <summary>
    /// The event that frees the player whom an entity of the given type holds, as another player strikes a part of it
    /// that tells it the given event, or null (see <see cref="EntityRegistryEntry.StruckFree"/>).
    /// </summary>
    public static string? StruckFreeBy(EntityType type, string eventName) {
        return StruckFree.TryGetValue(type, out var events) && events.TryGetValue(eventName, out var freeing)
            ? freeing
            : null;
    }

    /// <summary>
    /// Filters out entries whose <see cref="EntityRegistryEntry.TypeName"/> has no mapping in
    /// <see cref="EntityType"/>, and recursively validates children.
    /// </summary>
    /// <param name="entries">The raw loaded entries.</param>
    /// <returns>A validated list of entries.</returns>
    private static List<EntityRegistryEntry> GetValidEntries(IEnumerable<EntityRegistryEntry> entries) {
        var validEntries = new List<EntityRegistryEntry>();

        foreach (var entry in entries) {
            if (!entry.HasValidType) {
                Logger.Warn(
                    $"Ignoring entity registry entry '{entry.BaseObjectName}' with unmapped type '{entry.TypeName}'"
                );
                continue;
            }

            if (entry.Children != null) {
                entry.Children = GetValidEntries(entry.Children);
            }

            if (entry.LocalFirst) {
                LocalFirstTypes.Add(entry.Type);
            }

            if (entry.FightsCreatures) {
                FighterTypes.Add(entry.Type);
            }

            if (entry.FightsCreatures || entry.ComesOutAsThere) {
                ComingOutTypes.Add(entry.Type);
            }

            if (entry.CarriedBy != null) {
                Carriers[entry.Type] = entry.CarriedBy;
            }

            if (entry.EachGameFsms is { Count: > 0 } eachGameFsms) {
                if (!EachGameFsms.TryGetValue(entry.Type, out var names)) {
                    EachGameFsms[entry.Type] = names = new HashSet<string>(StringComparer.Ordinal);
                }

                names.UnionWith(eachGameFsms);
            }

            if (entry.HitterGameFsms is { Count: > 0 } hitterGameFsms) {
                if (!HitterGameFsms.TryGetValue(entry.Type, out var names)) {
                    HitterGameFsms[entry.Type] = names = new HashSet<string>(StringComparer.Ordinal);
                }

                names.UnionWith(hitterGameFsms);
            }

            if (entry.GrabEvents != null) {
                AnyGrabEvents.UnionWith(entry.GrabEvents);
            }

            if (entry.CatchEvents != null) {
                AnyCatchEvents.UnionWith(entry.CatchEvents);
            }

            if (entry.EachGameFrom is { Count: > 0 } eachGameFrom) {
                EachGameFrom[entry.Type] = new Dictionary<string, string>(eachGameFrom, StringComparer.Ordinal);
            }

            if (entry.Tries is { Count: > 0 } tries) {
                Tries[entry.Type] = tries.ToDictionary(
                    machine => machine.Key,
                    machine => new Dictionary<string, string>(machine.Value, StringComparer.Ordinal),
                    StringComparer.Ordinal
                );
            }

            if (entry.StruckFree is { Count: > 0 } struckFree) {
                StruckFree[entry.Type] = new Dictionary<string, string>(struckFree, StringComparer.Ordinal);
            }

            if (entry.RunsHere is { Count: > 0 } runsHere) {
                if (!RunsHere.TryGetValue(entry.Type, out var fsms)) {
                    RunsHere[entry.Type] = fsms =
                        new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
                }

                foreach (var fsm in runsHere) {
                    if (!fsms.TryGetValue(fsm.Key, out var moves)) {
                        fsms[fsm.Key] = moves = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    }

                    foreach (var move in fsm.Value) {
                        moves[move.Key] = new HashSet<string>(move.Value, StringComparer.Ordinal) { move.Key };
                    }
                }
            }

            validEntries.Add(entry);
        }

        return validEntries;
    }

    /// <summary>
    /// Finds the best-matching entry for <paramref name="gameObject"/> within the top-level registry.
    /// Matching prefers the entry with the longest <see cref="EntityRegistryEntry.BaseObjectName"/>
    /// that is a substring of the object's name, optionally filtered by FSM and parent name.
    ///
    /// An object whose name has more words than the entry's, and that has no health of its own or above it, is
    /// something named after the creature rather than the creature: a boss's strands, a fight's floor bumps, a trap
    /// named after what it catches, a crowd or a dig effect. It is not that entry's, and runs in each game as the
    /// room's own (D95, USER 11-08 "可以都改"): the strands of one boss, copied from the scene host's, were drawn at
    /// the wrong slant on a pattern flipped on one axis, and only the scene host's player could be caught by them. An
    /// entry whose creature has no health by nature keeps such names (<see cref="EntityRegistryEntry.WithoutHealth"/>),
    /// and so does a name an entry keeps (<see cref="EntityRegistryEntry.KeptNames"/>). A part under a creature has
    /// the creature's health above it, and stays.
    /// </summary>
    /// <param name="gameObject">The game object to find an entry for.</param>
    /// <param name="foundEntry">The matched entry, or <c>null</c> if none matched.</param>
    /// <returns><c>true</c> if a matching entry was found.</returns>
    public static bool TryGetEntry(GameObject gameObject, [NotNullWhen(true)] out EntityRegistryEntry? foundEntry) {
        return TryGetEntry(Entries, gameObject, true, out foundEntry);
    }

    /// <summary>
    /// Finds the best-matching entry for <paramref name="gameObject"/> within
    /// <paramref name="entries"/>. Useful for searching within a parent entry's children.
    /// </summary>
    /// <remarks>
    /// Known limitation: entries that share the same <see cref="EntityRegistryEntry.BaseObjectName"/>
    /// and FSM names are ambiguous. The type field is not part of the selection criteria.
    /// Example: GreatConchfly vs RagingConchfly under Coral Conch Driller Giant Solo.
    /// </remarks>
    /// <param name="entries">The set of entries to search.</param>
    /// <param name="gameObject">The game object to find an entry for.</param>
    /// <param name="foundEntry">The matched entry, or <c>null</c> if none matched.</param>
    /// <returns><c>true</c> if a matching entry was found.</returns>
    public static bool TryGetEntry(
        IEnumerable<EntityRegistryEntry> entries,
        GameObject gameObject,
        [NotNullWhen(true)] out EntityRegistryEntry? foundEntry
    ) {
        return TryGetEntry(entries, gameObject, false, out foundEntry);
    }

    /// <summary>
    /// Finds the best-matching entry for an object within the given entries (see the overloads).
    /// </summary>
    /// <param name="entries">The set of entries to search.</param>
    /// <param name="gameObject">The game object to find an entry for.</param>
    /// <param name="ofTheRoom">Whether the entries are the top of the registry, for an object of the room or a
    /// prefab, where a name with more words and no health is not the entry's.</param>
    /// <param name="foundEntry">The matched entry, or <c>null</c> if none matched.</param>
    private static bool TryGetEntry(
        IEnumerable<EntityRegistryEntry> entries,
        GameObject gameObject,
        bool ofTheRoom,
        [NotNullWhen(true)] out EntityRegistryEntry? foundEntry
    ) {
        foundEntry = null;
        var longestBaseName = 0;

        // GetComponents<T>() allocates a new array each call. We defer it until we encounter
        // an entry that actually requires FSM filtering, and then reuse the result for the rest
        // of the loop. This avoids the allocation entirely when no entry uses FSM names.
        PlayMakerFSM[]? fsms = null;

        // The name is asked of the game once rather than for each entry. Each asking goes into the engine and makes a
        // new string, and a room change asked it of every object of the room for every entry; the mod's part of a
        // room change took up to 1.7 s on a slow computer (USER 10-16 "我原版可没有这么长的黑屏时间")
        var name = gameObject.name;

        // Whether the object has health of its own or above it, asked of the game only once a name has more words
        bool? hasHealth = null;

        foreach (var entry in entries) {
            if (!name.Contains(entry.BaseObjectName)) {
                continue;
            }

            if (ofTheRoom && !entry.WithoutHealth && HasMoreWords(name, entry.BaseObjectName) &&
                !entry.KeepsName(name) &&
                !(hasHealth ??= gameObject.GetComponentInParent<HealthManager>(true) != null)) {
                if (SaidNamedAfter.Add(gameObject.GetInstanceID())) {
                    Logger.Info(
                        $"[Registry] '{name}' is named after ({entry.Type}) but has no health of its own or above " +
                        "it, so it is the room's own in each game"
                    );
                }

                continue;
            }

            if (entry.HasFsmFilter) {
                fsms ??= gameObject.GetComponents<PlayMakerFSM>();
                if (!HasMatchingFsm(fsms, entry)) continue;
            }

            if (entry.ParentName != null) {
                var parent = gameObject.transform.parent;
                // No parent means it trivially cannot match the required parent name.
                if (!parent || !parent.gameObject.name.Contains(entry.ParentName)) {
                    continue;
                }
            }

            var nameLength = entry.BaseObjectName.Length;
            if (nameLength <= longestBaseName) {
                continue;
            }

            longestBaseName = nameLength;
            foundEntry = entry;
        }

        // Do not use (longestBaseName == 0) as the "not found" check: an entry with an empty
        // BaseObjectName would always match Contains("") but would never win the length comparison,
        // causing a false negative. foundEntry != null is strictly correct.
        return foundEntry != null;
    }

    /// <summary>
    /// The objects said in the log to be named after a creature without being it, by instance ID, each said once.
    /// </summary>
    private static readonly HashSet<int> SaidNamedAfter = [];

    /// <summary>
    /// Whether the name of an object says more than the base name of an entry: anything but spaces, digits, "(n)" and
    /// "(Clone)" around the first place it holds the base name, which only tell one object of a kind from another.
    /// </summary>
    private static bool HasMoreWords(string name, string baseName) {
        if (name.Length == baseName.Length) {
            return false;
        }

        var at = name.IndexOf(baseName, StringComparison.Ordinal);
        return !IsPlain(name, 0, at) || !IsPlain(name, at + baseName.Length, name.Length);
    }

    /// <summary>
    /// Whether a stretch of a name holds only spaces, digits, "(n)" and "(Clone)".
    /// </summary>
    private static bool IsPlain(string name, int start, int end) {
        const string clone = "(Clone)";

        var at = start;
        while (at < end) {
            var character = name[at];
            if (char.IsWhiteSpace(character) || char.IsDigit(character)) {
                at++;
                continue;
            }

            if (character != '(') {
                return false;
            }

            if (at + clone.Length <= end && string.CompareOrdinal(name, at, clone, 0, clone.Length) == 0) {
                at += clone.Length;
                continue;
            }

            var digits = at + 1;
            while (digits < end && char.IsDigit(name[digits])) {
                digits++;
            }

            if (digits == at + 1 || digits >= end || name[digits] != ')') {
                return false;
            }

            at = digits + 1;
        }

        return true;
    }

    /// <summary>
    /// Returns true if any FSM in <paramref name="fsms"/> matches the entry's FSM name filter.
    /// Avoids LINQ and closure allocations; uses the entry's pre-built hash set for O(1) lookup.
    /// </summary>
    /// <param name="fsms">The FSMs on the game object.</param>
    /// <param name="entry">The registry entry with filter filters.</param>
    /// <returns>True if a match exists, false otherwise.</returns>
    private static bool HasMatchingFsm(PlayMakerFSM[] fsms, EntityRegistryEntry entry) {
        foreach (var fsm in fsms) {
            if (entry.ContainsFsmName(fsm.Fsm.Name)) return true;
        }

        return false;
    }
}

/// <summary>
/// A single entry in the entity registry, describing how to identify and construct an entity.
/// Instances are created by JSON deserialization and treated as read-only after initialization.
/// </summary>
internal class EntityRegistryEntry {
    /// <summary>
    /// The base of the game object name for this entity type.
    /// For example: "Zombie Leaper", which in-game may appear as "Zombie Leaper (Clone) (1)".
    /// Matching uses <see cref="string.Contains(string)"/> against the live object's name.
    /// </summary>
    [JsonProperty("base_object_name")]
    public string BaseObjectName { get; set; } = null!;

    /// <summary>The resolved entity type. Valid only when <see cref="HasValidType"/> is true.</summary>
    [JsonIgnore]
    public EntityType Type { get; private set; }

    /// <summary>The raw type string from the registry file, used for diagnostics and logging.</summary>
    [JsonProperty("type")]
    public string TypeName { get; private set; } = null!;

    /// <summary>
    /// Whether <see cref="TypeName"/> successfully mapped to a known <see cref="EntityType"/>.
    /// Entries where this is false are discarded during loading.
    /// </summary>
    [JsonIgnore]
    public bool HasValidType { get; private set; }

    /// <summary>
    /// FSM names used to disambiguate this entry from others sharing the same
    /// <see cref="BaseObjectName"/>. Null or empty means FSM matching is not required.
    /// </summary>
    [JsonProperty("fsm_names")]
    public List<string>? FsmNames { get; set; }

    /// <summary>
    /// Whether the creature has no health by nature, as the bells and the boulders of some fights have none: an object
    /// of the room named after it with more words is still it (see EntityRegistry.TryGetEntry).
    /// </summary>
    [JsonProperty("without_health")]
    public bool WithoutHealth { get; set; }

    /// <summary>
    /// Whether every game runs the room's own creature of this kind by itself, with no copy made of it, and shares only
    /// what decides it: what it rolls, the hits it takes and the state that the scene host's game has it in (see
    /// OwnCreatures). A trial (USER 11-14, "用游戏本身那只，更像是一种白名单", "先微微试一下").
    /// </summary>
    [JsonProperty("own_in_each_game")]
    public bool OwnInEachGame { get; set; }

    /// <summary>
    /// Whether the creature fights the room's creatures beside the players, as the allies of some fights do, and every
    /// game runs it by itself (see <see cref="OwnInEachGame"/>): which creature it goes for, and what it does by where
    /// that creature is, are the scene host's game's, as what a creature does by where a player is (see
    /// CoopSave.OwnFighters; USER 11-27 "这么定行").
    /// </summary>
    [JsonProperty("fights_creatures")]
    public bool FightsCreatures { get; set; }

    /// <summary>
    /// Whether the creature, which every game runs by itself (see <see cref="OwnInEachGame"/>), comes out in every game
    /// where it is out in another, as one that fights the room's creatures does (see CoopSave.OwnFighters): what lets
    /// it out reads each player's own save or waits for each player's own touch, like the cage of the flea that fights
    /// the players once they break it, which every game breaks as the hits of both players count in each, but which a
    /// member who comes in after it broke still has whole, their flag of having let it out unset: its flea would fight
    /// the others where that member could not see it, where the copy that the scene host's game ran came out in every
    /// game (11-27 research, USER "不对啊，现在笼子是一起破的吧").
    /// </summary>
    [JsonProperty("comes_out_as_there")]
    public bool ComesOutAsThere { get; set; }

    /// <summary>
    /// Names of objects without health, named after the creature with more words, that are still taken for it, each
    /// found to need it: a spawner whose pools grow with the creature's, a crowd whose members follow the scene host's,
    /// a trap that waits for a row of its own (see EntityRegistry.TryGetEntry). Null for none.
    /// </summary>
    [JsonProperty("kept_names")]
    public List<string>? KeptNames { get; set; }

    /// <summary>
    /// Required parent name substring, or null if the parent is not part of the match criteria.
    /// </summary>
    [JsonProperty("parent_name")]
    public string? ParentName { get; set; }

    /// <summary>
    /// The name of the object above the creature, of a kind that every game runs by itself (see
    /// <see cref="OwnInEachGame"/>), that its state machines move through the room, whose place, turn and speed are the
    /// creature's, or null where they move the creature itself: the health and the state machines of one boss are on
    /// its head, which hangs on the body that they move. Put where the scene host's head was, the head would come off
    /// the body.
    /// </summary>
    [JsonProperty("carried_by")]
    public string? CarriedBy { get; set; }

    /// <summary>
    /// Additional component types to initialize when this entity is created.
    /// </summary>
    [JsonProperty("components")]
    public EntityComponentType[]? ComponentTypes { get; set; }

    /// <summary>
    /// Alert range name fragments that identify ranges which may validate an existing approved target,
    /// but must not acquire or switch to a new target.
    /// </summary>
    [JsonProperty("non_acquiring_ranges")]
    public List<string>? NonAcquiringRanges { get; set; }

    /// <summary>
    /// Events that the FSMs of the entity send themselves when the player touches it, like a rock that bursts on the
    /// player it hits. The copy on a scene client runs none of its FSMs and so never notices its own player: with
    /// these listed, it plays what the event leads to at once and has the scene host send the event to the entity
    /// (see <see cref="Entity.ListenForTouches"/>).
    /// </summary>
    [JsonProperty("touch_events")]
    public List<string>? TouchEvents { get; set; }

    /// <summary>
    /// Events with which an FSM of the entity catches the player who touches what the FSM itself watches for them,
    /// and carries them off, like the cage that a creature drops on the player to take them away. The copy on a scene
    /// client runs none of its FSMs and never caught its own player: with these listed, the local player touching
    /// what the copy's FSM watches in the state the scene host says it is in is a catch that their game leads, and
    /// the scene host takes it from that state even when its creature has gone on since (see
    /// <see cref="Entity.ListenForCatches"/>).
    /// </summary>
    [JsonProperty("catch_events")]
    public List<string>? CatchEvents { get; set; }

    /// <summary>
    /// Events by which a part of the entity, of a kind that every game runs by itself (see
    /// <see cref="OwnInEachGame"/>), tells it that it grabbed the player, under names that other creatures give to
    /// other things: the ghost of the maze that charges at the player and drains their silk is told GRAB by the part
    /// of its charge that grabbed them, the name of a move of the large fly of the prison. Its grab goes as the grabs
    /// of the game's own names do (CoopSave.OwnCatches): the game of the player grabbed leads it, and the creature
    /// grabs whoever it touches.
    /// </summary>
    [JsonProperty("grab_events")]
    public List<string>? GrabEvents { get; set; }

    /// <summary>
    /// Events that a part of the entity tells it as a player strikes the part, each with the event that frees the
    /// player the entity holds then, which its FSM takes wherever it holds a player and lets them go on a hurt of
    /// theirs: the tendril of a vine pulling one player up lets go of them as the other strikes it (USER 11-14 "加",
    /// asked whether a strike should free the one it holds). The player held does not free themselves; in the game
    /// itself nobody else is there to strike it (Entity.StrikeFrees).
    /// </summary>
    [JsonProperty("struck_free")]
    public Dictionary<string, string>? StruckFree { get; set; }

    /// <summary>
    /// Whether what the player of a scene client does to the copy of the entity - a strike that tells its FSM
    /// something, or a touch (see <see cref="TouchEvents"/>) - is played at once in that player's game by the copy's
    /// own FSM, and the scene host plays the same from there (see <see cref="Entity.PlayHere"/>). For something whose
    /// answer to the player is all in how it moves: a juggled flea that flies off, a bell knocked away, a rock that
    /// bursts. What such an FSM does to anything both games share is left to the scene host either way.
    /// </summary>
    [JsonProperty("local_first")]
    public bool LocalFirst { get; set; }

    /// <summary>
    /// FSMs of the entity that each game runs by itself, on the copy of a scene client as well as on the room's own
    /// entity, and none of whose doings is sent.
    /// Some only ever do something to the player who runs into the entity, like the fleas of a game of the festival
    /// that knock the player aside. The player of the other game is not the one who ran into the flea, and the one who
    /// did is knocked aside at once rather than a round trip later - the way the copy of a creature already hurts the
    /// local player. The FSM of the scene host was sent, and its knock was about the scene host's player alone: a scene
    /// client ran through the fleas untouched.
    /// Others only show the hits the entity takes, like the shaking and the sparks of a nest, which is what the
    /// components of most creatures do: each game shows the hits of its own player as they land, and those of the
    /// partner as their game sends them (CoopHits.ApplyHitEffect). Run by the scene host alone, the nest showed only
    /// the blows of the scene host's player, and to the other player striking it felt like striking a thing of the
    /// room rather than a creature.
    /// And some watch for the player to grab, like the grab box of a creature that pounces on the player whole and
    /// carries them off: each game's notices its own player, and the game of the player it caught leads what the
    /// creature does with them (Entity.HearCopyTold). Run by the scene host alone, it never noticed the other player,
    /// and the creature went through them.
    /// And some listen for a sign that only the player's own game gives - the harpoon thrown, a taunt, a bind - and
    /// tell the creature what to make of it from where that player is: to leap out of the harpoon's way, to turn on the
    /// one who taunted it, an ally to get up when the player binds beside it. Each game's hears its own player, and
    /// what it tells the creature plays at once in that game and in the scene host's (Entity.OwnSign). Run by the scene
    /// host alone, it heard only the scene host's player, and the creature never dodged the other player's harpoon.
    /// And some keep the nail off the creature by where the player stands, like the guard of the keeper of the roaches
    /// against blows from below: each game's keeps off the blows of its own player, at whom it looks rather than at the
    /// player the creature goes after (GamePatcher.LooksAtOwnPlayer), and a blow of another player goes as their game
    /// judged it (CoopHits.TakeAsWound). Run by the scene host alone, the guard went up and down by where the player
    /// whom the creature went after stood, and kept off the blows of the other one standing over it.
    /// </summary>
    [JsonProperty("each_game_fsms")]
    public List<string>? EachGameFsms { get; set; }

    /// <summary>
    /// FSMs of the entity that each game runs by itself for the hits of its own player only, like the one that flings
    /// shards at whoever strikes the creature. Each game runs it on the creature it shows - the room's own in the scene
    /// host's game, the copy in a scene client's - and neither hears of the partner's hits, so each player is paid for
    /// their own and the partner's blows pay nothing here. None of what it does is sent, and what it keeps in the save,
    /// like how many shards are left, each save keeps for its own player (Entity.KeepSavesOfTheCopy). Run by the scene
    /// host alone, it flung shards in the scene host's game for the hits of both players, and the other player never
    /// got one.
    /// </summary>
    [JsonProperty("hitter_game_fsms")]
    public List<string>? HitterGameFsms { get; set; }

    /// <summary>
    /// FSMs of the entity that each game runs by itself from a state on, by name, with that state: the end of a boss
    /// that the game plays for one player. The player is taken to the boss and binds it with their own button, gets
    /// what it gives and is sent into the memory it keeps; or hears its last words and is sent out of the memory it was
    /// fought in. The scene host's game plays it for its own player as it always did, and the copy of a scene client
    /// plays it for theirs, from that state, from the moment the scene host says the FSM is in it or any state it leads
    /// to (Entity.RunEachGamePart). Played by the scene host alone, only its player did the binding, and the other
    /// stood by and watched it, or was left in the memory. Of a kind that every game runs by itself (see
    /// <see cref="OwnInEachGame"/>), each game runs the FSM by itself from the moment it goes into that state, telling
    /// and taking no step of it until the room is left (OwnCreatures.BeginsEachGamePart).
    /// </summary>
    [JsonProperty("each_game_from")]
    public Dictionary<string, string>? EachGameFrom { get; set; }

    /// <summary>
    /// States of FSMs of the entity, of a kind that every game runs by itself (see <see cref="OwnInEachGame"/>), where
    /// each player has a try of their own at what the moment asks of them, by FSM name and then by state, with the
    /// event by which a success takes the FSM out of the state: the parry at the prompt in the last clash with the boss
    /// of the organ, which each game plays with its own player's character. One success, in any game, is everyone's,
    /// and any other way out of the state waits until every player in the room missed (CoopSave.OwnTries).
    /// </summary>
    [JsonProperty("tries")]
    public Dictionary<string, Dictionary<string, string>>? Tries { get; set; }

    /// <summary>
    /// Moves of the entity that the copy of a scene client plays by itself, by FSM name and then by the state each
    /// starts in, with the states that follow it in the move: a spin across the room that turns at the walls, a charge
    /// that ends where its time or a wall ends it. Once the scene host says its FSM went into the first state, the
    /// copy's own FSM goes into it too and on through the rest, and the copy moves by its own body as the room's own
    /// creature does; where the scene host's FSM goes out of the move, the copy follows it again (Entity.RunMoveHere).
    /// Followed by its positions alone, the copy shook all through such a move, as the positions came in unevenly
    /// over the relay (USER 10-17 "旋风那个动作轨迹一直在抖", "尽量不要用位置同步了").
    ///
    /// Only for a move that goes the same way from the same start in both games: no dice and nothing about a player
    /// in any of its states, which a move that turns to face the player first starts only after it has turned, so
    /// that the copy faces the way the scene host's creature does. The state it starts in has to last a moment, as
    /// only the latest state of the scene host's FSM is sent, and the move never goes back to it.
    /// </summary>
    [JsonProperty("runs_here")]
    public Dictionary<string, Dictionary<string, List<string>>>? RunsHere { get; set; }

    /// <summary>
    /// Child entries nested under this entry. Populated from the registry file and validated
    /// during startup. Null if no children are defined.
    /// </summary>
    [JsonProperty("children")]
    public List<EntityRegistryEntry>? Children { get; set; }

    /// <summary>
    /// True if this entry requires FSM-based filtering during lookup.
    /// Set during deserialization; safe to read concurrently.
    /// </summary>
    [JsonIgnore]
    internal bool HasFsmFilter { get; private set; }

    /// <summary>
    /// Fast-lookup set compiled from FsmNames for O(1) comparison checks.
    /// </summary>
    private HashSet<string>? _fsmNameSet;

    [OnDeserialized]
    private void OnDeserialized(StreamingContext _) {
        HasValidType = Enum.TryParse(TypeName, ignoreCase: false, out EntityType type);
        Type = type;

        if (FsmNames is not { Count: > 0 }) return;
        _fsmNameSet = new HashSet<string>(FsmNames, StringComparer.Ordinal);
        HasFsmFilter = true;
    }

    /// <summary>
    /// Returns true if <paramref name="fsmName"/> is in this entry's FSM name filter.
    /// Always false when <see cref="HasFsmFilter"/> is false.
    /// </summary>
    internal bool ContainsFsmName(string fsmName) => _fsmNameSet?.Contains(fsmName) ?? false;

    /// <summary>
    /// Whether the name of an object holds one of the names this entry keeps (see <see cref="KeptNames"/>).
    /// </summary>
    internal bool KeepsName(string name) {
        if (KeptNames == null) {
            return false;
        }

        foreach (var kept in KeptNames) {
            if (name.Contains(kept)) {
                return true;
            }
        }

        return false;
    }
}
