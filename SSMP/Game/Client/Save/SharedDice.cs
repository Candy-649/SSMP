using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The dice of the game, carried with something that one player set off, so that the other game throws the same numbers
/// when it does the same thing. The game that set it off decides: a bell that its own player struck.
///
/// What goes with it is the state of <see cref="Random"/> as it was set off, and again as each action of a state machine
/// of the room that rolls started. Everything such an action rolls comes out the same from the same state, however many
/// numbers and of whatever kind. The start of each action is written down, and not only the start of the whole, because
/// the game rolls for other things in between that the two games do not do alike: a sound that was played a moment ago
/// is not played again, and the pitch it would have rolled is not rolled.
///
/// Each roll is written down under the action that made it: its object, state machine, state and place in the state.
/// The other game gives an action the first roll written down under the same action that no action took yet, wherever
/// that is, and lets an action with none roll its own. So a trap that another thing set off does not take the rolls of
/// that thing when it went off over there already by itself, a state machine that goes another way over there does not
/// shift every roll after, and the same actions started in another order there still take their own rolls: a part that
/// one game started in the middle of a state, as it was switched on again, and the other after it, as it was switched
/// on for the first time.
///
/// A shuffle is another thing: its dice don't go into what is done, but into a list that it shuffles as the list
/// stands, and each game came to its list by itself. The same dice put two lists that stood in other orders into other
/// orders, and what a controller picks from such a list in turn came out otherwise in each game for good once one game
/// had shuffled the list once more than the other (the user, 10-13). So what goes with a shuffle is not its dice but
/// the order it came to, thing by thing, each known by where it is in the scene or by its value. The other game puts
/// the same things of its own list in that order and shuffles nothing (the user, 10-13), and goes on from the dice as
/// the shuffle left them, for what is rolled after it in the same moment. A list that doesn't hold the same things over
/// there is shuffled there by itself, with a line in the log.
///
/// It covers only what happens at once, in the same call, and the dice are lent for the one thing and handed back.
///
/// What rolls under a name rolls the same later too, as the creatures and the things that they throw do
/// (<see cref="RollByName"/>), and every other thing of the room, which rolls under its place in the room from its first
/// roll until something else names it (see <see cref="RoomRollName"/>): each roll comes from the name and how many times
/// that action rolled under it before, whatever the frame rate. (One seed for the whole room, rolled on by everything in
/// it, was turned down: each game rolls at its own frame rate and for its own player, so it soon gives other numbers.)
/// What a player sets off goes by the dice that come with it for a thing under its place, as each game may have had it
/// roll more or fewer times (see <see cref="RollInTheMoment"/>). Where one game names a thing for the others, like what
/// was struck, that game rolls a seed for each of the first uses of each of its actions that roll and sends them with
/// the name, which come first (see <see cref="WaitingTables"/>). A machine of the room is given a name for each round
/// that the scene host paces (see CoopSave.PacedMachines). What a creature tells, and what such a part tells in turn, is
/// named after it in every game alike, and rolls from the name alone (see ToldParts).
/// </summary>
internal static partial class SharedDice {
    /// <summary>
    /// Does something that rolls with dice that every game makes alike from the same seed, and hands the game back its
    /// own.
    /// </summary>
    internal static void Rolling(int seed, Action roll) {
        var own = Random.state;
        Random.InitState(seed);
        try {
            roll();
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// Does something that rolls with the dice of a name, which every game makes alike from the same name, and hands the
    /// game back its own.
    /// </summary>
    internal static void Rolling(string name, Action roll) => Rolling(SeedOf(name), roll);

    /// <summary>
    /// The seed of the dice of a name, the same in every game.
    /// </summary>
    internal static int SeedOf(string name) => unchecked((int) StableHash.Of(name));

    /// <summary>
    /// How many numbers the state of <see cref="Random"/> is.
    /// </summary>
    private const int StateSize = 4;

    /// <summary>
    /// How many numbers come before what each record of the dice holds: what it holds, for which action, and how many
    /// numbers.
    /// </summary>
    private const int RecordHeadSize = 3;

    /// <summary>
    /// What a record of the dice holds.
    /// </summary>
    private enum RecordKind {
        /// <summary>
        /// The state of <see cref="Random"/> as an action that rolls started.
        /// </summary>
        Roll = 0,

        /// <summary>
        /// The order that a shuffle put the part of its list in that it goes through: where that part starts in the
        /// list, the state of <see cref="Random"/> after the shuffle, then the number of each thing in it in turn (see
        /// <see cref="KeyOf"/>).
        /// </summary>
        Order = 1,

        /// <summary>
        /// What a check of the player of the game that set the thing off came to (see
        /// <see cref="JudgingActionTypes"/>): 1 for yes and 0 for no.
        /// </summary>
        Judgment = 2
    }

    /// <summary>
    /// The most numbers that go with one thing, which keeps what is sent and what is read within bounds.
    /// </summary>
    private const int MaxNumbers = 2048;

    /// <summary>
    /// The actions of state machines that roll as they start, by name. Each game hooks them to write the dice down, or
    /// to take them from what the partner set off. A creature's search takes those of them that roll or pick within
    /// its state machine (see CoopSave.SearchActionTypes).
    /// </summary>
    internal static readonly string[] RollingActionNames = [
        "RandomFloat", "RandomFloatV2", "RandomFloatEither", "FloatAddRandom", "RandomInt", "RandomBool",
        "RandomBoolPercent", "RandomVector2", "RandomVector3", "Vector2RandomValue", "RandomlyFlipFloat",
        "RandomlyFlipScale", "RandomlyFlipYScale", "SetRandomRotation", "TranslateRandom", "WaitRandom", "RandomWait",
        "SendRandomEvent", "SendRandomEventV2", "SendRandomEventV3", "SendRandomEventV3ActiveBool",
        "SendRandomEventV4", "SendRandomEventFair", "GetRandomChild", "GetRandomObject", "SelectRandomGameObject",
        "SelectRandomGameObjectV2", "SelectRandomGameObjectFair", "GetRandomFromChildList", "SelectRandomString",
        "SelectRandomInt", "SelectRandomFloat", "SelectRandomVector3", "SetBoolValueAtRandomTime",
        "SelectRandomColor", "ArrayGetRandom", "ArrayShuffle", "SpawnRandomObjects", "SpawnRandomObjectsV2",
        "SpawnRandomObjectsVelocity", "SpawnRandomObjectsRadial", "SpawnRandomObjectsRadialV2", "CreateObjectsRandom",
        "SpawnFromPool", "SpawnFromPoolV2", "CreatePoolObjects", "FlingObject", "FlingObjects", "FlingObjectsV2",
        "FlingObjectsFromGlobalPool", "FlingObjectsFromGlobalPoolV2", "FlingObjectsFromGlobalPoolV3",
        "FlingObjectsFromGlobalPoolVel", "AudioPlayerOneShot", "AudioPlayerOneShotSingle", "AudioPlayRandom",
        "AudioPlayRandomSingle", "PlayRandomSound", "PlayRandomAnimation", "Tk2dSpriteSetIdRandom", "WalkLeftRight",
        "WallClingerSetMovementState", "WallClingerMoveInState"
    ];

    /// <summary>
    /// What is being written down, for each thing being set off here that goes to the partner. More than one at once
    /// when one sets off another, like a tink that sets off a trap.
    /// </summary>
    private static readonly List<List<int>> Recordings = [];

    /// <summary>
    /// What is being written down of something that no player set off - a machine of the room going round as the
    /// scene host paces it, a game of the festival that its director runs - which takes no answers of checks of the
    /// player (see <see cref="RecordKind.Judgment"/>): each game's own player meets it.
    /// </summary>
    private static readonly HashSet<List<int>> Unjudged = [];

    /// <summary>
    /// The dice of the thing that the partner set off and this game is doing now, or null.
    /// </summary>
    private static IReadOnlyList<int>? _thrown;

    /// <summary>
    /// The records of <see cref="_thrown"/>: what each holds, for which action, and where in the dice and how many
    /// numbers.
    /// </summary>
    private static (RecordKind Kind, int Action, int Start, int Length)[]? _records;

    /// <summary>
    /// Which of <see cref="_records"/> an action here has taken, so that each is taken once.
    /// </summary>
    private static bool[]? _taken;

    /// <summary>
    /// The objects of the room that roll under a name rather than with the game's own dice, the same in every game,
    /// with how many times each of their actions rolled under it (see <see cref="RollByName"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, NamedRoller> NamedRollers = new();

    /// <summary>
    /// The name of its place in the room that a thing of the room that has no name yet rolls under from then on, the
    /// same in every game, or null for what is not the room's (see CoopSave.RoomVisits); set by the CoopSave.
    /// </summary>
    public static Func<GameObject, string?>? RoomRollName { get; set; }

    /// <summary>
    /// <see cref="RollingActionNames"/> as a set, to look an action up by the name of its kind.
    /// </summary>
    private static readonly HashSet<string> RollingActionSet = new(RollingActionNames, StringComparer.Ordinal);

    /// <summary>
    /// Whether an action rolls as it starts (see <see cref="RollingActionNames"/>).
    /// </summary>
    internal static bool Rolls(FsmStateAction action) {
        return RollingActionSet.Contains(action.GetType().Name);
    }

    /// <summary>
    /// The actions of state machines that check something that only the player of their own game has: the crest they
    /// wear, a tool they have on them. What the partner set off is about the partner, and only their game knows these
    /// of them: a creature that turns on a player who binds, unless they wear a crest that binds another way, judged a
    /// bind of the partner by the crest of the player of the game that runs it (the user, 10-15). So what the check
    /// came to in the game that set the thing off goes with its dice, and the other game takes that rather than ask its
    /// own player, as the player who throws the dice decides what they roll (see <see cref="OnJudge"/>).
    /// </summary>
    private static readonly Type[] JudgingActionTypes = [typeof(CheckIfCrestEquipped), typeof(CheckIfToolEquipped)];

    /// <summary>
    /// The state machines found to have an action that rolls or that aims at a player (see
    /// <see cref="Rolls(PlayMakerFSM)"/> and <see cref="Aims"/>), each with which of the two, kept until the room is
    /// left. Only what was found is kept: the actions of a state machine that hasn't woken yet may not be there to look
    /// at.
    /// </summary>
    private static readonly Dictionary<HutongGames.PlayMaker.Fsm, (bool Rolls, bool Aims)> FoundMachines = new();

    /// <summary>
    /// Gets the hooks on the actions that roll as they start, for the hit replays to put in place.
    /// </summary>
    /// <returns>Each method and what replaces it.</returns>
    public static IEnumerable<(MethodInfo Method, Delegate Detour)> GetHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        foreach (var name in RollingActionNames) {
            var type = GamePatcher.GetFsmActionTypeByName(name);
            var onEnter = type?.GetMethod("OnEnter", flags);
            if (type == null || onEnter == null || onEnter.DeclaringType != type) {
                Logger.Debug($"No action {name} that rolls as it starts, so its dice are not shared");
                continue;
            }

            yield return (onEnter, new Action<Action<FsmStateAction>, FsmStateAction>(OnRollingActionEnter));
        }

        foreach (var buzz in GetBuzzHooks()) {
            yield return buzz;
        }

        foreach (var type in JudgingActionTypes) {
            var isTrue = type.GetMethod("get_IsTrue", flags);
            if (isTrue == null || isTrue.DeclaringType != type) {
                Logger.Debug($"No check of {type.Name} of its own, so what it comes to is not shared");
                continue;
            }

            yield return (isTrue, new Func<Func<FsmStateAction, bool>, FsmStateAction, bool>(OnJudge));
        }
    }

    /// <summary>
    /// Sets off something here that goes to the partner, writing the dice down as it goes.
    /// </summary>
    /// <param name="action">What is set off.</param>
    /// <param name="byPlayer">Whether the local player set it off, so that what it checks of a player goes with the
    /// dice (see <see cref="RecordKind.Judgment"/>).</param>
    /// <returns>The dice, for <see cref="Throw"/> in the partner's game.</returns>
    public static int[] Record(Action action, bool byPlayer = true) {
        var recording = new List<int>(TakeState());
        Recordings.Add(recording);
        if (!byPlayer) {
            Unjudged.Add(recording);
        }

        try {
            action();
        } finally {
            Recordings.Remove(recording);
            Unjudged.Remove(recording);
        }

        return recording.ToArray();
    }

    /// <summary>
    /// Does what the partner set off with the dice their game had as they set it off, and hands this game back its own.
    /// </summary>
    /// <param name="dice">The dice, or null or broken ones for none, which leaves the game to roll its own.</param>
    /// <param name="action">What the partner set off.</param>
    public static void Throw(IReadOnlyList<int>? dice, Action action) {
        if (dice == null || ReadRecords(dice) is not { } records) {
            action();
            return;
        }

        var own = Random.state;
        var (lastThrown, lastRecords, lastTaken) = (_thrown, _records, _taken);
        Random.state = ToState(dice, 0);
        (_thrown, _records, _taken) = (dice, records, new bool[records.Length]);
        try {
            action();
        } finally {
            (_thrown, _records, _taken) = (lastThrown, lastRecords, lastTaken);
            Random.state = own;
        }
    }

    /// <summary>
    /// Whether what a player of another game set off is being played here, with the dice their game had (see
    /// <see cref="Throw"/>): what it does plays out as it did there, and nothing of this game's own should be decided
    /// in the middle of it.
    /// </summary>
    public static bool PlaysAnotherGame => _thrown != null;

    /// <summary>
    /// Reads the records of dice: after the state as the thing was set off, each record says what it holds, for which
    /// action and how many numbers, and then holds them.
    /// </summary>
    /// <returns>The records, or null for broken dice.</returns>
    private static (RecordKind Kind, int Action, int Start, int Length)[]? ReadRecords(IReadOnlyList<int> dice) {
        if (dice.Count < StateSize) {
            return null;
        }

        var records = new List<(RecordKind Kind, int Action, int Start, int Length)>();
        for (var at = StateSize; at < dice.Count;) {
            if (dice.Count - at < RecordHeadSize) {
                return null;
            }

            // Dice of another kind of build are left whole, rather than read in part
            var kind = (RecordKind) dice[at];
            var length = dice[at + 2];
            if (kind is not (RecordKind.Roll or RecordKind.Order or RecordKind.Judgment) || length < 0 ||
                length > dice.Count - at - RecordHeadSize) {
                return null;
            }

            records.Add((kind, dice[at + 1], at + RecordHeadSize, length));
            at += RecordHeadSize + length;
        }

        return records.ToArray();
    }

    /// <summary>
    /// Takes the first record of the dice being thrown here that holds the given kind for the given action and that no
    /// action took yet.
    /// </summary>
    /// <returns>Where what it holds starts in the dice and how many numbers, or null for none.</returns>
    private static (int Start, int Length)? TakeRecord(RecordKind kind, int action) {
        if (_records is not { } records || _taken is not { } taken) {
            return null;
        }

        for (var index = 0; index < records.Length; index++) {
            var record = records[index];
            if (taken[index] || record.Kind != kind || record.Action != action) {
                continue;
            }

            taken[index] = true;
            return (record.Start, record.Length);
        }

        return null;
    }

    /// <summary>
    /// Has the state machines of an object of the room roll under a name from now on, rather than with the game's own
    /// dice, so that every game that gives the object the same name rolls the same, at whatever time and in whatever
    /// order its actions come, as the things that creatures throw do (see ThrownThings): the first uses of each action
    /// from the seeds that the game that named it rolled and sent with the name, and past those from the name and how
    /// many times that action rolled under it before. It keeps the name until it is given another or the room is left.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="name">The name, the same in every game. The name the object has already keeps what rolled under
    /// it: one game can be given it twice, by the partner's trap and then by the partner's tell that set it off, where
    /// the other gave it once.</param>
    /// <param name="seeds">For the game that names the object in a word to the others: the tables that go with the
    /// word, where the object's goes, rolled here unless one came for the name. Null for a game that was given the
    /// name, which takes the table that came with it, and for a name that every game makes alike, which no table goes
    /// with.</param>
    public static void RollByName(GameObject gameObject, string name, NamedSeeds? seeds = null) {
        if (NamedRollers.TryGetValue(gameObject, out var named) && named.Name == name) {
            if (seeds != null && named.Table != null) {
                seeds.Add(name, named.Table);
            }

            return;
        }

        var table = TakeTable(name);
        var rolledHere = table == null && seeds != null;
        if (rolledHere) {
            table = SeedTable.Roll(RollersOf(gameObject));
        }

        if (table != null) {
            seeds?.Add(name, table);
            SayTable(gameObject, name, table, rolledHere);
        }

        NamedRollers[gameObject] = new NamedRoller(name, table);
    }

    /// <summary>
    /// Has an own creature, or a part of one with state machines of its own, roll under its name in the room from now
    /// on (see <see cref="Entity.OwnCreatures.RollName"/>): its place as the room loaded it and the visit of the room,
    /// the same in every game, given at its first roll (D109).
    /// </summary>
    public static void NameOwn(GameObject creature) => RollByName(creature, Entity.OwnCreatures.RollName(creature));

    /// <summary>
    /// What an object rolls under, or null for one that rolls with the game's own dice. A thing of the room that has no
    /// name yet is given that of its place in the room (see <see cref="RoomRollName"/>).
    /// </summary>
    private static NamedRoller? NamedOf(GameObject thing) {
        if (!NamedRollers.TryGetValue(thing, out var named) && RoomRollName?.Invoke(thing) is { } name) {
            NamedRollers[thing] = named = new NamedRoller(name, null, true);
        }

        return named;
    }

    /// <summary>
    /// Whether what an object tells rolls under a name made from its own (see ToldParts): one that rolls under a name
    /// that it was given, and not under its place in the room alone, as what it tells has a place of its own to roll
    /// under.
    /// </summary>
    public static bool PassesNameOn(GameObject gameObject) {
        return NamedRollers.TryGetValue(gameObject, out var named) && !named.OfRoom;
    }

    /// <summary>
    /// The things that roll under their place in the room and rolled here since it had loaded, with how many times each
    /// of their actions did (see <see cref="RollCounts"/>), for a player who comes in: one that rolled only as the room
    /// loaded did so in their game too, and one that something gave another name is given the next with what sets it off
    /// next.
    /// </summary>
    public static IEnumerable<(GameObject Thing, List<int> Counts)> RollsSinceLoaded() {
        return NamedRollers.Where(roller => roller.Value is { OfRoom: true, SinceLoaded: true } && roller.Key != null)
            .Select(roller => (roller.Key, RollCounts(roller.Key)));
    }

    /// <summary>
    /// Has a thing of the room roll on from how many times each of its actions rolled in the scene host's game, as the
    /// player of this one came in (see <see cref="RollsSinceLoaded"/>), unless something here gave it another name.
    /// </summary>
    /// <returns>Whether it goes on so.</returns>
    public static bool TakeRolls(GameObject thing, List<int> counts) {
        if (NamedOf(thing) is not { OfRoom: true } named) {
            return false;
        }

        SetRollCounts(thing, counts);
        named.SinceLoaded = true;
        return true;
    }

    /// <summary>
    /// The name an object of the room rolls under now, or null if it rolls with the game's own dice.
    /// </summary>
    public static string? NameOf(GameObject gameObject) {
        return NamedRollers.Count > 0 && NamedRollers.TryGetValue(gameObject, out var named) ? named.Name : null;
    }

    /// <summary>
    /// How many times each action of an object rolled under the name it rolls under, and how many things each of its
    /// state machines told under it (see <see cref="TellRoller"/>), as pairs of the number and the times, in the order
    /// of the numbers: the same in another game whose object rolled and told alike. Empty for an object that rolls with
    /// the game's own dice.
    /// </summary>
    public static List<int> RollCounts(GameObject gameObject) {
        var counts = new List<int>();
        if (!NamedRollers.TryGetValue(gameObject, out var named)) {
            return counts;
        }

        var rollers = new List<int>(named.Times.Keys);
        rollers.Sort();
        foreach (var roller in rollers) {
            counts.Add(roller);
            counts.Add(named.Times[roller]);
        }

        return counts;
    }

    /// <summary>
    /// Has an object that rolls under a name go on from how many times each of its actions rolled in another game, and
    /// how many things each of its state machines told there (see <see cref="RollCounts"/>), so that it rolls from
    /// there what the object of that game rolls, and what it tells rolls so too (see <see cref="NextTellName"/>): the
    /// whole of a creature as its death plays on from there. The boss at the end of the second act names its strands
    /// by how many things it told: a member who came in, who had told none, would see them elsewhere.
    /// </summary>
    public static void SetRollCounts(GameObject gameObject, List<int> counts) {
        var named = NamedRollers[gameObject];
        named.Times.Clear();
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            named.Times[counts[i]] = counts[i + 1];
        }
    }

    /// <summary>
    /// The numbers under which what each state machine that started rolls and tells is counted (see
    /// <see cref="OwnRollersOf"/>), written down the first time.
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<int>> MachineRollers = new();

    /// <summary>
    /// The numbers of the other state machines of the object of each state machine that take steps of their own (see
    /// <see cref="OthersRollers"/>), once all of them started.
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<int>> OtherMachinesRollers = new();

    /// <summary>
    /// The numbers under which what a state machine rolls and tells is counted, its own and no other's: those of the
    /// actions of its states (see <see cref="Identify(FsmStateAction, PlayMakerFSM)"/>), those of the actions of the
    /// state machines that its states run (RunFSM), which take no steps of their own and are counted under the names of
    /// their own states, and the number of what it told (see <see cref="TellRoller"/>). Null for one that has not
    /// started: one made from a template holds a stand-in of its own until then, whose states have no actions. Every
    /// count of an object is so one state machine's, which the steps of that one alone set and match (the user, 12-09).
    /// </summary>
    private static HashSet<int>? OwnRollersOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!fsm.Started || fsm.FsmComponent is not { } machine) {
            return null;
        }

        if (!MachineRollers.TryGetValue(fsm, out var rollers)) {
            rollers = [TellRoller(machine)];
            AddActionRollers(fsm, machine, rollers);
            MachineRollers.Add(fsm, rollers);
        }

        return rollers;
    }

    /// <summary>
    /// Adds the numbers of the actions of the states of a state machine, and of the state machines that they run, under
    /// which their object counts their rolls (see <see cref="Identify(FsmStateAction, PlayMakerFSM)"/>).
    /// </summary>
    private static void AddActionRollers(HutongGames.PlayMaker.Fsm fsm, PlayMakerFSM machine, HashSet<int> rollers) {
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                rollers.Add(Identify(action, machine));
            }
        }

        foreach (var run in fsm.SubFsmList) {
            AddActionRollers(run, machine, rollers);
        }
    }

    /// <summary>
    /// The number under which how many things a state machine told is counted among the roll counts of its object, by
    /// the name by which every game knows it (see MachineKeys, <see cref="NextTellName"/>), as a roll of none of its
    /// actions: each state machine counts its own, which its own steps set and match, as they do its rolls. One count
    /// for the whole object went with a step of any of its state machines: the counter of the hunter of the bone town,
    /// put to the scene host's step a moment before the hunter here called its spikes, took that game's count with the
    /// call there in it, and the spikes here came up under the count after (the user's log of 12-06, 21:31:03.894).
    /// </summary>
    private static int TellRoller(PlayMakerFSM machine) {
        return Identify(WithoutClone(machine.gameObject.name), MachineKeys.Of(machine), TellsState, -1);
    }

    /// <summary>
    /// The name, of no state, under which what a state machine told is counted (see <see cref="TellRoller"/>).
    /// </summary>
    private const string TellsState = ">";

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself takes steps of its own, which the scene
    /// host's game tells and every other game is put to (see CoopSave.OwnCreatures): one that each game does not run
    /// by itself, of the creature, or of a part of it that looks at a player (see <see cref="Aims"/>).
    /// </summary>
    private static bool TakesStepsOfItsOwn(PlayMakerFSM machine) {
        return !Entity.OwnCreatures.RunsInEachGame(machine) &&
               (!Entity.OwnCreatures.IsPart(machine.gameObject) || Aims(machine));
    }

    /// <summary>
    /// The numbers of the other state machines of the object of a state machine that take steps of their own (see
    /// <see cref="TakesStepsOfItsOwn"/>, <see cref="OwnRollersOf"/>), but for its own: what a member who has just
    /// come in is told of one of those sets what is theirs (see <see cref="SetRollCountsAtJoin"/>).
    /// </summary>
    private static HashSet<int> OthersRollers(HutongGames.PlayMaker.Fsm fsm) {
        if (OtherMachinesRollers.TryGetValue(fsm, out var known)) {
            return known;
        }

        var others = new HashSet<int>();
        if (fsm.FsmComponent is not { } machine || machine == null) {
            return others;
        }

        var all = true;
        foreach (var other in machine.GetComponents<PlayMakerFSM>()) {
            if (other == machine || !TakesStepsOfItsOwn(other)) {
                continue;
            }

            if (OwnRollersOf(other.Fsm) is { } rollers) {
                others.UnionWith(rollers);
            } else {
                all = false;
            }
        }

        if (OwnRollersOf(fsm) is { } own) {
            others.ExceptWith(own);
        } else {
            all = false;
        }

        if (all) {
            OtherMachinesRollers.Add(fsm, others);
        }

        return others;
    }

    /// <summary>
    /// What roll counts of an object (see <see cref="RollCounts"/>) say of some of its actions alone, in their order.
    /// </summary>
    private static IEnumerable<int> CountsIn(HashSet<int> rollers, List<int> counts) {
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (rollers.Contains(counts[i])) {
                yield return counts[i];
                yield return counts[i + 1];
            }
        }
    }

    /// <summary>
    /// What roll counts of an object (see <see cref="RollCounts"/>) say but of some of its actions, in their order.
    /// </summary>
    private static IEnumerable<int> CountsBut(HashSet<int> others, List<int> counts) {
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (!others.Contains(counts[i])) {
                yield return counts[i];
                yield return counts[i + 1];
            }
        }
    }

    /// <summary>
    /// What roll counts of the object of a state machine (see <see cref="RollCounts"/>) say of what is that state
    /// machine's own (see <see cref="OwnRollersOf"/>), in their order; none for one that has not started.
    /// </summary>
    public static List<int> RollCountsFor(HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        return OwnRollersOf(fsm) is { } own ? CountsIn(own, counts).ToList() : [];
    }

    /// <summary>
    /// The roll counts of what is a state machine's own (see <see cref="RollCountsFor"/>) as its object has them now:
    /// the controller of the fight with the two dancers, which every game runs to a beat of its own (see
    /// CoopSave.BeatMachines).
    /// </summary>
    public static List<int> OwnRollCounts(HutongGames.PlayMaker.Fsm fsm) {
        return RollCountsFor(fsm, RollCounts(fsm.FsmComponent.gameObject));
    }

    /// <summary>
    /// Whether two roll counts of the object of a state machine, of this game and of another (see
    /// <see cref="RollCounts"/>), say the same of what is that state machine's own (see <see cref="OwnRollersOf"/>).
    /// </summary>
    public static bool SameRollsOf(HutongGames.PlayMaker.Fsm fsm, List<int> here, List<int> there) {
        return OwnRollersOf(fsm) is not { } own || CountsIn(own, here).SequenceEqual(CountsIn(own, there));
    }

    /// <summary>
    /// Has a state machine whose object rolls under a name go on from roll counts of another game for what is its own
    /// (see <see cref="OwnRollersOf"/>), as it is put to a step of that game, or gets to one by itself after other
    /// rolls of its own: the rest of its object goes on from what it rolled and told here, which the steps of the state
    /// machines whose it is set. The scene host's voice of a roach came from its pick to bark, and set the rolls of the
    /// creature where they were after that pick, so that the pick here, a moment behind, rolled the next number and the
    /// roach ran on, to be pulled back 11.9 units a second later (the user's log of 11-28, 16:43:32.258; the partner's,
    /// 16:43:32.144).
    /// </summary>
    public static void SetRollCountsOf(GameObject gameObject, HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        if (OwnRollersOf(fsm) is not { } own) {
            return;
        }

        var named = NamedRollers[gameObject];
        foreach (var roller in own) {
            named.Times.Remove(roller);
        }

        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (own.Contains(counts[i])) {
                named.Times[counts[i]] = counts[i + 1];
            }
        }
    }

    /// <summary>
    /// Whether two roll counts of the object of a state machine, of this game and of another (see
    /// <see cref="RollCounts"/>), say the same of what a member who has just come in is told by the word of that state
    /// machine (see <see cref="SetRollCountsAtJoin"/>).
    /// </summary>
    public static bool SameRollsAtJoin(HutongGames.PlayMaker.Fsm fsm, List<int> here, List<int> there) {
        var others = OthersRollers(fsm);
        return CountsBut(others, here).SequenceEqual(CountsBut(others, there));
    }

    /// <summary>
    /// Has an object that rolls under a name go on from roll counts of another game as a member who has just come in is
    /// told where one of its state machines is there (see <see cref="SetRollCounts"/>): for all but what is another
    /// state machine's of it that takes steps of its own, which the word of that one sets (see
    /// <see cref="OthersRollers"/>), so that what no step sets is set too, like a state machine that each game runs by
    /// itself, or one of a part that looks at no player (review of 427ed83: a member who walked in kept 0 for those).
    /// </summary>
    public static void SetRollCountsAtJoin(GameObject gameObject, HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        var others = OthersRollers(fsm);
        var named = NamedRollers[gameObject];
        var kept = new List<KeyValuePair<int, int>>();
        foreach (var pair in named.Times) {
            if (others.Contains(pair.Key)) {
                kept.Add(pair);
            }
        }

        SetRollCounts(gameObject, CountsBut(others, counts).ToList());
        foreach (var pair in kept) {
            named.Times[pair.Key] = pair.Value;
        }
    }

    /// <summary>
    /// Roll counts of the object of a state machine (see <see cref="RollCounts"/>) with what is that state machine's
    /// own as some say (see <see cref="OwnRollersOf"/>) and the rest as others say: what a member who has just come in
    /// is told with the state that the state machine is in, its own as it went into the state there, which their game
    /// rolls on from as it goes into it, and the rest as it is now, as no step sets it (see
    /// <see cref="SetRollCountsAtJoin"/>; review of 8c03028: the counts of a state machine of a part that looks at no
    /// player, told as they were as another state machine of it went into its state seconds before, would have stayed
    /// behind in that game for good).
    /// </summary>
    public static List<int> WithOwnFrom(HutongGames.PlayMaker.Fsm fsm, List<int> own, List<int> rest) {
        if (OwnRollersOf(fsm) is not { } rollers) {
            return rest;
        }

        var times = TimesOf(rest);
        foreach (var roller in rollers) {
            times.Remove(roller);
        }

        for (var i = 0; i + 1 < own.Count; i += 2) {
            if (rollers.Contains(own[i])) {
                times[own[i]] = own[i + 1];
            }
        }

        return CountsOf(times);
    }

    /// <summary>
    /// How many things a state machine whose object rolls under a name told under it (see <see cref="NextTellName"/>),
    /// or none for one that rolls with the game's own dice.
    /// </summary>
    public static int TellsOf(HutongGames.PlayMaker.Fsm fsm) {
        return fsm.FsmComponent is { } machine && NamedRollers.TryGetValue(machine.gameObject, out var named) &&
               named.Times.TryGetValue(TellRoller(machine), out var tells)
            ? tells
            : 0;
    }

    /// <summary>
    /// Has a state machine whose object rolls under a name go on from how many things it told in another game, so that
    /// what it tells next rolls under the name that it rolled under there (see <see cref="NextTellName"/>).
    /// </summary>
    public static void SetTells(HutongGames.PlayMaker.Fsm fsm, int tells) {
        var machine = fsm.FsmComponent;
        var times = NamedRollers[machine.gameObject].Times;
        if (tells > 0) {
            times[TellRoller(machine)] = tells;
        } else {
            times.Remove(TellRoller(machine));
        }
    }

    /// <summary>
    /// How many more times what is a state machine's own rolled and told in some roll counts of its object than in
    /// others (see <see cref="RollCountsFor"/>), less than 0 for fewer, for those that are not the same, in the same
    /// form.
    /// </summary>
    public static List<int> CountsApart(HutongGames.PlayMaker.Fsm fsm, List<int> counts, List<int> than) {
        var apart = TimesOf(RollCountsFor(fsm, counts));
        foreach (var (roller, times) in TimesOf(RollCountsFor(fsm, than))) {
            apart.TryGetValue(roller, out var more);
            apart[roller] = more - times;
        }

        return CountsOf(apart);
    }

    /// <summary>
    /// Roll counts with others added to them (see <see cref="RollCounts"/>, <see cref="CountsApart"/>), in the same
    /// form.
    /// </summary>
    public static List<int> AddCounts(List<int> counts, List<int> more) {
        var sums = TimesOf(counts);
        foreach (var (roller, times) in TimesOf(more)) {
            sums.TryGetValue(roller, out var sum);
            sums[roller] = sum + times;
        }

        return CountsOf(sums);
    }

    /// <summary>
    /// The times of each action and state machine in roll counts (see <see cref="RollCounts"/>).
    /// </summary>
    private static Dictionary<int, int> TimesOf(List<int> counts) {
        var times = new Dictionary<int, int>();
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            times[counts[i]] = counts[i + 1];
        }

        return times;
    }

    /// <summary>
    /// Roll counts of the times of each action and state machine (see <see cref="RollCounts"/>), but of those that are
    /// none.
    /// </summary>
    private static List<int> CountsOf(Dictionary<int, int> times) {
        var rollers = new List<int>(times.Keys);
        rollers.Sort();
        var counts = new List<int>();
        foreach (var roller in rollers) {
            if (times[roller] != 0) {
                counts.Add(roller);
                counts.Add(times[roller]);
            }
        }

        return counts;
    }

    /// <summary>
    /// The numbers of a song of a creature that every game runs by itself (see OwnCreatures), each of which comes
    /// from the dice of that song (see <see cref="RollForSong"/>).
    /// </summary>
    public enum SongDice {
        /// <summary>
        /// How long it waits as what it hears changes: before it stops to sing, as the song stops, as the one who
        /// plays comes nearer.
        /// </summary>
        Wait,

        /// <summary>
        /// How long it sings.
        /// </summary>
        Length,

        /// <summary>
        /// How long it rests after the song before it can sing again.
        /// </summary>
        Rest
    }

    /// <summary>
    /// Rolls a number of a song of a creature that every game runs by itself from the dice of that song: from the
    /// creature's name, which song it is and which number of the song, the same in every game that heard the same
    /// songs. A song begins as the creature hears a player play in its range while it has none going (the user, 11-15),
    /// and when it stops to sing, how long it sings and how long it rests after all come from the dice of that song.
    /// Which song it is goes with each step of the scene host's creature, and a creature that is put to that step goes
    /// on from there (see CoopSave.OwnCreatures).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="number">Which number of the song is rolled.</param>
    /// <param name="roll">What rolls it, with the game's dice.</param>
    public static void RollForSong(GameObject creature, SongDice number, Action roll) {
        NameOwn(creature);
        var named = NamedRollers[creature];
        if (number == SongDice.Wait && !named.SongGoesOn) {
            named.Song++;
            named.SongWaits = 0;
            Logger.Info($"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' begins song {named.Song}");
        }

        named.SongGoesOn = number != SongDice.Rest;
        var part = number == SongDice.Wait ? named.SongWaits++ : 0;
        Rolling(
            ThrownThings.Seed(named.Name, Identify("", "", "song " + number, part), named.Song), roll
        );
    }

    /// <summary>
    /// Which song a creature that every game runs by itself is at (see <see cref="RollForSong"/>), 0 before its
    /// first.
    /// </summary>
    public static int SongOf(GameObject creature) {
        return NamedRollers.TryGetValue(creature, out var named) ? named.Song : 0;
    }

    /// <summary>
    /// Has a creature that every game runs by itself go on from the song that the creature of another game is at
    /// (see <see cref="RollForSong"/>).
    /// </summary>
    public static void SetSong(GameObject creature, int song) {
        var named = NamedRollers[creature];
        if (named.Song != song) {
            named.Song = song;
            named.SongWaits = 0;
        }
    }

    /// <summary>
    /// Rolls a number of the walk of a creature that every game runs by itself, which its Walker rolls in the game's
    /// code (see GamePatcher.RollWalk): from the creature's name and how many numbers of its walk it rolled before, the
    /// same in every game that walked alike, whatever the frame rate. How many goes with each step of the scene host's
    /// creature with the rest of where its walk is, and a creature that is put to the step goes on from there (see
    /// GamePatcher.PutWalk). As the song's, it is not among the rolls that tell whether a game took a step already: the
    /// walk goes on between the steps, and a game a moment behind has rolled a number of it less.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="roll">What rolls the number, with the game's dice.</param>
    public static T RollForWalk<T>(GameObject creature, Func<T> roll) {
        NameOwn(creature);
        var named = NamedRollers[creature];
        var result = default(T)!;
        Rolling(
            ThrownThings.Seed(named.Name, Identify("", nameof(Walker), "", 0), named.Walks++), () => result = roll()
        );
        return result;
    }

    /// <summary>
    /// How many numbers of its walk a creature that every game runs by itself rolled (see
    /// <see cref="RollForWalk{T}"/>).
    /// </summary>
    public static int WalksOf(GameObject creature) {
        return NamedRollers.TryGetValue(creature, out var named) ? named.Walks : 0;
    }

    /// <summary>
    /// Has a creature that every game runs by itself go on from how many numbers of its walk the creature of another
    /// game rolled (see <see cref="RollForWalk{T}"/>), as one whose walk rolled nothing under its name yet does: the
    /// word of the walk of the scene host's comes by no step, which names it first (review of 5471e9d).
    /// </summary>
    public static void SetWalks(GameObject creature, int walks) {
        NameOwn(creature);
        NamedRollers[creature].Walks = walks;
    }

    /// <summary>
    /// Has a creature that every game runs by itself bounce off what it hit, which its ObjectBounce does in the game's
    /// code with the game's dice, as fast as it flew times a number between 0.8 and 1.2, so that a flyer that bounces
    /// off the walls flew off another way in each game after its first bounce: now with dice from the creature's name
    /// and how many times it bounced before, the same in every game that bounced alike (see CoopHits.OnObjectBounce).
    /// How many goes with each step of the scene host's creature, and a creature that is put to the step goes on from
    /// there (see CoopSave.PutAtSceneHostsStep): a game that bounced once more at a corner rolls on as the others from
    /// the next step. As the walk's, it is not among the rolls that tell whether a game took a step already.
    ///
    /// What hung under a creature, like a piece that flies off its corpse, bounces under its own name, and so as the
    /// same one does in every game, whatever else of the creature bounces meanwhile, also once the creature is gone.
    /// </summary>
    /// <param name="thing">The creature, or what hung under it.</param>
    /// <param name="bounce">The bounce, which rolls with the game's dice.</param>
    public static void RollForBounce(GameObject thing, Action bounce) {
        NameOwn(thing);
        var named = NamedRollers[thing];
        Rolling(
            ThrownThings.Seed(named.Name, Identify("", nameof(ObjectBounce), "", 0), named.Bounces++), bounce
        );
    }

    /// <summary>
    /// How many times a creature that every game runs by itself bounced (see <see cref="RollForBounce"/>).
    /// </summary>
    public static int BouncesOf(GameObject creature) {
        return NamedRollers.TryGetValue(creature, out var named) ? named.Bounces : 0;
    }

    /// <summary>
    /// Has a creature that every game runs by itself go on from how many times the creature of another game bounced
    /// (see <see cref="RollForBounce"/>), as a member who has just come in, whose creature rolled nothing yet, does.
    /// </summary>
    public static void SetBounces(GameObject creature, int bounces) {
        NameOwn(creature);
        NamedRollers[creature].Bounces = bounces;
    }

    /// <summary>
    /// Rolls the way that the corpse of a creature that every game runs by itself flies up, or that its pieces fly
    /// off, which the game rolls in its code, from the name of what lets them fly - the creature, or what the pieces
    /// hang under - and how many times it did before, the same in every game (see GamePatcher.RollCorpseWay,
    /// GamePatcher.OnFlingPieces).
    /// </summary>
    /// <param name="thing">What lets them fly.</param>
    /// <param name="roll">What rolls the way, with the game's dice.</param>
    public static void RollForCorpse(GameObject thing, Action roll) {
        NameOwn(thing);
        var named = NamedRollers[thing];
        Rolling(
            ThrownThings.Seed(named.Name, Identify("", nameof(EnemyDeathEffects), "", 0), named.Corpses++), roll
        );
    }

    /// <summary>
    /// The name that what a state machine of an object rolling under a name tells next rolls under, made from the name
    /// of the object, the name by which every game knows the state machine (see MachineKeys) and how many things that
    /// state machine told under it before (see <see cref="TellRoller"/>), so that every game that gave the object the
    /// same name makes the same one, whichever of its state machines told first there (see ToldParts); or null if the
    /// object rolls with the game's own dice. What a state machine that a state runs (RunFSM) tells, the state machine
    /// that runs it tells.
    /// </summary>
    /// <param name="sender">The state machine that tells something.</param>
    public static string? NextTellName(HutongGames.PlayMaker.Fsm sender) {
        if (NamedRollers.Count == 0 || sender.FsmComponent is not { } machine || machine == null ||
            !NamedRollers.TryGetValue(machine.gameObject, out var named)) {
            return null;
        }

        var roller = TellRoller(machine);
        named.Times.TryGetValue(roller, out var tells);
        named.Times[roller] = ++tells;
        return named.Name + ">" + MachineKeys.Of(machine) + ">" + tells.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Whether a state machine has an action that rolls as it starts, whose rolls a name would decide.
    /// </summary>
    public static bool Rolls(PlayMakerFSM machine) {
        return Find(machine).Rolls;
    }

    /// <summary>
    /// Whether a state machine has an action that aims at whom its object goes after (see
    /// ActionRegistry.TargetedFsmActionTypes): where it looks at a player, it looks at that one. Not one of these kinds
    /// that looks at nothing but the creature that every game runs by itself that it is of (see
    /// Entity.Action.FsmReader.LooksOnlyAtItsCreature) and chooses no way by it: the two spires of coral that the
    /// brawler of the coral has come up beside it as it slams down read where they hang on it themselves, and came up
    /// at the scene host's step, where the brawler was then: in a game a moment behind it was still in the air, and
    /// they stood there, 3.2 to 8.0 above the ground, at four of its six slams (the partner's log of 11-29,
    /// 19:45:45.211; the user, 12-01).
    /// </summary>
    public static bool Aims(PlayMakerFSM machine) {
        return Find(machine).Aims;
    }

    /// <summary>
    /// Whether a state machine has an action that rolls, and one that aims at a player, as found once and kept.
    /// </summary>
    private static (bool Rolls, bool Aims) Find(PlayMakerFSM machine) {
        if (machine == null || machine.Fsm is not { } fsm) {
            return (false, false);
        }

        if (FoundMachines.TryGetValue(fsm, out var found)) {
            return found;
        }

        var rolls = false;
        var aims = false;
        foreach (var state in fsm.States) {
            // A state machine that hasn't woken has no actions to look at yet (see HasActions)
            if (!HasActions(state)) {
                return (false, false);
            }

            foreach (var action in state.Actions) {
                if (action is not { Enabled: true }) {
                    continue;
                }

                var name = action.GetType().Name;
                rolls |= RollingActionSet.Contains(name);
                aims |= Entity.Action.ActionRegistry.TargetedFsmActionTypes.Contains(name) &&
                        (Entity.Action.FsmReader.ChoosesWhereItGoes(action) ||
                         !Entity.Action.FsmReader.LooksOnlyAtItsCreature(action));
            }
        }

        if (rolls || aims) {
            FoundMachines[fsm] = (rolls, aims);
        }

        return (rolls, aims);
    }

    /// <summary>
    /// Has every object that rolls under a name roll with the game's own dice again once its room is left, as the room
    /// that this game came into is the one it is in, and forgets the tables of seeds that wait for names. What rolled
    /// under a name of the room come into as it loaded goes on from there (see CoopSave.RoomVisits): forgotten then
    /// too, it rolled again from the first roll of its name, as it did in no game that was in the room already.
    /// </summary>
    /// <param name="room">The scene of the room that this game came into.</param>
    public static void ForgetRollNames(UnityEngine.SceneManagement.Scene room) {
        bool Left(GameObject? thing) => thing == null || thing.scene != room;

        foreach (var thing in NamedRollers.Keys.Where(Left).ToList()) {
            NamedRollers.Remove(thing);
        }

        foreach (var fsm in OwnThrows.Keys.Where(fsm => fsm == null || Left(fsm.gameObject)).ToList()) {
            OwnThrows.Remove(fsm);
        }

        foreach (var fsm in FoundMachines.Keys.Where(fsm => Left(fsm.GameObject)).ToList()) {
            FoundMachines.Remove(fsm);
        }

        foreach (var fsm in PastPickers.Keys.Where(fsm => Left(fsm.GameObject)).ToList()) {
            PastPickers.Remove(fsm);
        }

        ForgetPicksByTell(Left);
        ForgetTables();
    }

    /// <summary>
    /// Adds dice to the end of what an update carries.
    /// </summary>
    /// <param name="data">What the update carries.</param>
    /// <param name="dice">The dice.</param>
    /// <returns>Both.</returns>
    public static byte[] Append(byte[] data, int[] dice) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(data);
        Write(writer, dice);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Writes dice.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="dice">The dice.</param>
    public static void Write(BinaryWriter writer, int[] dice) {
        writer.Write(dice.Length);
        foreach (var number in dice) {
            writer.Write(number);
        }
    }

    /// <summary>
    /// Reads dice that <see cref="Append"/> or <see cref="Write"/> wrote, if what is left to read holds any.
    /// </summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The dice, or null if nothing is left to read.</returns>
    /// <exception cref="EndOfStreamException">What is left is not dice.</exception>
    public static int[]? Read(BinaryReader reader) {
        var stream = reader.BaseStream;
        if (stream.Length - stream.Position == 0) {
            return null;
        }

        var count = reader.ReadInt32();
        if (count is < 0 or > MaxNumbers || stream.Length - stream.Position < (long) count * sizeof(int)) {
            throw new EndOfStreamException($"Dice of {count} numbers do not fit what is left");
        }

        var dice = new int[count];
        for (var i = 0; i < count; i++) {
            dice[i] = reader.ReadInt32();
        }

        return dice;
    }

    /// <summary>
    /// Hook for the start of an action that rolls. While something set off here is written down, the dice as it starts
    /// are written down; while something the partner set off is done here, the action starts from the dice their game
    /// had as the same action started there.
    ///
    /// Only the actions of objects of the room count. A hit also moves the player who struck, whose state machines may
    /// roll in the same moment, and none of that is done again in the other game: the player is that game's own.
    /// </summary>
    private static void OnRollingActionEnter(Action<FsmStateAction> orig, FsmStateAction self) {
        if (self.Fsm?.FsmComponent is not { } fsm || fsm == null) {
            orig(self);
            return;
        }

        // The start of the action as it would be is made into an action apart from this hook (EnterCall): a lambda in
        // it made its parameters into a closure on every start of an action that rolls, in the whole game
        // A thing that a creature threw rolls by its name, the same in every game (ThrownThings), whatever set it off
        var thing = fsm.gameObject;
        if (ThrownThings.Count > 0 && ThrownThings.TryGetMark(thing, out var mark)) {
            Rolling(mark.NextRoll(IdentifyThrown(self, fsm, mark)), EnterCall(orig, self));
            return;
        }

        // A creature that every game runs by itself rolls under its place in the room, the same in every game, from its
        // first roll, and so does each part of it with state machines of its own, under its own place (see
        // OwnCreatures)
        if (Entity.OwnCreatures.Count > 0 && Entity.OwnCreatures.RollsUnderPlace(thing)) {
            NameOwn(thing);
        }

        // So does an object of the room that was given a name to roll under, and every other thing of the room under
        // its place in it, but for what a player's own hero does by it
        var named = NamedOf(thing);
        if (named is { OfRoom: true } && PicksForTheHero(self)) {
            named = null;
        }

        if (named is { OfRoom: false }) {
            var pick = PickByTell(named, self);
            if (pick != null) {
                GoOnFromTellBefore(fsm, named);
            }

            Rolling(NextSeedOf(named, Identify(self, fsm), thing), EnterCall(orig, self));
            if (pick != null) {
                KeepPickByTell(fsm, pick, named.Name);
            }

            return;
        }

        if (named == null && (Recordings.Count == 0 && _thrown == null || !CoopHits.IsRoomObject(fsm))) {
            orig(self);
            return;
        }

        var action = Identify(self, fsm);
        if (named == null) {
            RollInTheMoment(orig, self, action);
            return;
        }

        var own = Random.state;
        Random.InitState(NextSeedOf(named, action, thing));
        try {
            RollInTheMoment(orig, self, action);
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// The seed of the next use of an action of an object that rolls under a name, which is counted.
    /// </summary>
    private static int NextSeedOf(NamedRoller named, int roller, GameObject thing) {
        named.Times.TryGetValue(roller, out var times);
        named.Times[roller] = times + 1;
        if (!named.SinceLoaded) {
            named.SinceLoaded = Entity.OwnCreatures.SceneRole?.Invoke() != null;
        }

        return SeedFor(named.Name, named.Table, roller, times, thing);
    }

    /// <summary>
    /// Whether an action of a thing of the room picks what the hero of its own game does: the way to sit on a bench, or
    /// to come out of a door, which it picks as the name of a clip. Two heroes who sit down side by side would move alike
    /// otherwise.
    /// </summary>
    private static bool PicksForTheHero(FsmStateAction action) => action is SelectRandomString;

    /// <summary>
    /// Starts an action that rolls with the dice that the game has now, those of the action's own name or its own: but
    /// where what a player of another game set off is done here, with the dice that the same action had in their game, and
    /// where something set off here goes to the others, the dice are written down.
    /// </summary>
    /// <param name="orig">The start of the action as it would be.</param>
    /// <param name="self">The action.</param>
    /// <param name="action">The number of the action (see <see cref="Identify(FsmStateAction, PlayMakerFSM)"/>).</param>
    private static void RollInTheMoment(Action<FsmStateAction> orig, FsmStateAction self, int action) {
        // A shuffle takes the order the partner's came to, rather than its dice
        if (self is ArrayShuffle shuffle) {
            if (_thrown is { } thrownOrder && TakeOrder(shuffle, thrownOrder, action)) {
                shuffle.Finish();
            } else {
                PutInPlainOrder(shuffle);
                orig(self);
            }

            WriteOrder(shuffle, action);
            return;
        }

        if (_thrown is { } thrown && TakeRecord(RecordKind.Roll, action) is { Length: StateSize } roll) {
            Random.state = ToState(thrown, roll.Start);
        }

        if (Recordings.Count > 0) {
            var state = TakeState();
            foreach (var recording in Recordings) {
                if (recording.Count + RecordHeadSize + StateSize <= MaxNumbers) {
                    recording.Add((int) RecordKind.Roll);
                    recording.Add(action);
                    recording.Add(StateSize);
                    recording.AddRange(state);
                }
            }
        }

        orig(self);
    }

    /// <summary>
    /// The start of an action as it would be, as an action (see <see cref="OnRollingActionEnter"/>).
    /// </summary>
    private static Action EnterCall(Action<FsmStateAction> orig, FsmStateAction self) {
        return () => {
            if (self is ArrayShuffle shuffle) {
                PutInPlainOrder(shuffle);
            }

            orig(self);
        };
    }

    /// <summary>
    /// Puts the part of its list that a shuffle goes through in an order that hangs on the things in it alone (see
    /// <see cref="KeyOf"/>), so that the same dice shuffle it the same in every game, also in one that shuffled it fewer
    /// times before, as one that came in later.
    /// </summary>
    private static void PutInPlainOrder(ArrayShuffle shuffle) {
        if (shuffle.array is not { Values: { } values } array) {
            return;
        }

        var (first, count) = ShuffledPart(shuffle, values.Length);
        var part = values.Skip(first).Take(count).ToArray();
        Array.Sort(part.Select(KeyOf).ToArray(), part);
        var ordered = (object[]) values.Clone();
        part.CopyTo(ordered, first);
        array.Values = ordered;
    }

    /// <summary>
    /// Hook for an action that checks something that only the player of its own game has (see
    /// <see cref="JudgingActionTypes"/>). While something set off here is written down, what the check came to is
    /// written down with the dice; while something that the partner set off is done here, the check takes what the
    /// same action came to in their game, of their player, rather than asking this game's player. Only the actions that
    /// take dice count (see <see cref="OnRollingActionEnter"/>).
    /// </summary>
    private static bool OnJudge(Func<FsmStateAction, bool> orig, FsmStateAction self) {
        if (Recordings.Count == 0 && _thrown == null || self.Fsm?.FsmComponent is not { } machine || machine == null ||
            !CoopHits.IsRoomObject(machine)) {
            return orig(self);
        }

        var action = Identify(self, machine);
        var answer = _thrown is { } thrown && TakeRecord(RecordKind.Judgment, action) is { Length: 1 } judged
            ? thrown[judged.Start] != 0
            : orig(self);
        foreach (var recording in Recordings) {
            if (!Unjudged.Contains(recording) && recording.Count + RecordHeadSize + 1 <= MaxNumbers) {
                recording.Add((int) RecordKind.Judgment);
                recording.Add(action);
                recording.Add(1);
                recording.Add(answer ? 1 : 0);
            }
        }

        return answer;
    }

    /// <summary>
    /// Puts the list of a shuffle here in the first order written down under the same action that no shuffle took yet
    /// and whose things the list here holds, and takes that order, with the state of <see cref="Random"/> that the
    /// partner's shuffle left. The name of an object is no path, so another list of an object with the same name may
    /// have written down an order under the same action, which is passed over.
    /// </summary>
    /// <returns>Whether the list was put in an order of the partner's.</returns>
    private static bool TakeOrder(ArrayShuffle shuffle, IReadOnlyList<int> dice, int action) {
        if (_records is not { } records || _taken is not { } taken) {
            return false;
        }

        var hadOrder = false;
        for (var index = 0; index < records.Length; index++) {
            var record = records[index];
            if (taken[index] || record.Kind != RecordKind.Order || record.Action != action) {
                continue;
            }

            hadOrder = true;
            if (PutInOrder(shuffle, dice, record.Start, record.Length)) {
                taken[index] = true;
                Random.state = ToState(dice, record.Start + 1);
                return true;
            }
        }

        Logger.Info(
            $"A shuffle of '{shuffle.Fsm?.GameObjectName}' shuffles by itself, since " + (hadOrder
                ? "its list holds other things than the partner's"
                : "no order of the partner's came for it")
        );
        return false;
    }

    /// <summary>
    /// Puts the part of the list of a shuffle here that the shuffle goes through in the order that the partner's came
    /// to, thing by thing, rather than shuffling it.
    /// </summary>
    /// <param name="shuffle">The shuffle.</param>
    /// <param name="dice">The dice that the partner's order is in.</param>
    /// <param name="start">Where the order starts in the dice: where the part starts in the list, the state after the
    /// shuffle, then the number of each thing in turn (see <see cref="KeyOf"/>).</param>
    /// <param name="length">How many numbers the order is.</param>
    /// <returns>Whether that part of the list here holds the same things as the partner's, and so was put in order.
    /// </returns>
    private static bool PutInOrder(ArrayShuffle shuffle, IReadOnlyList<int> dice, int start, int length) {
        if (shuffle.array is not { } array || array.Values is not { } values || length < 1 + StateSize) {
            return false;
        }

        var (first, count) = ShuffledPart(shuffle, values.Length);
        if (dice[start] != first || length - 1 - StateSize != count) {
            return false;
        }

        var keys = new int[count];
        for (var i = 0; i < count; i++) {
            keys[i] = KeyOf(values[first + i]);
        }

        var used = new bool[count];
        var ordered = (object[]) values.Clone();
        for (var place = 0; place < count; place++) {
            var key = dice[start + 1 + StateSize + place];
            var found = -1;
            for (var i = 0; i < count; i++) {
                if (!used[i] && keys[i] == key) {
                    found = i;
                    break;
                }
            }

            if (found < 0) {
                return false;
            }

            used[found] = true;
            ordered[first + place] = values[first + found];
        }

        array.Values = ordered;
        return true;
    }

    /// <summary>
    /// Writes down the order that a shuffle here put its list in, with the state of <see cref="Random"/> that it left,
    /// for each thing being set off here that goes to the partner: what the game rolls after the shuffle in the same
    /// moment, outside the actions that are written down, then comes out the same there.
    /// </summary>
    private static void WriteOrder(ArrayShuffle shuffle, int action) {
        if (Recordings.Count == 0 || shuffle.array?.Values is not { } values) {
            return;
        }

        var (first, count) = ShuffledPart(shuffle, values.Length);
        var order = new int[RecordHeadSize + 1 + StateSize + count];
        order[0] = (int) RecordKind.Order;
        order[1] = action;
        order[2] = 1 + StateSize + count;
        order[3] = first;
        TakeState().CopyTo(order, RecordHeadSize + 1);
        for (var i = 0; i < count; i++) {
            order[RecordHeadSize + 1 + StateSize + i] = KeyOf(values[first + i]);
        }

        foreach (var recording in Recordings) {
            if (recording.Count + order.Length <= MaxNumbers) {
                recording.AddRange(order);
            }
        }
    }

    /// <summary>
    /// The part of a list of the given length that a shuffle goes through, the way the game reckons it: where it starts
    /// and how many things.
    /// </summary>
    private static (int First, int Count) ShuffledPart(ArrayShuffle shuffle, int length) {
        if (length == 0) {
            return (0, 0);
        }

        var first = 0;
        var last = length - 1;
        if (shuffle.startIndex is { Value: > 0 } startIndex) {
            first = Mathf.Min(startIndex.Value, last);
        }

        if (shuffle.shufflingRange is { Value: > 0 } range) {
            last = Mathf.Min(length - 1, first + range.Value);
        }

        return (first, last - first + 1);
    }

    /// <summary>
    /// A number for a thing in a list that is the same for the same thing in every game: an object by its scene and its
    /// path there, a component by its object and its kind, anything else of the game by its kind and name, a value by
    /// its kind and the value.
    /// </summary>
    private static int KeyOf(object? thing) {
        var text = thing switch {
            null => "",
            GameObject gameObject => gameObject == null ? "" : PlaceOf(gameObject.transform),
            Component component => component == null
                ? ""
                : PlaceOf(component.transform) + "|" + component.GetType().FullName,
            UnityEngine.Object unityObject => unityObject == null
                ? ""
                : unityObject.GetType().FullName + "|" + unityObject.name,
            float number => "float|" + number.ToString("R", CultureInfo.InvariantCulture),
            double number => "double|" + number.ToString("R", CultureInfo.InvariantCulture),
            _ => thing.GetType().FullName + "|" + Convert.ToString(thing, CultureInfo.InvariantCulture)
        };

        // FNV-1a, since the hash of a string is not promised to be the same in another process
        return unchecked((int) StableHash.Of(text));
    }

    /// <summary>
    /// Where an object is, for <see cref="KeyOf"/>: its scene and its path there; for one in no loaded scene, like a
    /// prefab, which has no path to find, only its name.
    /// </summary>
    private static string PlaceOf(Transform transform) {
        var scene = transform.gameObject.scene;
        if (!scene.IsValid() || !scene.isLoaded) {
            return "|" + transform.name;
        }

        return scene.name + "|" + ScenePath.Get(transform);
    }

    /// <summary>
    /// A number for an action that is the same in both games: from the name of its object, the name by which every game
    /// knows its state machine (see MachineKeys), the name of its state and its place in the state. The "(Clone)" that
    /// the game puts on the end of the name of what it makes is left out, as many times as it is there: what is made of
    /// something made has it twice.
    /// </summary>
    private static int Identify(FsmStateAction action, PlayMakerFSM fsm) {
        var state = action.State;
        var place = state == null ? -1 : Array.IndexOf(state.Actions, action);
        return Identify(WithoutClone(fsm.gameObject.name), MachineKeys.Of(fsm), state?.Name ?? "", place);
    }

    /// <summary>
    /// The number of an action of a thing that a creature threw (see ThrownThings), the same in every game: of the thing
    /// itself by the name of its kind, without the number that the name of one that the room put in the pool ahead of
    /// time has ("Coral Bubble (5)", of PersonalObjectPool), as the pool may give out another of them in another game
    /// once they came back to it in another order, and then it rolled under another number; of its parts by their own
    /// names, which every one of them has alike.
    /// </summary>
    private static int IdentifyThrown(FsmStateAction action, PlayMakerFSM fsm, ThrownMark mark) {
        if (fsm.gameObject != mark.gameObject) {
            return Identify(action, fsm);
        }

        var state = action.State;
        var place = state == null ? -1 : Array.IndexOf(state.Actions, action);
        return Identify(KindName(fsm.gameObject.name), MachineKeys.Of(fsm), state?.Name ?? "", place);
    }

    /// <summary>
    /// The name of an object without "(Clone)" and without the number in brackets that the game puts on the end of the
    /// name of one of several alike in a scene ("Coral Bubble (5)").
    /// </summary>
    private static string KindName(string name) {
        name = WithoutClone(name);
        var open = name.LastIndexOf(" (", StringComparison.Ordinal);
        if (open <= 0 || !name.EndsWith(")", StringComparison.Ordinal) || open + 2 >= name.Length - 1) {
            return name;
        }

        for (var i = open + 2; i < name.Length - 1; i++) {
            if (!char.IsDigit(name[i])) {
                return name;
            }
        }

        return name[..open];
    }

    /// <summary>
    /// The number of an action from the name of its object without "(Clone)", of its state machine, of its state and
    /// its place among all the state's actions (see <see cref="Identify(FsmStateAction, PlayMakerFSM)"/>): for a game
    /// that plays the part of an object that it does not run, and rolls as that object's action would.
    /// </summary>
    public static int Identify(string objectName, string fsmName, string stateName, int place) {
        // FNV-1a, since the hash of a string is not promised to be the same in another process; each name is
        // followed by a '/'
        var hash = StableHash.Add(StableHash.Add(StableHash.Start, objectName), '/');
        hash = StableHash.Add(StableHash.Add(hash, fsmName), '/');
        hash = StableHash.Add(StableHash.Add(hash, stateName), '/');
        return unchecked((int) StableHash.Add(hash, (uint) place));
    }

    /// <summary>
    /// Rolls as an action of an object rolling under a name rolls the first time (see <see cref="RollByName"/>), for a
    /// game that plays the part of an object that it does not run: from the seed that the game that runs it rolled and
    /// sent with the name, or from the name.
    /// </summary>
    /// <param name="name">The name the object rolls under in the game that runs it.</param>
    /// <param name="action">The number of the action (see <see cref="Identify(string, string, string, int)"/>).</param>
    /// <param name="roll">What the action rolls.</param>
    public static T RollAs<T>(string name, int action, Func<T> roll) {
        var result = default(T)!;
        var seed = WaitingTables.TryGetValue(name, out var table) && table.TryGet(action, 0, out var rolled)
            ? rolled
            : ThrownThings.Seed(name, action, 0);
        Rolling(seed, () => result = roll());
        return result;
    }

    /// <summary>
    /// The seed of a run of an action of an object of the room that rolls under a name, an action that rolls on for as
    /// long as its state lasts rather than as it starts (see <see cref="RunOf"/>): from the name and how many runs of
    /// the action came before, the same in every game, each run counted as a roll of the action. Null for
    /// an object that rolls with the game's own dice, and for a creature that every game runs by itself: its steps are
    /// found by how many times its actions rolled (CoopSave.TakeOwnStep), which a run that one game left out, as its
    /// state was left before it updated, would put off.
    /// </summary>
    private static int? NextSeedByName(FsmStateAction action) {
        if (action.Fsm?.FsmComponent is not { } fsm || fsm == null) {
            return null;
        }

        var thing = fsm.gameObject;
        return Entity.OwnCreatures.Count > 0 && Entity.OwnCreatures.RollsUnderPlace(thing) ||
               NamedOf(thing) is not { } named
            ? null
            : NextSeedOf(named, Identify(action, fsm), thing);
    }

    /// <summary>
    /// For each state machine of a creature that every game runs by itself, or of a part of it, that threw something:
    /// the roll counts of its own at its last throw (see <see cref="RollCountsFor"/>), and how many times each of its
    /// actions threw at those counts.
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, (uint Counts, Dictionary<int, int> Throws)> OwnThrows = new();

    /// <summary>
    /// The name of the next thing that an action of a creature that every game runs by itself, or of a part of it,
    /// throws as it starts, the same in every game, with no word between them: from the name it rolls under, the number
    /// of the action, the roll counts of the state machine of the action, its own alone, which every game has alike, a
    /// step of the scene host's setting them as that game had them (see CoopSave.TakeOwnStep, RollCountsFor): what the
    /// other state machines of the creature roll and tell, a moment apart in each game, their own steps set. Then how
    /// many times the action threw at those counts, as most throws roll nothing and do not count. With no '|' in it,
    /// which starts the path of a part of a thrown thing (see ThrownThings.Find). Null for any other action.
    /// </summary>
    public static string? NextOwnThrowKey(FsmStateAction action) {
        return NextOwnThrow(action) is { } thrown
            ? "o." + thrown.Name.ToString("x8", CultureInfo.InvariantCulture) + "." +
              thrown.Roller.ToString("x8", CultureInfo.InvariantCulture) + "." +
              thrown.Counts.ToString("x8", CultureInfo.InvariantCulture) + "." +
              thrown.Times.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>
    /// The name of the next creature that an action of a machine of the room makes that a creature told to (see
    /// ToldParts), the same in every game: from the name that the machine rolls under since it was told, the number of
    /// the action, and how many it made under that name before, counted as its rolls are. Null for an action of a
    /// machine that rolls under no name.
    /// </summary>
    public static string? NextToldMakeKey(FsmStateAction action) {
        if (action.Fsm?.FsmComponent is not { } fsm || fsm == null ||
            !NamedRollers.TryGetValue(fsm.gameObject, out var named)) {
            return null;
        }

        var roller = Identify(action, fsm);
        named.Times.TryGetValue(roller, out var times);
        named.Times[roller] = times + 1;
        return "t." + StableHash.Of(named.Name).ToString("x8", CultureInfo.InvariantCulture) + "." +
               roller.ToString("x8", CultureInfo.InvariantCulture) + "." +
               times.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The seed of the next run of an action of a creature that every game runs by itself, or of a part of it, that
    /// rolls on for as long as its state lasts (see <see cref="RunOf"/>), the same in every game, as the name of a
    /// throw (see <see cref="NextOwnThrowKey"/>). The run is no roll of its own, as the steps of such a
    /// creature are found by how many times its actions rolled (CoopSave.TakeOwnStep), which a run that one game left
    /// out, as its state was left before it updated, would put off. Null for any other action.
    /// </summary>
    private static int? NextOwnRunSeed(FsmStateAction action) {
        return NextOwnThrow(action) is { } thrown
            ? ThrownThings.Seed(
                thrown.Name.ToString("x8", CultureInfo.InvariantCulture), thrown.Roller,
                unchecked((int) StableHash.Add(thrown.Counts, (uint) thrown.Times))
            )
            : null;
    }

    /// <summary>
    /// Counts a throw of an action of a creature that every game runs by itself, or of a part of it (see
    /// <see cref="NextOwnThrowKey"/>): the hash of the name it rolls under, the number of the action, the hash of its
    /// roll counts, and how many times the action threw at them before. Null for any other action.
    /// </summary>
    private static (uint Name, int Roller, uint Counts, int Times)? NextOwnThrow(FsmStateAction action) {
        if (Entity.OwnCreatures.Count == 0 || action.Fsm?.FsmComponent is not { } fsm || fsm == null ||
            !Entity.OwnCreatures.RollsUnderPlace(fsm.gameObject) ||
            !NamedRollers.TryGetValue(fsm.gameObject, out var named)) {
            return null;
        }

        var counts = CountsNowOf(fsm);
        if (!OwnThrows.TryGetValue(fsm, out var thrown) || thrown.Counts != counts) {
            thrown = (counts, new Dictionary<int, int>());
            OwnThrows[fsm] = thrown;
        }

        var roller = Identify(action, fsm);
        thrown.Throws.TryGetValue(roller, out var times);
        thrown.Throws[roller] = times + 1;
        return (StableHash.Add(StableHash.Start, named.Name), roller, counts, times);
    }

    /// <summary>
    /// The hash of the roll counts of a state machine's own as its object has them now (see
    /// <see cref="RollCountsFor"/>).
    /// </summary>
    private static uint CountsNowOf(PlayMakerFSM fsm) {
        var counts = StableHash.Start;
        foreach (var count in RollCountsFor(fsm.Fsm, RollCounts(fsm.gameObject))) {
            counts = StableHash.Add(counts, (uint) count);
        }

        return counts;
    }

    /// <summary>
    /// How many times each action of a state machine of a creature that every game runs by itself threw, or set out to
    /// fly it about, at the roll counts that the state machine has now (see <see cref="NextOwnThrow"/>), as pairs of
    /// the number of the action and the times, but for a run that it is in the middle of (see
    /// <see cref="IsInRun"/>), which begins in each game as it first rolls there: what a member who comes in goes on
    /// from (see CoopSave.OwnHovers).
    /// </summary>
    public static List<int> ThrowsOf(PlayMakerFSM fsm) {
        return OwnThrows.TryGetValue(fsm, out var thrown) && thrown.Counts == CountsNowOf(fsm)
            ? thrown.Throws.SelectMany(each => new[] { each.Key, each.Value - (IsInRun(fsm, each.Key) ? 1 : 0) })
                .ToList()
            : [];
    }

    /// <summary>
    /// Has a state machine go on from how many times its actions threw in another game at the roll counts that it has
    /// now (see <see cref="ThrowsOf"/>), and once more those that are in the middle of a run here.
    /// </summary>
    public static void SetThrows(PlayMakerFSM fsm, List<int> throws) {
        var times = new Dictionary<int, int>();
        for (var i = 0; i + 1 < throws.Count; i += 2) {
            times[throws[i]] = throws[i + 1] + (IsInRun(fsm, throws[i]) ? 1 : 0);
        }

        OwnThrows[fsm] = (CountsNowOf(fsm), times);
    }

    /// <summary>
    /// Takes the state of <see cref="Random"/> as numbers.
    /// </summary>
    private static int[] TakeState() => ToNumbers(Random.state);

    /// <summary>
    /// A state of <see cref="Random"/> as numbers.
    /// </summary>
    private static int[] ToNumbers(Random.State state) {
        return MemoryMarshal.Cast<Random.State, int>(MemoryMarshal.CreateSpan(ref state, 1)).ToArray();
    }

    /// <summary>
    /// Makes a state of <see cref="Random"/> from the numbers at the given place.
    /// </summary>
    private static Random.State ToState(IReadOnlyList<int> numbers, int start) {
        var state = new int[StateSize];
        for (var i = 0; i < StateSize; i++) {
            state[i] = numbers[start + i];
        }

        return MemoryMarshal.Cast<int, Random.State>(state)[0];
    }

    /// <summary>
    /// An object of the room that rolls under a name (see <see cref="RollByName"/>).
    /// </summary>
    private sealed class NamedRoller(string name, SeedTable? table, bool ofRoom = false) {
        /// <summary>
        /// The name, the same in every game.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// The seeds that the game that named it rolled for the first uses of its actions, or null for none.
        /// </summary>
        public SeedTable? Table { get; } = table;

        /// <summary>
        /// Whether the name is that of its place in the room, under which it rolls until something gives it another (see
        /// <see cref="RoomRollName"/>).
        /// </summary>
        public bool OfRoom { get; } = ofRoom;

        /// <summary>
        /// What the tells that came to it started from, if it rolls under the name of a tell (see
        /// <see cref="RollByTell"/>).
        /// </summary>
        public GameObject? Teller { get; set; }

        /// <summary>
        /// Whether it rolled since it was settled whose game runs the room, and not only as the room loaded.
        /// </summary>
        public bool SinceLoaded { get; set; }

        /// <summary>
        /// How many times each of its actions rolled under the name, by the number of the action, and how many things
        /// each of its state machines told under it (see <see cref="TellRoller"/>).
        /// </summary>
        public Dictionary<int, int> Times { get; } = new();

        /// <summary>
        /// How many songs it began (see <see cref="RollForSong"/>).
        /// </summary>
        public int Song { get; set; }

        /// <summary>
        /// Whether a song of its goes on: begun and not rested after yet.
        /// </summary>
        public bool SongGoesOn { get; set; }

        /// <summary>
        /// How many waits the song that goes on rolled.
        /// </summary>
        public int SongWaits { get; set; }

        /// <summary>
        /// How many numbers of its walk it rolled (see <see cref="RollForWalk{T}"/>).
        /// </summary>
        public int Walks { get; set; }

        /// <summary>
        /// How many times it bounced off what it hit (see <see cref="RollForBounce"/>).
        /// </summary>
        public int Bounces { get; set; }

        /// <summary>
        /// How many times it rolled the way that a corpse or its pieces fly (see <see cref="RollForCorpse"/>).
        /// </summary>
        public int Corpses { get; set; }
    }
}
