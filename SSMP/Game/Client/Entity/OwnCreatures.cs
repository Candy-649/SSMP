using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The creatures, which every game runs by itself as the room's own: those that the registry lists (see
/// <see cref="EntityRegistry"/>). The game runs each one in every game as it runs it for a player alone, and only what
/// decides it is shared: what it rolls, by its place in the room (see SharedDice), the hits it takes, as the room's own
/// objects take them (see CoopHits.IsRoomObject), and the state that the scene host's game has it in (see
/// CoopSave.OwnCreatures).
///
/// Begun as a trial of keeping to the game's own creature and sending what is listed, rather than showing a copy of it
/// whose every state machine the mod has to teach (the user, 11-14; 11-15).
///
/// The rocks that a boss's fight lets fall are run so too, though they have no health. Which ones fall is the fight's
/// own roll, the same in every game, and each one's steps are the scene host's as a creature's are.
///
/// The scene host's game decides every way of a boss that goes by where the players are, and whom it goes after; every
/// other game plays each move that comes from there itself, with the same dice, rather than deciding it (the user,
/// 11-15). Its parts with state machines of their own, like the hands of a boss and the blades on them, which leave it
/// as the fight wakes them and aim at the player it goes after, each roll under their own place in the room as the
/// creature does, go after whom the creature goes after, and take the steps by which they look at a player from the
/// scene host's game as the creature does (see CoopSave.OwnCreatures).
/// </summary>
internal static class OwnCreatures {
    /// <summary>
    /// The creatures of the rooms loaded now, with their scenes and their places in them as the rooms loaded them.
    /// </summary>
    private static readonly Dictionary<GameObject, (string Scene, string Place)> Creatures = new();

    /// <summary>
    /// The parts of the creatures that have state machines of their own, with the creature that each is of, its scene
    /// and its place in the room, as the room loaded them: the silk boss's hands leave it as the fight wakes them, with
    /// the blades on them, and hang in the room by themselves after.
    /// </summary>
    private static readonly Dictionary<GameObject, (GameObject Creature, string Scene, string Place)> Parts = new();

    /// <summary>
    /// What hangs under the creatures as the rooms loaded them, with its scene and its place in the room then, as their
    /// parts are named (see <see cref="PieceOf"/>), and by that scene and place: the points between which a flying
    /// creature goes on its round, which it lets go of into the room as it starts, where they hang among the points of
    /// the other creatures of the same name, in an order of their own in each game.
    /// </summary>
    private static readonly Dictionary<GameObject, (string Scene, string Place)> Pieces = new();

    /// <inheritdoc cref="Pieces"/>
    private static readonly Dictionary<(string Scene, string Place), GameObject> PiecesAt = new();

    /// <summary>
    /// The creatures of their own that hang under a creature that every game runs by itself, as the room loaded them:
    /// the bats of a flock, the wasps that a hive keeps, the group of creatures that a black thread core lets out.
    /// Neither they nor anything under them is of the creature above: taken as its parts, a creature under another was
    /// both a part of that one and a creature of its own, and what asked whose it was found the one above.
    /// </summary>
    private static readonly HashSet<GameObject> CreaturesUnder = new();

    /// <summary>
    /// The state machines of the creatures, and of their parts, that each game runs by itself for its own player alone
    /// (see EntityRegistryEntry.EachGameFsms), like the one that feels the player that the creature grabs: no game
    /// takes or tells the steps of another's (see CoopSave.OnOwnCreatureStep).
    /// </summary>
    private static readonly HashSet<PlayMakerFSM> EachGame = [];

    /// <summary>
    /// The creatures that fight the room's creatures beside the players (see EntityRegistryEntry.FightsCreatures).
    /// </summary>
    private static readonly HashSet<GameObject> Fighters = [];

    /// <summary>
    /// The corpses that the creatures here left as they died, with the creature of each. The game makes a creature's
    /// corpse ahead of time under it, and lets go of it as the creature dies (EnemyDeathEffects.EmitCorpse), into the
    /// room or under the creature's parent, where nothing tells whose it was (see <see cref="LetsOutSummon"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject> Corpses = new();

    /// <summary>
    /// The creatures that come out in every game where they are out in another (see
    /// EntityRegistryEntry.ComesOutAsThere), those that fight the room's creatures among them.
    /// </summary>
    private static readonly HashSet<GameObject> ComingOut = [];

    /// <summary>
    /// The bodies that the creatures here hang on which their state machines move, by the creature (see
    /// <see cref="BodyOf"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, Transform> Bodies = new();

    /// <summary>
    /// The state machines of the creatures that each game runs by itself for its own player from a state on, with that
    /// state (see EntityRegistryEntry.EachGameFrom): the end of a boss that takes the player's character, which each
    /// game plays on its own player (the user, 11-26; see BossRoomCoop.Endings). Taken by the scene host's steps, it
    /// went as the scene host's player did in it: bound when they bound, and a game whose player had yet to bind
    /// followed the scene host's on. Once it is in that state, it is one of <see cref="EachGame"/> until the room is
    /// left, as the parry boss's end, which a missed parry takes back into its fight, never comes back to the steps of
    /// the scene host's, and so is every other state machine of the creature and of its parts (see
    /// <see cref="BeginsEachGamePart"/>).
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, string> EachGameFrom = new();

    /// <summary>
    /// The state machines of the creatures that every game runs by itself with states where each player has a try of
    /// their own (see EntityRegistryEntry.Tries), with those states and the event of a success out of each.
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, Dictionary<string, string>> Tries = new();

    /// <summary>
    /// The health of the creatures whose FSMs keep it instead of a HealthManager, which each game reads by itself for
    /// the bar, as their parts take the blows of every player in every game (see FsmHealth).
    /// </summary>
    private static readonly List<FsmHealth> KeptHealths = [];

    /// <summary>
    /// How many there are.
    /// </summary>
    public static int Count => Creatures.Count;

    /// <summary>
    /// The creatures of the rooms loaded now, with their scenes and places as the rooms loaded them, including those
    /// that died since.
    /// </summary>
    public static IEnumerable<KeyValuePair<GameObject, (string Scene, string Place)>> All => Creatures;

    /// <summary>
    /// The creatures whose death this game has told or taken, the boss whose death the game leaves to its state
    /// machines among them, which takes no blow as its last and dies more than once.
    /// </summary>
    private static readonly HashSet<GameObject> Dead = [];

    /// <summary>
    /// How many deaths of each creature this game played, its own and those that it was told, which numbers the word
    /// of each death (see <see cref="CountDeath"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, ulong> Deaths = new();

    /// <summary>
    /// Whether this game is the scene host's, null while that is not settled yet; set by the ClientManager.
    /// </summary>
    public static Func<bool?>? SceneRole { get; set; }

    /// <summary>
    /// The game that runs each creature that was handed from one game to another (see CoopSave.OwnRunners): the game of
    /// the player that it goes after, which decides every step of it that looks at the players and whom it goes after,
    /// as the scene host's did, until it turns to another player, whose game it hands it to then (the user, 12-20). One
    /// never handed over is the scene host's, and so is one whose runner left the room.
    /// </summary>
    private static readonly Dictionary<GameObject, Runner> Runners = new();

    /// <summary>
    /// The game that runs a creature that was handed over (see <see cref="Runners"/>).
    /// </summary>
    /// <param name="Player">The player of that game.</param>
    /// <param name="Here">Whether it is this game.</param>
    /// <param name="Number">The number of the handover that gave it to them, which only a later one goes past.</param>
    public readonly record struct Runner(ushort Player, bool Here, ulong Number);

    /// <summary>
    /// The game that runs a creature that was handed over, or null for one that the scene host's game runs (see
    /// <see cref="Runners"/>).
    /// </summary>
    public static Runner? RunnerOf(GameObject creature) {
        return Runners.Count > 0 && Runners.TryGetValue(creature, out var runner) ? runner : null;
    }

    /// <summary>
    /// Notes the game that runs a creature, as it is handed to it (see <see cref="Runners"/>).
    /// </summary>
    public static void SetRunner(GameObject creature, Runner runner) {
        Runners[creature] = runner;
    }

    /// <summary>
    /// Gives a creature back to the scene host's, as it was handed to a player who is not in the room any more (see
    /// <see cref="Runners"/>).
    /// </summary>
    public static void ForgetRunner(GameObject creature) {
        Runners.Remove(creature);
    }

    /// <summary>
    /// The creatures that this game runs as they were handed to it, and those that the games of other players run (see
    /// <see cref="Runners"/>), with their runners.
    /// </summary>
    public static IEnumerable<(GameObject Creature, Runner Runner)> AllRunners() {
        foreach (var pair in Runners) {
            yield return (pair.Key, pair.Value);
        }
    }

    /// <summary>
    /// Gives each creature that the game of a player ran back to the scene host's, as that player left the room or the
    /// game (see <see cref="Runners"/>), returning those creatures.
    /// </summary>
    public static List<GameObject> ForgetRunnerOf(ushort player) {
        var given = new List<GameObject>();
        foreach (var pair in Runners) {
            if (pair.Value.Player == player && !pair.Value.Here) {
                given.Add(pair.Key);
            }
        }

        foreach (var creature in given) {
            Runners.Remove(creature);
        }

        return given;
    }

    /// <summary>
    /// The state machine that goes into a step of the scene host's creature now, and the state that the step goes to
    /// (see CoopSave.OnOwnCreature). Nothing here holds back the way into it; what the state does once it is in goes
    /// as anything else of the creature here does.
    /// </summary>
    public static (HutongGames.PlayMaker.Fsm Fsm, string State)? SceneHostsStep { get; set; }

    /// <summary>
    /// Whether a state machine goes into a step of the scene host's creature now (see <see cref="SceneHostsStep"/>).
    /// </summary>
    public static bool PlaysSceneHostsStep(HutongGames.PlayMaker.Fsm fsm) {
        return SceneHostsStep is { } step && step.Fsm == fsm;
    }

    /// <summary>
    /// A creature that takes a step that another game took, with a stand-in for the player that it goes after, put
    /// where that game had them as it took the step, or as far beside the creature as there (see CoopSave's
    /// SeeTargetAsTold). As the step starts, the creature's looks at where that player is, its turn to them, a
    /// distance, an aim, look at the stand-in (see GamePatcher.EnemyTargeting): a judgment by where the players are is
    /// the scene host's game's, and each game has the players a little elsewhere. Set into its stun, the knight turned
    /// to the player that it went after and sprang off backwards; where the partner's game had the user on its other
    /// side, it sprang off the other way (the partner's log of 11-19, 20:39:14.575; the user).
    /// </summary>
    public static (GameObject Creature, GameObject There)? TargetThere { get; private set; }

    /// <summary>
    /// The stand-in of <see cref="TargetThere"/>, made once.
    /// </summary>
    private static GameObject? _targetThere;

    /// <summary>
    /// A stand-in for the player that the creature of <see cref="TargetThere"/> goes after, put where the game whose
    /// step it takes had them stand as it took the step, for the parts of the room that the creature sets off as the
    /// step starts, or where the scene host's game had them as such a part went into a look of its own there (see
    /// CoopSave.PartLooks): what such a part lays out round that player as it is set off, like the spears of the
    /// conductor or the needles of the weaver, goes where that game laid it out (see GamePatcher.EnemyTargeting; the
    /// user, 12-02). Null while no creature starts such a step, or where the step says no place.
    /// </summary>
    public static GameObject? TargetStood { get; private set; }

    /// <summary>
    /// The stand-in of <see cref="TargetStood"/>, made once.
    /// </summary>
    private static GameObject? _targetStood;

    /// <summary>
    /// A stand-in for the creature that the creature of <see cref="TargetThere"/> fights, if it is one that fights the
    /// room's creatures (see CoopSave.OwnFighters), put where the game whose step it takes had that one, as the
    /// stand-in of <see cref="TargetThere"/> is for a player. Null where the step says no place, and while no such
    /// creature starts one.
    /// </summary>
    public static GameObject? FoughtThere { get; private set; }

    /// <summary>
    /// The stand-in of <see cref="FoughtThere"/>, made once.
    /// </summary>
    private static GameObject? _foughtThere;

    /// <summary>
    /// Has a creature look at a place for the player that it goes after, as it starts a step that another game took
    /// (see <see cref="TargetThere"/>), and what it sets off where that game had them stand, if it says (see
    /// <see cref="TargetStood"/>), and at a place for the creature that it fights, if it says (see
    /// <see cref="FoughtThere"/>), until <see cref="SeeTargetHere"/>.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="place">Where that game had the player.</param>
    /// <param name="stood">Where that game had the player stand, or null for a look of no step.</param>
    /// <param name="fought">Where that game had the creature that it fights, or null for none.</param>
    public static void SeeTargetThere(
        GameObject creature,
        Vector3 place,
        Vector3? stood = null,
        Vector3? fought = null
    ) {
        TargetThere = (creature, StandIn(ref _targetThere, "Where another game had the player", place));
        TargetStood = stood is { } at ? StandIn(ref _targetStood, "Where another game had the player stand", at) : null;
        FoughtThere = fought is { } there
            ? StandIn(ref _foughtThere, "Where another game had the creature fought", there)
            : null;
    }

    /// <summary>
    /// Puts a stand-in at a place, made the first time it is asked for.
    /// </summary>
    private static GameObject StandIn(ref GameObject? standIn, string name, Vector3 place) {
        if (standIn == null) {
            standIn = new GameObject(name);
            UnityEngine.Object.DontDestroyOnLoad(standIn);
        }

        standIn.transform.position = place;
        return standIn;
    }

    /// <summary>
    /// Has the creature that looked at a place for the player that it goes after look at that player again (see
    /// <see cref="SeeTargetThere"/>), or one look at the place again that it looked at before that (see
    /// <see cref="TargetSeen"/>).
    /// </summary>
    /// <param name="outer">The creature that looked at a place before, the place, where the player stood there, and
    /// where the creature that it fights was, or null for none.</param>
    public static void SeeTargetHere(
        (GameObject Creature, Vector3 Place, Vector3? Stood, Vector3? Fought)? outer = null
    ) {
        TargetThere = null;
        TargetStood = FoughtThere = null;
        if (outer is { } seen) {
            SeeTargetThere(seen.Creature, seen.Place, seen.Stood, seen.Fought);
        }
    }

    /// <summary>
    /// The creature that looks at a place now for the player that it goes after, with the place, where the player
    /// stood there and where the creature that it fights was (see <see cref="TargetThere"/>,
    /// <see cref="TargetStood"/>, <see cref="FoughtThere"/>), to look there again after another has looked (see
    /// <see cref="SeeTargetHere"/>).
    /// </summary>
    public static (GameObject Creature, Vector3 Place, Vector3? Stood, Vector3? Fought)? TargetSeen =>
        TargetThere is { } there
            ? (there.Creature, there.There.transform.position,
               TargetStood != null ? TargetStood.transform.position : null,
               FoughtThere != null ? FoughtThere.transform.position : null)
            : null;

    /// <summary>
    /// Where a creature looks here for a player whom another game had beside its own: where they stood, on each way of
    /// the two on which that is on the same side of the creature here as there, so that what it does comes at them,
    /// else as far beside it as there, so that what it does goes the way that it went there.
    /// </summary>
    /// <param name="here">Where the creature is here.</param>
    /// <param name="stood">Where the player stood.</param>
    /// <param name="beside">Where the other game had the player, from its creature.</param>
    public static Vector3 OnTheSideTold(Vector3 here, Vector3 stood, Vector2 beside) {
        return new Vector3(
            (stood.x - here.x) * beside.x > 0f ? stood.x : here.x + beside.x,
            (stood.y - here.y) * beside.y > 0f ? stood.y : here.y + beside.y,
            here.z
        );
    }

    /// <summary>
    /// For a creature that dies, where its death looks at the player, as the word of the death tells (see
    /// <see cref="SeeTargetAtDeath"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, Vector3> DeathLooks = new();

    /// <summary>
    /// The stand-in of <see cref="DeathLooks"/>, made once.
    /// </summary>
    private static GameObject? _deathThere;

    /// <summary>
    /// Has the first look at the player of the death of a creature, its own or a part's, look at the place that the
    /// word of its death tells, in the game that tells it as in every other (see CoopSave's DeathLookHere), as a step
    /// that another game took looks as it starts (see <see cref="TargetThere"/>), but whenever that look comes: the
    /// knight's body waits a frame, then turns to the player that the knight went after and falls away from them. Each
    /// game has the players a little elsewhere, and where one stood by the creature, it fell the other way in the other
    /// game (the user, 11-20).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="place">Where the word of its death says that it looks.</param>
    public static void SeeTargetAtDeath(GameObject creature, Vector3 place) {
        DeathLooks[creature] = place;
    }

    /// <summary>
    /// Has a creature that did not die after all, like a boss at the end of a phase, look at the player where they are
    /// (see <see cref="SeeTargetAtDeath"/>).
    /// </summary>
    public static void ForgetDeathLook(GameObject creature) {
        DeathLooks.Remove(creature);
    }

    /// <summary>
    /// The stand-in where the death of the creature that an object is, or is a part of, looks at the player first, if
    /// it died and has not looked yet (see <see cref="SeeTargetAtDeath"/>).
    /// </summary>
    /// <param name="looker">The object that looks.</param>
    public static GameObject? DeathLookOf(GameObject looker) {
        if (DeathLooks.Count == 0 || DyingOf(looker) is not { } dying) {
            return null;
        }

        if (_deathThere == null) {
            _deathThere = new GameObject("Where another game had the player at a death");
            UnityEngine.Object.DontDestroyOnLoad(_deathThere);
        }

        _deathThere.transform.position = DeathLooks[dying];
        return _deathThere;
    }

    /// <summary>
    /// What died whose death an object looks in, if a look of that death waits (see <see cref="SeeTargetAtDeath"/>):
    /// the object itself or what it is under, up to its creature, like a part with health of its own, whose death is
    /// told by the part, or else the creature that it is of. The part's death looked at the player it went after in
    /// every game, as the look waited for the creature (review of b6b27b5).
    /// </summary>
    /// <param name="looker">The object that looks.</param>
    private static GameObject? DyingOf(GameObject looker) {
        for (var current = looker.transform; current != null; current = current.parent) {
            if (DeathLooks.ContainsKey(current.gameObject)) {
                return current.gameObject;
            }

            if (Creatures.ContainsKey(current.gameObject)) {
                break;
            }
        }

        return Owning(looker) is { } creature && DeathLooks.ContainsKey(creature) ? creature : null;
    }

    /// <summary>
    /// Has the death of the creature that an object is, or is a part of, look at the player where they are, once it has
    /// looked where the word of it says (see <see cref="SeeTargetAtDeath"/>).
    /// </summary>
    /// <param name="looker">The object that looked.</param>
    public static void LookedAtDeath(GameObject looker) {
        if (DyingOf(looker) is { } dying) {
            DeathLooks.Remove(dying);
        }
    }

    /// <summary>
    /// Whether the health of a creature that every game runs by itself came to none in the scene host's game, as it
    /// told this game, which follows it, and was given no more here since (see CoopSave.OwnHealth); set by the
    /// CoopSave.
    /// </summary>
    public static Func<HealthManager, bool>? HasNoHealthAsTold { get; set; }

    /// <summary>
    /// Whether a state machine of the room makes what it makes alike in every game, by picks that every game takes
    /// from the one that laid the room out (see CoopSave.RoomLayouts), like the controller of a room of the maze, which
    /// makes the ghosts that haunt the room at the places that it picks (see <see cref="MakesRoomCreature"/>).
    /// </summary>
    public static Func<PlayMakerFSM, bool>? MakesAlike { get; set; }

    /// <summary>
    /// The number of the visit of the room that an object is in, the same in every game (see CoopSave.RoomVisits);
    /// set by the CoopSave.
    /// </summary>
    public static Func<GameObject, int>? VisitOf { get; set; }

    /// <summary>
    /// The step of the dance that a creature dances, where it dances to a machine of the room that every game runs to a
    /// beat of its own (see CoopSave.BeatMachines), or null.
    /// </summary>
    public static Func<GameObject, string?>? BeatOf { get; set; }

    /// <summary>
    /// The parts of the room that make creatures of a kind that every game runs by itself, as found as the room loaded
    /// (see RoomCreatures.FindMakers), which roll under the visit of the room (see <see cref="RoomRollName"/>) and make
    /// what they make in every game alike (see <see cref="MakesRoomCreature"/>, <see cref="LetsOutRoomCreature"/>).
    /// </summary>
    private static readonly HashSet<GameObject> RoomMakers = [];

    /// <summary>
    /// What the name starts with that a thing of the room rolls under from the start of the room (see
    /// <see cref="RoomRollName"/>).
    /// </summary>
    public const string RoomNameStart = "Room ";

    /// <summary>
    /// The name that a thing of the room that goes by no player rolls under from the start of the room, the same in
    /// every game: its room, the number of the room's visit and its place in the room (see CoopSave.RoomVisits).
    /// </summary>
    public static string RoomRollName(GameObject thing) {
        return RoomNameStart + VisitOf?.Invoke(thing).ToString(CultureInfo.InvariantCulture) + " " +
               thing.scene.name + "/" + ScenePath.Get(thing.transform);
    }

    /// <summary>
    /// Notes a part of the room that makes creatures of a kind that every game runs by itself (see
    /// <see cref="RoomMakers"/>).
    /// </summary>
    public static void NoteRoomMaker(GameObject maker) {
        RoomMakers.Add(maker);
    }

    /// <summary>
    /// Whether an object is a part of the room that makes creatures of a kind that every game runs by itself (see
    /// <see cref="RoomMakers"/>).
    /// </summary>
    public static bool IsRoomMaker(GameObject thing) {
        return RoomMakers.Count > 0 && RoomMakers.Contains(thing);
    }

    /// <summary>
    /// The parts of the room that each game runs by itself with nothing told of them (see
    /// <see cref="EntityRegistryEntry.EachGameAlone"/>).
    /// </summary>
    private static readonly HashSet<GameObject> Alone = [];

    /// <summary>
    /// Notes a part of the room that each game runs by itself with nothing told of it (see <see cref="Alone"/>).
    /// </summary>
    public static void TakeAlone(GameObject thing) {
        if (Alone.Add(thing)) {
            Logger.Info($"[Own creatures] '{ScenePath.Get(thing.transform)}' runs in each game by itself, alone");
        }
    }

    /// <summary>
    /// Whether an object is a part of the room that each game runs by itself with nothing told of it (see
    /// <see cref="Alone"/>).
    /// </summary>
    public static bool IsAlone(GameObject thing) {
        return Alone.Count > 0 && Alone.Contains(thing);
    }

    /// <summary>
    /// How many creatures each action of a state machine of the room made in the room so far, by the action, which
    /// names them (see <see cref="NextRoomPlace"/>).
    /// </summary>
    private static readonly Dictionary<string, int> RoomMakes = new();

    /// <summary>
    /// The state machine of a creature that every game runs by itself that a talk of the local player tells its event
    /// now, as a character tells its FSM about a talk (see Talks and CoopSave.OwnTalks).
    /// </summary>
    public static HutongGames.PlayMaker.Fsm? LocalTalk { get; set; }

    /// <summary>
    /// Takes a creature of the room as one that every game runs by itself.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="type">Its kind.</param>
    public static void Take(GameObject creature, EntityType type) {
        if (Creatures.ContainsKey(creature)) {
            return;
        }

        var place = ScenePath.Get(creature.transform);
        var parts = TakeAt(creature, type, place);
        Logger.Info(
            $"[Own creatures] '{place}' ({type}) runs in each game as the room's own, with {parts} part(s) with " +
            "state machines of their own"
        );
    }

    /// <summary>
    /// What starts the place of a summon: a creature that a creature that every game runs by itself made as it ran,
    /// which every game makes by itself and names alike (see <see cref="TakeSummon"/>), rather than a place in the
    /// room, where each game has its own made one at another place among the others.
    /// </summary>
    private const char SummonStart = '%';

    /// <summary>
    /// What stands between the place of a summon and the path of an object of it under it.
    /// </summary>
    private const char SummonPartStart = '|';

    /// <summary>
    /// What made a summon (see <see cref="TakeSummon"/>): the place of the creature that made it, or the path in its
    /// scene of the part of the room that made it (see <see cref="MakesRoomCreature"/>), the state machine, by the name
    /// by which every game knows it (see MachineKeys), and state of the action that made it, with the number of that
    /// action in the state, and the path under the maker of the object whose state machine that is, a shell of the
    /// creature (see <see cref="TakeLetOut"/>), or nothing for the maker itself, by which the scene host's game has a
    /// member who comes in make it too (see CoopSave.OwnSummons).
    /// </summary>
    public readonly record struct SummonMaker(string Place, string Fsm, string State, int Action, string Under) {
        /// <summary>
        /// The maker at the given place that made a summon by the given action.
        /// </summary>
        public static SummonMaker Of(string place, HutongGames.PlayMaker.FsmStateAction action, string under = "") {
            return new SummonMaker(
                place, MachineKeys.Of(action.Fsm.FsmComponent), action.State.Name, MachineKeys.PlaceOf(action), under
            );
        }
    }

    /// <summary>
    /// What made each summon here (see <see cref="SummonMaker"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, SummonMaker> Makers = new();

    /// <summary>
    /// The creature that made each summon here.
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject> SummonedBy = new();

    /// <summary>
    /// The summons made here at the word of the scene host's game for the local player, who came in after their makers
    /// made them there (see <see cref="MakeSummonAsTold"/>), that no action of their maker has made here since (see
    /// <see cref="MakesSummon"/>).
    /// </summary>
    private static readonly HashSet<GameObject> MadeAsTold = [];

    /// <summary>
    /// The summons that no frame here has found on yet: their maker puts them away in the moment in which it makes them
    /// and lets them out later, like the flies of a cocoon. Their state machines ran in that moment, by which they were
    /// taken for ones that had been out and are gone: a player who came into the room was told so of the flies in the
    /// cocoons, and as one broke, its flies were taken away in that player's game, and flew and caught the other player
    /// in the other game alone (both logs of 12-26, 22:31:58.242 and 22:32:21.763).
    /// </summary>
    private static readonly HashSet<GameObject> KeptIn = [];

    /// <summary>
    /// Whether two creatures that every game runs by itself are one, or one of them made the other as its summon (see
    /// <see cref="TakeSummon"/>): what one of them tells the other is the creature's own, as what its parts tell one
    /// another (see CoopSave.OwnTells).
    /// </summary>
    public static bool AreKin(GameObject? one, GameObject? other) {
        return one == other || one != null && other != null &&
            (SummonedBy.TryGetValue(one, out var oneBy) && oneBy == other ||
             SummonedBy.TryGetValue(other, out var otherBy) && otherBy == one);
    }

    /// <summary>
    /// Makes what an action of a creature that every game runs by itself, or of a part of one, makes as it starts,
    /// where that is a creature of a kind that every game runs by itself, as a summon of it (see
    /// <see cref="TakeSummon"/>), the way the action makes it (CreateObject.OnEnter): every game makes its own as its
    /// creature runs, under the name that the action gives it there. One of that name that is here already, made at
    /// the word of the scene host's game for the local player, who came in after it was made there (see
    /// CoopSave.OwnSummons), is the one that the action makes, and so is one made so by the same action of the same
    /// maker as the maker goes through it on its way into a step of the scene host's: such a player's conductor, still
    /// in its first wait as they were told of its step, went through the start that makes its flies at the rolls of
    /// that step, where it made them under other names than there, beside the ones that they were told of (review of
    /// 3653911). Whether the action is such a one.
    /// </summary>
    public static bool MakesSummon(CreateObject action) {
        return Creatures.Count > 0 && action.Fsm?.FsmComponent is { } machine && machine != null &&
               RollsUnderPlace(machine.gameObject) && MakeSummon(
                   machine, action, action.gameObject, action.storeObject,
                   () => MakeAs(action.gameObject.Value, action.spawnPoint, action.position, action.rotation)
               );
    }

    /// <summary>
    /// Has what an action takes out of a pool of the game, where that is a creature of a kind that every game runs by
    /// itself, be a summon as one that an action makes anew is (see <see cref="MakesSummon"/>): the small ones that a
    /// boss calls in wait in a pool, and so do those that a big one throws. What takes them out is a creature, or a
    /// machine of the room that a creature told to, which rolls under what it was told, the same in every game (see
    /// ToldParts). Each game took its own out, which rolled by itself and took the blows of its own player alone.
    ///
    /// The pool gives out what came back to it again. A summon is the room's from here on, and is destroyed as it is
    /// done with: what is known of a creature here, its steps, its blows and its death, is known by its object, and the
    /// next one has another. The pool makes new ones once the ones that it had are used up. Whether the action is such
    /// a one.
    /// </summary>
    /// <param name="take">Takes it out of the pool as the game does.</param>
    /// <param name="action">The action.</param>
    public static bool TakesPooledSummon(Action<SpawnObjectFromGlobalPool> take, SpawnObjectFromGlobalPool action) {
        return Creatures.Count > 0 && action.gameObject.Value is { } prefab && prefab != null &&
               prefab.TryGetComponent<HealthManager>(out _) && action.Fsm?.FsmComponent is { } machine &&
               machine != null && MakeSummon(
                   machine, action, action.gameObject, action.storeObject, () => {
                       take(action);
                       var taken = action.storeObject.Value;
                       ObjectPool.instance.RemoveSpawnedObject(taken);
                       SceneManager.MoveGameObjectToScene(taken, SceneManager.GetActiveScene());
                       return taken;
                   }
               );
    }

    /// <summary>
    /// Makes what an action makes as it starts, as a summon (see <see cref="MakesSummon"/>).
    /// </summary>
    /// <param name="machine">The state machine of the action.</param>
    /// <param name="action">The action.</param>
    /// <param name="makes">What it makes.</param>
    /// <param name="store">Where it keeps what it made.</param>
    /// <param name="make">Makes it as the action does.</param>
    /// <returns>Whether the action makes a summon.</returns>
    private static bool MakeSummon(
        PlayMakerFSM machine,
        HutongGames.PlayMaker.FsmStateAction action,
        HutongGames.PlayMaker.FsmGameObject makes,
        HutongGames.PlayMaker.FsmGameObject store,
        Func<GameObject> make
    ) {
        if (makes.Value is not { } prefab || prefab == null || !EntityRegistry.TryGetEntry(prefab, out var entry) ||
            entry.EachGameAlone) {
            return false;
        }

        var maker = machine.gameObject;
        var isOwn = RollsUnderPlace(maker);
        if (isOwn) {
            SharedDice.NameOwn(maker);
        }

        if ((isOwn ? SharedDice.NextOwnThrowKey(action) : SharedDice.NextToldMakeKey(action)) is not { } key) {
            return false;
        }

        var made = SummonMaker.Of(isOwn ? PlaceOf(maker) : ScenePath.Get(maker.transform), action);
        var named = Find(SceneManager.GetActiveScene().name, SummonStart + key);
        var summon = named ?? (PlaysSceneHostsStep(action.Fsm) ? MadeAsToldBy(made) : null);
        if (summon != null) {
            MadeAsTold.Remove(summon);
            Logger.Info(
                $"[Own creatures] '{made.Place}' makes '{SummonStart + key}' in '{made.State}' of '{made.Fsm}', " +
                (named != null
                    ? "which is here already"
                    : $"which is '{PlaceOf(summon)}', made here as the scene host's game told, on its way into a " +
                      "step of that game")
            );
        } else {
            summon = make();
            TakeSummon(summon, entry.Type, SummonStart + key, made, maker);
        }

        store.Value = summon;
        action.Finish();
        return true;
    }

    /// <summary>
    /// Makes what an action of a state machine of the room that makes what it makes alike in every game makes, where
    /// that is a creature of a kind that every game runs by itself, the way the action makes it (CreateObject.OnEnter):
    /// every game makes its own, and takes it as one that every game runs by itself under a name made of the action and
    /// of how many it made in the room before, the same in every game, as a summon is named (see
    /// <see cref="TakeSummon"/>). Whether the action is such a one.
    ///
    /// Such a machine is a part of the room that makes creatures of that kind (see <see cref="RoomMakers"/>), like the
    /// nest that makes the wasps that it sends out as the room starts, which rolls under the visit of the room, alike
    /// in every game (see CoopSave.RoomVisits). Before, the scene host's game made them alone and told the others, who
    /// made them at its word (the user, 11-30). A member who comes in later is told what made each, as of a summon (see
    /// CoopSave.OwnSummons), of which their game makes only what it has not made already, as the room started there
    /// too; and what it made at that word is the one that the action makes under the same name, which it finds so as it
    /// comes to make the same one (see MakeSummonAsTold, which doesn't count what it made as made by the action).
    ///
    /// Or it is a machine that takes its picks from the player who laid the room out (see <see cref="MakesAlike"/>),
    /// like the controller of a room of the maze, which makes the ghosts that haunt the room at the places that it
    /// picks: a member who comes in later lays the room out as it was laid out for the first one in, and their game
    /// makes each one again under the same name, which the words of the scene host's game wait for (see
    /// CoopSave.OwnSummons). Before, the scene host's game made them alone, and the ghosts of the maze were in that
    /// game only.
    /// </summary>
    public static bool MakesRoomCreature(CreateObject action) {
        if (action.Fsm?.FsmComponent is not { } machine || machine == null) {
            return false;
        }

        var byVisit = IsRoomMaker(machine.gameObject);
        if (!byVisit && (MakesAlike == null || !MakesAlike(machine)) || action.gameObject.Value is not { } prefab ||
            prefab == null || !EntityRegistry.TryGetEntry(prefab, out var entry) || entry.EachGameAlone) {
            return false;
        }

        var place = NextRoomPlace(machine, action);
        if (byVisit) {
            var made = SummonMaker.Of(ScenePath.Get(machine.transform), action);
            var had = Find(machine.gameObject.scene.name, place);
            if (had != null) {
                MadeAsTold.Remove(had);
                Logger.Info(
                    $"[Own creatures] '{made.Place}' makes '{place}' in '{made.State}' of '{made.Fsm}', which is " +
                    $"'{PlaceOf(had)}', made here already"
                );
            } else {
                had = MakeAs(prefab, action.spawnPoint, action.position, action.rotation);
                TakeSummon(had, entry.Type, place, made, machine.gameObject);
            }

            action.storeObject.Value = had;
            action.Finish();
            return true;
        }

        var creature = MakeAs(prefab, action.spawnPoint, action.position, action.rotation);
        var parts = TakeAt(creature, entry.Type, place);
        Logger.Info(
            $"[Own creatures] '{place}' ({entry.Type}), which '{machine.gameObject.name}' made here in " +
            $"'{action.State.Name}' of '{machine.FsmName}' as the room laid itself out, runs in each game as the " +
            $"room's own, made by each, with {parts} part(s) with state machines of their own"
        );
        action.storeObject.Value = creature;
        action.Finish();
        return true;
    }

    /// <summary>
    /// The name of the next creature that an action of a state machine of the room makes, the same in every game: made
    /// of the action and of how many it made in the room before (see <see cref="RoomMakes"/>).
    /// </summary>
    private static string NextRoomPlace(PlayMakerFSM machine, HutongGames.PlayMaker.FsmStateAction action) {
        var made = MachineKeys.OfAction(machine, action);
        RoomMakes.TryGetValue(made, out var before);
        RoomMakes[made] = before + 1;
        return SummonStart + "r." + StableHash.Of(made).ToString("x8", CultureInfo.InvariantCulture) + "." +
               before.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Lets out what a shell of the room made ahead of time to let out as it breaks, where that is a creature of a kind
    /// that every game runs by itself, as the action does, and takes it as one that every game runs by itself, named
    /// as a creature that a part of the room makes is (see <see cref="NextRoomPlace"/>): the shell breaks in every
    /// game, and every game lets out its own, as every game makes what a part of the room makes (see
    /// <see cref="MakesRoomCreature"/>). A member who comes in later is told what let it out, as of a summon (see
    /// CoopSave.OwnSummons), and lets it out of their own shell. Before, the scene host's game let it out alone and
    /// told the others, who let it out at its word. Whether the action is such a one.
    /// </summary>
    /// <param name="letOut">Lets it out as the game does.</param>
    /// <param name="action">The action.</param>
    public static bool LetsOutRoomCreature(
        Action<GetPreInstantiatedGameObject> letOut,
        GetPreInstantiatedGameObject action
    ) {
        if (ShellOf(action.Fsm, action) is not { } shell || shell.prefab == null ||
            !EntityRegistry.TryGetEntry(shell.prefab, out var entry) || entry.EachGameAlone) {
            return false;
        }

        letOut(action);

        // The game lets out what the shell made each time the action starts, the same one, which it let out at the
        // word of the scene host's game for a local player who came in later, too (see MakeSummonAsTold)
        if (shell.InstantiatedGameObject is not { } creature || creature == null) {
            return true;
        }

        MadeAsTold.Remove(creature);
        if (!Has(creature)) {
            var machine = action.Fsm.FsmComponent;
            var made = SummonMaker.Of(ScenePath.Get(machine.transform), action);
            TakeSummon(creature, entry.Type, NextRoomPlace(machine, action), made, machine.gameObject);
        }

        return true;
    }

    /// <summary>
    /// The shell whose creature, made ahead of time, an action lets out (GetPreInstantiatedGameObject.OnEnter), or
    /// null.
    /// </summary>
    public static PreInstantiateGameObject? ShellOf(
        HutongGames.PlayMaker.Fsm fsm,
        GetPreInstantiatedGameObject action
    ) {
        var target = fsm.GetOwnerDefaultTarget(action.target);
        return target != null && target.TryGetComponent<PreInstantiateGameObject>(out var shell) ? shell : null;
    }

    /// <summary>
    /// Lets out what a shell of a creature that every game runs by itself, or of a part of one, made ahead of time to
    /// let out as it breaks, where that is a creature of a kind that every game runs by itself, as the action does, and
    /// takes it as a summon of the creature (see <see cref="TakeLetOut"/>): the creature died in every game, and every
    /// game lets out its own, as the summons that a creature makes as it runs are made by every game (see
    /// <see cref="MakesSummon"/>). Whether the action is such a one.
    /// </summary>
    /// <param name="letOut">Lets it out as the game does.</param>
    /// <param name="action">The action.</param>
    public static bool LetsOutSummon(Action<GetPreInstantiatedGameObject> letOut, GetPreInstantiatedGameObject action) {
        if (Creatures.Count == 0 || ShellOf(action.Fsm, action) is not { } shell || shell.prefab == null ||
            !EntityRegistry.TryGetEntry(shell.prefab, out var entry) || entry.EachGameAlone ||
            OwnerOf(shell.gameObject) is not { } owner) {
            return false;
        }

        letOut(action);

        // The game lets out what the shell made each time the action starts, the same one
        if (shell.InstantiatedGameObject is { } creature && creature != null && !Has(creature)) {
            TakeLetOut(creature, entry.Type, owner, shell, action);
        }

        return true;
    }

    /// <summary>
    /// Takes what a shell of a creature that every game runs by itself let out (see <see cref="LetsOutSummon"/>) as a
    /// summon of the creature, under a name made of the creature's place and of the path of the shell under it, the
    /// same in every game, as the name of a summon is (see <see cref="TakeSummon"/>). Before, nothing took it, as the
    /// summons were those that an action makes anew: each game let out its own, which ran by itself and took the blows
    /// of its own player alone, like the little flyer that the corpse of a shellwood creature lets out as it lands (the
    /// partner's log of 11-28, 16:26:36.668; the user).
    /// </summary>
    /// <param name="creature">What the shell let out.</param>
    /// <param name="type">Its kind.</param>
    /// <param name="owner">The creature whose shell it is.</param>
    /// <param name="shell">The shell.</param>
    /// <param name="action">The action that let it out.</param>
    private static void TakeLetOut(
        GameObject creature,
        EntityType type,
        GameObject owner,
        PreInstantiateGameObject shell,
        GetPreInstantiatedGameObject action
    ) {
        var made = SummonMaker.Of(PlaceOf(owner), action, PathUnder(owner, action.Fsm.FsmComponent.transform));
        var shellPath = made.Place + SummonPartStart + PathUnder(owner, shell.transform);
        var place = SummonStart + "l." + StableHash.Of(shellPath).ToString("x8", CultureInfo.InvariantCulture);
        TakeSummon(creature, type, place, made, owner);
    }

    /// <summary>
    /// The creature that every game runs by itself whose corpse an object is, or is under (see <see cref="Corpses"/>),
    /// or that it is, or is a part of, or null.
    /// </summary>
    private static GameObject? OwnerOf(GameObject thing) {
        return CorpseOwnerOf(thing) is { } creature ? creature : Owning(thing);
    }

    /// <summary>
    /// The creature that every game runs by itself whose corpse an object is, or is under (see <see cref="Corpses"/>),
    /// or null.
    /// </summary>
    private static GameObject? CorpseOwnerOf(GameObject thing) {
        for (var current = thing.transform; Corpses.Count > 0 && current != null; current = current.parent) {
            if (Corpses.TryGetValue(current.gameObject, out var creature)) {
                return creature;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an object is a corpse that a creature that every game runs by itself let go of as it died, or is under
    /// one (see <see cref="Corpses"/>), which every game runs as the game has it (see CoopSave.OnOwnCreatureStep).
    /// </summary>
    public static bool IsOfCorpse(GameObject thing) {
        return CorpseOwnerOf(thing) is not null;
    }

    /// <summary>
    /// The path under a creature that every game runs by itself of an object of it, as the creature has it while it
    /// lives, which a member who comes in later finds under theirs: of its corpse, that the game let go of as it died,
    /// from where the game made it, under the creature itself (EnemyDeathEffects.PreInstantiate; see
    /// <see cref="Corpses"/>).
    /// </summary>
    private static string PathUnder(GameObject creature, Transform thing) {
        // The creature may be gone as its corpse lets out what it made ahead of time: the hanging shellwood flyer was
        // as its corpse landed, and the let-out threw there, which left the little flyer switched on where it was made
        // and the rest of the corpse's state undone, so that it never flew out (the user's Player.log of 11-29; the
        // user)
        for (var current = thing; current != null && current.gameObject != creature; current = current.parent) {
            if (Corpses.TryGetValue(current.gameObject, out var of) && of == creature) {
                var under = ScenePath.GetUnder(current, thing);
                return under.Length == 0 ? current.name : current.name + "/" + under;
            }
        }

        return ScenePath.GetUnder(creature.transform, thing);
    }

    /// <summary>
    /// Makes a summon that the scene host's game made before the local player came in, or a creature that a part of
    /// the room made there (see <see cref="MakesRoomCreature"/>), as the action that made it there makes it (see
    /// <see cref="MakesSummon"/>), or lets it out of the shell that made it ahead of time, as the action that let it
    /// out there does (see <see cref="TakeLetOut"/>), and takes it at its place there.
    /// </summary>
    /// <param name="place">Its place there.</param>
    /// <param name="maker">What made it there.</param>
    /// <returns>The summon, or null where its maker or the action is not here.</returns>
    public static GameObject? MakeSummonAsTold(string place, SummonMaker maker) {
        var own = Find(null, maker.Place);
        if ((own ?? (NamesOwn(null, maker.Place) ? null : ScenePath.Find(maker.Place))) is not { } by ||
            (maker.Under.Length == 0 ? by.transform : by.transform.Find(maker.Under)) is not { } on ||
            MachineKeys.FindOn(on.gameObject, maker.Fsm) is not { } machine ||
            machine.Fsm.GetState(maker.State) is not { } state || maker.Action >= state.Actions.Length) {
            return null;
        }

        GameObject summon;
        EntityRegistryEntry? entry;
        if (state.Actions[maker.Action] is CreateObject action && action.gameObject.Value is { } prefab &&
            EntityRegistry.TryGetEntry(prefab, out entry)) {
            summon = MakeAs(prefab, action.spawnPoint, action.position, action.rotation);
        } else if (state.Actions[maker.Action] is SpawnObjectFromGlobalPool take &&
                   take.gameObject.Value is { } pooled && EntityRegistry.TryGetEntry(pooled, out entry)) {
            summon = MakeAs(pooled, take.spawnPoint, take.position, take.rotation);
        } else if (state.Actions[maker.Action] is GetPreInstantiatedGameObject letOut &&
                   ShellOf(machine.Fsm, letOut) is { } shell && shell.InstantiatedGameObject is { } made &&
                   made != null && EntityRegistry.TryGetEntry(shell.prefab, out entry)) {
            // As the action lets it out (GetPreInstantiatedGameObject.OnEnter)
            made.SetActive(true);
            summon = made;
        } else {
            return null;
        }

        // What a part of the room made there is counted as made here too, so that what this game makes by the action
        // once it runs the room is named after it, as there (see NextRoomPlace); but not one that every game makes by
        // itself as the room starts: the action here names its own by the count, the same as there, and finds this one
        // by its name as it comes to make it (see MakesRoomCreature)
        if (own == null && !IsRoomMaker(machine.gameObject)) {
            var made = MachineKeys.OfAction(machine, state.Actions[maker.Action]);
            RoomMakes.TryGetValue(made, out var before);
            var number = int.Parse(place.Substring(place.LastIndexOf('.') + 1), CultureInfo.InvariantCulture);
            RoomMakes[made] = System.Math.Max(before, number + 1);
        }

        TakeSummon(summon, entry.Type, place, maker, by);
        MadeAsTold.Add(summon);
        return summon;
    }

    /// <summary>
    /// A summon made here at the word of the scene host's game that the given action of the given maker made there and
    /// that no action has made here since, or null (see <see cref="MadeAsTold"/>).
    /// </summary>
    private static GameObject? MadeAsToldBy(SummonMaker made) {
        foreach (var summon in MadeAsTold) {
            if (summon != null && Makers.TryGetValue(summon, out var by) && by == made) {
                return summon;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds which of the summons that their makers keep came out, once a frame (see <see cref="KeptIn"/>).
    /// </summary>
    public static void UpdateKeptIn() {
        KeptIn.RemoveWhere(summon => summon == null || summon.activeInHierarchy);
    }

    /// <summary>
    /// Whether a creature that every game runs by itself has been out here: its state machines ran, and it is no summon
    /// that its maker still keeps (see <see cref="KeptIn"/>).
    /// </summary>
    public static bool HasBeenOut(GameObject creature) {
        return !KeptIn.Contains(creature) &&
               Array.Exists(creature.GetComponents<PlayMakerFSM>(), machine => machine.Fsm.Started);
    }

    /// <summary>
    /// What made a summon here, or null for a creature that is none (see <see cref="Makers"/>).
    /// </summary>
    public static SummonMaker? MakerOf(GameObject creature) {
        return Makers.TryGetValue(creature, out var maker) ? maker : null;
    }

    /// <summary>
    /// Makes what an action that makes an object makes, as the action does (CreateObject.OnEnter,
    /// SpawnObjectFromGlobalPool.OnEnter): at its spawn point, moved by its position and turned as it is or by its
    /// rotation, or else at its position and rotation.
    /// </summary>
    private static GameObject MakeAs(
        GameObject prefab,
        HutongGames.PlayMaker.FsmGameObject spawnPoint,
        HutongGames.PlayMaker.FsmVector3 position,
        HutongGames.PlayMaker.FsmVector3 rotation
    ) {
        var place = Vector3.zero;
        var angles = Vector3.zero;
        if (spawnPoint.Value is { } point && point != null) {
            place = point.transform.position;
            if (!position.IsNone) {
                place += position.Value;
            }

            angles = rotation.IsNone ? point.transform.eulerAngles : rotation.Value;
        } else {
            if (!position.IsNone) {
                place = position.Value;
            }

            if (!rotation.IsNone) {
                angles = rotation.Value;
            }
        }

        return UnityEngine.Object.Instantiate(prefab, place, Quaternion.Euler(angles));
    }

    /// <summary>
    /// Takes a creature that a creature that every game runs by itself made as it ran, its summon, as one that every
    /// game runs by itself too, under the name that the action that made it gave it, the same in every game (see
    /// SharedDice.NextOwnThrowKey): each game makes its own, which rolls under that name, and whose parts are named
    /// after it (the user, 11-25).
    /// </summary>
    /// <param name="creature">The summon.</param>
    /// <param name="type">Its kind.</param>
    /// <param name="place">Its name.</param>
    /// <param name="made">What made it.</param>
    /// <param name="by">The creature, or part of one, or part of the room, that made it.</param>
    private static void TakeSummon(
        GameObject creature,
        EntityType type,
        string place,
        SummonMaker made,
        GameObject by
    ) {
        var parts = TakeAt(creature, type, place);
        Makers[creature] = made;
        SummonedBy[creature] = Owning(by) ?? by;
        KeptIn.Add(creature);
        if (creature.TryGetComponent<HealthManager>(out var health)) {
            OwnLosses.TakeOwedToSummon(health, place);
        }

        Logger.Info(
            $"[Own creatures] '{place}' ({type}), which '{made.Place}' made here in '{made.State}' of '{made.Fsm}', " +
            $"runs in each game as the room's own, made by each, with {parts} part(s) with state machines of their own"
        );
    }

    /// <summary>
    /// Takes a creature as one that every game runs by itself at its place in the room (see <see cref="Take"/>), or
    /// under a name, the same in every game, where every game makes it by itself (see <see cref="TakeSummon"/>,
    /// <see cref="MakesRoomCreature"/>), with what hangs under it (see <see cref="TakeParts"/>). A talk with it goes
    /// through the hook on how a talking character tells its FSM about a talk.
    /// </summary>
    /// <returns>How many parts with state machines of their own it has.</returns>
    private static int TakeAt(GameObject creature, EntityType type, string place) {
        Talks.PutHookInPlace();
        Creatures[creature] = (creature.scene.name, place);
        if (creature.TryGetComponent<EnemyDeathEffects>(out var deathEffects)) {
            deathEffects.CorpseEmitted += corpse => {
                Corpses[corpse] = creature;
                Logger.Info(
                    $"[Own creatures] '{place}' lets go of its corpse '{corpse.name}', which every game runs as the " +
                    "game has it from now on"
                );
            };
        }
        if (EntityRegistry.FightsCreatures(type)) {
            Fighters.Add(creature);
        }

        if (EntityRegistry.ComesOutAsThere(type)) {
            ComingOut.Add(creature);
        }

        if (EntityRegistry.TryGetCarrier(type, out var carrier)) {
            Bodies[creature] = Array.Find(
                creature.GetComponentsInParent<Transform>(true), above => above.name == carrier
            );
        }

        return TakeParts(creature, type, creature.transform);
    }

    /// <summary>
    /// Takes the corpse that the game makes ahead of time under a creature that every game runs by itself, and what is
    /// under it, as of the creature, as the one that is there already as the creature is taken: that of a creature
    /// which is switched off then, like one of a wave whose part of the room comes on later, is made as it comes out
    /// (EnemyDeathEffects.PreInstantiate). Unnamed, what flies off it as it dies went another way in each game
    /// (GamePatcher.OwnCorpses).
    /// </summary>
    public static void TakeCorpse(GameObject creature, GameObject corpse) {
        if (Has(creature) && EntityRegistry.TryGetEntry(creature, out var entry)) {
            TakeParts(creature, entry.Type, corpse.transform);
        }
    }

    /// <summary>
    /// Takes what hangs under a creature that every game runs by itself, from an object of it down, each at its place
    /// on from the creature's: the parts with state machines of their own, with those that each game runs by itself,
    /// and everything else that is named by it in every game (see <see cref="Pieces"/>).
    /// </summary>
    /// <returns>How many parts with state machines of their own there are.</returns>
    private static int TakeParts(GameObject creature, EntityType type, Transform top) {
        var place = Creatures[creature].Place;
        string PlaceOfPart(GameObject part) => IsSummonPlace(place)
            ? place + SummonPartStart + ScenePath.GetUnder(creature.transform, part.transform)
            : place + "/" + ScenePath.Get(part.transform, creature.transform);

        var parts = 0;
        var keepsHealth = false;
        foreach (var machine in top.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var part = machine.gameObject;
            if (part != creature && IsOfCreatureUnder(creature, part)) {
                continue;
            }

            ToldValues.NoteLoaded(machine.Fsm);
            keepsHealth |= machine.FsmName == FsmHealth.PartFsmName;
            if (part != creature && !Parts.ContainsKey(part)) {
                Parts[part] = (creature, creature.scene.name, PlaceOfPart(part));
                parts++;
            }

            if (EntityRegistry.IsEachGameFsm(type, machine.FsmName)) {
                EachGame.Add(machine);
            } else if (part == creature && EntityRegistry.TryGetEachGameFrom(type, machine.FsmName, out var from)) {
                EachGameFrom[machine] = from;
            }

            if (part == creature && EntityRegistry.TryGetTries(type, machine.FsmName, out var tries)) {
                Tries[machine] = tries;
            }
        }

        if (keepsHealth && new FsmHealth(creature) is { KeepsHealth: true } health) {
            KeptHealths.Add(health);
        }

        foreach (var under in top.GetComponentsInChildren<Transform>(true)) {
            var piece = under.gameObject;
            if (piece != creature && !IsOfCreatureUnder(creature, piece)) {
                var at = (creature.scene.name, PlaceOfPart(piece));
                Pieces[piece] = at;
                PiecesAt[at] = piece;
            }
        }

        return parts;
    }

    /// <summary>
    /// The place in the room of something that hung under a creature that every game runs by itself as the room loaded
    /// it, wherever it hangs now, which names it in every game (see <see cref="FindPath"/>), or null for anything
    /// else. A creature lets go of the points of its round into the room, among those of the others of its kind, where
    /// each game has them in another order: the path that they have there named another one in another game.
    /// </summary>
    public static string? PieceOf(GameObject thing) {
        return Pieces.TryGetValue(thing, out var at) ? at.Place : null;
    }

    /// <summary>
    /// What hung under a creature that every game runs by itself at a place in a room as the room loaded it (see
    /// <see cref="PieceOf"/>), or null for no such thing here.
    /// </summary>
    private static GameObject? FindPiece(string scene, string place) {
        return PiecesAt.TryGetValue((scene, place), out var piece) && piece != null ? piece : null;
    }

    /// <summary>
    /// The scene and path that name an object in every game, wherever it hangs now, for a creature that every game runs
    /// by itself, for what hung under one as the room loaded it or as it was made, and for what came under those since;
    /// null for anything else (see <see cref="FindPath"/>). By the path that it has now, a creature that left its wave
    /// in one game and hung under it still in another was not found there: six blows on a handmaiden of an arena took
    /// nothing in the user's game, where it had all its health until it was told dead (both logs of 11-29, 20:32:47).
    /// </summary>
    public static (string Scene, string Path)? PathOf(GameObject thing) {
        if (Creatures.Count == 0) {
            return null;
        }

        for (var current = thing.transform; current != null; current = current.parent) {
            if (Creatures.TryGetValue(current.gameObject, out var at) ||
                Pieces.TryGetValue(current.gameObject, out at)) {
                return (
                    at.Scene,
                    current == thing.transform
                        ? at.Place
                        : at.Place + SummonPartStart + ScenePath.GetUnder(current, thing.transform)
                );
            }
        }

        return null;
    }

    /// <summary>
    /// The object that a path names (see <see cref="PathOf"/>), or null where there is none here.
    /// </summary>
    public static GameObject? FindPath(string scene, string path) {
        if (Creatures.Count == 0) {
            return null;
        }

        if ((FindPiece(scene, path) ?? Find(scene, path)) is { } found) {
            return found;
        }

        var start = path.LastIndexOf(SummonPartStart);
        if (start < 0 || FindPath(scene, path.Substring(0, start)) is not { } above) {
            return null;
        }

        var under = above.transform.Find(path.Substring(start + 1));
        return under != null ? under.gameObject : null;
    }

    /// <summary>
    /// The object that a scene and path from another game name: a creature that every game runs by itself, a part or a
    /// piece of one, or what is under those, by its place (see <see cref="FindPath"/>), and anything else by its path in
    /// the scene as it is now. One that this game took at that place and that is gone here, as the game took a dead
    /// creature away, is not here (see <see cref="NamesOwn"/>).
    /// </summary>
    public static GameObject? FindTold(string scene, string path) {
        return FindPath(scene, path) ?? (NamesOwn(scene, path) ? null : ScenePath.Find(path, scene));
    }

    /// <summary>
    /// Whether a path names a creature that every game runs by itself, a part or a piece of one, or what is under those
    /// (see <see cref="PathOf"/>), as this game took it, here still or gone. One gone is not looked for by its path in
    /// the scene as it is now, which names the next of its name then: the user's game had taken away the first of two
    /// of one name, dead, as a blow of the partner's on it came 0.19 s later, and the second took it, 20 health to 2,
    /// and kept 20 there (both logs of 12-06, 21:51:25.741; the user, 12-08).
    /// </summary>
    public static bool NamesOwn(string? scene, string path) {
        if (Creatures.Count == 0) {
            return false;
        }

        foreach (var at in Creatures.Values) {
            if ((scene == null || at.Scene == scene) && at.Place == path) {
                return true;
            }
        }

        foreach (var at in Parts.Values) {
            if ((scene == null || at.Scene == scene) && at.Place == path) {
                return true;
            }
        }

        foreach (var at in PiecesAt.Keys) {
            if ((scene == null || at.Scene == scene) && at.Place == path) {
                return true;
            }
        }

        var start = path.LastIndexOf(SummonPartStart);
        return start >= 0 && NamesOwn(scene, path.Substring(0, start));
    }

    /// <summary>
    /// The creature that every game runs by itself whose health goes down as something is struck: one that it is, or is
    /// a part of, or that it passes what it takes on to, as the part of the skull king that takes the piercing blows
    /// does, which leaves him as the room starts; null for none.
    /// </summary>
    public static GameObject? OwningHealth(HealthManager health) {
        return Owning(health.gameObject) ??
               (health.sendDamageTo != null ? Owning(health.sendDamageTo.gameObject) : null);
    }

    /// <summary>
    /// Whether an object under a creature is, or hangs under, a creature of its own between them (see
    /// <see cref="CreaturesUnder"/>), which is noted as one.
    /// </summary>
    private static bool IsOfCreatureUnder(GameObject creature, GameObject part) {
        for (var current = part.transform; current.gameObject != creature; current = current.parent) {
            var under = current.gameObject;
            if (CreaturesUnder.Contains(under) || IsCreatureOfItsOwn(under)) {
                CreaturesUnder.Add(under);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object under a creature is a creature of its own: of a kind of the registry (see
    /// EntityRegistry.TryGetEntry), with health of its own, or of a kind without health or kept by its name. A part
    /// named after its creature, like a chain of the crow father, has none, and is a part of it.
    /// </summary>
    private static bool IsCreatureOfItsOwn(GameObject under) {
        return EntityRegistry.TryGetEntry(under, out var entry) &&
               (under.GetComponent<HealthManager>() != null || entry.WithoutHealth || entry.KeepsName(under.name));
    }

    /// <summary>
    /// Whether a place is that of a summon or of a part of one (see <see cref="TakeSummon"/>).
    /// </summary>
    public static bool IsSummonPlace(string place) {
        return place.Length > 0 && place[0] == SummonStart;
    }

    /// <summary>
    /// The place of the summon that a place is of (see <see cref="SummonPartStart"/>).
    /// </summary>
    public static string SummonOf(string place) {
        var part = place.IndexOf(SummonPartStart);
        return part < 0 ? place : place.Substring(0, part);
    }

    /// <summary>
    /// Whether an object is a summon or of one (see <see cref="TakeSummon"/>), which every game names alike.
    /// </summary>
    public static bool IsOfSummon(GameObject thing) {
        return PathOf(thing) is { } at && IsSummonPlace(at.Path);
    }

    /// <summary>
    /// Whether an object is a creature that every game runs by itself.
    /// </summary>
    public static bool Has(GameObject gameObject) {
        return Creatures.Count > 0 && Creatures.ContainsKey(gameObject);
    }

    /// <summary>
    /// The creature that every game runs by itself that an object is, or is a part of, or null, as for what is of a
    /// creature of its own under it (see <see cref="CreaturesUnder"/>).
    /// </summary>
    public static GameObject? Owning(GameObject part) {
        if (Creatures.Count == 0) {
            return null;
        }

        // A part that left the creature is its part still
        if (Parts.TryGetValue(part, out var of)) {
            return of.Creature;
        }

        // A creature is its own, also once it is gone, like the one whose corpse lets out its summon (see PathUnder)
        if (Creatures.ContainsKey(part)) {
            return part;
        }

        for (var current = part.transform; current != null; current = current.parent) {
            if (Creatures.ContainsKey(current.gameObject)) {
                return current.gameObject;
            }

            if (CreaturesUnder.Contains(current.gameObject)) {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an object is, or is a part of, a creature here that fights the room's creatures beside the players (see
    /// <see cref="Fighters"/>).
    /// </summary>
    public static bool FightsCreatures(GameObject part) {
        return Fighters.Count > 0 && Owning(part) is { } creature && Fighters.Contains(creature);
    }

    /// <summary>
    /// Whether a creature here comes out in every game where it is out in another (see <see cref="ComingOut"/>).
    /// </summary>
    public static bool ComesOutAsThere(GameObject creature) {
        return ComingOut.Count > 0 && ComingOut.Contains(creature);
    }

    /// <summary>
    /// What a creature's state machines move through the room, which tells its place, turn and speed: the creature
    /// itself, or the body above it that it hangs on (see EntityRegistryEntry.CarriedBy).
    /// </summary>
    public static Transform BodyOf(GameObject creature) {
        return Bodies.Count > 0 && Bodies.TryGetValue(creature, out var body) ? body : creature.transform;
    }

    /// <summary>
    /// Whether a part of a creature hangs on it with no body of its own, like the head of a machine on its neck: where
    /// it is in the room, it is by where what it hangs on has it.
    /// </summary>
    public static bool HangsOn(GameObject part) {
        return Owning(part) is { } creature && creature != part && part.transform.IsChildOf(creature.transform) &&
               !part.TryGetComponent<Rigidbody2D>(out _);
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, or of a part of one, is one that each game
    /// runs by itself for its own player alone (see <see cref="EachGame"/>).
    /// </summary>
    public static bool RunsInEachGame(PlayMakerFSM machine) {
        return EachGame.Count > 0 && EachGame.Contains(machine);
    }

    /// <summary>
    /// Takes a state machine of a creature that every game runs by itself as one that each game runs by itself from
    /// now on, as it goes into the state from which it does (see <see cref="EachGameFrom"/>), and every other state
    /// machine of the creature and of its parts with it, returning whether it did. The rest of the boss, taking the
    /// scene host's steps still, told the end that this game played by itself to go elsewhere: the count of the
    /// widow's stun, filled by the blows of the scene host's player while she still fought there, stunned her here in
    /// the middle of her end, which took the character of this game's player (review of b18af06..c5de11d).
    /// </summary>
    public static bool BeginsEachGamePart(PlayMakerFSM machine, string toState) {
        if (EachGameFrom.Count == 0 || !EachGameFrom.TryGetValue(machine, out var from) || from != toState ||
            !EachGame.Add(machine)) {
            return false;
        }

        var creature = machine.gameObject;
        EachGame.UnionWith(creature.GetComponents<PlayMakerFSM>());
        foreach (var pair in Parts) {
            if (pair.Value.Creature == creature && pair.Key != null) {
                EachGame.UnionWith(pair.Key.GetComponents<PlayMakerFSM>());
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself is in the end of it that each game plays by
    /// itself on its own player (see <see cref="BeginsEachGamePart"/>).
    /// </summary>
    public static bool IsInEachGamePart(PlayMakerFSM machine) {
        return EachGameFrom.ContainsKey(machine) && EachGame.Contains(machine);
    }

    /// <summary>
    /// Whether a state of a state machine of a creature that every game runs by itself is one where each player has a
    /// try of their own (see <see cref="Tries"/>), with the event of a success out of it.
    /// </summary>
    public static bool IsTry(PlayMakerFSM machine, string state, [NotNullWhen(true)] out string? success) {
        success = null;
        return Tries.Count > 0 && Tries.TryGetValue(machine, out var states) && states.TryGetValue(state, out success);
    }

    /// <summary>
    /// Whether a creature here has states where each player has a try of their own (see <see cref="Tries"/>).
    /// </summary>
    public static bool HasTries => Tries.Count > 0;

    /// <summary>
    /// The health of the creatures here whose FSMs keep it (see <see cref="KeptHealths"/>).
    /// </summary>
    public static IReadOnlyList<FsmHealth> FsmHealths => KeptHealths;

    /// <summary>
    /// Whether a creature that every game runs by itself plays its end in each game by itself (see
    /// <see cref="EachGameFrom"/>).
    /// </summary>
    public static bool PlaysEndInEachGame(GameObject creature) {
        if (EachGameFrom.Count == 0) {
            return false;
        }

        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (EachGameFrom.ContainsKey(machine)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object is a part with state machines of its own of a creature that every game runs by itself (see
    /// <see cref="Parts"/>).
    /// </summary>
    public static bool IsPart(GameObject gameObject) {
        return Parts.Count > 0 && Parts.ContainsKey(gameObject);
    }

    /// <summary>
    /// Whether an object rolls under its place in the room, the same in every game (see <see cref="RollName"/>): a
    /// creature that every game runs by itself, or a part of one with state machines of its own.
    /// </summary>
    public static bool RollsUnderPlace(GameObject gameObject) {
        return Has(gameObject) || IsPart(gameObject);
    }

    /// <summary>
    /// The parts with state machines of their own of the creatures of the rooms loaded now (see <see cref="Parts"/>),
    /// with the creature that each is of.
    /// </summary>
    public static IEnumerable<(GameObject Part, GameObject Creature)> AllParts() {
        foreach (var pair in Parts) {
            yield return (pair.Key, pair.Value.Creature);
        }
    }

    /// <summary>
    /// The creatures of the rooms loaded now, and their parts with state machines of their own (see
    /// <see cref="Parts"/>).
    /// </summary>
    public static IEnumerable<GameObject> AllWithMachines() {
        foreach (var creature in Creatures.Keys) {
            yield return creature;
        }

        foreach (var part in Parts.Keys) {
            yield return part;
        }
    }

    /// <summary>
    /// Whether an object is, or is a part of, a creature that every game runs by itself, in the game that runs it, which
    /// decides for every game whom it goes after and where it goes by where the players are: the game that it was
    /// handed to, the game of the player it goes after (see <see cref="Runners"/>), or else the scene host's.
    /// </summary>
    public static bool RunsHere(GameObject part) {
        return RoleOf(part) == true;
    }

    /// <summary>
    /// Whether an object is, or is a part of, a creature that every game runs by itself, in a game that follows the
    /// game that runs it (see <see cref="RunsHere"/>): it goes after whom that one's goes after, and takes the steps
    /// that go by where the players are from there. The words of the scene host's steps are the words of that game's.
    /// </summary>
    public static bool FollowsSceneHost(GameObject part) {
        return RoleOf(part) == false;
    }

    /// <summary>
    /// Whether this game runs a creature that every game runs by itself, or a part of one (see <see cref="RunsHere"/>):
    /// false where it follows the game that runs it, and null for no such creature, or for one of the scene host's
    /// while it is not settled whether this game is the scene host.
    /// </summary>
    public static bool? RoleOf(GameObject part) {
        if (Creatures.Count == 0 || Owning(part) is not { } creature) {
            return null;
        }

        return Runners.Count > 0 && Runners.TryGetValue(creature, out var runner) ? runner.Here : SceneRole?.Invoke();
    }

    /// <summary>
    /// Whether this game follows the game that runs any creature of the rooms loaded now that is still there and alive
    /// (see <see cref="FollowsSceneHost"/>).
    /// </summary>
    public static bool FollowsAny() {
        foreach (var creature in Creatures.Keys) {
            if (creature != null && !IsMarkedDead(creature) && RoleOf(creature) == false) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Notes the death of a creature that every game runs by itself, which this game tells or takes once, returning
    /// whether it is the first.
    /// </summary>
    public static bool MarkDead(GameObject creature) {
        return Dead.Add(creature);
    }

    /// <summary>
    /// Whether the death of a creature that every game runs by itself was told or taken (see <see cref="MarkDead"/>).
    /// </summary>
    public static bool IsMarkedDead(GameObject creature) {
        return Dead.Count > 0 && Dead.Contains(creature);
    }

    /// <summary>
    /// Notes that a creature that every game runs by itself that died has health again, as its state machines play a
    /// death that it comes back from, like the bell creature that sinks into the ground and comes up again, whose next
    /// death here is told once more (see <see cref="MarkDead"/>; a word of another game's goes by its number, see
    /// <see cref="TakeDeath"/>). A look of its death that never came goes with it: a flyer that a boss calls out, whose
    /// death looks at no player, would have turned for its next swoop to where the one who killed it had stood (see
    /// <see cref="SeeTargetAtDeath"/>).
    /// </summary>
    public static void MarkAlive(GameObject creature) {
        Dead.Remove(creature);
        DeathLooks.Remove(creature);
    }

    /// <summary>
    /// Counts a death of a creature that every game runs by itself that this game tells, returning its number, by
    /// which every other game knows whether it played that death already (see <see cref="TakeDeath"/>).
    /// </summary>
    public static ulong CountDeath(GameObject creature) {
        Deaths.TryGetValue(creature, out var deaths);
        Deaths[creature] = ++deaths;
        return deaths;
    }

    /// <summary>
    /// Takes a death of a creature that every game runs by itself that another game told, by its number there,
    /// returning whether this game has yet to play it: not one that it played already, as its own or at the word of
    /// a third game, which comes again or late. A creature that comes back from its death has health again before such
    /// a word, like the map seller, whose health is set high as her defeat starts, and its death was played once more
    /// (review of cfaf69f; the user's log of 11-21, 21:41:49).
    /// </summary>
    public static bool TakeDeath(GameObject creature, ulong number) {
        if (Deaths.TryGetValue(creature, out var deaths) && deaths >= number) {
            return false;
        }

        Deaths[creature] = number;
        Dead.Add(creature);
        return true;
    }

    /// <summary>
    /// How many deaths of a creature that every game runs by itself this game played, which a member who comes into
    /// the room counts from (see <see cref="SetDeaths"/>).
    /// </summary>
    public static ulong DeathsOf(GameObject creature) {
        return Deaths.TryGetValue(creature, out var deaths) ? deaths : 0;
    }

    /// <summary>
    /// Has this game count the deaths of a creature that every game runs by itself from as many as the scene host's
    /// game played before the local player came in.
    /// </summary>
    public static void SetDeaths(GameObject creature, ulong deaths) {
        Deaths[creature] = deaths;
    }

    /// <summary>
    /// The creature at a place of a scene as the room loaded it, if it is one that every game runs by itself, or the
    /// part with state machines of its own of one there; of any scene of the room for none given, like the creature
    /// that made a summon, which may stand in a part of the room loaded beside it, while what it made is made in the
    /// room itself.
    /// </summary>
    public static GameObject? Find(string? scene, string place) {
        foreach (var pair in Creatures) {
            if (pair.Key != null && (scene == null || pair.Value.Scene == scene) && pair.Value.Place == place) {
                return pair.Key;
            }
        }

        foreach (var pair in Parts) {
            if (pair.Key != null && (scene == null || pair.Value.Scene == scene) && pair.Value.Place == place) {
                return pair.Key;
            }
        }

        return null;
    }

    /// <summary>
    /// The scene and the place by which <see cref="Find"/> finds a creature that every game runs by itself, also once
    /// it is gone.
    /// </summary>
    public static (string Scene, string Place) NameOf(GameObject creature) => Creatures[creature];

    /// <summary>
    /// Whether an object has a place that names it in every game (see <see cref="PlaceOf"/>): a creature that every
    /// game runs by itself, or what hung under one, which keeps it wherever it hangs now, also once the creature is
    /// gone.
    /// </summary>
    public static bool HasPlace(GameObject thing) {
        return Has(thing) || Pieces.ContainsKey(thing);
    }

    /// <summary>
    /// The place of a creature, or of what hung under one (see <see cref="Pieces"/>), as the room loaded it or as it
    /// was made.
    /// </summary>
    public static string PlaceOf(GameObject thing) {
        return (Creatures.TryGetValue(thing, out var at) ? at : Pieces[thing]).Place;
    }

    /// <summary>
    /// The name that a creature, or what hung under one, rolls under, the same in every game (see
    /// SharedDice.RollByName): its place and the number of the visit of its room (see CoopSave.RoomVisits). Of its
    /// place alone, it rolled the same at every visit of the room, from the first roll on (the user, 11-30). One that
    /// dances to a beat rolls under the step of the dance too (see <see cref="BeatOf"/>).
    /// </summary>
    public static string RollName(GameObject creature) {
        return "Own " + VisitOf?.Invoke(creature).ToString(CultureInfo.InvariantCulture) + " " + PlaceOf(creature) +
               BeatOf?.Invoke(creature);
    }

    /// <summary>
    /// Has the death of a creature that every game runs by itself go into the journal of the local player, as the game
    /// has it when a blow of the player's struck it (HealthManager.TakeDamage, by the AwardJournalKill of the
    /// DamageEnemies that struck). A blow of another player is replayed here by a stand-in that is no attack of the
    /// player's, and a death that another game told comes with no blow at all: the creature went into the journal of
    /// the player who killed it only, where a copy of it had gone into both (the user, 11-14).
    /// </summary>
    public static void AwardJournalKill(HealthManager health) {
        health.WillAwardJournalKill = true;
    }

    /// <summary>
    /// Forgets the creatures, as the room is left, with what is known of what the third act does to them.
    /// </summary>
    public static void Clear() {
        Creatures.Clear();
        Runners.Clear();
        Parts.Clear();
        Pieces.Clear();
        PiecesAt.Clear();
        CreaturesUnder.Clear();
        Corpses.Clear();
        Makers.Clear();
        SummonedBy.Clear();
        MadeAsTold.Clear();
        KeptIn.Clear();
        RoomMakes.Clear();
        RoomMakers.Clear();
        Alone.Clear();
        EachGame.Clear();
        Fighters.Clear();
        ComingOut.Clear();
        Bodies.Clear();
        EachGameFrom.Clear();
        Tries.Clear();
        KeptHealths.Clear();
        Dead.Clear();
        Deaths.Clear();
        DeathLooks.Clear();
        OwnLosses.Clear();
        OwnThreads.Clear();
        GamePatcher.ForgetOwnWalks();
    }
}
