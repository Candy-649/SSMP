using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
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
    /// The types of creature whose entry says that they fight the room's creatures beside the players (see
    /// <see cref="EntityRegistryEntry.FightsCreatures"/>).
    /// </summary>
    private static readonly HashSet<EntityType> FighterTypes = [];

    /// <summary>
    /// The types of creature whose entry says that they come out in every game where they are out in another (see
    /// <see cref="EntityRegistryEntry.ComesOutAsThere"/>), with those that fight the room's creatures.
    /// </summary>
    private static readonly HashSet<EntityType> ComingOutTypes = [];

    /// <summary>
    /// For each type of creature whose entry names one, the object above it that its state machines move (see
    /// <see cref="EntityRegistryEntry.CarriedBy"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, string> Carriers = new();

    /// <summary>
    /// For each type of creature whose entry names any, the FSMs that each game runs by itself (see
    /// <see cref="EntityRegistryEntry.EachGameFsms"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, HashSet<string>> EachGameFsms = new();

    /// <summary>
    /// Every event that an entry names as one by which a part of its creature tells it that it grabbed the player (see
    /// <see cref="EntityRegistryEntry.GrabEvents"/>), by which an event that none names is told at once.
    /// </summary>
    private static readonly HashSet<string> AnyGrabEvents = new(StringComparer.Ordinal);

    /// <summary>
    /// Every event that an entry names as one with which its creature catches whoever touches what it watches (see
    /// <see cref="EntityRegistryEntry.CatchEvents"/>), by which an event that none names is told at once.
    /// </summary>
    private static readonly HashSet<string> AnyCatchEvents = new(StringComparer.Ordinal);

    /// <summary>
    /// For each type of creature whose entry names any, the FSMs that each game runs by itself from a state on, with
    /// that state (see <see cref="EntityRegistryEntry.EachGameFrom"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, string>> EachGameFrom = new();

    /// <summary>
    /// For each type of creature whose entry names any, the states of its FSMs where each player has a try of their
    /// own, by FSM and then by state, with the event of a success (see <see cref="EntityRegistryEntry.Tries"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, Dictionary<string, string>>> Tries = new();

    /// <summary>
    /// For each type of creature whose entry names any, the events that a part of it struck by a player tells it, each
    /// with the event that frees the player it holds then (see <see cref="EntityRegistryEntry.StruckFree"/>).
    /// </summary>
    private static readonly Dictionary<EntityType, Dictionary<string, string>> StruckFree = new();

    static EntityRegistry() {
        var loadedEntries = FileUtil.LoadObjectFromEmbeddedJson<List<EntityRegistryEntry>>(EntityRegistryFilePath)
                            ?? throw new InvalidDataException("Could not deserialize entries from embedded JSON.");

        Entries = GetValidEntries(loadedEntries);
    }

    /// <summary>
    /// Whether a creature of the given type fights the room's creatures beside the players (see
    /// <see cref="EntityRegistryEntry.FightsCreatures"/>).
    /// </summary>
    public static bool FightsCreatures(EntityType type) => FighterTypes.Contains(type);

    /// <summary>
    /// Whether a creature of the given type comes out in every game where it is out in another (see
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
    /// Whether an FSM of a creature of the given type is one that each game runs by itself (see
    /// <see cref="EntityRegistryEntry.EachGameFsms"/>).
    /// </summary>
    public static bool IsEachGameFsm(EntityType type, string fsmName) {
        return EachGameFsms.TryGetValue(type, out var names) && names.Contains(fsmName);
    }

    /// <summary>
    /// Whether an event is one that the entry of any kind names as one by which a part of its creature tells it that it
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
    /// Whether an event is one by which the given creature is told that the player it grabbed is let go of, as the
    /// entry of its kind names it (see <see cref="EntityRegistryEntry.GrabEnds"/>).
    /// </summary>
    public static bool IsGrabEndOf(GameObject creature, string eventName) {
        return TryGetEntry(creature, out var entry) && entry.GrabEnds?.Contains(eventName) == true;
    }

    /// <summary>
    /// Whether an event is one that the entry of any kind names as one with which its creature catches whoever touches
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
    /// Gets the state from which each game runs an FSM of a creature of the given type by itself, if it does (see
    /// <see cref="EntityRegistryEntry.EachGameFrom"/>).
    /// </summary>
    public static bool TryGetEachGameFrom(EntityType type, string fsmName, [NotNullWhen(true)] out string? stateName) {
        stateName = null;
        return EachGameFrom.TryGetValue(type, out var states) && states.TryGetValue(fsmName, out stateName);
    }

    /// <summary>
    /// Gets the states of an FSM of a creature of the given type where each player has a try of their own, with the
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
    /// The event that frees the player whom a creature of the given type holds, as another player strikes a part of it
    /// that tells it the given event, or null (see <see cref="EntityRegistryEntry.StruckFree"/>).
    /// </summary>
    public static string? StruckFreeBy(EntityType type, string eventName) {
        return StruckFree.TryGetValue(type, out var events) && events.TryGetValue(eventName, out var freeing)
            ? freeing
            : null;
    }

    /// <summary>
    /// Filters out entries whose <see cref="EntityRegistryEntry.TypeName"/> has no mapping in
    /// <see cref="EntityType"/>.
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

            validEntries.Add(entry);
        }

        return validEntries;
    }

    /// <summary>
    /// Finds the best-matching entry for <paramref name="gameObject"/>: an object of the room or a prefab. Matching
    /// prefers the entry with the longest <see cref="EntityRegistryEntry.BaseObjectName"/> that is a substring of the
    /// object's name, optionally filtered by FSM and parent name.
    ///
    /// An object whose name has more words than the entry's, and that has no health of its own or above it, is
    /// something named after the creature rather than the creature: a boss's strands, a fight's floor bumps, a trap
    /// named after what it catches, a crowd or a dig effect. It is not that entry's, and runs in each game as the
    /// room's own (D95, USER 11-08 "可以都改"). An entry whose creature has no health by nature keeps such names
    /// (<see cref="EntityRegistryEntry.WithoutHealth"/>), and so does a name an entry keeps
    /// (<see cref="EntityRegistryEntry.KeptNames"/>). A part under a creature has the creature's health above it, and
    /// stays.
    /// </summary>
    /// <param name="gameObject">The game object to find an entry for.</param>
    /// <param name="foundEntry">The matched entry, or <c>null</c> if none matched.</param>
    /// <returns><c>true</c> if a matching entry was found.</returns>
    public static bool TryGetEntry(GameObject gameObject, [NotNullWhen(true)] out EntityRegistryEntry? foundEntry) {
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

        foreach (var entry in Entries) {
            if (!name.Contains(entry.BaseObjectName)) {
                continue;
            }

            if (!entry.WithoutHealth && HasMoreWords(name, entry.BaseObjectName) && !entry.KeepsName(name) &&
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
/// A single entry in the entity registry, describing how to identify a creature and what is its own about it.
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
    /// Whether the creature is a part of the room rather than something to fight, with no health of its own, which
    /// each game runs by itself, with nothing told of it: what it does follows from what each game knows of every
    /// player (see GamePatcher.ReadPlayerOf), its rolls go by the room's visit (see
    /// OwnCreatures.RoomRollName), and the hurt that it does is each game's own (USER 11-30 "触须最好本地化了，各自游戏判断
    /// 所有玩家的位置就行了，这个触须和怪完全不一样，它更像场景物体，也没有血条"). So are the needles, rocks, boulders and
    /// stalactites that a machine of the room picks at random and lets out, which every game lets out by its own
    /// machine, with the rolls of what it tells alike, under a name made from its tell (see ToldParts): the one that
    /// the machine of one game picks may be another of the same look in another, as they come back at other moments.
    /// Taken as creatures, each game played the other's pick too (11-29), or held its own for the scene host's step,
    /// which then came from where its machine had last put another (USER 12-02 "你不觉得就算挑错了，交给游戏自己拿针释放针也是更好的吗",
    /// "是居然没有核对这一招已经掉过了的问题").
    /// </summary>
    [JsonProperty("each_game_alone")]
    public bool EachGameAlone { get; set; }

    /// <summary>
    /// Whether the creature fights the room's creatures beside the players, as the allies of some fights do: which
    /// creature it goes for, and what it does by where that creature is, are the scene host's game's, as what a
    /// creature does by where a player is (see CoopSave.OwnFighters; USER 11-27 "这么定行").
    /// </summary>
    [JsonProperty("fights_creatures")]
    public bool FightsCreatures { get; set; }

    /// <summary>
    /// Whether the creature comes out in every game where it is out in another, as one that fights the room's
    /// creatures does (see CoopSave.OwnFighters): what lets it out reads each player's own save or waits for each
    /// player's own touch, like the cage of the flea that fights the players once they break it, which every game
    /// breaks as the hits of both players count in each, but which a member who comes in after it broke still has
    /// whole, their flag of having let it out unset: its flea would fight the others where that member could not see
    /// it (11-27 research, USER "不对啊，现在笼子是一起破的吧").
    /// </summary>
    [JsonProperty("comes_out_as_there")]
    public bool ComesOutAsThere { get; set; }

    /// <summary>
    /// Names of objects without health, named after the creature with more words, that are still taken for it, each
    /// found to need it: a crowd whose members follow the scene host's, the blasts that are twins by key, the roosting
    /// gnat whose leaving sets off an ambush, the inert ball, the bat flock, and the giant driller's mourning, which has
    /// an entry of its own (see EntityRegistry.TryGetEntry). Null for none.
    /// </summary>
    [JsonProperty("kept_names")]
    public List<string>? KeptNames { get; set; }

    /// <summary>
    /// Required parent name substring, or null if the parent is not part of the match criteria.
    /// </summary>
    [JsonProperty("parent_name")]
    public string? ParentName { get; set; }

    /// <summary>
    /// The name of the object above the creature that its state machines move through the room, whose place, turn and
    /// speed are the creature's, or null where they move the creature itself: the health and the state machines of one
    /// boss are on its head, which hangs on the body that they move. Put where the scene host's head was, the head
    /// would come off the body.
    /// </summary>
    [JsonProperty("carried_by")]
    public string? CarriedBy { get; set; }

    /// <summary>
    /// Events with which an FSM of the creature catches the player who touches what the FSM itself watches for them,
    /// and carries them off, like the cage that a creature drops on the player to take them away: a catch of the
    /// player of the game that it happens in, which that game leads (see CoopSave.OwnCatches). Only events under
    /// names that the game's own catches and grabs do not have (Catches.CatchEvents, CoopSave.GrabEvents), which
    /// are known for every kind.
    /// </summary>
    [JsonProperty("catch_events")]
    public List<string>? CatchEvents { get; set; }

    /// <summary>
    /// Events by which a part of the creature tells it that it grabbed the player, under names that other creatures
    /// give to other things: the ghost of the maze that charges at the player and drains their silk is told GRAB by the
    /// part of its charge that grabbed them, the name of a move of the large fly of the prison. Its grab goes as the
    /// grabs of the game's own names do (CoopSave.OwnCatches): the game of the player grabbed leads it, and the
    /// creature grabs whoever it touches.
    /// </summary>
    [JsonProperty("grab_events")]
    public List<string>? GrabEvents { get; set; }

    /// <summary>
    /// Events by which a machine of the room that plays the scene of a grab on the player held tells the creature that
    /// it lets them go, for which the creature waits: the boss that takes a player off the screen stands aside until
    /// then. The scene plays in the game of the player held alone, so that the wait is of the grab, which that game
    /// leads to its end, and the creature goes on as at that word once the player has left the room
    /// (CoopSave.OwnCatches, CoopSave.OwnLedMoves).
    /// </summary>
    [JsonProperty("grab_ends")]
    public List<string>? GrabEnds { get; set; }

    /// <summary>
    /// Events that a part of the creature tells it as a player strikes the part, each with the event that frees the
    /// player the creature holds then, which its FSM takes wherever it holds a player and lets them go on a hurt of
    /// theirs: the tendril of a vine pulling one player up lets go of them as the other strikes it (USER 11-14 "加",
    /// asked whether a strike should free the one it holds). The player held does not free themselves; in the game
    /// itself nobody else is there to strike it (CoopSave.OwnStruckFree).
    /// </summary>
    [JsonProperty("struck_free")]
    public Dictionary<string, string>? StruckFree { get; set; }

    /// <summary>
    /// FSMs of the creature that each game runs by itself, with none of their steps told and none taken.
    /// Some only show the hits the creature takes, like the shaking and the sparks of a nest, which is what the
    /// components of most creatures do: each game shows the hits of its own player as they land, and those of the
    /// other players as their games send them.
    /// And some watch for the player to grab, like the grab box of a creature that pounces on the player whole and
    /// carries them off (Detect Grab): each game's notices its own player, who is grabbed at once rather than a round
    /// trip later, and the game of the player it caught leads what the creature does with them (CoopSave.OwnCatches).
    /// And some listen for a sign that only the player's own game gives - the harpoon thrown, a taunt, a bind - and
    /// tell the creature what to make of it from where that player is: to leap out of the harpoon's way, to turn on the
    /// one who taunted it, an ally to get up when the player binds beside it (see PlayerSigns).
    /// And some keep the nail off the creature by where the player stands, like the guard of the keeper of the roaches
    /// against blows from below: each game's keeps off the blows of its own player, at whom it looks rather than at the
    /// player the creature goes after (GamePatcher.LooksAtOwnPlayer).
    /// And one pulls in what comes into its reach, the players' bombs among it, as the shaman of the swamp sucks: each
    /// game's pulls what that game has there. Taken by the scene host's steps, it waited here in its pull for a minute,
    /// as something came into its reach in the user's game that did not in Luminary's, and pulled in nothing more (the
    /// user's log of 11-29, 20:22:21.267), and the scene host's told each of its pulls, one a frame.
    /// </summary>
    [JsonProperty("each_game_fsms")]
    public List<string>? EachGameFsms { get; set; }

    /// <summary>
    /// FSMs of the creature that each game runs by itself from a state on, by name, with that state: the end of a boss
    /// that the game plays for one player. The player is taken to the boss and binds it with their own button, gets
    /// what it gives and is sent into the memory it keeps; or hears its last words and is sent out of the memory it was
    /// fought in. Each game runs the FSM by itself from the moment it goes into that state, telling and taking no step
    /// of it until the room is left (OwnCreatures.BeginsEachGamePart).
    /// </summary>
    [JsonProperty("each_game_from")]
    public Dictionary<string, string>? EachGameFrom { get; set; }

    /// <summary>
    /// States of FSMs of the creature where each player has a try of their own at what the moment asks of them, by FSM
    /// name and then by state, with the event by which a success takes the FSM out of the state: the parry at the
    /// prompt in the last clash with the boss of the organ, which each game plays with its own player's character. One
    /// success, in any game, is everyone's, and any other way out of the state waits until every player in the room
    /// missed (CoopSave.OwnTries).
    /// </summary>
    [JsonProperty("tries")]
    public Dictionary<string, Dictionary<string, string>>? Tries { get; set; }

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
