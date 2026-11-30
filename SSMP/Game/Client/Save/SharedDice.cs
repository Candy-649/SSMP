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
/// when it does the same thing. The game that set it off decides: a trap that its own player walked into, a bell that
/// its own player struck.
///
/// A mine that its player walks near leaps out, turns, flips and lands a little higher or lower, all by the dice, and
/// each game rolled its own: the mine that went off beside one player lay somewhere else for the other. What goes with
/// it is the state of <see cref="Random"/> as it was set off, and again as each action of a state machine of the room
/// that rolls started. Everything such an action rolls comes out the same from the same state, however many numbers
/// and of whatever kind. The start of each action is written down, and not only the start of the whole, because the
/// game rolls for other things in between that the two games do not do alike: a sound that was played a moment ago is
/// not played again, and the pitch it would have rolled is not rolled.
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
/// had shuffled the list once more than the other (USER 10-13: 骰子先供给给一个列表，还要再客机那边后处理的就不行). So
/// what goes with a shuffle is not its dice but the order it came to, thing by thing, each known by where it is in the
/// scene or by its value. The other game puts the same things of its own list in that order and shuffles nothing (USER
/// 10-13: 为什么不直接同步列表的结果), and goes on from the dice as the shuffle left them, for what is rolled after it
/// in the same moment. A list that doesn't hold the same things over there is shuffled there by itself, with a line in
/// the log.
///
/// It covers only what happens at once, in the same call: what the thing rolls later, after a wait, each game rolls
/// again. This is no seed shared by the room. That was turned down, since each game rolls at its own frame rate and for
/// its own player, so the same seed soon gives different numbers. Here the dice are lent for the one thing and handed
/// back.
///
/// Only an object that is given a name to roll under rolls the same later too, as the things that creatures throw do
/// (<see cref="RollByName"/>): the game that names it for the others rolls a seed for each of the first uses of each of
/// its actions that roll and sends them with the name, and past those each roll comes from the name and how many times
/// that action rolled under it before, whatever the frame rate (see SharedDice.Seeds). A part that a controller of a
/// fight sends off is given one by the word that tells the other game, for as long as it goes; so is a part of the room
/// that a creature tells to go, by what goes with the creature's action (see ToldParts), and a machine of the room for
/// each round that the scene host paces (see CoopSave.PacedMachines). What such a part tells in turn is named after it
/// in every game alike, and rolls from the name alone.
/// </summary>
internal static partial class SharedDice {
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
    /// to take them from what the partner set off.
    /// </summary>
    private static readonly string[] RollingActionNames = [
        "RandomFloat", "RandomFloatV2", "RandomFloatEither", "FloatAddRandom", "RandomInt", "RandomBool",
        "RandomBoolPercent", "RandomVector2", "RandomVector3", "Vector2RandomValue", "RandomlyFlipFloat",
        "RandomlyFlipScale", "RandomlyFlipYScale", "SetRandomRotation", "TranslateRandom", "WaitRandom", "RandomWait",
        "SendRandomEvent", "SendRandomEventV2", "SendRandomEventV3", "SendRandomEventV3ActiveBool",
        "SendRandomEventV4", "SendRandomEventFair", "GetRandomChild", "GetRandomObject", "SelectRandomGameObject",
        "SelectRandomGameObjectV2", "SelectRandomString", "SelectRandomInt", "SelectRandomFloat", "SelectRandomVector3",
        "SelectRandomColor", "ArrayGetRandom", "ArrayShuffle", "SpawnRandomObjects", "SpawnRandomObjectsV2",
        "SpawnRandomObjectsVelocity", "SpawnRandomObjectsRadial", "SpawnRandomObjectsRadialV2", "CreateObjectsRandom",
        "SpawnFromPool", "SpawnFromPoolV2", "CreatePoolObjects", "FlingObject", "FlingObjects", "FlingObjectsV2",
        "FlingObjectsFromGlobalPool", "FlingObjectsFromGlobalPoolV2", "FlingObjectsFromGlobalPoolV3",
        "FlingObjectsFromGlobalPoolVel", "AudioPlayerOneShot", "AudioPlayerOneShotSingle", "AudioPlayRandom",
        "AudioPlayRandomSingle", "PlayRandomSound", "PlayRandomAnimation", "Tk2dSpriteSetIdRandom", "WalkLeftRight"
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
    /// The name that a thing of the room that rolls with no name yet rolls under from then on, as an action of it
    /// starts that rolls, if it goes by no player and rolls alike in every game from the start of the room, or null
    /// (see CoopSave.RoomVisits); set by the CoopSave.
    /// </summary>
    public static Func<FsmStateAction, string?>? RoomRollName { get; set; }

    /// <summary>
    /// <see cref="RollingActionNames"/> as a set, to look an action up by the name of its kind.
    /// </summary>
    private static readonly HashSet<string> RollingActionSet = new(RollingActionNames, StringComparer.Ordinal);

    /// <summary>
    /// The actions of state machines that check something that only the player of their own game has: the crest they
    /// wear, a tool they have on them. What the partner set off is about the partner, and only their game knows these
    /// of them: a creature that turns on a player who binds, unless they wear a crest that binds another way, judged a
    /// bind of the partner by the crest of the player of the game that runs it (USER 10-15, "改成有人治疗就改吧"). So
    /// what the check came to in the game that set the thing off goes with its dice, and the other game takes that
    /// rather than ask its own player, as the player who throws the dice decides what they roll (see
    /// <see cref="OnJudge"/>).
    /// </summary>
    private static readonly Type[] JudgingActionTypes = [typeof(CheckIfCrestEquipped), typeof(CheckIfToolEquipped)];

    /// <summary>
    /// The state machine that plays here what a player of another game set off, with the game's name for the crest
    /// that player wears, or null (see <see cref="JudgeFor"/>).
    /// </summary>
    private static (HutongGames.PlayMaker.Fsm Fsm, string Crest)? _setter;

    /// <summary>
    /// The state machines found to have an action that rolls or that aims at a player (see <see cref="Rolls"/> and
    /// <see cref="Aims"/>), each with which of the two, kept until the room is left. Only what was found is kept: the
    /// actions of a state machine that hasn't woken yet may not be there to look at.
    /// </summary>
    private static readonly Dictionary<HutongGames.PlayMaker.Fsm, (bool Rolls, bool Aims)> FoundMachines = new();

    /// <summary>
    /// The state machine of an entity that rolls with the dice of what is being set off, or null for none. Otherwise
    /// only the room's own state machines do: an entity rolls where the scene host runs it, except for something that
    /// a strike or touch of the other player's has it do (see <see cref="Entity.Entity.PlayHere"/>).
    /// </summary>
    private static HutongGames.PlayMaker.Fsm? _entityFsm;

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
    /// <param name="entityFsm">The state machine of an entity that rolls with these dice too, or null for none.</param>
    /// <param name="byPlayer">Whether the local player set it off, so that what it checks of a player goes with the
    /// dice (see <see cref="RecordKind.Judgment"/>).</param>
    /// <returns>The dice, for <see cref="Throw"/> in the partner's game.</returns>
    public static int[] Record(Action action, HutongGames.PlayMaker.Fsm? entityFsm = null, bool byPlayer = true) {
        var recording = new List<int>(TakeState());
        var lastEntityFsm = _entityFsm;
        Recordings.Add(recording);
        if (!byPlayer) {
            Unjudged.Add(recording);
        }

        _entityFsm = entityFsm ?? lastEntityFsm;
        try {
            action();
        } finally {
            Recordings.Remove(recording);
            Unjudged.Remove(recording);
            _entityFsm = lastEntityFsm;
        }

        return recording.ToArray();
    }

    /// <summary>
    /// Does what the partner set off with the dice their game had as they set it off, and hands this game back its own.
    /// </summary>
    /// <param name="dice">The dice, or null or broken ones for none, which leaves the game to roll its own.</param>
    /// <param name="action">What the partner set off.</param>
    /// <param name="entityFsm">The state machine of an entity that rolls with these dice too, or null for none.</param>
    public static void Throw(IReadOnlyList<int>? dice, Action action, HutongGames.PlayMaker.Fsm? entityFsm = null) {
        if (dice == null || ReadRecords(dice) is not { } records) {
            action();
            return;
        }

        var own = Random.state;
        var (lastThrown, lastRecords, lastTaken, lastEntityFsm) = (_thrown, _records, _taken, _entityFsm);
        Random.state = ToState(dice, 0);
        (_thrown, _records, _taken, _entityFsm) = (
            dice, records, new bool[records.Length], entityFsm ?? lastEntityFsm
        );
        try {
            action();
        } finally {
            (_thrown, _records, _taken, _entityFsm) = (lastThrown, lastRecords, lastTaken, lastEntityFsm);
            Random.state = own;
        }
    }

    /// <summary>
    /// How many plays of what a player of another game set off are going on here (see <see cref="JudgeFor"/>).
    /// </summary>
    private static int _playsForOthers;

    /// <summary>
    /// Whether what a player of another game set off is being played here, with the dice their game had (see
    /// <see cref="Throw"/>) or as it is told (see <see cref="JudgeFor"/>): what it does plays out as it did there, and
    /// nothing of this game's own should be decided in the middle of it.
    /// </summary>
    public static bool PlaysAnotherGame => _thrown != null || _playsForOthers > 0;

    /// <summary>
    /// Plays here what a player of another game set off on a state machine, where a check of the crest that player
    /// wears that came with no answer of their game (see <see cref="RecordKind.Judgment"/>) is answered by the crest
    /// that every game is told they wear: what their game sent without dice, because its copy could not play it there
    /// at once, or what their copy did not come to there. While it plays, <see cref="PlaysAnotherGame"/> says so.
    /// </summary>
    /// <param name="fsm">The state machine, or null for none.</param>
    /// <param name="crest">The game's name for the crest that the player wears, or null if it is not known.</param>
    /// <param name="action">What the player set off.</param>
    public static void JudgeFor(HutongGames.PlayMaker.Fsm? fsm, string? crest, Action action) {
        _playsForOthers++;
        var last = _setter;
        if (fsm != null && crest != null) {
            _setter = (fsm, crest);
        }

        try {
            action();
        } finally {
            _setter = last;
            _playsForOthers--;
        }
    }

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
    /// many times that action rolled under it before. A part that a controller of a fight sends off is given one by the
    /// word that tells the other game (see CoopSave.ShownParts), and keeps it until it is given another or the room is
    /// left.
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
            table = RollTable(gameObject, false, false);
        }

        if (table != null) {
            seeds?.Add(name, table);
            SayTable(gameObject, name, table, rolledHere);
        }

        NamedRollers[gameObject] = new NamedRoller(name, table);
    }

    /// <summary>
    /// Whether an object of the room rolls under a name now.
    /// </summary>
    public static bool RollsByName(GameObject gameObject) {
        return NamedRollers.Count > 0 && NamedRollers.ContainsKey(gameObject);
    }

    /// <summary>
    /// The name an object of the room rolls under now, or null if it rolls with the game's own dice.
    /// </summary>
    public static string? NameOf(GameObject gameObject) {
        return NamedRollers.Count > 0 && NamedRollers.TryGetValue(gameObject, out var named) ? named.Name : null;
    }

    /// <summary>
    /// How many times each action of an object rolled under the name it rolls under, as pairs of the number of the
    /// action and the times, in the order of the numbers, and how many things it told, under a number of no action:
    /// the same in another game whose object rolled and told alike. Empty for an object that rolls with the game's own
    /// dice.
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

        if (named.Tells > 0) {
            counts.Add(TellsCount);
            counts.Add(named.Tells);
        }

        return counts;
    }

    /// <summary>
    /// Has an object that rolls under a name go on from how many times each of its actions rolled in another game, and
    /// how many things it told there (see <see cref="RollCounts"/>), so that it rolls from there what the object of
    /// that game rolls, and what it tells rolls so too (see <see cref="NextTellName"/>). The boss at the end of the
    /// second act names its strands by how many things it told: a member who came in, who had told none, would see
    /// them elsewhere.
    /// </summary>
    public static void SetRollCounts(GameObject gameObject, List<int> counts) {
        var named = NamedRollers[gameObject];
        named.Times.Clear();
        named.Tells = 0;
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (counts[i] == TellsCount) {
                named.Tells = counts[i + 1];
            } else {
                named.Times[counts[i]] = counts[i + 1];
            }
        }
    }

    /// <summary>
    /// The numbers of the actions of each state machine that started, under which their rolls are counted (see
    /// <see cref="Identify(FsmStateAction, PlayMakerFSM)"/>), written down the first time.
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<int>> MachineRollers = new();

    /// <summary>
    /// The numbers of the actions of the other state machines of the object of each state machine that take steps of
    /// their own (see <see cref="OthersRollers"/>), once all of them started.
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<int>> OtherMachinesRollers = new();

    /// <summary>
    /// The numbers of the actions of the states of a state machine under which their rolls are counted, or null for
    /// one that has not started: one made from a template holds a stand-in of its own until then, whose states have
    /// no actions. What a state machine that one of its states runs (RunFSM) rolls is counted under numbers of its
    /// own states, which are none of these.
    /// </summary>
    private static HashSet<int>? RollersOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!fsm.Started || fsm.FsmComponent is not { } machine) {
            return null;
        }

        if (!MachineRollers.TryGetValue(fsm, out var rollers)) {
            rollers = [];
            foreach (var state in fsm.States) {
                foreach (var action in state.Actions) {
                    rollers.Add(Identify(action, machine));
                }
            }

            MachineRollers.Add(fsm, rollers);
        }

        return rollers;
    }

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
    /// The numbers of the actions of the other state machines of the object of a state machine that take steps of
    /// their own (see <see cref="TakesStepsOfItsOwn"/>), but for its own: their own steps set and match what they
    /// rolled, a moment apart in each game. What the rest of the object rolled, like a state machine that a state runs
    /// or one that each game runs by itself, goes with the steps of any of them, as it did.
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

            if (RollersOf(other.Fsm) is { } rollers) {
                others.UnionWith(rollers);
            } else {
                all = false;
            }
        }

        if (RollersOf(fsm) is { } own) {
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
    /// What roll counts of the object of a state machine (see <see cref="RollCounts"/>) say for that state machine:
    /// all but what its other state machines that take steps of their own rolled (see <see cref="OthersRollers"/>).
    /// </summary>
    public static List<int> RollCountsFor(HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        var others = OthersRollers(fsm);
        return others.Count == 0 ? counts : CountsBut(others, counts).ToList();
    }

    /// <summary>
    /// Whether two roll counts of the object of a state machine, of this game and of another (see
    /// <see cref="RollCounts"/>), say the same for that state machine (see <see cref="RollCountsFor"/>).
    /// </summary>
    public static bool SameRollsOf(HutongGames.PlayMaker.Fsm fsm, List<int> here, List<int> there) {
        var others = OthersRollers(fsm);
        return others.Count == 0
            ? here.SequenceEqual(there)
            : CountsBut(others, here).SequenceEqual(CountsBut(others, there));
    }

    /// <summary>
    /// Has an object that rolls under a name go on from roll counts of another game (see <see cref="SetRollCounts"/>)
    /// as one of its state machines is put to a step of that game, but for the actions of its other state machines
    /// that take steps of their own, which go on from what they rolled here, as their own steps set it (see
    /// <see cref="OthersRollers"/>). The scene host's voice of a roach came from its pick to bark, and set the rolls of
    /// the creature where they were after that pick, so that the pick here, a moment behind, rolled the next number
    /// and the roach ran on, to be pulled back 11.9 units a second later (the user's log of 11-28, 16:43:32.258;
    /// Luminary's, 16:43:32.144).
    /// </summary>
    public static void SetRollCountsOf(GameObject gameObject, HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        var others = OthersRollers(fsm);
        if (others.Count == 0) {
            SetRollCounts(gameObject, counts);
            return;
        }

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
    /// The roll counts of the object of a state machine (see <see cref="RollCounts"/>) but for what its other state
    /// machines rolled, which roll at moments of their own: the controller of the fight with the two dancers, which
    /// every game runs to a beat of its own (see CoopSave.BeatMachines).
    /// </summary>
    public static List<int> MachineRollCounts(HutongGames.PlayMaker.Fsm fsm) {
        var own = RollersOf(fsm)!;
        var counts = RollCounts(fsm.FsmComponent.gameObject);
        var mine = new List<int>();
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (counts[i] == TellsCount || own.Contains(counts[i])) {
                mine.Add(counts[i]);
                mine.Add(counts[i + 1]);
            }
        }

        return mine;
    }

    /// <summary>
    /// Has a state machine whose object rolls under a name go on from the roll counts of another game (see
    /// <see cref="MachineRollCounts"/>), and its other state machines from what they rolled here.
    /// </summary>
    public static void SetMachineRollCounts(HutongGames.PlayMaker.Fsm fsm, List<int> counts) {
        var named = NamedRollers[fsm.FsmComponent.gameObject];
        foreach (var roller in RollersOf(fsm)!) {
            named.Times.Remove(roller);
        }

        named.Tells = 0;
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            if (counts[i] == TellsCount) {
                named.Tells = counts[i + 1];
            } else {
                named.Times[counts[i]] = counts[i + 1];
            }
        }
    }

    /// <summary>
    /// The number under which the roll counts of an object say how many things it told (see <see cref="RollCounts"/>),
    /// which is no action's.
    /// </summary>
    private const int TellsCount = int.MinValue;

    /// <summary>
    /// How many things an object that rolls under a name told under it (see <see cref="NextTellName"/>), or none for
    /// one that rolls with the game's own dice.
    /// </summary>
    public static int TellsOf(GameObject gameObject) {
        return NamedRollers.TryGetValue(gameObject, out var named) ? named.Tells : 0;
    }

    /// <summary>
    /// Has an object that rolls under a name go on from how many things it told in another game, so that what it tells
    /// next rolls under the name that it rolled under there (see <see cref="NextTellName"/>).
    /// </summary>
    public static void SetTells(GameObject gameObject, int tells) {
        NamedRollers[gameObject].Tells = tells;
    }

    /// <summary>
    /// How many more times each action rolled, and how many more things the object told, in some roll counts than in
    /// others (see <see cref="RollCounts"/>), for those that are more, in the same form.
    /// </summary>
    public static List<int> CountsAhead(List<int> counts, List<int> than) {
        var ahead = TimesOf(counts);
        foreach (var (roller, times) in TimesOf(than)) {
            ahead.TryGetValue(roller, out var more);
            ahead[roller] = more - times;
        }

        return CountsOf(ahead);
    }

    /// <summary>
    /// How many more times each action of an object rolled, and how many more things it told, in some roll counts than
    /// in others, for one of its state machines (see <see cref="CountsAhead"/>, <see cref="RollCountsFor"/>): what its
    /// other state machines that take steps of their own rolled is theirs.
    /// </summary>
    public static List<int> CountsAheadOf(HutongGames.PlayMaker.Fsm fsm, List<int> counts, List<int> than) {
        return CountsAhead(RollCountsFor(fsm, counts), RollCountsFor(fsm, than));
    }

    /// <summary>
    /// Roll counts with others added to them (see <see cref="RollCounts"/>), in the same form.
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
    /// The times of each action, and how many things were told, in roll counts (see <see cref="RollCounts"/>).
    /// </summary>
    private static Dictionary<int, int> TimesOf(List<int> counts) {
        var times = new Dictionary<int, int>();
        for (var i = 0; i + 1 < counts.Count; i += 2) {
            times[counts[i]] = counts[i + 1];
        }

        return times;
    }

    /// <summary>
    /// Roll counts of the times of each action and how many things were told (see <see cref="RollCounts"/>), of those
    /// that are more than none.
    /// </summary>
    private static List<int> CountsOf(Dictionary<int, int> times) {
        var rollers = new List<int>(times.Keys);
        rollers.Remove(TellsCount);
        rollers.Sort();
        var counts = new List<int>();
        foreach (var roller in rollers) {
            if (times[roller] > 0) {
                counts.Add(roller);
                counts.Add(times[roller]);
            }
        }

        if (times.TryGetValue(TellsCount, out var tells) && tells > 0) {
            counts.Add(TellsCount);
            counts.Add(tells);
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
    /// songs. A song begins as the creature hears a player play in its range while it has none going (USER 11-15,
    /// "这个小螃蟹只要可以接收到有大黄蜂在范围内弹琴就可以立刻开始第几次唱歌的投骰子"), and when it stops to sing,
    /// how long it sings and how long it rests after all come from the dice of that song ("你必须要保证什么时候停下
    /// 来唱歌，唱多久，甚至两次唱歌之间的cd都要用这次唱歌的随机数设好"). Which song it is goes with each step of the
    /// scene host's creature, and a creature that is put to that step goes on from there ("就靠房主那边同一个动作的回声
    /// 校准就行了"; see CoopSave.OwnCreatures).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="number">Which number of the song is rolled.</param>
    /// <param name="roll">What rolls it, with the game's dice.</param>
    public static void RollForSong(GameObject creature, SongDice number, Action roll) {
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
        var named = NamedRollers[creature];
        if (number == SongDice.Wait && !named.SongGoesOn) {
            named.Song++;
            named.SongWaits = 0;
            Logger.Info($"[Own creatures] '{Entity.OwnCreatures.PlaceOf(creature)}' begins song {named.Song}");
        }

        named.SongGoesOn = number != SongDice.Rest;
        var part = number == SongDice.Wait ? named.SongWaits++ : 0;
        ThrownThings.Rolling(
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
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
        var named = NamedRollers[creature];
        var result = default(T)!;
        ThrownThings.Rolling(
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
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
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
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="bounce">The bounce, which rolls with the game's dice.</param>
    public static void RollForBounce(GameObject creature, Action bounce) {
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
        var named = NamedRollers[creature];
        ThrownThings.Rolling(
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
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
        NamedRollers[creature].Bounces = bounces;
    }

    /// <summary>
    /// Rolls the way that the corpse of a creature that every game runs by itself flies up, in the game's code, from
    /// the creature's name and how many of its corpses rolled one before, the same in every game (see
    /// GamePatcher.RollCorpseWay).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="roll">What rolls the way, with the game's dice.</param>
    public static float RollForCorpse(GameObject creature, Func<float> roll) {
        RollByName(creature, Entity.OwnCreatures.RollName(creature));
        var named = NamedRollers[creature];
        var way = 0f;
        ThrownThings.Rolling(
            ThrownThings.Seed(named.Name, Identify("", nameof(EnemyDeathEffects), "", 0), named.Corpses++),
            () => way = roll()
        );
        return way;
    }

    /// <summary>
    /// The name an object of the room rolls under now if nothing rolled or was told under it yet, or null: a name
    /// that the object was just given for what it is about to do, like a trap that another one tells to go off.
    /// </summary>
    public static string? FreshName(GameObject gameObject) {
        return NamedRollers.Count > 0 && NamedRollers.TryGetValue(gameObject, out var named) &&
               named.Times.Count == 0 && named.Tells == 0
            ? named.Name
            : null;
    }

    /// <summary>
    /// The name that what an object rolling under a name tells next rolls under, made from its own name and how many
    /// things it told under it before, so that every game that gave it the same name makes the same one (see
    /// ToldParts), or null if the object rolls with the game's own dice.
    /// </summary>
    /// <param name="gameObject">The object that tells something.</param>
    public static string? NextTellName(GameObject gameObject) {
        if (NamedRollers.Count == 0 || !NamedRollers.TryGetValue(gameObject, out var named)) {
            return null;
        }

        named.Tells++;
        return named.Name + ">" + named.Tells.ToString(CultureInfo.InvariantCulture);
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
    /// Entity.Action.EntityFsmActions.LooksOnlyAtItsCreature) and chooses no way by it: the two spires of coral that
    /// the brawler of the coral has come up beside it as it slams down read where they hang on it themselves, and came
    /// up at the scene host's step, where the brawler was then: in a game a moment behind it was still in the air, and
    /// they stood there, 3.2 to 8.0 above the ground, at four of its six slams (Luminary's log of 11-29, 19:45:45.211;
    /// USER 12-01 "还有珊瑚精英怪砸地长出来的珊瑚在我朋友那边长在空中").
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
                        (Entity.Action.EntityFsmActions.ChoosesWhereItGoes(action) ||
                         !Entity.Action.EntityFsmActions.LooksOnlyAtItsCreature(action));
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

        foreach (var action in BuzzDice.Keys.Where(action => Left(action.Fsm?.GameObject)).ToList()) {
            BuzzDice.Remove(action);
        }

        foreach (var fsm in FoundMachines.Keys.Where(fsm => Left(fsm.GameObject)).ToList()) {
            FoundMachines.Remove(fsm);
        }

        foreach (var fsm in PastPickers.Keys.Where(fsm => Left(fsm.GameObject)).ToList()) {
            PastPickers.Remove(fsm);
        }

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
    /// Only the actions of objects of the room count. A hit also moves the player who struck and the enemies around,
    /// whose state machines may roll in the same moment, and none of that is done again in the other game: the player
    /// is that game's own, and the enemies roll where the scene host runs them.
    /// </summary>
    private static void OnRollingActionEnter(Action<FsmStateAction> orig, FsmStateAction self) {
        // The start of the action as it would be is made into an action apart from this hook (EnterCall): a lambda in
        // it made its parameters into a closure on every start of an action that rolls, in the whole game
        // A thing that a creature threw rolls by its name, the same in every game (ThrownThings), whatever set it off
        if (ThrownThings.Count > 0 && self.Fsm?.FsmComponent is { } thrownFsm &&
            ThrownThings.TryGetMark(thrownFsm.gameObject, out var mark)) {
            ThrownThings.Rolling(mark.NextRoll(Identify(self, thrownFsm)), EnterCall(orig, self));
            return;
        }

        // A creature that every game runs by itself rolls under its place in the room, the same in every game, from its
        // first roll, and so does each part of it with state machines of its own, under its own place (see
        // OwnCreatures)
        if (Entity.OwnCreatures.Count > 0 && self.Fsm?.FsmComponent is { } ownFsm && ownFsm != null &&
            Entity.OwnCreatures.RollsUnderPlace(ownFsm.gameObject)) {
            RollByName(ownFsm.gameObject, Entity.OwnCreatures.RollName(ownFsm.gameObject));
        } else if (RoomRollName != null && self.Fsm?.FsmComponent is { } roomFsm && roomFsm != null &&
                   !NamedRollers.ContainsKey(roomFsm.gameObject) && RoomRollName(self) is { } roomName) {
            // And a thing of the room that goes by no player under the visit of its room, from its first roll, unless
            // it rolls under another name already (see CoopSave.RoomVisits)
            RollByName(roomFsm.gameObject, roomName);
        }

        // So does an object of the room that was given a name to roll under
        if (NamedRollers.Count > 0 && self.Fsm?.FsmComponent is { } namedFsm && namedFsm != null &&
            NamedRollers.TryGetValue(namedFsm.gameObject, out var named)) {
            var roller = Identify(self, namedFsm);
            named.Times.TryGetValue(roller, out var times);
            named.Times[roller] = times + 1;
            ThrownThings.Rolling(
                SeedFor(named.Name, named.Table, roller, times, namedFsm.gameObject), EnterCall(orig, self)
            );
            return;
        }

        if (Recordings.Count == 0 && _thrown == null || self.Fsm?.FsmComponent is not { } fsm ||
            self.Fsm != _entityFsm && !CoopHits.IsRoomObject(fsm)) {
            orig(self);
            return;
        }

        var action = Identify(self, fsm);

        // A shuffle takes the order the partner's came to, rather than its dice
        if (self is ArrayShuffle shuffle) {
            if (_thrown is { } thrownOrder && TakeOrder(shuffle, thrownOrder, action)) {
                shuffle.Finish();
            } else {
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
        return () => orig(self);
    }

    /// <summary>
    /// Hook for an action that checks something that only the player of its own game has (see
    /// <see cref="JudgingActionTypes"/>). While something set off here is written down, what the check came to is
    /// written down with the dice; while something that the partner set off is done here, the check takes what the
    /// same action came to in their game, of their player, rather than asking this game's player. A check of the crest
    /// that came with no answer is answered by the crest they wear (see <see cref="JudgeFor"/>). Only the actions that
    /// take dice count (see <see cref="OnRollingActionEnter"/>).
    /// </summary>
    private static bool OnJudge(Func<FsmStateAction, bool> orig, FsmStateAction self) {
        if (Recordings.Count == 0 && _thrown == null && _setter == null || self.Fsm is not { } fsm ||
            fsm.FsmComponent is not { } machine || machine == null) {
            return orig(self);
        }

        var counts = fsm == _entityFsm || CoopHits.IsRoomObject(machine);
        var action = counts ? Identify(self, machine) : 0;
        bool answer;
        if (counts && _thrown is { } thrown && TakeRecord(RecordKind.Judgment, action) is { Length: 1 } judged) {
            answer = thrown[judged.Start] != 0;
        } else if (_setter is { } setter && setter.Fsm == fsm && self is CheckIfCrestEquipped crestCheck) {
            answer = crestCheck.Crest?.Value is ToolCrest crest && crest != null && crest.name == setter.Crest;
        } else {
            answer = orig(self);
        }

        if (!counts) {
            return answer;
        }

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
    /// A number for an action that is the same in both games: from the name of its object, of its state machine, of its
    /// state and its place in the state. The copy of an entity is named after the entity with "(Clone)" on the end,
    /// which is left out, as many times as it is there: the copy of something spawned has it twice.
    /// </summary>
    private static int Identify(FsmStateAction action, PlayMakerFSM fsm) {
        var state = action.State;
        var place = state == null ? -1 : Array.IndexOf(state.Actions, action);
        return Identify(WithoutClone(fsm.gameObject.name), fsm.FsmName, state?.Name ?? "", place);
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
        ThrownThings.Rolling(seed, () => result = roll());
        return result;
    }

    /// <summary>
    /// The seed of a run of an action of an object of the room that rolls under a name, an action that rolls on a clock
    /// for as long as its state lasts rather than as it starts (EntityFsmActions.TimedSpawns): from the name and how
    /// many runs of the action came before, the same in every game, each run counted as a roll of the action. Null for
    /// an object that rolls with the game's own dice, and for a creature that every game runs by itself: its steps are
    /// found by how many times its actions rolled (CoopSave.TakeOwnStep), which a run that one game left out, as its
    /// state was left before it updated, would put off.
    /// </summary>
    public static int? NextSeedByName(FsmStateAction action) {
        if (NamedRollers.Count == 0 || action.Fsm?.FsmComponent is not { } fsm || fsm == null) {
            return null;
        }

        var thing = fsm.gameObject;
        if (!NamedRollers.TryGetValue(thing, out var named) ||
            Entity.OwnCreatures.Count > 0 && Entity.OwnCreatures.RollsUnderPlace(thing)) {
            return null;
        }

        var roller = Identify(action, fsm);
        named.Times.TryGetValue(roller, out var times);
        named.Times[roller] = times + 1;
        return SeedFor(named.Name, named.Table, roller, times, thing);
    }

    /// <summary>
    /// For each state machine of a creature that every game runs by itself, or of a part of it, that threw something:
    /// the roll counts it had for it at its last throw (see <see cref="RollCountsFor"/>), and how many times each of
    /// its actions threw at those counts.
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, (uint Counts, Dictionary<int, int> Throws)> OwnThrows = new();

    /// <summary>
    /// The name of the next thing that an action of a creature that every game runs by itself, or of a part of it,
    /// throws as it starts, the same in every game, with no word between them: from the name it rolls under, the number
    /// of the action, the roll counts of the creature for the state machine of the action, which every game has alike,
    /// a step of the scene host's setting them as that game had them (see CoopSave.TakeOwnStep, RollCountsFor): the
    /// other state machines of the creature that take steps of their own, a moment apart in each game, are left out,
    /// as their steps set them. Then how many times the action threw at those counts, as most throws roll nothing and
    /// do not count. With no '|' in it, which starts the path of a part of a thrown thing (see ThrownThings.Find). Null
    /// for any other action.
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
    /// The seed of the next run of an action of a creature that every game runs by itself, or of a part of it, that
    /// throws on a clock for as long as its state lasts (EntityFsmActions.TimedSpawns), the same in every game, as the
    /// name of a throw (see <see cref="NextOwnThrowKey"/>). The run is no roll of its own, as the steps of such a
    /// creature are found by how many times its actions rolled (CoopSave.TakeOwnStep), which a run that one game left
    /// out, as its state was left before it updated, would put off. Null for any other action.
    /// </summary>
    public static int? NextOwnRunSeed(FsmStateAction action) {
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

        var counts = StableHash.Start;
        foreach (var count in RollCountsFor(fsm.Fsm, RollCounts(fsm.gameObject))) {
            counts = StableHash.Add(counts, (uint) count);
        }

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
    /// Takes the state of <see cref="Random"/> as numbers.
    /// </summary>
    private static int[] TakeState() {
        var state = Random.state;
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
    private sealed class NamedRoller(string name, SeedTable? table) {
        /// <summary>
        /// The name, the same in every game.
        /// </summary>
        public string Name { get; } = name;

        /// <summary>
        /// The seeds that the game that named it rolled for the first uses of its actions, or null for none.
        /// </summary>
        public SeedTable? Table { get; } = table;

        /// <summary>
        /// How many times each of its actions rolled under the name, by the number of the action.
        /// </summary>
        public Dictionary<int, int> Times { get; } = new();

        /// <summary>
        /// How many things it told under the name (see <see cref="NextTellName"/>).
        /// </summary>
        public int Tells { get; set; }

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
        /// How many of its corpses rolled the way that they fly up (see <see cref="RollForCorpse"/>).
        /// </summary>
        public int Corpses { get; set; }
    }
}
