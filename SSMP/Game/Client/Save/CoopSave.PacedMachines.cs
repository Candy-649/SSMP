using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Machines of a room that run by themselves on a clock of their own, in a checked two-player save: boxes that drop to
/// be stood on and are ground away, chutes that pour debris, grinders that smash back and forth, vents and columns
/// that puff steam and exhaust that hurt, bolts of lightning that zap over and over while a player is near, spiked
/// pendulums, drifting snowflakes, and lava falls, spiking floors and rubble of fights (found by FsmScan --hazards,
/// USER 10-13). Each game ran its own from the moment it was on, so the two players saw
/// them at different points of their rounds and stood on boxes that weren't there for the other. A player that a
/// grinder caught had their own grinders go back to where they began as they were put back at the last safe place,
/// and only theirs. The user decided (10-06) that both games show these machines the way the scene host's game has
/// them, and that being caught no longer sends them back.
///
/// Every game runs each of them by itself, and none waits for another game's word, the way the controller of the
/// dancers runs to its own beat (see CoopSave.BeatMachines; USER 12-10 "为什么不能两边游戏自己跑着，然后让房主同步过来拍子用于
/// 校准", "这样的好处是没有房主的消息也不会停下", "改吧"). Each round rolls under a name that every game gives it, from the
/// machine, the visit of the room and the number of the round, so what it rolls, later in the round too, comes out the
/// same in every game, and so does what the parts it tells roll (USER 10-13). The scene host's game tells each round
/// it starts, with its number, and a game that follows numbers its own rounds after the nearest of the scene host's
/// and puts its clock right between two rounds where the same round started more than a tenth of a second apart here:
/// a round that started later than the scene host's has the timers that it waits on until its next round end sooner,
/// by a quarter of each at most, and one that started sooner has its next round wait that much before it starts (see
/// <see cref="MachineClock"/>). A round that something else in the room told the machine into is the teller's to put
/// right where the teller keeps in step itself (see <see cref="KeepsInStep"/>): a box that its controller drops, a
/// grinder that the one it goes with sends on, a floor that the creature of a fight spikes. Where the same round of the
/// scene host's came already and started in another state, this one starts there, and a grinder is put where the
/// scene host's was as that round started and takes its next way, since a grinder stopped by a catch in one game, or
/// one that came into the room later, would go on from somewhere else: a grinder keeps a little behind the scene
/// host's for it. Before, a game that followed held each machine at the end of its round until the scene host's word
/// of the next came, and went on by itself only after 10 s without one.
///
/// A grinder that catches a player stops, with the grinders that go with it, until the player is put back at the last
/// safe place, and that only happened in the game of the player it caught. The user decided (10-06) that whoever is
/// caught, they stop in both games: the other game stops the same grinders where they are, and they go on in both once
/// the caught player's go on. A player who went down instead of being put back is never put back, so their grinders go
/// on as they go down, the way enemies go on while a player lies waiting to be stood up (USER 10-06): they can't hurt a
/// player who lies there.
///
/// The machines that send creatures out or fireballs at the players are still the scene host's to pace (see
/// <see cref="MachineKind.WaitsForHost"/>): a game that follows holds each at the end of its round until the scene
/// host's word comes, for as long as it takes, and plays that round with the scene host's dice, as two games that
/// picked otherwise would send out a creature more. So does the controller of a fight, in every state rather than at
/// the starts of rounds (see CoopSave.DirectedFights).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How many of its own rounds and of the scene host's a machine that every game runs by itself keeps (see
    /// <see cref="MachineClock"/>).
    /// </summary>
    private const int MachineRoundsKept = 4;

    /// <summary>
    /// How far, in seconds, a grinder in a game that follows the scene host's keeps behind the scene host's word of
    /// each round, so that the word is here as the grinder starts the round, which puts it where the scene host's was
    /// and on the scene host's way (see <see cref="PutGrinderWhereTheHostsIs"/>).
    /// </summary>
    private const float GrinderBehind = 0.05f;

    /// <summary>
    /// How close, in units, a grinder may be put to the local player when it is put where the scene host's is: one that
    /// would land closer stays where it is, since landing on the player would catch them.
    /// </summary>
    private const float GrinderPutClearance = 0.5f;

    /// <summary>
    /// The state that a grinder goes back to its start from, as the player it caught is put back at the last safe place.
    /// </summary>
    private const string GrinderResetStateName = "Reset";

    /// <summary>
    /// The state in which a grinder picks its next way to go.
    /// </summary>
    private const string GrinderNextWayStateName = "Get Dir";

    /// <summary>
    /// The state that a grinder goes to as it catches the local player, which tells the grinders that go with it to stop.
    /// </summary>
    private const string GrinderCatchStateName = "Buddy?";

    /// <summary>
    /// The FSM of the part of a grinder that notices the local player in it and catches them.
    /// </summary>
    private const string GrinderCatcherFsmName = "Multihitter";

    /// <summary>
    /// The state in which the part of a grinder that catches the local player starts to, as they are in it. It catches
    /// even a player who can't be hurt.
    /// </summary>
    private const string GrinderCatcherStartStateName = "Start Hit?";

    /// <summary>
    /// The state in which a grinder that caught the local player waits for them to be put back at the last safe place.
    /// </summary>
    private const string GrinderHazardHitStateName = "Hazard Hit";

    /// <summary>
    /// The state in which a grinder that was told to stop waits to be told to go on.
    /// </summary>
    private const string GrinderStoppedStateName = "Buddy Stop";

    /// <summary>
    /// The event that stops a grinder where it is, which a grinder that caught the player sends the ones that go with it.
    /// </summary>
    private const string GrinderStopEventName = "BUDDY STOP";

    /// <summary>
    /// The event that sets a stopped grinder going again, by way of its state that sends it on.
    /// </summary>
    private const string GrinderGoEventName = "GO";

    /// <summary>
    /// The event that a grinder that caught the local player waits for, which the game sends everything as it puts the
    /// player back at the last safe place.
    /// </summary>
    private const string GrinderPutBackEventName = "HAZARD RELOAD";

    /// <summary>
    /// How long grinders stopped for the partner wait for them to go on, in seconds: longer than a grinder holds a
    /// player it caught, so that only a word that was lost makes them go on by themselves.
    /// </summary>
    private const float PartnerGrinderStopLimit = 10f;

    /// <summary>
    /// The FSM of a grinder.
    /// </summary>
    private const string GrinderFsmName = "Control";

    /// <summary>
    /// The variables of a grinder that hold the grinders that go with it, which it stops as it catches the player.
    /// </summary>
    private static readonly string[] GrinderGroupVariableNames = ["Buddy", "Buddy 2", "Boss"];

    /// <summary>
    /// The states of a grinder catching the local player, which a stop for the partner leaves alone.
    /// </summary>
    private static readonly HashSet<string> GrinderCatchStateNames =
        new(StringComparer.Ordinal) { GrinderCatchStateName, "Multihitting", GrinderHazardHitStateName };

    /// <summary>
    /// The machines that the scene host paces, each named by what its objects are called and by the states its rounds
    /// start with.
    /// </summary>
    private static readonly MachineKind[] MachineKinds = [
        // Controllers that drop boxes and pour chutes in a pattern, which way going by the side it is set for (see
        // GamePatcher.BoxPassages)
        new(["Grind Plat Control"], "Control", ["Pattern R", "Pattern L", "State 2", "State 3", "State 4"]),

        // The boxes: those of a controller drop when it says, the others by themselves. Which of three looks each
        // round has is rolled. One that drops by itself starts its round with a warning, which goes on into the look
        // in the same round; one of a controller starts it with the look.
        new(["Understore Grind Plat"], "Control", ["Drop Antic", "Choose Sprite"], againFromStateNames: ["Drop Antic"]),

        // Chutes that pour debris, by themselves or when a controller says. Only the pitch of their sound is rolled.
        new(["junk_chute_"], "Control", ["Flow"]),

        // Vents that puff steam that hurts, over and over from the moment they are on, which for most is as their room
        // loads. A player walked through steam that had stopped for the other, or was scalded where the other saw
        // nothing (USER 10-13). The short ones start their rounds with the warning itself, and come first since their
        // name starts like the others'.
        new(["steam_vent_short"], "Control", ["Antic"]),
        new(["steam_vent"], "Control", ["Antic SFX?"]),

        // Timers that send columns of exhaust down and up in turn, one of them only while a player is near, and one
        // that sends up columns of steam while a player is near. The columns only answer their timer.
        new(["Exhaust Column Timer"], "Control", ["Down Antic"]),
        new(["Steam Column Timer"], "Control", ["Start Pause"]),

        // Grinders, in groups that go together, which go through their list of ways without rolling anything
        new(["Understore_Grinder"], "Control", [GrinderNextWayStateName], isGrinder: true),

        // Machines of fights that go round by themselves once they are on, and some of them when the creature tells
        // them to as well (FsmScan --hazards, USER 10-13): the lava falls of one fight, the middle one pouring after a
        // wait it rolls and the two at the sides in a row of their own; the bolts of another that zap over and over
        // while a player is near, after a pause they roll; the floors of a third that spike up, and the fields there
        // that rain rubble. A lava fall's warning goes on into its pour in the same round.
        new(
            ["Lava_Waterfall"], "Control", ["Lava Antic", "Lava 1"], sceneName: "Dock_09",
            againFromStateNames: ["Lava Antic", "Lava Antic2"]
        ),
        new(["Bolt"], "Control", ["Antic"], sceneName: "Coral_29"),
        new(["Spike Floor"], "Control", ["Attack Delay"], sceneName: "Cradle_03"),
        new(["Rubble Field"], "FSM", ["Set Attack", "Set Attack Long"], sceneName: "Cradle_03"),

        // The spear that a fight sets going by itself for one part of the fight, which aims at a player and drops on
        // them over and over until the fight stops it; its round starts as it aims, and it aims again in the same round
        // when the aim comes too close to where the last spear fell. The other spears of the fight go when the creature
        // tells them to (see ToldParts). The scene client's fight never got that far before (USER 10-27).
        new(
            ["Ward Boss Spear Auto"], "Control", ["Aim Hero"], sceneName: "Ward_02_boss", wholeNames: true,
            againFromStateNames: ["Retry"]
        ),

        // Bolts like those of the fight elsewhere, which a player near sets zapping, or a controller of theirs that
        // tells them to in turn as a player comes. The controller has the same name before its own, but no round.
        new(["Zap Worm Lightning"], "Control", ["Antic"]),

        // The nests of the crawl rooms, which drop a bone worm out of the ceiling, picked at random from the room's
        // pool, after a wait they roll, as long as a player is near. The worms run in every game (D109), so the nests
        // of each game would drop others at times of their own; a round starts with the wait. Any player near sets the
        // scene host's nests off, so one here never drops a worm by itself.
        new(["Bone Worm Nest"], "FSM", ["Extra Pause"], waitsForHost: true),

        // The lanterns of a room that summon a fireball over and over as long as any player is in their range, one
        // fireball a round, at the rate the game gives one lantern however many players there are; the fireball is the
        // same in every game, named after the round (USER 11-14, D107). Their only dice is the angle it flies out at.
        // The host's word for the next round can come at any time after the last one, so one here never summons by
        // itself while another game runs the room.
        new(["Wisp Flame Lantern"], "Control", ["Summon Antic"], waitsForHost: true, namesThrows: true),

        // Hazards that move by themselves with dice of their own (FsmScan --hazards): spiked pendulums that swing by
        // an angle and for a time they roll, a round from each swing to the left; and snowflakes that drift down with
        // a look, speeds and a side they roll, break on the ground and drift down again a moment later, a round from
        // each start. A spawner also sends one it picks every so often, which only brings that one's start forward,
        // so the spawner itself is left to each game. Crystals that grow back after being struck are not here: the
        // strike sets their round going in both games, and what they roll after it goes by the strike (CoopHits).
        new(["Spike Pendulum Hanging"], "Control", ["Left"]),
        new(["Drifting Snowflake"], "Control", ["Spawn"]),

        // The sauna of a room with a bench, which drips, puffs steam and thickens its fog after a pause it rolls, over
        // and over: each game had it at its own time, and the players saw the steam come at different times (USER
        // 10-25, "同步一下"). It hurts nobody; it only looks the same in both games now.
        new(["Sauna Control"], "FSM", ["Drip Sequence"], sceneName: "Dock_10"),

        // The machine of the room before the fight with the conductor of the ward that sends husks out again once the
        // fight is won, two at a time that it picks, whenever a player is near and the last two are back under it,
        // dead. The husks run in every game (D109), so the machine of each game would send others than the scene
        // host's, at times of its own; a round starts as it picks.
        new(["Respawn Scene"], "Control", ["Spawn Choice"], sceneName: "Ward_02", wholeNames: true, waitsForHost: true),

        // The summoner of the fights with the giant bone flyer, which sends one of its creatures, picked at random,
        // where a summoning cage landed or the flyer called them. The creatures run in every game (D109), so the
        // summoner of each game would pick one of its own, and the scene host's game would play the others' picks
        // too; a round starts as it picks. The host's word can come before this game's own cage lands, so one here
        // never summons by itself.
        new(["Summon Enemies"], "Control", ["Summon"], wholeNames: true, waitsForHost: true),

        // The controller of the fight with the great centipede, which tells its head and its tail when to come and
        // go, raises the walls of its body and sends its coils through the ground, and goes from one part of the fight
        // to the next by the health of head and tail, which each game has a little otherwise. The other game follows
        // it in every state from the first part of the fight on; the start before that, with the walls coming up, the
        // roar and the word that sets head and tail going, each game has by itself as its player walks in.
        new(
            ["Centipede Control"], "Control", [], sceneName: "Bellway_Centipede_Arena", wholeNames: true,
            ownStateNames: [
                "Init", "Briefly Activate Bell Beast NPC", "Dormant", "Set HP", "Body R Up", "Intro Cam",
                "Body L Down", "Roar Head Up", "Intro Roar", "Intro Roar End", "Start Pause", "Battle Start"
            ]
        ),

        // The controller of the fight with the conductor of the ward, which sends its husks in, wave after wave, goes
        // on to the next wave as they are all back under it, dead, which each game has a moment otherwise, wakes the
        // conductor and holds back the next wave until the conductor tells it that it was struck down to its next
        // part. The other game follows it in every state from the first husk on. The start before that, with the title
        // of the boss, each game has by itself as its player walks in, and so the end after the conductor bursts: the
        // heart that each player takes in their own game, which marks the boss beaten for them, and the gate that
        // opens for them once they took it.
        new(
            ["Boss Scene"], "Control", [], sceneName: "Ward_02_boss", wholeNames: true,
            ownStateNames: [
                "Init", "Idle", "Arena Start", "Shuffle R", "Boss Title", "Encountered Pause", "Encountered Start",
                "Silk Heart", "Battle End", "Open Gate"
            ]
        ),

        // The state machine of the fight with the two drillers of the coral that picks their moves by the dice as both
        // are ready, rests them by the health they have left and calls them to sing to a player's song. The other game
        // follows it in every state from the first move on; before that it waits for the first driller to come out of
        // the ground, as each game has it.
        new(["Boss Scene"], "Boss AI", [], sceneName: "Coral_11", wholeNames: true, ownStateNames: ["Init", "Dormant"]),

        // The controller of the same fight, which calls the two drillers up as a player walks in, kills the last of
        // them as it is struck with no health left, and lets in the giant that mourns it. The drillers run in every
        // game, and the last one dies in the other game by the scene host's word, not at the blow that this
        // controller waits for there to kill it: kept apart from the scene host's, it would wait for good, and never
        // open the gates nor mark the fight won. The other game follows it from the call on, and has the start before
        // it by itself.
        new(
            ["Boss Scene"], "Control", [], sceneName: "Coral_11", wholeNames: true,
            ownStateNames: [
                "Pause", "State", "Ready", "Restart Ready", "Arena Start", "Start Pause", "Start Pause S",
                "All Defeated", "Solo Ready", "Waiting For Pos", "Solo Fight L", "Solo Fight R", "Battle Start S",
                "Battle End S"
            ]
        ),

        // The controller of the fight on the stage that sets off flares over it, whose parts the other game shows as
        // they go up in the scene host's game, and which it holds past the states where it finds its parts (see
        // CoopSave.ShownParts). Only the object of this name, since the flares under it are named after it. The one
        // that bursts the floor open in a row is each game's: it rolls under a name from what the boss tells it (see
        // ToldParts.PassOn), and the boss comes up out of the last of its pick, which a game that held it did not
        // know: the boss came out 5 to 20.7 from where it did in the scene host's game each time (both logs of 11-29).
        new(
            ["Flare Glitter"], "Control", [], sceneName: "Library_13", ownStateNames: ["Init", "Build Array"],
            wholeNames: true, showsParts: true
        ),

        // The controllers of another fight that send spiked balls flying, one for each part of the fight, which tell
        // the balls of their pick which way to fly; the other game shows which ball was told what, and holds its own
        // past the state where each finds the creature (see CoopSave.ShownParts). The balls are never switched on or
        // off, and fly by themselves once told.
        new(
            ["Spike Balls", "Spike Balls P1"], "Control", [], sceneName: "Shellwood_11b_Memory",
            ownStateNames: ["Init"], wholeNames: true, showsParts: true, partsTold: true
        )
    ];

    /// <summary>
    /// The states of <see cref="MachineKinds"/> that a change of state is asked about at all, kept as a set because
    /// the hook this serves is called for every change of state of every state machine in the game.
    /// </summary>
    private static readonly HashSet<string> MachineStateNames = BuildMachineStateNames();

    /// <summary>
    /// The FSMs of the controllers of fights among <see cref="MachineKinds"/>, which a change of state is asked about
    /// in every state.
    /// </summary>
    private static readonly HashSet<string> DirectorFsmNames = new(
        MachineKinds.Where(kind => kind.IsDirector).Select(kind => kind.FsmName), StringComparer.Ordinal
    );

    /// <summary>
    /// The machines here that wait for the scene host's word: the state each waits in, and the state it was about to
    /// start its round with.
    /// </summary>
    private readonly Dictionary<Fsm, (FsmState From, FsmState To)> _heldMachines = new();

    /// <summary>
    /// The clocks of the machines here that every game runs by itself (see <see cref="MachineClock"/>).
    /// </summary>
    private readonly Dictionary<Fsm, MachineClock> _machineClocks = new();

    /// <summary>
    /// The machines here that every game runs by itself that wait a while before their next round, as their last
    /// started sooner than the scene host's: the state each waits in, the state it was about to start its round with,
    /// and until when it waits, in unscaled time.
    /// </summary>
    private readonly Dictionary<Fsm, (FsmState From, FsmState To, float Until)> _clockHolds = new();

    /// <summary>
    /// How many rounds the scene host's word started on each machine here that waits for the word, before anything
    /// here told it into them (see <see cref="HoldMachineRound"/>).
    /// </summary>
    private readonly Dictionary<Fsm, int> _roundsBeforeTells = new();

    /// <summary>
    /// The scene host's words that came while their machine here was in the middle of a round, the newest for each,
    /// which the machine takes as the round ends.
    /// </summary>
    private readonly Dictionary<Fsm, CoopSaveUpdate> _pendingMachineRounds = new();

    /// <summary>
    /// The scene host's words for a controller of a fight here that came while it was still in its own start, every
    /// one as they came, which it goes through as its start ends (see <see cref="TakeWordsOfTheStart"/>).
    /// </summary>
    private readonly Dictionary<Fsm, List<CoopSaveUpdate>> _wordsInStart = new();

    /// <summary>
    /// The number of the newest word taken for each machine from each member, whose words count up by themselves, so
    /// that a word that comes late, after a newer one, is dropped.
    /// </summary>
    private readonly Dictionary<(Fsm, ushort), ulong> _takenMachineRounds = new();

    /// <summary>
    /// The machines that were said in the log to follow the scene host, so that it is said once for each.
    /// </summary>
    private readonly HashSet<Fsm> _machinesSaid = [];

    /// <summary>
    /// The rounds of the scene host's that the machines here that name their throws are in, which what they throw is
    /// named after (see ThrownThings.RoundOf).
    /// </summary>
    private readonly Dictionary<Fsm, ThrownThings.RoundThrows> _roundThrows = new();

    /// <summary>
    /// The machine whose round of the scene host's is being started here, which is let through.
    /// </summary>
    private Fsm? _startingMachineRound;

    /// <summary>
    /// The state of the scene host's word that the controller of a fight in <see cref="_startingMachineRound"/> goes
    /// into here, which alone is let through: anything it would go on to by itself in the same breath is held as ever.
    /// Null for the other machines, which are let through in any state while their round starts.
    /// </summary>
    private FsmState? _startingMachineState;

    /// <summary>
    /// The grinders that caught the local player and haven't gone on yet.
    /// </summary>
    private readonly HashSet<Fsm> _caughtGrinders = [];

    /// <summary>
    /// The grinders here that stopped because the same grinder caught the partner in their game, with when, in unscaled
    /// time. Each goes on when the partner's does, sending the grinders that go with it on too.
    /// </summary>
    private readonly Dictionary<Fsm, float> _grindersStoppedForPartner = new();

    /// <summary>
    /// The number of the last word about a machine that this game said: a round as scene host, or a grinder that caught
    /// the local player stopping or going on. It starts from the clock, so that the words of a game that was started
    /// again come after those it said before.
    /// </summary>
    private ulong _machineRoundCount = (ulong) DateTime.UtcNow.Ticks;

    /// <summary>
    /// What a machine changing state does in the hook on changes of FSM state.
    /// </summary>
    private enum MachineStep {
        /// <summary>
        /// Nothing of this: the change goes on as usual.
        /// </summary>
        None,

        /// <summary>
        /// The scene host's machine starts a round, which goes to the other game with its dice.
        /// </summary>
        Tell,

        /// <summary>
        /// The machine here starts a round by itself, which waits for the scene host's word.
        /// </summary>
        Hold,

        /// <summary>
        /// The machine here starts the round of the scene host's word that came while it was busy.
        /// </summary>
        TakePending,

        /// <summary>
        /// A machine that every game runs by itself starts a round here, which the scene host's game tells the others
        /// of, and which a game that follows puts right to the scene host's (see <see cref="MachineClock"/>).
        /// </summary>
        OwnRound,

        /// <summary>
        /// A grinder goes back to its start, which it doesn't any more in a checked save.
        /// </summary>
        StayPut,

        /// <summary>
        /// A grinder that caught the local player goes on: it stays where it is, and the partner's goes on too.
        /// </summary>
        GoOnAfterCatch,

        /// <summary>
        /// A grinder catches the local player, which stops it in the partner's game as well.
        /// </summary>
        Catch,

        /// <summary>
        /// The part of a grinder that catches the local player would catch them while they lie waiting to be stood up,
        /// where nothing can hurt them: it doesn't, and the grinder goes on over them.
        /// </summary>
        SpareLyingPlayer,

        /// <summary>
        /// The controller of a fight here, still in the start of the fight, would be sent into the fight by something
        /// else than the end of its start: it stays where it is (see CoopSave.DirectedFights).
        /// </summary>
        StayInStart
    }

    /// <summary>
    /// Decides what a change of state of a machine of <see cref="MachineKinds"/> does. Asks nothing of the game that
    /// could change it, so that what throws here only leaves the change to go on as usual.
    /// </summary>
    /// <param name="fsm">The FSM that is changing state.</param>
    /// <param name="toState">The state it is changing into.</param>
    /// <param name="kind">The kind of machine, if it is one.</param>
    private MachineStep DecideMachineSwitch(Fsm fsm, FsmState toState, out MachineKind? kind) {
        kind = null;
        if (_checkedMembers.Count == 0 || MachineSwitchToStateField == null) {
            return MachineStep.None;
        }

        // The controller of a fight, which is paced in every state rather than at the starts of rounds, or whose parts
        // the other game shows (see CoopSave.ShownParts)
        if (FindDirector(fsm) is { } director) {
            kind = director;
            if (director.ShowsParts) {
                NoteShownController(fsm, director);
            }

            return DecideDirectorSwitch(fsm, toState, director);
        }

        if (!MachineStateNames.Contains(toState.Name) || fsm == _startingMachineRound ||
            fsm.GameObject is not { } gameObject) {
            return MachineStep.None;
        }

        // The part that catches the player sits under the grinder, and would catch a player lying in its way again and
        // again, stopping the grinders in both games each time
        if (toState.Name == GrinderCatcherStartStateName) {
            if (fsm.Name != GrinderCatcherFsmName || gameObject.transform.parent is not { } grinder ||
                HeroController.instance is not { } hero || !PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
                return MachineStep.None;
            }

            kind = FindMachineKind(grinder.gameObject, GrinderFsmName);
            return kind is { IsGrinder: true } ? MachineStep.SpareLyingPlayer : MachineStep.None;
        }

        kind = FindMachineKind(gameObject, fsm.Name);
        if (kind == null) {
            return MachineStep.None;
        }

        // A grinder that caught the local player goes on once they are put back, or once a grinder that went with it
        // and stopped it as well sends it on
        if (kind.IsGrinder && toState.Name == GrinderResetStateName) {
            return fsm.ActiveState?.Name == GrinderHazardHitStateName || _caughtGrinders.Contains(fsm)
                ? MachineStep.GoOnAfterCatch
                : MachineStep.StayPut;
        }

        if (kind.IsGrinder && toState.Name == GrinderCatchStateName) {
            return MachineStep.Catch;
        }

        if (Array.IndexOf(kind.RoundStateNames, toState.Name) < 0) {
            return MachineStep.None;
        }

        // A round with nobody else in the room is none of the scene host's, and what it throws is named after none
        if (!IsMemberInRoom()) {
            _roundThrows.Remove(fsm);
            return MachineStep.None;
        }

        // Going into the start of the round again within it is neither told nor held: the two games try again as many
        // times as their own players' places have them try, and a word for each try came to more drops in one game
        // than in the other (review, 10-27)
        if (kind.AgainFromStateNames is { } againFrom && fsm.ActiveState is { } from &&
            Array.IndexOf(againFrom, from.Name) >= 0) {
            return MachineStep.None;
        }

        // A grinder at the end of its list only goes back to the first of its ways and picks again, which is the round
        if (kind.IsGrinder && IsAtEndOfWays(toState)) {
            return MachineStep.None;
        }

        if (kind.RunsOwnClock) {
            return MachineStep.OwnRound;
        }

        if (IsSceneHost?.Invoke() == true) {
            return MachineStep.Tell;
        }

        return _pendingMachineRounds.ContainsKey(fsm) ? MachineStep.TakePending : MachineStep.Hold;
    }

    /// <summary>
    /// Whether a grinder going into the state that picks its next way finds its list at its end, the way the game's
    /// action that picks it reckons it: it then picks nothing, starts the list again, and comes back to pick the first.
    /// </summary>
    private static bool IsAtEndOfWays(FsmState nextWayState) {
        if (GetNextWay(nextWayState) is not { array: { } ways } nextWay) {
            return false;
        }

        var index = nextWay.nextItemIndex;
        var startIndex = nextWay.startIndex?.Value ?? 0;
        if (index == 0 && startIndex > 0) {
            index = startIndex;
        }

        if (nextWay.resetFlag is { Value: true }) {
            index = startIndex;
        }

        var endIndex = nextWay.endIndex?.Value ?? 0;
        return index >= ways.Length || (endIndex > 0 && index >= endIndex);
    }

    /// <summary>
    /// Does what <see cref="DecideMachineSwitch"/> decided for a change of state of a machine, letting the change itself
    /// go on at most once.
    /// </summary>
    private void TakeMachineStep(
        MachineStep step,
        MachineKind kind,
        Fsm fsm,
        FsmState toState,
        Action<Fsm, FsmState> orig
    ) {
        switch (step) {
            case MachineStep.Tell:
                TellMachineRound(kind, fsm, toState, orig);
                return;
            case MachineStep.Hold:
                HoldMachineRound(fsm, toState);
                return;
            case MachineStep.TakePending:
                _pendingMachineRounds.Remove(fsm, out var pending);
                if (pending == null || fsm.GetState(pending.StateName) is not { } pendingState) {
                    _wordsInStart.Remove(fsm);
                    HoldMachineRound(fsm, toState);
                    return;
                }

                TakeWordsOfTheStart(kind, fsm, pending, state => orig(fsm, state));
                StartMachineRound(kind, fsm, pending, () => orig(fsm, pendingState));
                return;
            case MachineStep.OwnRound:
                TakeOwnRound(kind, fsm, toState, orig);
                return;
            case MachineStep.StayPut:
                StayPutOnReset(fsm, toState, orig);
                return;
            case MachineStep.GoOnAfterCatch:
                StayPutOnReset(fsm, toState, orig);
                _caughtGrinders.Remove(fsm);
                // A word for a round that came while it held the player is for a round the scene host's broke off
                DropPendingRounds(GetGrinderGroup(fsm));
                TellPartnerAboutGrinder(CoopSaveUpdateKind.MachineGo, fsm);
                return;
            case MachineStep.SpareLyingPlayer:
                MachineSwitchToStateField?.SetValue(fsm, null);
                return;
            case MachineStep.StayInStart:
                MachineSwitchToStateField?.SetValue(fsm, null);
                CountDirectedState(fsm, DirectedStep.StayedInStart);
                return;
            case MachineStep.Catch:
                orig(fsm, toState);
                _caughtGrinders.Add(fsm);
                TellPartnerAboutGrinder(CoopSaveUpdateKind.MachineStop, fsm);
                return;
            default:
                orig(fsm, toState);
                return;
        }
    }

    /// <summary>
    /// Lets the scene host's machine that the other games follow start a round, and tells the other games with the dice
    /// it rolled.
    /// </summary>
    private void TellMachineRound(MachineKind kind, Fsm fsm, FsmState toState, Action<Fsm, FsmState> orig) {
        CoopSaveUpdate? word = null;
        List<(Transform Part, bool WasOn, Vector3 Was)>? partsBefore = null;
        try {
            var gameObject = fsm.GameObject;
            word = MachineRoundWord(fsm, toState);
            if (kind.IsDirector) {
                partsBefore = TakeParts(fsm);
            } else {
                // The whole round rolls by a name the other game has from the word, not only its start, the first
                // rolls of each action from seeds rolled here that go with the word
                var seeds = new NamedSeeds();
                SharedDice.RollByName(gameObject, RoundRollName(word), seeds);
                word.Bytes = seeds.ToBytes();
            }
        } catch (Exception e) {
            LogInteractionError(e);
            word = null;
        }

        if (word == null) {
            orig(fsm, toState);
            return;
        }

        if (kind.NamesThrows) {
            _roundThrows[fsm] = new ThrownThings.RoundThrows(word.Sequence);
        }

        try {
            word.Amounts = [
                .. SharedDice.Record(() => {
                    orig(fsm, toState);
                    if (kind.IsDirector) {
                        StartSwitchedOnParts(fsm);
                    }
                }, byPlayer: false)
            ];

            // Where the parts are that the state switched on or moved, which also hangs on where earlier states left
            // them: states that the partner's game may not have gone through
            if (partsBefore != null) {
                TellPartsMoved(word, partsBefore);
            }
        } finally {
            Send(word);
            if (kind.IsDirector) {
                CountDirectedState(fsm, DirectedStep.Told);
            }
        }
    }

    /// <summary>
    /// The scene host's word that a machine starts a round, with the state that it starts with.
    /// </summary>
    private CoopSaveUpdate MachineRoundWord(Fsm fsm, FsmState toState) {
        var gameObject = fsm.GameObject;
        return new CoopSaveUpdate {
            TargetId = CoopTargets.Everyone,
            Kind = CoopSaveUpdateKind.MachineRound,
            Scene = gameObject.scene.name,
            ObjectPath = ScenePath.Get(gameObject.transform),
            FsmName = fsm.Name,
            StateName = toState.Name,
            Sequence = ++_machineRoundCount
        };
    }

    /// <summary>
    /// Has a machine that every game runs by itself start a round here, numbered and named as every game numbers and
    /// names it, and, in the scene host's game, tells the members in the room, with the number of the round and, for a
    /// grinder, where it is and which of its ways comes next, as it was before the round started. In a game that
    /// follows the scene host's, a round of the machine's own that it was not told into waits first where its last
    /// started sooner than the scene host's (see <see cref="WaitsBeforeRound"/>); where the same round of the scene
    /// host's came already, it starts in the state that the scene host's did, a grinder is put where the scene host's
    /// was, and the two are looked at for how far apart they started (see <see cref="NoteRoundApart"/>).
    /// </summary>
    private void TakeOwnRound(MachineKind kind, Fsm fsm, FsmState toState, Action<Fsm, FsmState> orig) {
        var clock = ClockOf(fsm);
        var host = IsSceneHost?.Invoke() == true;
        var told = Fsm.EventData?.SentByFsm is { } teller && teller != fsm && fsm.LastTransition is { } way &&
                   way.ToState == toState.Name && KeepsInStep(teller);
        if (!host && !told && WaitsBeforeRound(fsm, clock, toState)) {
            return;
        }

        var number = host ? clock.Number + 1 : NextRoundNumber(clock);
        CoopSaveUpdate? hosts = null;
        if (!host && clock.Hosts.TryGetValue(number, out hosts)) {
            if (hosts.StateName != toState.Name && fsm.GetState(hosts.StateName) is { } hostsState) {
                Logger.Info(
                    $"[Machines] '{fsm.GameObject.name}' starts its round {number} in '{hostsState.Name}' as the " +
                    $"scene host's did, not in '{toState.Name}'"
                );
                toState = hostsState;
            }

            if (kind.IsGrinder) {
                PutGrinderWhereTheHostsIs(fsm, hosts);
            }
        }

        CoopSaveUpdate? word = null;
        if (host) {
            word = MachineRoundWord(fsm, toState);
            word.Key = (ulong) number;
            if (kind.IsGrinder) {
                var position = fsm.GameObject.transform.position;
                word.Values = [position.x, position.y];
                if (GetNextWay(toState) is { } nextWay) {
                    word.Part = (ushort) Mathf.Clamp(nextWay.nextItemIndex, 0, ushort.MaxValue);
                    word.PartCount = (ushort) (nextWay.resetFlag is { Value: true } ? 1 : 0);
                }
            }
        }

        SharedDice.RollByName(fsm.GameObject, OwnRoundName(fsm, number));
        var now = Time.unscaledTime;
        clock.Length = clock.StartedAt >= 0f ? now - clock.StartedAt : 0f;
        clock.StartedAt = now;
        clock.Number = number;
        clock.Told = told;
        clock.Behind = 0f;
        clock.WaitBefore = 0f;
        clock.Hurried.Clear();
        if (hosts != null) {
            NoteRoundApart(kind, fsm, clock, now - hosts.CameAt);
        }

        try {
            orig(fsm, toState);
        } finally {
            if (word != null) {
                Send(word);
            }
        }
    }

    /// <summary>
    /// Whether a machine that every game runs by itself, in a game that follows the scene host's, waits before it
    /// starts its next round, which it does where its last started sooner than the scene host's, for as long as it was
    /// sooner: it stays in the state that it is in, where a timer that ran out or a check of the room left it. Whether
    /// it waits still, as it asked to start its round again.
    /// </summary>
    private bool WaitsBeforeRound(Fsm fsm, MachineClock clock, FsmState toState) {
        if (_clockHolds.TryGetValue(fsm, out var hold)) {
            if (hold.From == fsm.ActiveState && Time.unscaledTime < hold.Until) {
                MachineSwitchToStateField?.SetValue(fsm, null);
                return true;
            }

            _clockHolds.Remove(fsm);
            return false;
        }

        if (clock.WaitBefore <= 0f || fsm.ActiveState is not { } from) {
            return false;
        }

        Logger.Info(
            $"[Machines] '{fsm.GameObject.name}' waits {clock.WaitBefore:F2} s in '{from.Name}' before its next " +
            "round, as its last started that much before the scene host's"
        );
        _clockHolds[fsm] = (from, toState, Time.unscaledTime + clock.WaitBefore);
        clock.WaitBefore = 0f;
        MachineSwitchToStateField?.SetValue(fsm, null);
        return true;
    }

    /// <summary>
    /// Whether a state machine that tells a machine that every game runs by itself into a round keeps in step with the
    /// scene host's itself, so that the machine it tells does too, and is not put right by itself: a machine of the
    /// room that has rounds of its own here (see <see cref="MachineClock"/>), one that follows the scene host's rounds
    /// or states, or a creature that every game runs by itself, which goes by the scene host's steps. The timer of a
    /// room that zaps a row of bolts one after another goes by nothing of the scene host's, and the bolts that it told
    /// went apart from the scene host's for good (12-10, after 8e400219).
    /// </summary>
    private bool KeepsInStep(Fsm teller) {
        return _machineClocks.ContainsKey(teller) ||
               teller.GameObject is { } tellerObject && tellerObject != null &&
               (FindMachineKind(tellerObject, teller.Name) is { RunsOwnClock: false } ||
                Entity.OwnCreatures.Owning(tellerObject) != null);
    }

    /// <summary>
    /// The number of the round that a machine that every game runs by itself starts here, in a game that follows the
    /// scene host's: that of the scene host's round nearest in time, the latest that came or the one after it, by how
    /// long ago the latest came against how long a round lasts; the next of its own where no word of the scene host's
    /// came since its last round, or where that nearest is the number of its last.
    /// </summary>
    private static int NextRoundNumber(MachineClock clock) {
        if (clock.LatestHost is not { } latest || latest.CameAt < clock.StartedAt) {
            return clock.Number + 1;
        }

        var length = clock.HostLength > 0f ? clock.HostLength : clock.Length;
        var number = (int) latest.Key + (length > 0f && Time.unscaledTime - latest.CameAt > length / 2f ? 1 : 0);
        return number == clock.Number ? number + 1 : number;
    }

    /// <summary>
    /// The name that a round of a machine that every game runs by itself rolls under in every game: of the machine,
    /// the visit of its room and the number of the round.
    /// </summary>
    private string OwnRoundName(Fsm fsm, int number) {
        var gameObject = fsm.GameObject;
        return "Round " + VisitOf(gameObject) + " " + ScenePath.Get(gameObject.transform) + " " + fsm.Name + " " +
               number;
    }

    /// <summary>
    /// Notes how much later the latest round of a machine that every game runs by itself started here than the same
    /// round of the scene host's, by when its word came, or how much sooner, less than none: by more than a tenth of a
    /// second, and less than half of a round, it is made up for before the next round (see <see cref="MachineClock"/>).
    /// A grinder makes up for any round that started sooner, and waits <see cref="GrinderBehind"/> more: one that
    /// started its rounds as the word came, a little sooner each time, was never put where the scene host's was, nor
    /// on the scene host's way, which it was not on as it came into the room (review of 8e400219). Farther apart, the
    /// next round is numbered after the other round of the scene host's that it is nearer to (see
    /// <see cref="NextRoundNumber"/>). A round that something that keeps in step itself told the machine into is the
    /// teller's to put right (see <see cref="KeepsInStep"/>).
    /// </summary>
    private static void NoteRoundApart(MachineKind kind, Fsm fsm, MachineClock clock, float behind) {
        clock.Behind = 0f;
        clock.WaitBefore = 0f;
        var length = clock.Length > 0f ? clock.Length : clock.HostLength;
        var sooner = kind.IsGrinder ? behind < 0f : behind < -BeatApart;
        if (clock.Told || !sooner && behind <= BeatApart || Mathf.Abs(behind) >= length / 2f) {
            return;
        }

        var wait = sooner ? -behind + (kind.IsGrinder ? GrinderBehind : 0f) : 0f;
        Logger.Info(
            $"[Machines] '{fsm.GameObject.name}' started its round {clock.Number} {Mathf.Abs(behind):F2} s " +
            (sooner
                ? $"before the scene host's, and waits {wait:F2} s before its next"
                : "after the scene host's, and the timers it waits on until its next end sooner")
        );
        if (sooner) {
            clock.WaitBefore = wait;
        } else {
            clock.Behind = behind;
        }
    }

    /// <summary>
    /// Takes the scene host's word that a machine that every game runs by itself started a round, which this game puts
    /// its own rounds of the machine right to (see <see cref="MachineClock"/>).
    /// </summary>
    private void TakeHostsRound(MachineKind kind, Fsm fsm, CoopSaveUpdate update) {
        var clock = ClockOf(fsm);
        var number = (int) update.Key;
        clock.HostLength = clock.LatestHost is { } last && (int) last.Key == number - 1
            ? update.CameAt - last.CameAt
            : 0f;
        clock.LatestHost = update;
        clock.Hosts[number] = update;
        if (clock.Hosts.Count > MachineRoundsKept) {
            clock.Hosts.Remove(clock.Hosts.Keys.Min());
        }

        if (_machinesSaid.Add(fsm)) {
            Logger.Info(
                $"[Machines] '{update.ObjectPath}' runs here by itself, and its rounds are put right to the scene " +
                $"host's, from the scene host's round {number}"
            );
        }

        if (number == clock.Number && clock.StartedAt >= 0f) {
            NoteRoundApart(kind, fsm, clock, clock.StartedAt - update.CameAt);
        }
    }

    /// <summary>
    /// Puts the clocks of the machines here that every game runs by itself right to the scene host's (see
    /// <see cref="MachineClock"/>): one whose wait before its next round is over starts the round, unless what it is
    /// in asks by itself when to start it; and one whose latest round started later than the scene host's has the
    /// timers of the state that it is in end sooner, by a quarter of each at most, until it made up for that.
    /// </summary>
    private void UpdateOwnClocks() {
        foreach (var pair in _clockHolds.ToList()) {
            var fsm = pair.Key;
            var (from, to, until) = pair.Value;
            if (fsm.GameObject == null || from != fsm.ActiveState) {
                _clockHolds.Remove(fsm);
                continue;
            }

            if (Time.unscaledTime < until) {
                continue;
            }

            _clockHolds.Remove(fsm);
            if (!StillAsks(from, to)) {
                fsm.SetStateAsItRuns(to.Name);
            }
        }

        foreach (var pair in _machineClocks) {
            var (fsm, clock) = (pair.Key, pair.Value);
            if (clock.Behind <= 0f || fsm.GameObject == null || fsm.ActiveState is not { } state) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (clock.Behind <= 0f) {
                    break;
                }

                if (!action.Enabled || action.Finished || !clock.Hurried.Add(action)) {
                    continue;
                }

                var by = RunTimerOn(action, clock.Behind);
                if (by > 0f) {
                    clock.Behind -= by;
                    Logger.Info(
                        $"[Machines] '{fsm.GameObject.name}' ends its wait in '{state.Name}' {by:F2} s sooner, to " +
                        "make up for its round that started after the scene host's"
                    );
                }
            }
        }
    }

    /// <summary>
    /// Has a timer run on by as much as is asked, but a quarter of the time that it waits at most, and no farther than
    /// its end, as though that much more time had gone by. How far it ran on, none for an action that is no timer.
    /// </summary>
    private static float RunTimerOn(FsmStateAction action, float most) {
        var (timer, time) = action switch {
            Wait wait => (wait.timer, wait.time.Value),
            WaitRandom wait => (wait.timer, wait.time),
            RandomWait wait => (wait.timer, wait.time),
            _ => (0f, 0f)
        };
        var by = Mathf.Min(most, time / 4f, time - timer);
        if (by <= 0f) {
            return 0f;
        }

        switch (action) {
            case Wait wait:
                wait.timer += by;
                wait.startTime -= by;
                break;
            case WaitRandom wait:
                wait.timer += by;
                wait.startTime -= by;
                break;
            case RandomWait wait:
                wait.timer += by;
                wait.startTime -= by;
                break;
        }

        return by;
    }

    /// <summary>
    /// The clock of a machine that every game runs by itself, kept from its first round here or the first word of the
    /// scene host's of it.
    /// </summary>
    private MachineClock ClockOf(Fsm fsm) {
        if (!_machineClocks.TryGetValue(fsm, out var clock)) {
            clock = new MachineClock();
            _machineClocks[fsm] = clock;
        }

        return clock;
    }

    /// <summary>
    /// Keeps a machine here where it is instead of starting a round by itself, until the scene host's word comes. The
    /// state it was about to go to is cleared, as the game clears it once it has gone there, so that the game does not
    /// try again in a loop.
    /// </summary>
    private void HoldMachineRound(Fsm fsm, FsmState toState) {
        MachineSwitchToStateField?.SetValue(fsm, null);

        // A round that something outside the machine tells it into here after the scene host's word started it ran
        // already: held, it waited for a word that never came, and set off a round more as this game came to run the
        // room (review of 81641bc: a cage of the giant bone flyer that landed here after the scene host's word told
        // the summoner to summon, which, held, summoned once more at its old spot)
        if (Fsm.EventData?.SentByFsm is { } teller && teller != fsm &&
            _roundsBeforeTells.TryGetValue(fsm, out var before) && before > 0) {
            _roundsBeforeTells[fsm] = before - 1;
            Logger.Info(
                $"The machine '{fsm.GameObject.name}' is told into '{toState.Name}' by '{teller.Name}' here, a round " +
                "that the scene host's word started already"
            );
            return;
        }

        if (!_heldMachines.TryGetValue(fsm, out var held) || held.From != fsm.ActiveState) {
            _heldMachines[fsm] = (fsm.ActiveState, toState);
        }
    }

    /// <summary>
    /// Takes the scene host's word that a machine started a round: a machine that every game runs by itself puts its
    /// rounds here right to it (see <see cref="TakeHostsRound"/>), and one that follows the scene host's starts the
    /// same round now if it is where a round can start, and otherwise once its own round ends.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update, which names the machine by its path in its scene.</param>
    private void OnMachineRound(ClientPlayerData player, CoopSaveUpdate update) {
        update.CameAt = Time.unscaledTime;
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) ||
            !_checkedMembers.Contains(player.Id) || IsSceneHost?.Invoke() == true) {
            return;
        }

        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { activeInHierarchy: true } target ||
            FindMachineKind(target, update.FsmName) is not { } kind) {
            return;
        }

        foreach (var playMakerFsm in target.GetComponents<PlayMakerFSM>()) {
            if (playMakerFsm == null || playMakerFsm.FsmName != update.FsmName || playMakerFsm.Fsm is not { } fsm) {
                continue;
            }

            if (_takenMachineRounds.TryGetValue((fsm, player.Id), out var taken) && update.Sequence <= taken) {
                return;
            }

            _takenMachineRounds[(fsm, player.Id)] = update.Sequence;
            if (kind.RunsOwnClock) {
                TakeHostsRound(kind, fsm, update);
            } else if (!TryStartMachineRoundNow(kind, fsm, update)) {
                _pendingMachineRounds[fsm] = update;
                if (kind.IsDirector) {
                    if (!_wordsInStart.TryGetValue(fsm, out var words)) {
                        words = [];
                        _wordsInStart[fsm] = words;
                    }

                    words.Add(update);
                }
            }

            return;
        }
    }

    /// <summary>
    /// Starts the round of a word of the scene host on a machine here, if the machine is where that round can start:
    /// held at the end of its last round, or in a state that goes into the round by itself. The controller of a fight
    /// goes into the host's state from anywhere in the fight.
    /// </summary>
    /// <returns>Whether the round started.</returns>
    private bool TryStartMachineRoundNow(MachineKind kind, Fsm fsm, CoopSaveUpdate update) {
        var isHeld = _heldMachines.TryGetValue(fsm, out var held) && fsm.ActiveState != null &&
                     held.From == fsm.ActiveState;
        if (!isHeld && !GoesStraightTo(fsm.ActiveState, update.StateName) && !IsInDirectedPart(kind, fsm)) {
            return false;
        }

        // A state that the controller of a fight doesn't have is nothing to go into, and leaves it waiting as it was
        if (kind.IsDirector && fsm.GetState(update.StateName) == null) {
            return true;
        }

        // A round of one that waits for the word, which nothing here told it into yet
        if (!isHeld && kind.WaitsForHost) {
            _roundsBeforeTells[fsm] = _roundsBeforeTells.GetValueOrDefault(fsm) + 1;
        }

        _heldMachines.Remove(fsm);
        StartMachineRound(kind, fsm, update, () => fsm.SetState(update.StateName));
        return true;
    }

    /// <summary>
    /// Whether a state goes into another by one of its own ways out.
    /// </summary>
    private static bool GoesStraightTo(FsmState? state, string toStateName) {
        if (state == null) {
            return false;
        }

        foreach (var transition in state.Transitions) {
            if (transition.ToState == toStateName) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Starts a round of the scene host's on a machine here that follows the scene host's, with the host's dice,
    /// letting the change of state through the hook.
    /// </summary>
    private void StartMachineRound(MachineKind kind, Fsm fsm, CoopSaveUpdate update, Action start) {
        if (_machinesSaid.Add(fsm)) {
            Logger.Info(
                kind.IsDirector
                    ? $"The fight controller '{update.ObjectPath}' follows the scene host's in every state"
                    : $"The machine '{update.ObjectPath}' follows the rounds of the scene host's"
            );
        }

        if (kind.IsDirector) {
            if (fsm.GetState(update.StateName) is { } state) {
                EnterDirectedState(fsm, state, update.Amounts, start, update);
                CountDirectedState(fsm, DirectedStep.Followed);
            }

            return;
        }

        NamedSeeds.Read(update.Bytes);
        SharedDice.RollByName(fsm.GameObject, RoundRollName(update));
        if (kind.NamesThrows) {
            _roundThrows[fsm] = new ThrownThings.RoundThrows(update.Sequence);
        }

        var lastStarting = _startingMachineRound;
        _startingMachineRound = fsm;
        try {
            SharedDice.Throw(update.Amounts, () => fsm.DoAsItRuns(start));
        } finally {
            _startingMachineRound = lastStarting;
        }
    }

    /// <summary>
    /// Takes the controller of a fight here through the scene host's words that came while it was still in its own
    /// start (see <see cref="_wordsInStart"/>), up to the last of them, which is then taken as before: each state is
    /// gone into as its word came, with its dice, and does what it does to the room as it is entered. The newest word
    /// alone took the controller of the great centipede, whose player walked in late, past the state that makes its
    /// room wide: the walls of its body and the camera stayed as narrow as at the start in that game, while the head
    /// and the tail went about the wide room of the scene host's game (review of e499a84).
    /// </summary>
    /// <param name="kind">The kind of the controller.</param>
    /// <param name="fsm">The FSM of the controller.</param>
    /// <param name="last">The last word, which the caller takes.</param>
    /// <param name="go">What goes into a state.</param>
    private void TakeWordsOfTheStart(MachineKind kind, Fsm fsm, CoopSaveUpdate last, Action<FsmState> go) {
        if (!_wordsInStart.Remove(fsm, out var words)) {
            return;
        }

        foreach (var word in words) {
            if (word != last && fsm.GetState(word.StateName) is { } state) {
                StartMachineRound(kind, fsm, word, () => go(state));
            }
        }
    }

    /// <summary>
    /// The name that a round of a machine that the scene host paces rolls under in every game, from the machine and the
    /// number of the host's word: what it rolls later in the round, after a wait, comes out the same as well, and so
    /// does what it rolls between rounds and what the parts it tells roll (see SharedDice.RollByName and ToldParts).
    /// </summary>
    private static string RoundRollName(CoopSaveUpdate word) {
        return word.Scene + "|" + word.ObjectPath + "|" + word.FsmName + "#" + word.Sequence;
    }

    /// <summary>
    /// Puts a grinder here where the scene host's was as its round started, and gives it the host's next way to go.
    /// </summary>
    private static void PutGrinderWhereTheHostsIs(Fsm fsm, CoopSaveUpdate update) {
        if (fsm.GetState(GrinderNextWayStateName) is { } nextWayState && GetNextWay(nextWayState) is { } nextWay) {
            nextWay.nextItemIndex = update.Part;
            if (nextWay.resetFlag != null) {
                nextWay.resetFlag.Value = update.PartCount == 1;
            }
        }

        if (update.Values.Count < 2) {
            return;
        }

        var transform = fsm.GameObject.transform;
        var now = transform.position;
        var there = new Vector3(update.Values[0], update.Values[1], now.z);
        if (WouldLandOnLocalPlayer(fsm.GameObject, there - now)) {
            return;
        }

        transform.position = there;
        if (fsm.GameObject.TryGetComponent<Rigidbody2D>(out var body)) {
            body.position = there;
            body.linearVelocity = Vector2.zero;
        }
    }

    /// <summary>
    /// Whether a grinder moved by an offset would have any of its parts, the one that catches the player among them, on
    /// the local player or closer to them than <see cref="GrinderPutClearance"/>.
    /// </summary>
    private static bool WouldLandOnLocalPlayer(GameObject grinder, Vector3 offset) {
        if (HeroController.SilentInstance is not { } hero || hero.col2d is not { } heroCollider) {
            return false;
        }

        var heroBounds = heroCollider.bounds;
        foreach (var collider in grinder.GetComponentsInChildren<Collider2D>()) {
            if (!collider.enabled) {
                continue;
            }

            var bounds = collider.bounds;
            var min = bounds.min + offset;
            var max = bounds.max + offset;
            if (min.x - GrinderPutClearance <= heroBounds.max.x && max.x + GrinderPutClearance >= heroBounds.min.x &&
                min.y - GrinderPutClearance <= heroBounds.max.y && max.y + GrinderPutClearance >= heroBounds.min.y) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The action of a grinder that picks its next way to go, in the state that does that.
    /// </summary>
    private static ArrayGetNext? GetNextWay(FsmState state) {
        foreach (var action in state.Actions) {
            if (action is ArrayGetNext nextWay) {
                return nextWay;
            }
        }

        return null;
    }

    /// <summary>
    /// Lets a grinder that caught the local player stop and send its group on as the game has it, but without going back
    /// to where it began and to the first of its ways: the user decided (10-06) that being caught no longer sends the
    /// machines back, which only ever happened in the game of the player who was caught.
    /// </summary>
    private static void StayPutOnReset(Fsm fsm, FsmState toState, Action<Fsm, FsmState> orig) {
        var switchedOff = new List<FsmStateAction>();
        foreach (var action in toState.Actions) {
            if (action is { Enabled: true } and (SetPosition or SetBoolValue)) {
                action.Enabled = false;
                switchedOff.Add(action);
            }
        }

        try {
            orig(fsm, toState);
        } finally {
            foreach (var action in switchedOff) {
                action.Enabled = true;
            }
        }

        Logger.Info($"The grinder '{fsm.GameObject.name}' stays where it is instead of going back to its start");
    }

    /// <summary>
    /// Puts the clocks of the machines that every game runs by itself right, takes words of the scene host that waited
    /// for their machine here to be ready, and lets machines that wait for the scene host's word go by themselves once
    /// this game runs the room.
    /// </summary>
    private void UpdateMachines() {
        UpdateGrinderStops();
        UpdateCaughtCogs();
        UpdateShownParts();
        UpdateOwnClocks();
        if (_heldMachines.Count == 0 && _pendingMachineRounds.Count == 0) {
            return;
        }

        // Words of a scene host that this game took over from, or of a partner who left, are no longer the room's
        var runsTheRoom = _checkedMembers.Count == 0 || IsSceneHost?.Invoke() == true || !IsMemberInRoom();
        if (runsTheRoom) {
            _pendingMachineRounds.Clear();
            _wordsInStart.Clear();
            _takenMachineRounds.Clear();
        }

        // Starting a round can start rounds of other machines on the way, which take their own words, so each word is
        // looked up again before it is taken
        foreach (var pair in _pendingMachineRounds.ToList()) {
            var fsm = pair.Key;
            if (!_pendingMachineRounds.TryGetValue(fsm, out var update) || update != pair.Value) {
                continue;
            }

            if (fsm.GameObject == null) {
                _pendingMachineRounds.Remove(fsm);
                _wordsInStart.Remove(fsm);
                continue;
            }

            if (FindMachineKind(fsm.GameObject, fsm.Name) is not { } kind) {
                continue;
            }

            if (GoesStraightTo(fsm.ActiveState, update.StateName) || IsInDirectedPart(kind, fsm)) {
                _pendingMachineRounds.Remove(fsm);
                TakeWordsOfTheStart(kind, fsm, update, state => fsm.SetState(state.Name));
                StartMachineRound(kind, fsm, update, () => fsm.SetState(update.StateName));
            } else if (!kind.IsDirector) {
                HurryWaits(fsm.ActiveState);
            }
        }

        // A machine that waits for the scene host's word waits for as long as it takes, like the controller of a
        // fight: the scene host's tells every round, or every state, it goes into, so a word that doesn't come means
        // that it is still where it was, and a step of its own here would only go another way
        foreach (var pair in _heldMachines.ToList()) {
            var fsm = pair.Key;
            var (from, state) = pair.Value;

            // One that went on in the meantime waits no more
            if (fsm.GameObject == null || from != fsm.ActiveState) {
                _heldMachines.Remove(fsm);
                continue;
            }

            // Looked up again, since the rounds started on the way may have changed what is held
            if (!runsTheRoom || !_heldMachines.Remove(fsm)) {
                continue;
            }

            // One whose state still checks by itself whether to start, like whether a player is near, asks again as
            // soon as it wants to. Sent on now, it went off with no one near, a player having stepped in and out again
            // before the host's started (review of the steam columns, 10-13).
            if (FindDirector(fsm) == null && StillAsks(from, state)) {
                Logger.Info($"The machine '{fsm.GameObject.name}' waits no more, and starts when it asks again");
                continue;
            }

            Logger.Info($"The machine '{fsm.GameObject.name}' goes by itself, since this game runs the room now");

            // A machine of a game that now runs the room goes through the hook as any other, so that the round is said
            // to a partner in the room. A controller whose parts the other game shows, held in the fight, goes into the
            // state it was held in afresh rather than on to the step it was held from, which was set going long ago:
            // by the creature's word to send balls flying.
            if (FindDirector(fsm) is { } director) {
                var goTo = director.ShowsParts && !director.OwnStateNames!.Contains(from.Name) ? from.Name : state.Name;
                EnterDirectedState(fsm, null, null, () => fsm.SetState(goTo));

                continue;
            }

            fsm.SetStateAsItRuns(state.Name);
        }
    }

    /// <summary>
    /// Has a machine here that is behind the scene host's - the host's word for its next round came while it was still
    /// in the middle of its own - go through the rest of its round without waiting: what the state it is in waits for
    /// ends at once, so that it does every step of its round as the game has it, only sooner, and starts the host's
    /// round as it gets there. Before, it only caught up within the wait of the state that leads into its round, and a
    /// timer that comes to its round through a check of whether a player is near has no wait there: it fell further
    /// behind with every stall of its game and never caught up (review of the steam columns, 10-13).
    /// </summary>
    private static void HurryWaits(FsmState? state) {
        if (state == null) {
            return;
        }

        foreach (var action in state.Actions) {
            if (action is { Enabled: true, Finished: false }) {
                EndWait(action);
            }
        }
    }

    /// <summary>
    /// Whether a machine held on its way into a round still has an action going, in the state it was held in, that can
    /// send it into that round by itself later, like a check every frame of whether a player is near. A state whose
    /// wait ran out has none. Neither has one whose actions still going only keep something in place every frame, like
    /// a pendulum held at the end of its swing, or only watch for what takes it elsewhere, like a player going: sent on
    /// by none of them, such a machine stood still for good (review of the pendulums, 10-13).
    /// </summary>
    /// <param name="from">The state the machine was held in.</param>
    /// <param name="state">The state its round starts with.</param>
    private static bool StillAsks(FsmState from, FsmState state) {
        foreach (var action in from.Actions) {
            if (action is not { Enabled: true, Finished: false }) {
                continue;
            }

            foreach (var field in EventFieldsOf(action.GetType())) {
                switch (field.GetValue(action)) {
                    case FsmEvent fsmEvent when LeadsInto(from, fsmEvent, state):
                        return true;
                    case FsmEvent[] fsmEvents when fsmEvents.Any(fsmEvent => LeadsInto(from, fsmEvent, state)):
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The fields of each kind of action that hold an event it can send, found once for each kind.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ActionEventFields = new();

    /// <summary>
    /// The fields of a kind of action that hold an event it can send.
    /// </summary>
    private static FieldInfo[] EventFieldsOf(Type type) {
        if (!ActionEventFields.TryGetValue(type, out var fields)) {
            ActionEventFields[type] = fields = type
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(field => field.FieldType == typeof(FsmEvent) || field.FieldType == typeof(FsmEvent[]))
                .ToArray();
        }

        return fields;
    }

    /// <summary>
    /// Whether an event sent to a machine in a state takes it into another state, by the state's own ways out first
    /// and then by those of the whole machine, as PlayMaker goes.
    /// </summary>
    private static bool LeadsInto(FsmState from, FsmEvent? fsmEvent, FsmState state) {
        if (fsmEvent == null || string.IsNullOrEmpty(fsmEvent.Name)) {
            return false;
        }

        foreach (var transition in from.Transitions) {
            if (transition.EventName == fsmEvent.Name) {
                return transition.ToState == state.Name;
            }
        }

        foreach (var transition in from.Fsm?.GlobalTransitions ?? []) {
            if (transition.EventName == fsmEvent.Name) {
                return transition.ToState == state.Name;
            }
        }

        return false;
    }

    /// <summary>
    /// Forgets the machines of the room that was left.
    /// </summary>
    private void ResetMachines() {
        _heldMachines.Clear();
        _machineClocks.Clear();
        _clockHolds.Clear();
        _roundsBeforeTells.Clear();
        _pendingMachineRounds.Clear();
        _wordsInStart.Clear();
        _takenMachineRounds.Clear();
        _machinesSaid.Clear();
        _roundThrows.Clear();
        _caughtGrinders.Clear();
        _caughtCogs.Clear();
        _cogsStoppedForLocal.Clear();
        _cogsStoppedForMembers.Clear();
        _grindersStoppedForPartner.Clear();
        _directors.Clear();
        ResetShownParts();
        LogDirectedStates();
    }

    /// <summary>
    /// Tells the members in the room that a grinder caught the local player and stopped, or that it goes on again.
    /// </summary>
    private void TellPartnerAboutGrinder(CoopSaveUpdateKind kind, Fsm fsm) {
        if (!IsMemberInRoom() || fsm.GameObject is not { } gameObject) {
            return;
        }

        SendToMembers(new CoopSaveUpdate {
            Kind = kind,
            Scene = gameObject.scene.name,
            ObjectPath = ScenePath.Get(gameObject.transform),
            FsmName = fsm.Name,
            Sequence = ++_machineRoundCount
        });
    }

    /// <summary>
    /// Takes the partner's word that a grinder caught them: the same grinder here stops where it is, with the grinders
    /// that go with it, as the game stops them in the partner's game. One that is catching the local player is left
    /// to it.
    /// </summary>
    private void OnMachineStop(ClientPlayerData player, CoopSaveUpdate update) {
        if (FindPartnerGrinder(player, update) is not { } fsm || IsOldMachineWord(fsm, update)) {
            return;
        }

        foreach (var grinder in GetGrinderGroup(fsm)) {
            if (grinder.ActiveState?.Name is { } state && GrinderCatchStateNames.Contains(state)) {
                continue;
            }

            // A word for a round that came before the stop is old by the time it goes on
            _pendingMachineRounds.Remove(grinder);
            grinder.Event(GrinderStopEventName);
        }

        if (fsm.ActiveState?.Name == GrinderStoppedStateName) {
            _grindersStoppedForPartner[fsm] = Time.unscaledTime;
            Logger.Info($"The grinder '{update.ObjectPath}' stops here too, since it caught {player.Username}");
        }
    }

    /// <summary>
    /// Takes the partner's word that a grinder that caught them goes on: the same grinder here goes on, and sends the
    /// grinders that go with it on as the game does.
    /// </summary>
    private void OnMachineGo(ClientPlayerData player, CoopSaveUpdate update) {
        if (FindPartnerGrinder(player, update) is not { } fsm || IsOldMachineWord(fsm, update) ||
            !_grindersStoppedForPartner.Remove(fsm) || fsm.ActiveState?.Name != GrinderStoppedStateName) {
            return;
        }

        // A word for a round that came while it was stopped is for a round the scene host's broke off
        DropPendingRounds(GetGrinderGroup(fsm));
        Logger.Info($"The grinder '{update.ObjectPath}' goes on here too, since it let {player.Username} go");
        fsm.Event(GrinderGoEventName);
    }

    /// <summary>
    /// Whether a word of the partner about a machine is older than one already taken for it, which a word sent again
    /// late can be: a stop that comes after the go would stop the grinder with nothing left to send it on. Takes the
    /// word's number otherwise.
    /// </summary>
    private bool IsOldMachineWord(Fsm fsm, CoopSaveUpdate update) {
        if (_takenMachineRounds.TryGetValue((fsm, update.PlayerId), out var taken) && update.Sequence <= taken) {
            return true;
        }

        _takenMachineRounds[(fsm, update.PlayerId)] = update.Sequence;
        return false;
    }

    /// <summary>
    /// A grinder with the grinders that go with it, which it stops as it catches the player and sends on after.
    /// </summary>
    private static List<Fsm> GetGrinderGroup(Fsm fsm) {
        var group = new List<Fsm> { fsm };
        foreach (var name in GrinderGroupVariableNames) {
            if (fsm.Variables.GetFsmGameObject(name)?.Value is { } other &&
                FindMachineFsm(other, fsm.Name) is { } otherFsm && !group.Contains(otherFsm)) {
                group.Add(otherFsm);
            }
        }

        return group;
    }

    /// <summary>
    /// Forgets the scene host's words that waited for machines to take them.
    /// </summary>
    private void DropPendingRounds(List<Fsm> machines) {
        foreach (var machine in machines) {
            _pendingMachineRounds.Remove(machine);
        }
    }

    /// <summary>
    /// Finds the grinder here that a word of the partner names, if the word comes from the partner of the checked save
    /// and the grinder is in the room.
    /// </summary>
    private Fsm? FindPartnerGrinder(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) ||
            !_checkedMembers.Contains(player.Id)) {
            return null;
        }

        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { activeInHierarchy: true } target ||
            FindMachineKind(target, update.FsmName) is not { IsGrinder: true }) {
            return null;
        }

        return FindMachineFsm(target, update.FsmName);
    }

    /// <summary>
    /// The FSM of a name on an object, if it has one.
    /// </summary>
    private static Fsm? FindMachineFsm(GameObject gameObject, string fsmName) {
        foreach (var playMakerFsm in gameObject.GetComponents<PlayMakerFSM>()) {
            if (playMakerFsm != null && playMakerFsm.FsmName == fsmName && playMakerFsm.Fsm is { } fsm) {
                return fsm;
            }
        }

        return null;
    }

    /// <summary>
    /// Sends grinders on that wait for something that won't come: a grinder that caught the local player, who went down
    /// instead of being put back at the last safe place, goes on as they go down, as it would once they were put back.
    /// Grinders stopped for the partner go on once the partner is no longer in the room, or when the word that theirs
    /// went on was lost.
    /// </summary>
    private void UpdateGrinderStops() {
        if (_caughtGrinders.Count > 0) {
            var hero = HeroController.instance;
            foreach (var fsm in _caughtGrinders.ToList()) {
                // One that another grinder that went with it stopped still has to say that it goes on
                if (fsm.GameObject == null || fsm.ActiveState?.Name is not { } state ||
                    (!GrinderCatchStateNames.Contains(state) && state != GrinderStoppedStateName)) {
                    _caughtGrinders.Remove(fsm);
                    continue;
                }

                if (hero == null || !PlayerTargetRegistry.IsPlayerDown(hero.gameObject)) {
                    continue;
                }

                // Stood up again where it caught them, they would be caught again as soon as they were on their feet
                if (_rescue is { ByGrinder: false } rescue) {
                    rescue.ByGrinder = true;
                    Logger.Info($"The grinder '{fsm.GameObject.name}' held the player as they went down");
                }

                if (state == GrinderHazardHitStateName) {
                    Logger.Info($"The grinder '{fsm.GameObject.name}' goes on, since the player it caught went down");
                    fsm.Event(GrinderPutBackEventName);
                }
            }
        }

        if (_grindersStoppedForPartner.Count == 0) {
            return;
        }

        var isPartnerHere = IsMemberInRoom();
        foreach (var pair in _grindersStoppedForPartner.ToList()) {
            var fsm = pair.Key;
            if (fsm.GameObject == null || fsm.ActiveState?.Name != GrinderStoppedStateName) {
                _grindersStoppedForPartner.Remove(fsm);
                continue;
            }

            if (isPartnerHere && Time.unscaledTime - pair.Value <= PartnerGrinderStopLimit) {
                continue;
            }

            _grindersStoppedForPartner.Remove(fsm);
            Logger.Info(
                isPartnerHere
                    ? $"The grinder '{fsm.GameObject.name}' goes on by itself, since the partner's word didn't come"
                    : $"The grinder '{fsm.GameObject.name}' goes on, since the partner left the room"
            );
            fsm.Event(GrinderGoEventName);
        }
    }

    /// <summary>
    /// Collects the states of <see cref="MachineKinds"/> that a change of state is asked about.
    /// </summary>
    private static HashSet<string> BuildMachineStateNames() {
        var names = new HashSet<string>(StringComparer.Ordinal) {
            GrinderResetStateName, GrinderCatchStateName, GrinderCatcherStartStateName
        };
        foreach (var kind in MachineKinds) {
            names.UnionWith(kind.RoundStateNames);
        }

        return names;
    }

    /// <summary>
    /// The kind of machine that an object is, going by its name, the FSM and, for a kind of one room, its scene.
    /// </summary>
    private static MachineKind? FindMachineKind(GameObject gameObject, string fsmName) {
        string? name = null;
        foreach (var kind in MachineKinds) {
            if (kind.FsmName != fsmName) {
                continue;
            }

            name ??= gameObject.name;
            foreach (var prefix in kind.NamePrefixes) {
                var isNamed = kind.WholeNames ? name == prefix : name.StartsWith(prefix, StringComparison.Ordinal);
                if (isNamed && (kind.SceneName == null ||
                        string.Equals(gameObject.scene.name, kind.SceneName, StringComparison.OrdinalIgnoreCase))) {
                    return kind;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The state an FSM is about to go to, which is cleared to keep a machine where it is.
    /// </summary>
    private static readonly FieldInfo? MachineSwitchToStateField = typeof(Fsm).GetField(
        "switchToState", BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>
    /// One kind of machine of the room that goes round by itself, whose rounds every game names alike.
    /// </summary>
    private sealed class MachineKind {
        public MachineKind(
            string[] namePrefixes,
            string fsmName,
            string[] roundStateNames,
            bool isGrinder = false,
            string? sceneName = null,
            string[]? ownStateNames = null,
            bool wholeNames = false,
            bool showsParts = false,
            bool partsTold = false,
            bool waitsForHost = false,
            string[]? againFromStateNames = null,
            bool namesThrows = false
        ) {
            NamePrefixes = namePrefixes;
            FsmName = fsmName;
            RoundStateNames = roundStateNames;
            IsGrinder = isGrinder;
            SceneName = sceneName;
            OwnStateNames = ownStateNames == null ? null : new HashSet<string>(ownStateNames, StringComparer.Ordinal);
            WholeNames = wholeNames;
            ShowsParts = showsParts;
            PartsTold = partsTold;
            WaitsForHost = waitsForHost;
            AgainFromStateNames = againFromStateNames;
            NamesThrows = namesThrows;
        }

        /// <summary>
        /// Whether what a machine of this kind throws in a round is named after the round in every game (see
        /// ThrownThings.RoundOf), as it is the same thing in each: a fireball of a lantern.
        /// </summary>
        public bool NamesThrows { get; }

        /// <summary>
        /// The states from which a machine of this kind goes into a state that starts its rounds within the same round,
        /// which starts no round: a box whose warning goes on into its look, a lava fall whose warning goes on into its
        /// pour, a spear that aims again when its aim came too close to the spear before. Counted as two, the rounds of
        /// a box would be numbered in turn after its warning and its look, which lie 0.5 s and some 5 s apart (review
        /// of 8e400219). Null for a kind with none.
        /// </summary>
        public string[]? AgainFromStateNames { get; }

        /// <summary>
        /// Whether a machine of this kind sends creatures out, or fireballs at the players, so that a game that follows
        /// the scene host's holds it at the end of each round until the scene host's word comes, and plays that round
        /// with the scene host's dice: one that started its rounds by itself would send out others at other moments.
        /// </summary>
        public bool WaitsForHost { get; }

        /// <summary>
        /// Whether every game runs a machine of this kind by itself, put right to the scene host's rounds (see
        /// <see cref="MachineClock"/>): every one but the controllers of fights and those that wait for the scene
        /// host's word.
        /// </summary>
        public bool RunsOwnClock => !IsDirector && !WaitsForHost;

        /// <summary>
        /// For a controller of a fight, whether the other game doesn't follow its states but shows its parts the way
        /// they go up in the scene host's game, and holds it in every state but <see cref="OwnStateNames"/> (see
        /// CoopSave.ShownParts).
        /// </summary>
        public bool ShowsParts { get; }

        /// <summary>
        /// For a controller whose parts the other game shows, whether it sends its parts off only by telling them, so
        /// that only what it tells them is told to the other game, and not how they go up, move or go out.
        /// </summary>
        public bool PartsTold { get; }

        /// <summary>
        /// What the objects of this kind are called, of which the name of one starts with any of them, or is one of
        /// them for a kind of <see cref="WholeNames"/>.
        /// </summary>
        public string[] NamePrefixes { get; }

        /// <summary>
        /// Whether an object of this kind is called one of <see cref="NamePrefixes"/> as a whole, for a kind whose
        /// parts are named after it.
        /// </summary>
        public bool WholeNames { get; }

        /// <summary>
        /// The state machine that runs it.
        /// </summary>
        public string FsmName { get; }

        /// <summary>
        /// The states that its rounds start with.
        /// </summary>
        public string[] RoundStateNames { get; }

        /// <summary>
        /// Whether it is a grinder, which also goes by where it is and by its list of ways.
        /// </summary>
        public bool IsGrinder { get; }

        /// <summary>
        /// The scene that the objects of this kind are in, for a kind of one room, or null for any scene.
        /// </summary>
        public string? SceneName { get; }

        /// <summary>
        /// For the controller of a fight, the states that each game goes into by itself: the start of the fight, and
        /// for one whose end is each player's own, the end. Every other state is paced. Null for a machine that is
        /// paced at the starts of its rounds.
        /// </summary>
        public HashSet<string>? OwnStateNames { get; }

        /// <summary>
        /// Whether it is the controller of a fight, which is paced in every state but <see cref="OwnStateNames"/>.
        /// </summary>
        public bool IsDirector => OwnStateNames != null;
    }

    /// <summary>
    /// The clock of a machine that every game runs by itself (see <see cref="MachineKind.RunsOwnClock"/>): its rounds
    /// here, numbered as the scene host's game numbers its own, and, in a game that follows the scene host's, the
    /// scene host's latest rounds as their words came, which its own are put right to. The same round started a while
    /// later here than the scene host's word of it came, or sooner, by more than a tenth of a second and less than half
    /// a round, the machine makes up for it before its next round (USER 12-10 "两边游戏自己跑着，然后让房主同步过来拍子用于
    /// 校准", as the beat of the dancers is put right, D116): a round that started later has the timers that the machine
    /// waits on until its next end sooner, by a quarter of each at most, and one that started sooner has the next wait
    /// that much in the state that leads into it, as the timer that ended there or the check of the room that sends it
    /// on leave it. It waits for no word: without one, it goes on as its own clock has it.
    /// </summary>
    private sealed class MachineClock {
        /// <summary>
        /// The number of its latest round here, none before its first.
        /// </summary>
        public int Number;

        /// <summary>
        /// When its latest round started here, by Time.unscaledTime, or less than none before its first.
        /// </summary>
        public float StartedAt = -1f;

        /// <summary>
        /// How long its round before the latest lasted here, in seconds, or none before its second.
        /// </summary>
        public float Length;

        /// <summary>
        /// Whether something else in the room that keeps in step itself told it into its latest round, like a
        /// controller that drops its boxes, whose rounds are put right instead (see <see cref="KeepsInStep"/>).
        /// </summary>
        public bool Told;

        /// <summary>
        /// The scene host's latest rounds, by their numbers, as their words came.
        /// </summary>
        public readonly Dictionary<int, CoopSaveUpdate> Hosts = new();

        /// <summary>
        /// The word of the scene host's latest round that came.
        /// </summary>
        public CoopSaveUpdate? LatestHost;

        /// <summary>
        /// How long the scene host's round before its latest lasted, by when their words came, or none where the two
        /// that came last are not one after the other.
        /// </summary>
        public float HostLength;

        /// <summary>
        /// How much later than the scene host's its latest round started here, in seconds, as much as the timers it
        /// waits on until its next round have not made up for yet, or none.
        /// </summary>
        public float Behind;

        /// <summary>
        /// How long it waits before its next round, in seconds, as its latest started that much sooner than the scene
        /// host's, or none.
        /// </summary>
        public float WaitBefore;

        /// <summary>
        /// The actions of it that were looked at to end sooner since its latest round started, each once.
        /// </summary>
        public readonly HashSet<FsmStateAction> Hurried = [];
    }
}
