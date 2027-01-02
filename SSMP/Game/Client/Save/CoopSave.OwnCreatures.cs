using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.Cil;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The creatures that every game runs by itself as the room's own (see OwnCreatures), kept to how the scene host's
/// game has them. Each one rolls what the scene host's rolls, by its place in the room, and takes the same hits, so it
/// does what that one does as long as nothing that only one game has, like where its own player stands, takes it
/// somewhere else.
///
/// As a creature of the scene host's goes from one state to another, the members in the room are told which state it
/// went to, how many times its actions had rolled before and where it was. A creature of theirs that did not take the
/// same step, a moment before or after, takes it from the same rolls, the way the game goes there from the state it is
/// in, so that what the game does on the way is done too. Set straight into its song from a walk, it skipped the step
/// that stops the walk first, which the scene host's had no need of, as it had begun the song standing, and crawled on
/// as it sang (the user, 11-14; the user, 11-15). It hears every player's song in every game, and each number of a song
/// comes from the dice of that song (see SharedDice.RollForSong): which song it is goes with each step, and one that
/// takes the step goes on from that song. A member who comes into the room is told where each one is and what it does,
/// or that it is dead, which theirs then is too. One that dies in any game dies in the others as well, whatever killed
/// it there: a blow that killed it in one game took less in another that took the blows of both players in another
/// order (see EnemyHealthCoop).
///
/// What a creature does and what it loses is the same in every game, but not to the unit where it does it, as two games
/// are never at the same moment. It is put where the scene host's was as it makes a move, however near it is (see
/// <see cref="StaysWhereItIs"/>), so that what is wrong of where it is never grows (the user, 12-04): what it looks at
/// the players for goes as there (see <see cref="SeeTargetAsTold"/>). Put there only where it was more than 3 away
/// (12-01), it drifted a little at each move and was set back by 3 and more at once. What happens to it plays where it
/// is as the word comes, turned as there: a blow, a block that it strikes back from, a hurt of a player that ends its
/// run, its death (the user, 12-01).
///
/// A step that goes by where the players are - whether one stands in a range, where the one it goes after is, how far -
/// is the scene host's to take, and so is a step that another state machine told it, which decided by them too, but for
/// those of a leap at the player of the game, which that game plays to its end by itself (see CoopSave.OwnCatches), and
/// those of a talk, which each game plays to its end at its player's pace (see CoopSave.OwnTalks). In the other games
/// the creature waits for it there: each of them has the players a moment late and a little elsewhere, and a boss chose
/// other moves in each game. A look that matters for one blow alone is each game's own: where a run at the player ends
/// (see <see cref="EndsRun"/>), and whether a blow that the creature repeats by itself goes on or ends (see
/// <see cref="ChecksRepeat"/>). A state that moves the creature after a player all along is wholly the scene host's
/// (see <see cref="KeepsAfterAPlayer"/>; the user, 11-30). Whom it goes after comes with each step, and a member who
/// comes in takes its health too. All else of a move each game plays itself, with the same dice: what it rolls goes by
/// the rolls that came with the step, so nothing waits for a number (the user, 11-15).
///
/// A part of such a creature with state machines of its own that looks at a player, like a hand of the boss at the end
/// of the second act, which aims its blades where the player it goes after stands, takes its steps as the creature
/// does: those that go by where the players are, and those that the creature or another part told it, are the scene
/// host's, and those are the ones that the scene host's game tells, as a part steps on many times in each move (see
/// <see cref="TakesOwnSteps"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How long a state machine of a creature that every game runs by itself keeps a step that it took, in seconds, to
    /// tell whether it took a step of the scene host's creature before the word of it came; the step that it is at
    /// stays kept as long as it is there, and those of a leap that it plays by itself through that leap (see
    /// <see cref="KeptOwnSteps"/>). Its last 8 steps were kept, however old, and one step of the scene host's not found
    /// among them dropped them all: the muckman of the swamp, under the water, went through 13 states in 0.03 s as it
    /// looked for where to come up, and the word of the step that began the look, which came 0.4 s after it took it,
    /// was taken for one that it had yet to take. It was pulled back under the water, 26.9, from where it was about to
    /// come up, twice (the partner's log of 12-03, 21:56:59.000 and 21:56:59.098; the user, 12-05).
    /// </summary>
    internal const float OwnStepsKeptFor = 1f;

    /// <summary>
    /// How far a creature that every game runs by itself may have stood from where the scene host's stood as both took
    /// the same step, before the log tells it: it is moved only as it makes a move (see OnOwnCreature).
    /// </summary>
    private const float OwnCreatureDrift = 0.5f;

    /// <summary>
    /// How far a creature that every game runs by itself may be in the scene host's game from where it was in a game
    /// that something outside told of something, and be told the same where it is (see <see cref="StaysNear"/>): about
    /// as far as a needle reaches, within which a player who strikes it in one game stands by it in every other. Not
    /// as it makes a move, where it is put however near (see <see cref="StaysWhereItIs"/>). Also how far one in a move
    /// after a player may be from where the scene host's is before it is put there (see CoopSave.OwnFollows).
    /// </summary>
    private const float OwnCreatureNear = 3f;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells a member who has just come in
    /// which state it is in here (see TellOwnState), which their own takes as it comes, wherever it is. So is a member
    /// told in whose game it came into what kills it, and all that is said here of one who has just come in goes for
    /// them too, but for the health, which both games know (see AskWhereItIs).
    /// </summary>
    private const ushort OwnToldPart = 9;

    /// <summary>
    /// The <see cref="CoopSaveUpdate.Key"/> of the word of a death of a creature that every game runs by itself that
    /// tells a member who has just come in that it lies dead here (see TellLyingDead): it drops nothing there and is no
    /// kill in the journal. That of one that died for good, not by a death of its own that its state machines play, is
    /// 1, and 0 that of any other.
    /// </summary>
    private const ulong OwnLyingDeadKey = 2;

    /// <summary>
    /// Where the word of a death of a creature that every game runs by itself tells the way of the blow that killed it,
    /// if there was one.
    /// </summary>
    private const int DeathWayValue = 10;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells a step that a blow of another
    /// player than this game's set off here as the game took the blow, which every other game takes where its own
    /// creature is (see MovesAt), with that player in <see cref="CoopSaveUpdate.Key"/>, as a throw names a player
    /// (see ThrownThings.CodeOf), and the number of the blow in their game in <see cref="CoopSaveUpdate.Sequence"/>:
    /// their game plays it with the moment that the game stands still for, the feel of their blow, which every other
    /// game leaves out, but for a parry of the creature, which every game plays (see CoopHits.TakesAnothersBlow).
    /// </summary>
    private const ushort OwnStruckPart = 10;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells a step that a blow of this game's
    /// player set off here as the game took the blow, which every other game takes where its own creature is (see
    /// StaysWhereItIs), without the moment that the game stands still for, which is this game's player's feel of their
    /// blow, but for a parry of the creature, which every game plays (see CoopHits.TakesAnothersBlow). So is a step
    /// that this game took as it struck back at a blow of another player at the word of their game, which played it
    /// first (see CoopSave.OwnStrikeBacks), and a step that a blow by no player set off here, which this game alone
    /// takes as the scene host's, for every game, and the others replay as a blow of this game's player (see
    /// CoopHits.TakeByNoPlayer). The number of a blow of this game's player, or of one by no player, is in
    /// <see cref="CoopSaveUpdate.Key"/> (see CoopSave.OwnBlows).
    /// </summary>
    private const ushort OwnHostStruckPart = 11;

    /// <summary>
    /// What an update of a creature that every game runs by itself is when the scene host's game tells the game of
    /// another player that it is through with a blow of theirs on it, whatever the blow set off there, with the number
    /// of the blow in their game in <see cref="CoopSaveUpdate.Sequence"/>: that game waits for an answer to it no more
    /// (see TellStrikeDone).
    /// </summary>
    private const ushort OwnStrikeDonePart = 14;

    /// <summary>
    /// Where in the values of an update of a creature that every game runs by itself the place of the player that it
    /// goes after is, beside it, as the game that took the step had them: x, then y (see SeeTargetAsTold).
    /// </summary>
    private const int OwnBesideValue = 8;

    /// <summary>
    /// Where in the values of an update of a creature that every game runs by itself that tells a member who has just
    /// come into the room which state it is in here (see TellOwnState) whether it is shown here is: 1, or 0 for out of
    /// sight.
    /// </summary>
    private const int OwnShownValue = 10;

    /// <summary>
    /// Where in those values how long its state machine has been in that state here is, in seconds of the time that the
    /// state's timers go by (see <see cref="GoOnInStateAsThere"/>).
    /// </summary>
    private const int OwnStateTimeValue = 11;

    /// <summary>
    /// Where in those values whether the place told is where it stood as that state started, rather than where it is
    /// now, is: 1, or 0 (see <see cref="MovesItselfFromStart"/>).
    /// </summary>
    private const int OwnFromStartValue = 12;

    /// <summary>
    /// Where in the values of an update of a creature that every game runs by itself its speed is, with how it falls
    /// after it (see <see cref="GoOnAsThere"/>).
    /// </summary>
    private const int OwnSpeedValue = 5;

    /// <summary>
    /// Where in the values of an update of a creature that every game runs by itself its health is, which a member who
    /// has just come into the room is told with it (see TellOwnState).
    /// </summary>
    private const int OwnHealthValue = 13;

    /// <summary>
    /// The most steps that a state machine takes through the states between on its way into a step of the scene host's
    /// (see WalkInto).
    /// </summary>
    private const int MaxWayInSteps = 16;

    /// <summary>
    /// The last steps of the state machines of the creatures that every game runs by itself, the last one last.
    /// </summary>
    private readonly Dictionary<Fsm, List<OwnStep>> _ownSteps = new();

    /// <summary>
    /// Whether a creature that every game runs by itself dies as another game told, which is not told back.
    /// </summary>
    private bool _dyingAsTold;

    /// <summary>
    /// The player whose blow the creature that dies as another game told died of there, with the number of the blow in
    /// their game, or null for none.
    /// </summary>
    private (ushort Striker, uint Strike)? _dyingOfBlow;

    /// <summary>
    /// The creatures that every game runs by itself that the game has die now (HealthManager.Die), with, for one whose
    /// death this game tells, the words of the steps that its state machines take in it, and whether each is one that
    /// the game hands them (see <see cref="OnOwnCreatureDie"/>), or null.
    /// </summary>
    private readonly Dictionary<HealthManager, List<(CoopSaveUpdate Word, bool Handed)>?> _dying = new();

    /// <summary>
    /// The deaths that this game tells of the creatures that the game has die now, the innermost last, each with what
    /// tells it as the game marks the creature dead (see <see cref="TellDeathAsMarkedDead"/>).
    /// </summary>
    private readonly List<(HealthManager Health, Action Tell)> _deathsToTell = [];

    /// <summary>
    /// The events by which the game hands a creature's death to its state machines (HealthManager.Die).
    /// </summary>
    private static readonly HashSet<string> DeathEvents = ["ZERO HP", "LAVA DEATH", "FATAL DAMAGE"];

    /// <summary>
    /// The state machines of creatures that every game runs by itself that wait here for a step of the scene host's
    /// (see OnOwnCreatureStep, <see cref="UpdateOwnCreatureHolds"/>).
    /// </summary>
    private readonly Dictionary<Fsm, OwnHold> _heldOwnSteps = new();

    /// <summary>
    /// The state machines that go on in the state that a step put them into from the next frame on (see
    /// <see cref="HoldForTheFrame"/>).
    /// </summary>
    private readonly List<Fsm> _heldForFrame = [];

    /// <summary>
    /// How a state machine waits here for a step of the scene host's.
    /// </summary>
    /// <param name="In">The state that it waits in.</param>
    /// <param name="Into">For one whose way out of that state is its own and that waits only to go into the state that
    /// it leads to, that state.</param>
    /// <param name="Way">For one that goes on by itself once nothing comes of that game, the event of the way that it
    /// picked here first (see CoopSave.OwnAlone).</param>
    /// <param name="Told">Whether another state machine of its creature told it to go that way.</param>
    /// <param name="At">When it began to wait, by Time.unscaledTime.</param>
    /// <param name="Ends">Whether that state came to its end here since it picked that way, which tells it but once to
    /// go on by another. Not one that ends in the frame in which it picks a way, whose end the game would never come
    /// to, as it goes that way before: a crawler that a blow finds in its wall, which goes back into it where no player
    /// is near, came out of the wall by the end of that look as the link was held up, and was 15 s out of it in one
    /// game and in it in the other (two test games, 12-23).</param>
    /// <param name="Clip">The clip a frame of which takes it out of that state, held at the frame while it waits (see
    /// <see cref="PutClipAsThere"/>).</param>
    private readonly record struct OwnHold(
        string In,
        string? Into = null,
        string? Way = null,
        bool Told = false,
        float At = 0f,
        bool Ends = false,
        ClipAt? Clip = null
    );

    /// <summary>
    /// The frame in which each state machine of a creature that every game runs by itself came to the state that it is
    /// in (see <see cref="HoldStillAtCheck"/>).
    /// </summary>
    private readonly Dictionary<Fsm, int> _cameInFrame = new();

    /// <summary>
    /// The creatures held still at a check as they wait for the scene host's step (see
    /// <see cref="HoldStillAtCheck"/>), by the state machine that waits: the check, the body and how fast it went.
    /// </summary>
    private readonly Dictionary<Fsm, (FsmState Check, Rigidbody2D Body, Vector2 Speed)> _heldStill = new();

    /// <summary>
    /// The actions by which a state goes by where the players are: those that look at where the player whom the
    /// creature goes after is, how far, whether it passed them, whether a player stands in one of its ranges, or
    /// whether this game's player has come into place, and those that look at whether a player sees the creature or at
    /// how many things are in a zone that a player comes into, like a creature that waits to be seen, or until no
    /// player is near to come out again: each game's player sees it and comes near at other moments (the user, 11-24).
    /// Facing one leaves where it goes as it is, and a song a creature hears in every game (see
    /// SharedDice.RollForSong).
    /// </summary>
    private static readonly HashSet<string> PlayerWayActionTypes = new(
        Entity.Action.ActionRegistry.TargetedFsmActionTypes
            .Where(type => !type.StartsWith("Face") && type is not ("Tk2DAnimationByDirection" or "TakeSilk"))
            .Concat([
                "CheckAlertRangeByName", "WaitForHeroInPosition", "CheckOutOfCamera", "GameObjectIsVisible",
                "CheckTrackTriggerCount", "CheckTrackTriggerCountV2"
            ])
    );

    /// <summary>
    /// The variables that the actions by which a state goes by where the players are store, for each state machine of
    /// a creature that every game runs by itself whose steps this game has looked at (see PlayerWayValuesOf).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _playerWayValues = new();

    /// <summary>
    /// The variables in which each state of a creature that every game runs by itself that was left by itself at a step
    /// of the scene host's keeps what its looks at the players find (see <see cref="LookedUpBy"/>).
    /// </summary>
    private readonly Dictionary<FsmState, HashSet<string>> _lookedUpBy = new();

    /// <summary>
    /// The variables that hold a value that each game has for itself, for each state machine of a creature that every
    /// game runs by itself whose steps this game has looked at (see ChoosesByOwnValue).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _ownValues = new();

    /// <summary>
    /// The variables that hold a value that something else gives each game, for each state machine of a creature that
    /// every game runs by itself whose steps this game has looked at (see GivenValuesOf).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _givenValues = new();

    /// <summary>
    /// The variables that may hold what a look at the players found, or a value that something else gives each game,
    /// for each state machine of a creature that every game runs by itself whose steps this game has looked at (see
    /// LookedOrGivenValuesOf).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _lookedOrGivenValues = new();

    /// <summary>
    /// The variables that the machines of each loaded room that run by the scene host's word, and the creatures of it
    /// that every game runs by itself, set on other state machines, by the name of the state machine and of the
    /// variable (see MachineSetValues).
    /// </summary>
    private readonly Dictionary<string, HashSet<(string Fsm, string Variable)>> _machineSetValues = new();

    /// <summary>
    /// Whether each state machine of a creature that every game runs by itself whose steps this game has taken makes
    /// moves of it (see MakesMoves).
    /// </summary>
    private readonly Dictionary<Fsm, bool> _makesMoves = new();

    /// <summary>
    /// Whether each state machine of a creature that every game runs by itself whose steps this game has taken only
    /// shows it (see OnlyShows).
    /// </summary>
    private readonly Dictionary<Fsm, bool> _onlyShows = new();

    /// <summary>
    /// The kinds of actions that show a creature: they turn it to the player it goes after, read how it goes and play
    /// its clips (see <see cref="OnlyShows"/>).
    /// </summary>
    private static readonly HashSet<string> ShowingActionTypes = [
        "FaceObjectV2", "CheckFacingTarget", "FlipScale", "GetVelocity2d", "FloatTestToBool", "SetBoolByXScale",
        "SetBoolValue", "SetBoolValueAtTime", "BoolTestMulti", "Tk2dPlayAnimation", "Tk2dPlayAnimationWithEvents"
    ];

    /// <summary>
    /// The kinds of actions that look where the players are and move nothing, and those that do nothing to the body of
    /// their creature: they keep counts, times and places of their state machine and test them, find things, wait, tell
    /// events, set what other state machines go by, show effects, spawn things or set what blows do to it. A state
    /// machine of these alone watches the players and makes no move (see <see cref="MakesMoves"/>).
    /// </summary>
    private static readonly HashSet<string> WatchingActionTypes = [
        "CheckAlertRange", "CheckAlertRangeByName", "CheckTargetDirection", "CheckTrackTriggerCount",
        "CheckTrackTriggerCountV2", "CheckHeroPerformanceRegion", "CheckHeroPerformanceRegionV2", "CheckOutOfCamera",
        "GameObjectIsVisible", "Trigger2dEvent", "GetDistance", "GetDistanceV2",
        "SetFloatValue", "SetIntValue", "SetBoolValue", "SetStringValue", "FloatAdd", "IntAdd", "FloatClamp",
        "IntClamp", "FloatMultiply", "FloatOperator", "IntOperator", "BoolFlip", "BoolOperator", "FloatCompare",
        "IntCompare", "BoolTest", "BoolAllTrue", "BoolNoneTrue", "FloatTestToBool", "IntSwitch", "FloatSwitch",
        "RandomFloat", "RandomInt", "RandomBool", "Wait", "WaitRandom", "NextFrameEvent", "SendEvent",
        "SendEventByName", "SendEventByNameV2", "AddEventRegister", "PlayParticleEmitterInState",
        "PreventInvincibleEffect", "SetInvincible", "CheckFacingTarget", "FindNamedChild", "FloatSubtract",
        "FloatDivide", "PlayerdataIntCompare", "GetAngleToTarget2D", "PlayAudioEvent", "TakeSilk", "AddUsingSilk",
        "RemoveUsingSilk", "GetXDistance", "GetYDistance", "GetPosition2d", "GetPosition2D", "GetScale", "GetParent",
        "GetVector2XY", "SetVector2XY", "FindAlertRange", "FindClosest", "FloatInRange", "FloatAddRandom",
        "RandomlyFlipFloat", "ClampAngleByScale", "BoolTestMulti", "BoolTestToGameObject", "CheckXPosition",
        "CheckYPosition", "CheckIfToolEquipped", "CheckIsBlackThreaded", "RayCast2dV2", "SendRandomEvent",
        "SendRandomEventV4", "SendEventToRegister", "SetFsmBool", "SetFsmFloat", "SetFsmGameObject", "SetFsmVector2",
        "SpawnObjectFromGlobalPool", "Tk2dWatchAnimationEvents", "TransitionToAudioSnapshot", "BoolCompare",
        "BoolFlipEveryFrame", "CheckYPositionV2", "FloatAddV3", "FloatInRangeV2", "FloatOperatorConditional",
        "SetBoolByXScale", "SetFloatValueV2", "GetFsmBool", "GetPosition", "SendEventByScale"
    ];

    /// <summary>
    /// The event by which the state machine of a creature goes to what it does as the player is dead.
    /// </summary>
    private const string PlayerDeadEvent = "HORNET DEAD";

    /// <summary>
    /// The message that sets whether a creature is struck by nails (see HealthManager).
    /// </summary>
    private const string NailImmunityMessage = "SetImmuneToNailAttacks";

    /// <summary>
    /// The kinds of actions that do what they do to the object that they are given alone: put it, set it going, turn
    /// it, size it, hang it elsewhere, switch it or its collider on or off, set how fast its particles fly, or tell it
    /// something. Given another object than their creature, they do nothing to its body (see
    /// <see cref="OnlyWatches"/>).
    /// </summary>
    private static readonly HashSet<string> ObjectActionTypes = [
        "SetCollider", "SetPositionToObject2D", "SetPosition", "SetPosition2d", "SetPosition2D", "SetVelocityAsAngle",
        "SetRotation", "SetScale", "SetParent", "ActivateGameObject", "ActivateGameObjectDelay",
        "SetParticleEmissionSpeed", "SendMessage", "TranslateRandom", "ClampPosition", "RandomlyFlipScale"
    ];

    /// <summary>
    /// The field of each kind of <see cref="ObjectActionTypes"/> that holds the object it is given, by type, for the
    /// types that were looked up.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo?> ObjectFields = new();

    /// <summary>
    /// Whether a step of the scene host's into each state of each state machine of a creature that every game runs by
    /// itself, whose steps this game has taken, leads it on a way that puts it at a place of its own (see
    /// PutsItselfOnItsWay).
    /// </summary>
    private readonly Dictionary<(Fsm Fsm, string State), bool> _putsItself = new();

    /// <summary>
    /// Whether each state of a creature that every game runs by itself, or of a part of it, whose steps this game has
    /// looked at puts something where the player that the creature goes after is (see PlacesByPlayer).
    /// </summary>
    private readonly Dictionary<FsmState, bool> _placesByPlayer = new();

    /// <summary>
    /// How each state of a creature that every game runs by itself, by each event, whose steps this game has looked at
    /// ends a run at the player it goes after (see RunEndOf).
    /// </summary>
    private readonly Dictionary<(FsmState State, string Event), RunEnd> _runEnds = new();

    /// <summary>
    /// The blows that each state machine of a creature that every game runs by itself, whose steps this game has looked
    /// at, repeats by itself, by the count of each, with the states on the way of the blow back to itself (see
    /// RepeatsOf).
    /// </summary>
    private readonly Dictionary<Fsm, Dictionary<string, HashSet<FsmState>>> _repeats = new();

    /// <summary>
    /// Whether each state of a creature that every game runs by itself, whose steps this game has looked at, checks
    /// whether a blow that the creature repeats by itself goes on (see ChecksRepeat).
    /// </summary>
    private readonly Dictionary<FsmState, bool> _checksRepeat = new();

    /// <summary>
    /// Whether each state of a creature that every game runs by itself, by each event, whose steps this game has looked
    /// at goes on by what its creature does itself, with when the state that its state machine was in had started, or
    /// -1 for a state that it was not in (see GoesOnByItself).
    /// </summary>
    private readonly Dictionary<(FsmState State, string Event), (bool Goes, float InSince)> _goesOnByItself = new();

    /// <summary>
    /// The variables of each state machine of a creature that every game runs by itself, whose steps this game has
    /// looked at, that may hold what a look at a player found, a roll, or a value that each game has for itself (see
    /// ValuesNotOfItsOwn).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _valuesNotOfItsOwn = new();

    /// <summary>
    /// The variables that any state machine of each loaded room sets on other state machines, by the name of the state
    /// machine and of the variable (see RoomSetValues).
    /// </summary>
    private readonly Dictionary<string, HashSet<(string Fsm, string Variable)>> _roomSetValues = new();

    /// <summary>
    /// The kinds of actions that send their state on by what its creature does itself, with what they are given: a
    /// test of a number or a switch of its state machine, where it is against a mark, on which side of one or whether it
    /// passed one, like the points that the gulls fly to and fro between, what a
    /// wall or the ground does to it as it moves, or the end of a while (see GoesOnByItself). The body of a creature
    /// touches no player: the body of this game's player goes through creatures, and the figures of the others are
    /// triggers. Not the next frame: sent a frame after the state's looks at the players, it is the way that they did
    /// not take (review of 26d9231: a scout that looked once and went on to dig the next frame dug in every game that
    /// follows the scene host's).
    /// </summary>
    private static readonly HashSet<string> OwnWayActionTypes = [
        "FloatCompare", "FloatTestToBool", "FloatSwitch", "IntCompare", "IntSwitch", "BoolTest", "BoolTestMulti",
        "BoolAllTrue", "BoolAnyTrue", "BoolNoneTrue", "CheckXPosition", "CheckYPosition", "CheckYPositionV2",
        "CheckTargetDirection", "CheckPassedTarget", "CheckCollisionSide", "CheckCollisionSideEnter", "RayCast2d",
        "RayCast2dV2", "CheckIsCharacterGrounded", "Wait"
    ];

    /// <summary>
    /// The kinds of actions that work out a number or a switch of their state machine from what they are given alone:
    /// how far its creature is from a mark, where it is, how fast it goes, what a ray from it hits, what it touches of
    /// the walls and the ground, or other numbers and switches (see ValuesNotOfItsOwn).
    /// </summary>
    private static readonly HashSet<string> OwnValueActionTypes = [
        "GetXDistance", "GetYDistance", "GetDistance", "GetDistanceV2", "GetPosition", "GetPosition2d", "GetPosition2D",
        "GetVelocity2d", "GetSpeed2d", "GetScale", "GetAngleToTarget2D", "SetFloatValue", "SetFloatValueV2",
        "SetIntValue", "SetBoolValue", "SetBoolValueAtTime", "FloatAdd", "FloatAddV2", "FloatSubtract", "FloatMultiply",
        "FloatMultiplyV2", "FloatDivide", "FloatOperator", "FloatAbs", "FloatClamp", "FloatMinClamp", "FloatInRange",
        "FloatAddV3", "FloatInRangeV2", "FloatOperatorConditional", "FloatSignToBool", "IntAdd", "IntOperator",
        "IntClamp", "IntTestToBool", "IntCompareToBool", "BoolFlip", "BoolOperator", "BoolCompare", "SetBoolByXScale",
        "ConvertIntToFloat", "ConvertFloatToInt", "ConvertBoolToFloat", "ConvertBoolToInt"
    ];

    /// <summary>
    /// The kinds of actions that look at the players whatever they are given: whether one stands in a range of the
    /// creature, plays near it, has come into place, is seen or sees it, or how many are in a zone. So does an action
    /// that feels what touches it, which may be a player, and one that is given a player, like a look at the side of
    /// the creature that they are on (see IsPlayerLook).
    /// </summary>
    private static readonly HashSet<string> PlayerLookActionTypes = [
        "CheckAlertRange", "CheckAlertRangeByName", "CheckHeroPerformanceRegion", "CheckHeroPerformanceRegionV2",
        "WaitForHeroInPosition", "CheckOutOfCamera", "GameObjectIsVisible", "CheckTrackTriggerCount",
        "CheckTrackTriggerCountV2"
    ];

    /// <summary>
    /// The kinds of looks that send their events by name: they hold the name of an event where others hold the event
    /// (see SendsIn).
    /// </summary>
    private static readonly HashSet<string> NamedEventLookTypes = [
        "CheckAlertRangeByName", "CheckCanSeeHero", "GetCanSeeHero", "GetCanSeeHeroV2", "SendTrigger2DEventByName"
    ];

    /// <summary>
    /// The fields of each of those kinds of looks that hold the name of an event, by type, for the types that were
    /// looked up, and none of any other kind (see NamedEventFieldsOf).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> NamedEventFields = new();

    /// <summary>
    /// The fields of each kind of action that hold an object it is given, other than where it keeps what it found, by
    /// type, for the types that were looked up (see GivenAPlayer).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> GivenObjectFields = new();

    /// <summary>
    /// How fast, in units a second, a creature goes as it runs at the player it goes after (see EndsRun), rather than
    /// standing as the player comes near or gets past it: one that stands its ground and turns round to a player who
    /// comes past it chooses to turn or not by where the player is, which stays the scene host's, as every such pick.
    /// The big pilgrim runs past at 18.
    /// </summary>
    private const float RunsPastSpeed = 3f;

    /// <summary>
    /// How a state ends a run of its creature at the player it goes after (see RunEndOf): not at all, whichever way the
    /// creature goes, or only as it goes across or up and down, the way along which the player comes to be on another
    /// side of it.
    /// </summary>
    [Flags]
    private enum RunEnd {
        None = 0,
        EitherWay = 1,
        Across = 2,
        Upright = 4
    }

    /// <summary>
    /// The kinds of actions that look how far the player that the creature goes after is (see RunEndOf,
    /// <see cref="PlaceLookActionTypes"/>).
    /// </summary>
    private static readonly HashSet<string> DistanceLookActionTypes = [
        "GetXDistance", "GetYDistance", "GetDistance", "GetDistanceV2"
    ];

    /// <summary>
    /// The kinds of actions that look where the player that the creature goes after is from it: how far, on which side
    /// of it, or whether it has passed them (see ChecksRepeat).
    /// </summary>
    private static readonly HashSet<string> PlaceLookActionTypes = [
        ..DistanceLookActionTypes, "CheckTargetDirection", "CheckPassedTarget"
    ];

    /// <summary>
    /// The kinds of actions that set a number of their state machine anew, like the count of a blow that their creature
    /// is to repeat (see ComesInAsItWas).
    /// </summary>
    private static readonly HashSet<string> CountSetActionTypes = [
        "SetIntValue", "SetFloatValue", "RandomInt", "RandomFloat"
    ];

    /// <summary>
    /// The kinds of actions that test a number or a switch of their state machine, or where their creature is, as their
    /// state starts or at every frame, and send the state on by it (see RunEndOf, TestsOnlyAtStart).
    /// </summary>
    private static readonly HashSet<string> TestActionTypes = [
        "BoolTest", "BoolTestMulti", "BoolAllTrue", "BoolAnyTrue", "BoolNoneTrue", "FloatCompare", "FloatSwitch",
        "IntCompare", "IntSwitch", "CheckXPosition", "CheckYPosition"
    ];

    /// <summary>
    /// The state machines of creatures that every game runs by itself that took a step here that a blow set off, of
    /// this game's player or another's as it came, or a hurt of a player (see CoopSave.OwnHits), and go on from there
    /// by themselves until they next wait for a step of the scene host's (see TakeOwnStep).
    /// </summary>
    private readonly HashSet<Fsm> _ownWays = new();

    /// <summary>
    /// The states that each state machine of a creature that every game runs by itself went through here since it last
    /// started (see <see cref="IsPast"/>).
    /// </summary>
    private readonly Dictionary<Fsm, HashSet<string>> _statesBehind = new();

    /// <summary>
    /// The steps of the scene host's, with whose game they came from, that a state machine of a creature that every
    /// game runs by itself gets to here by itself from where it is, or is told to go to once another one of its
    /// creature gets to a step of its own (see <see cref="ToldOnTheWay"/>), the first first, as long as it has not got
    /// to them (see <see cref="KeepOwnStep"/>), with whether it got to each by itself from where it was as it came.
    /// </summary>
    private readonly Dictionary<Fsm, List<(ClientPlayerData Player, CoopSaveUpdate Step, bool ByItself)>>
        _keptOwnSteps = new();

    /// <summary>
    /// Whether this game takes the steps of the scene host's that a state machine kept (see
    /// <see cref="TakeKeptSteps"/>).
    /// </summary>
    private bool _takingKeptSteps;

    /// <summary>
    /// The line of steps of the scene host's of each creature that every game runs by itself that has one (see
    /// <see cref="InLine"/>), by the creature.
    /// </summary>
    private readonly Dictionary<GameObject, InLine> _stepsInLine = new();

    /// <summary>
    /// The creatures with lines of steps of the scene host's, as this game looks at them each frame (see
    /// <see cref="UpdateStepsInLine"/>), kept to make no garbage.
    /// </summary>
    private readonly List<GameObject> _linesLookedAt = [];

    /// <summary>
    /// The creature whose steps of the scene host's that waited in line this game takes now, out of the line, with when
    /// the line began, until which the steps that its state machines took by themselves stay kept (see
    /// <see cref="LineSince"/>), or null.
    /// </summary>
    private (GameObject Creature, float Since)? _lineTaken;

    /// <summary>
    /// The state of the last step of each state machine of a creature that every game runs by itself that came from
    /// each player's game, as the scene host's, when it came here and its number there (see <see cref="NoteStay"/>),
    /// since that game has run it (see <see cref="ForgetStepsCame"/>). By the player and not by their ID, which one
    /// who comes back takes up again with numbers that begin anew.
    /// </summary>
    private readonly
        Dictionary<(ClientPlayerData Player, string Place, string Fsm), (string State, float At, uint Order)>
        _stepsCame = new();

    /// <summary>
    /// How long after a step of the scene host's came here, in seconds of real time, a state machine of a creature that
    /// every game runs by itself that gets to it by itself may still be on its way to it: later than that, the creature
    /// is set onto the scene host's latest (see <see cref="UpdateKeptSteps"/>). A move that the game plays by itself
    /// ends within moments, and one that has not by then waits in a state for what does not come here, like a place
    /// that it never gets to (review of 06e0bad), and a game that stopped for a moment is that much behind from then on
    /// (the user, 11-23). For as long may one be on its way to where the scene host's was as it took the step (see
    /// <see cref="StillOnItsWay"/>). It was a second until 12-07 (the user): of the steps that the creatures got to by
    /// themselves in the logs of 12-06, nine in ten took 0.15 s at most and 99 in a hundred 0.6 s, and half a second
    /// sets the user's game onto the scene host's about once more a minute. What another game told of a thing that
    /// cannot take it yet waits here as long at the most (see CoopHits.WaitTime): one number for both.
    /// </summary>
    internal const float MoveThroughWait = 0.5f;

    /// <summary>
    /// Whether this game takes steps of the scene host's that waited here, in line (see
    /// <see cref="UpdateStepsInLine"/>) or kept, which go into no line behind a move played through as it does.
    /// </summary>
    private bool _takingStepsAfterMove;

    /// <summary>
    /// Whether this game sets a creature onto the scene host's latest steps, half a second behind them (see
    /// <see cref="UpdateKeptSteps"/>), or through those before its death (see <see cref="TakeStepsBeforeDeath"/>):
    /// none of them is kept to be got to by itself, nor waits for a move.
    /// </summary>
    private bool _settingOntoLatest;

    /// <summary>
    /// While this game sets a creature through steps of the scene host's in one go, those that play as the game has
    /// them (see <see cref="EnterQuietOnTheWay"/>): the words of each state machine of the creature and of its parts
    /// that that game made in the frame of the last of them, and apart from them those of its picks in the frame of its
    /// last pick (see <see cref="PlayLastFramesAsIs"/>), or in the frame of the step that they are taken before (see
    /// <see cref="TakeKeptStepsBefore"/>), and before its death those that it made in the frame of the death (see
    /// <see cref="TakeStepsBeforeDeath"/>). What that game did in one frame it did at once, as these play here at once:
    /// until 12-15 the last step alone played so, and the pirate that leaps at a player and blows itself up as it
    /// lands, set through its landing, its blast and its death, blew up with no sound and no shake, as its blast was a
    /// step before its death in the same frame there (found reading; the user, 12-15).
    /// </summary>
    private readonly HashSet<CoopSaveUpdate> _stepsAsIs = new();

    /// <summary>
    /// The state machines that this game set on their way into a step of the scene host's that plays as the game has
    /// it (see <see cref="_stepsAsIs"/>), or that got to its state by themselves, what they go to from there on
    /// playing as the game has it.
    /// </summary>
    private readonly HashSet<Fsm> _atStepAsIs = new();

    /// <summary>
    /// The creature that takes the steps of the scene host's before a death that another game told (see
    /// <see cref="TakeStepsBeforeDeath"/>), or null: marked dead by the word already, it comes back from no death with
    /// the health that it still has on them, and nothing of its own starts on them (see
    /// <see cref="CatchesUpInAFrame"/>).
    /// </summary>
    private GameObject? _stepsBeforeDeathOf;

    /// <summary>
    /// How many states that play as the game has them, one inside another, this game takes state machines into as it
    /// sets them through steps of the scene host's one after another (see <see cref="EnterQuietOnTheWay"/>): what
    /// such a state sets off in other state machines as it starts plays so too.
    /// </summary>
    private int _playingAsIs;

    /// <summary>
    /// The kinds of actions that play a sound once, which is heard over every other one, or shake the camera, that a
    /// state leaves out where this game sets a state machine through it on its way to a later step of the scene
    /// host's (see <see cref="EnterQuietOnTheWay"/>). Not those that play a sound on a source of the creature's own,
    /// which the next play of it starts over, nor a loop, which goes on after the state.
    /// </summary>
    private static readonly HashSet<string> NoisesOnTheWay = [
        "PlayAudioEvent", "PlayAudioEventV2", "PlayAudioEventRandom", "PlayAudioEventRandomV2",
        "PlayAudioEventRandomBool", "PlayRandomAudioClipTable", "PlayRandomAudioClipTableV2",
        "PlayRandomAudioClipTableV3", "AudioPlayerOneShot", "AudioPlayerOneShotSingle", "AudioPlayerOneShotSingleV2",
        "AudioPlayRandom", "AudioPlayRandomSingle", "AudioPlayRandomVoice", "AudioPlayRandomVoiceFromTable",
        "AudioPlayRandomVoiceFromTableV2", "AudioPlayRandomVoiceFromTableBool", "PlayOneShotOnAudioSource",
        "PlaySound", "PlayRandomSound", "LimitedPlayAudioClipSpawn", "DoCameraShake", "DoCameraShakeV2",
        "DoCameraShakeV3", "DoCameraShakeV4", "DoCameraShakeRepeating", "DoCameraShakeRepeatingV2",
        "CameraRumbleSequence"
    ];

    /// <summary>
    /// The steps of the scene host's that a state machine of a creature that every game runs by itself went on its way
    /// into through a state between, which does its part over a while and has not finished into the step yet (see
    /// OnOwnCreature).
    /// </summary>
    private readonly Dictionary<Fsm, CoopSaveUpdate> _waysThrough = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that a blow of this game's player set off on a
    /// way of their own here, in a game that follows the scene host's, with until when, in unscaled time, the steps of
    /// the scene host's of them are from before the blow there (see <see cref="AwaitsLocalBlow"/>), the number of the
    /// blow (see Blow.Number), which the answer of that game names: an answer to an earlier blow is from
    /// before this one there, and the state that the blow set it off into here, the first of its way that the answer
    /// has not come to yet, into which a blow there turns it only from some states (see <see cref="CanTurnInto"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (float Until, uint Strike, string Into)> _awaitedBlows = new();

    /// <summary>
    /// The newest step of the scene host's of each state machine in <see cref="_awaitedBlows"/> that was let go of as
    /// from before the blow there, or as one of the answer that the creature did not take here on its way to what the
    /// blow set off, with whose game it came from: taken as the wait for the answer runs out with no
    /// answer, as the scene host's creature, in which the blow set nothing off there, went on meanwhile, and a state
    /// machine here waited for the step after it (review of 45dad32).
    /// </summary>
    private readonly Dictionary<Fsm, (ClientPlayerData Player, CoopSaveUpdate Step)> _stepsBeforeBlow = new();

    /// <summary>
    /// How long, in seconds, the steps of the scene host's of a state machine that a blow of this game's player set off
    /// on a way of its own are taken for steps from before the blow there, at the most (see
    /// <see cref="AwaitsLocalBlow"/>): the scene host's game has the blow a round trip later, and answers it with a
    /// step of its own, unless the blow sets nothing off there, and then tells that it is through with it, however it
    /// got through (see TellStrikeDone). This is for a word that never comes, as from a game that had nothing here of
    /// what was struck, and none can come while the link is held up, which is not
    /// counted: the boss of the stage, killed by the user as the link broke for 11.7 s, was set back by the steps from
    /// before, which came in a lump as it was back, into the whirlwind that it was killed in, 25.1 away, and flew and
    /// died once more (the user's log of 11-29, 21:09:50.822).
    /// </summary>
    private const float LocalBlowAnswerWait = 1f;

    /// <summary>
    /// How long, in seconds, nothing has come of a player in the room (see ClientPlayerData.HeardAt), or what was sent
    /// to the server has not been taken in there, for the link to count as held up for
    /// <see cref="LocalBlowAnswerWait"/>. The link of the player whose server it is, to their own server, never is.
    /// </summary>
    private const double LinkHeldUpAfter = 0.5;

    /// <summary>
    /// While a state machine goes through the states between into a step of the scene host's (see WalkInto): the
    /// states of the part of it that the step goes round in, the step, and the states that it went through.
    /// </summary>
    private HashSet<string>? _wayInLoop;

    private CoopSaveUpdate? _wayInStep;
    private string? _wayInFrom;
    private readonly List<string> _wayInStates = [];

    /// <summary>
    /// Where a creature that had not got up yet rests, while it gets up on its way into a step of the scene host's (see
    /// WalkInto): until it comes to the step, the states on the way, and what they set off, play no sound and shake no
    /// camera (see <see cref="EnterQuietOnTheWay"/>), and the rest does not look where the players are.
    /// </summary>
    private FsmState? _gettingUpFrom;

    /// <summary>
    /// While a state machine goes on in a frame through what is left of a way of its own (see PlayOnInAFrame): that
    /// state machine, the state that it started from, the state of the step of the scene host's, and the states that it
    /// gets to only through the one it started from, but for an end of the way that would leave the creature away (see
    /// LeaveOutGoingAway); and the states that it went through.
    /// </summary>
    private PlayOn? _playOn;

    private readonly List<string> _playedOn = [];

    /// <summary>
    /// A state machine that goes on in a frame through what is left of a way of its own (see <see cref="_playOn"/>).
    /// </summary>
    private readonly record struct PlayOn(Fsm Fsm, FsmState From, string Step, HashSet<FsmState> Only);

    /// <summary>
    /// The player whose game's step of a creature that every game runs by itself this game took last, as the scene
    /// host's (see OnOwnCreature).
    /// </summary>
    private ushort _stepsHost;

    /// <summary>
    /// The steps that a state machine of a creature that every game runs by itself took here one after another within
    /// one frame, that the members in the room were told with nothing else between them (see
    /// <see cref="RoundsBefore"/>): the state that each left, its state, what another state machine set on it there,
    /// and how many words there were before it.
    /// </summary>
    private readonly List<(FsmState? Left, FsmState State, List<string> SetOnIt, int WordsBefore)> _toldInARow = [];

    /// <summary>
    /// The state machine that took the steps told in a row, the frame in which it did, and how many words there were
    /// after them (see <see cref="_toldInARow"/>).
    /// </summary>
    private (Fsm Fsm, int Frame, int WordsAfter) _toldInARowOf;

    /// <summary>
    /// How often a state machine goes into one state in one go before it counts as going round for nothing, whatever
    /// its states do (see <see cref="RoundsBefore"/>): more than twice as often as the state machine of any creature
    /// goes round to make something each time, which is up to four times, as the one that calls four gulls does.
    /// </summary>
    private const int MostRoundsInOneGo = 10;

    /// <summary>
    /// The searches that state machines go round in silently, by state machine (see <see cref="Search"/>).
    /// </summary>
    private readonly Dictionary<Fsm, Search> _searching = new();

    /// <summary>
    /// The search that a state machine went out of last, in the frame of its step out, which is yet to take what it
    /// worked with, or null.
    /// </summary>
    private Search? _searched;

    /// <summary>
    /// Whether each state of a creature that every game runs by itself that it went round to does nothing but search
    /// (see <see cref="Searches"/>).
    /// </summary>
    private readonly Dictionary<FsmState, bool> _searches = new();

    /// <summary>
    /// How the names of those actions that roll (SharedDice.RollingActionNames) begin that are no part of a search:
    /// they make or fling things, which reach beyond the creature and stay told round by round, or they play a sound
    /// or an animation or walk the creature, which is no search either.
    /// </summary>
    private static readonly string[] NoSearchRollStarts = [
        "Spawn", "Fling", "Create", "Audio", "PlayRandom", "Walk", "WallClinger"
    ];

    /// <summary>
    /// The kinds of actions that set how fast their creature goes, or keep that within a limit.
    /// </summary>
    private static readonly string[] SpeedActionTypes = ["SetVelocity2d", "SetVelocityByScale", "ClampVelocity2D"];

    /// <summary>
    /// The kinds of actions of a search (see <see cref="Searches"/>): those that look, reckon, roll or pick, set what
    /// their state machine keeps or how fast their creature goes, or put or turn something, as the next round does
    /// anew. A pirate that jumped off its ship and fell past the rings looked for one to hook on to some 1000 times in
    /// a frame, as often as the game lets a state machine go round, and its fall, which holds its speed
    /// (SetVelocityByScale, ClampVelocity2D, then missing here), had every round told: it held the partner's game 1 s,
    /// a second one another, and all that she did for the next 46 s reached the user at once after it: they lay in the
    /// cocoon that she had long opened, and gave up 0.6 s before (both logs of 12-25, 22:09:38.303 to 22:10:26.310).
    /// Those that roll are the
    /// dice's own list but for what makes, flings, sounds or walks (<see cref="NoSearchRollStarts"/>), so that one the
    /// dice learn is part of a search too: the last boss, which tries up to 100 places in a frame and flips on which
    /// side of the player each is (RandomlyFlipFloat, then missing here), told every one of them where none fitted,
    /// 80 kB in a frame, more than a packet holds: it was dropped with all that was in it (two test games, 12-24).
    /// </summary>
    private static readonly HashSet<string> SearchActionTypes = [
        ..OwnWayActionTypes, ..OwnValueActionTypes, ..PlayerLookActionTypes,
        ..Array.FindAll(SharedDice.RollingActionNames, RollsInSearch), "FindClosest", "GetColliderRange",
        "GetSceneDimensions", "GetFsmString", "GameObjectCompare", "StringSwitch", "GetVector2XY", "GetVector3XYZ",
        "SetVector2XY", "SetVector3XYZ", "SetVector2Value", "SetVector3Value", "Vector2Multiply",
        "ConvertAngleToVector2", "DistanceBetweenPoints", "GetDifferenceBetweenFloats", "NextFrameEvent",
        "SetMeshRenderer", "SetPosition", "SetPosition2d", "SetPosition2D", "SetPositionToObject",
        "SetPositionToObject2D", "Translate", "FaceObjectV2", "GameObjectIsNull", "GetTrackTriggerClosestObject",
        ..SpeedActionTypes
    ];

    /// <summary>
    /// Those of <see cref="SearchActionTypes"/> that put, turn, move or show something, which stays to be seen while a
    /// search waits for the next frame (see <see cref="TriesUnseen"/>).
    /// </summary>
    private static readonly HashSet<string> SearchPutTypes = [
        "SetMeshRenderer", "SetPosition", "SetPosition2d", "SetPosition2D", "SetPositionToObject",
        "SetPositionToObject2D", "Translate", "TranslateRandom", "FaceObjectV2", "RandomlyFlipScale",
        "RandomlyFlipYScale", "SetRandomRotation", "Tk2dSpriteSetIdRandom", ..SpeedActionTypes
    ];

    /// <summary>
    /// Whether an action that rolls, by the name of its kind, is part of a search (see
    /// <see cref="NoSearchRollStarts"/>).
    /// </summary>
    private static bool RollsInSearch(string name) {
        foreach (var start in NoSearchRollStarts) {
            if (name.StartsWith(start, StringComparison.Ordinal)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Watches the creatures that every game runs by itself go from one state to another and die.
    /// </summary>
    private void RegisterOwnCreatureHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        OwnThreads.SendToRoomMembers = SendToRoomMembers;
        CoopHits.ReplayedStrike = TellStrikeDone;
        CoopHits.TakesOthersExtract = TakeOthersExtract;
        CoopHits.LinesUp = LinesUp;
        CoopHits.TellsRolling = SendToRoomMembers;
        OwnCreatures.HasNoHealthAsTold = HasNoHealthAsTold;
        OwnCreatures.MakesAlike = machine => LayoutOf(machine.gameObject) != null;
        OwnCreatures.VisitOf = VisitOf;
        OwnCreatures.BeatOf = BeatOf;
        SharedDice.RoomRollName = RoomRollNameOf;
        GamePatcher.OrderOfPlayer = OrderOf;
        GamePatcher.RoomTime = () => RoomTime;
        GamePatcher.TellsLarvaRound = (range, round, holds) => SendToRoomMembers(LarvaRound(range, round, holds));
        GamePatcher.TellsTimedPick = (timer, children) => SendToRoomMembers(TimedPick(timer, children));
        GamePatcher.TellsRoomRolls = (scene, parts, rounds) => SendToRoomMembers(RoomRolls(scene, parts, rounds, false));
        GamePatcher.TellsWalk = TellOwnWalk;
        GamePatcher.LineMoved = NoteLineMove;
        CreatureMoves.IsRound = (fsm, state) =>
            GoesRound(fsm, state) && !FoughtLately(OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject);
        RegisterRunnerHooks();
        RegisterKnockbackHooks();
        ToldParts.OwnPick = OwnPickOf;
        ToldParts.ToldOwnPick = TellOwnPick;
        SharedDice.PickedByTell = TellPickByTell;
        GamePatcher.LetChildOut = OnChildLetOut;
        RegisterBroughtBackHooks();
        _hooks.Add(
            typeof(Fsm).GetMethod("SwitchState", flags, null, [typeof(FsmState)], null),
            new Action<Action<Fsm, FsmState>, Fsm, FsmState>(OnOwnCreatureStep)
        );

        // Its picks of a child of an object of the room at random, which every game makes by the same dice (see
        // CoopSave.OwnPicks)
        _hooks.Add(
            typeof(HutongGames.PlayMaker.Actions.GetRandomChild).GetMethod(
                "DoGetRandomChild", flags, null, Type.EmptyTypes, null
            ),
            new Action<Action<HutongGames.PlayMaker.Actions.GetRandomChild>,
                HutongGames.PlayMaker.Actions.GetRandomChild>(OnChildPick)
        );
        _hooks.Add(
            typeof(ChildList).GetMethod(nameof(ChildList.GetRandomChild), InstanceFlags),
            new Func<Func<ChildList, GameObject>, ChildList, GameObject?>(OnPickFromChildList)
        );

        // Its checks of what a player has on (see CoopSave.OwnToolChecks)
        _hooks.Add(
            typeof(HutongGames.PlayMaker.Actions.CheckIfToolEquipped).GetProperty("IsTrue", flags)?.GetGetMethod(true),
            new Func<Func<HutongGames.PlayMaker.Actions.CheckIfToolEquipped, bool>,
                HutongGames.PlayMaker.Actions.CheckIfToolEquipped, bool>(OnToolCheck)
        );

        // The largest of the ways to die, which the others call, and the moment in it that the game marks the
        // creature dead (see DieHere)
        var dieMethod = typeof(HealthManager).GetMethod(
            nameof(HealthManager.Die), flags, null,
            [
                typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject), typeof(bool),
                typeof(float), typeof(bool), typeof(bool)
            ],
            null
        );
        _hooks.Add(
            dieMethod,
            new Action<Action<HealthManager, float?, AttackTypes, NailElements, GameObject, bool, float, bool, bool>,
                HealthManager, float?, AttackTypes, NailElements, GameObject, bool, float, bool, bool>(OnOwnCreatureDie)
        );
        _hooks.Change(dieMethod, TellDeathAsMarked);

        // What it switches on of the room for a catch of a player (see CoopSave.OwnCatchThings)
        RegisterCatchThingHook();

        // Its look at its health (see CoopSave.OwnHealth), and its health given anew and healed (see
        // CoopSave.OwnLosses)
        RegisterOwnHealthHook();
        RegisterOwnLossHooks();
    }

    /// <summary>
    /// Hook for a state machine going to another state, which keeps the step of a creature that every game runs by
    /// itself and, in the scene host's game, tells the members in the room of it. It is told as it is taken, before the
    /// state starts, so that a step that the state takes at once is told after it.
    /// </summary>
    private void OnOwnCreatureStep(Action<Fsm, FsmState> orig, Fsm self, FsmState toState) {
        // The scene of a catch of another player that plays here goes on (see CoopSave.OwnCatchScenes), also once
        // nobody is connected any more
        if (_catchScene is { } scene && scene.Fsm == self) {
            GoOnInCatchScene(scene, toState!);
        }

        // A switch to no state, which the game makes nothing of, is passed on as it is
        if (OwnCreatures.Count == 0 || toState == null || self.FsmComponent is not { } machine || machine == null) {
            orig(self, toState!);
            return;
        }

        // A round of a search that it goes round in in the scene host's game, past its second within one frame, or past
        // its first of one that waits a frame between, goes as the game has it, and nothing of it is kept, told or
        // written down: its step out of the search stands for it (see Search)
        if (_searching.TryGetValue(self, out var searching)) {
            if (GoesRoundSilently(searching, toState)) {
                // One that keeps coming back to the state that it stood in, which sends it out again at once, goes on
                // from there in the next frame, once in each. The game lets it go round 1000 times and then switches
                // it off, which is no matter to one player: the fly of the depths goes at a player who is hurt and
                // near at once, and turns back at once from one who is dead, when the room is left a moment later.
                // Here the other players fight on, and the one who died comes back, with a fly that does nothing more
                // (the user's log of 12-26, 22:35:49.508)
                if (self.ActiveState == searching.StoodIn && toState.loopCount >= searching.MostInOneGo) {
                    searching.MostInOneGo = 1;
                    MachineSwitchToStateField?.SetValue(self, null);
                    return;
                }

                searching.Leaves(self.ActiveState);
                if (toState == searching.First) {
                    searching.Rounds++;
                }

                EnterOwnState(orig, self, toState);

                // The game switches off a state machine that goes round more than 1000 times in one frame
                // (Fsm.MaxLoopCount), and its creature does nothing more
                if (!machine.enabled) {
                    _searching.Remove(self);
                    Logger.Info(
                        $"[Own creatures] '{OwnCreatures.PlaceOf(self.GameObject)}' went round to " +
                        $"'{searching.First.Name}' of '{self.Name}' {searching.Rounds} time(s) after its first " +
                        "round, upon which the game switched that state machine off"
                    );
                }

                return;
            }

            EndSearch(searching, toState);
        }

        // A state machine that a state of the creature's runs as a part of that state (RunFSM), like the one with which
        // a grab hurts and holds the player it grabbed, or the one with which a centipede digs under the ground to
        // where it comes out, goes as the game has it in every game, as what that state does: its steps are none of the
        // creature's, and its states none of the state machine that runs it, of which only the state that runs it and
        // what it tells that state are steps. Taken as steps of the creature, they ended at once the grab that the game
        // of the player grabbed leads, which then took the old steps of the scene host's over it and grabbed again, and
        // the scene host's game, told them as steps of the grab, could take none, refused the second and held the grab
        // for good: the creature went on away from the player it held in the air for 6.5 s, until it died (the
        // partner's log of 11-28, 16:38:57.610; the user)
        if (self.Host != null) {
            orig(self, toState);
            return;
        }

        // A corpse that a creature let go of as it died, and what is under it, like the part that a player talks to it
        // by, goes in every game as the game has it from then on: where it lands, which way it turns and on which side
        // it is talked to are each game's own, and no game tells another of its steps or takes theirs (the user,
        // 12-05). Which way it falls goes with the creature's death (see DeathLookHere). Told by the scene host's game,
        // the step in which the corpse of the boss of the tower turns as it lands asked its gone boss what it switches,
        // threw every frame, and left the corpse lying in the pose of its flight, never to be talked to (the partner's
        // log of 12-03, 22:23:35.543)
        if (OwnCreatures.IsOfCorpse(machine.gameObject)) {
            orig(self, toState);
            return;
        }

        // The way of a catch of another player's that this game plays is one from outside the state machine, which
        // it takes as it runs (see CoopSave.OwnCatches), and which stays marked as such through the switch
        if (_othersCatchWay is { } othersCatch && othersCatch.Fsm == self && self.LastTransition == othersCatch.Way &&
            Fsm.EventData != null) {
            Fsm.EventData.SentByFsm = null;
        }

        // A living creature that a player's put-back would send back to where it started, while another player is in
        // the room, stays as it is (see CoopSave.PutBack), here before the step is kept or told: passed on, the switch
        // would be held later, after the scene host's game had told the others of a step that it never took, which
        // would send their spiked flyer back to its start
        if (KeepsCreatureInPlace(self, toState)) {
            MachineSwitchToStateField?.SetValue(self, null);
            return;
        }

        // The pirate that calls jellies laughs at a player who died in a state that takes no time and leads back to its
        // choice of a move, which sends it there again: it went round a thousand times within the frame, until the
        // engine stopped its state machine, which the game does with one player too. The scene host's game told the
        // others each step of it, 2000 in a frame of 0.3 s (the user's log of 12-12, 20:27:04.075; the user). Every
        // other creature stays where it goes to as the player is dead, and so does this one
        if (self.LastTransition is { EventName: PlayerDeadEvent } dead && dead.ToState == toState.Name &&
            self.ActiveState is { } before) {
            toState.Transitions = Array.FindAll(toState.Transitions, way => way.ToState != before.Name);
        }

        // A state machine that each game runs by itself for its own player, like the one that feels the player that the
        // creature grabs, goes as the game has it, and no game tells another of its steps: what it tells the rest of
        // the creature is as if something outside it told it (see ToldFromOutside). Taken as the scene host's step, the
        // one of a game that follows the scene host's told the creature that it grabbed that game's player, who had
        // been nowhere near it. A strike of this game's player that it feels may free another player whom the creature
        // holds, whose game is told (see CoopSave.OwnStruckFree)
        if (OwnCreatures.RunsInEachGame(machine)) {
            TellStruckFree(machine, toState);
            orig(self, toState);
            return;
        }

        // A try of each player's at a moment of the fight, of which one success is everyone's: a miss here waits for
        // the tries of the others (see CoopSave.OwnTries)
        if (HoldsTry(self, toState)) {
            return;
        }

        // The end of a boss that takes the player's character, which each game plays on its own player from the state
        // where it begins (see OwnCreatures.BeginsEachGamePart): nothing of it is told or taken from then on, and a
        // player lying in their cocoon is stood up for it first (see EndFightOfFallenBoss)
        if (OwnCreatures.BeginsEachGamePart(machine, toState.Name)) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(machine.gameObject)}' goes into '{toState.Name}' of " +
                $"'{self.Name}', from which each game runs it by itself for its own player"
            );
            EndFightOfFallenBoss();
            orig(self, toState);
            return;
        }

        // A part of such a creature catches the local player whenever it touches them, as in a game of one (see
        // CoopSave.OwnCatches). One that looks at a player takes its steps as the creature does, and the rest of them
        // go as the game has them, with their own dice (see OwnCreatures)
        if (!OwnCreatures.Has(machine.gameObject)) {
            // A part of the room that a creature set off, as it goes by itself into a state where it looks at the
            // player, looks where the scene host's game had them as it went into it there (see CoopSave.PartLooks)
            if (HoldsPartLook(orig, self, toState)) {
                return;
            }

            if (!TakesOwnSteps(machine)) {
                EnterQuietOnTheWay(orig, self, toState);
                return;
            }
        }

        // On what is left of a way of its own that it goes through in a frame, it goes on only as a state finishes,
        // into a state that it gets to only through the one it started from and that it was not in yet, and stays in
        // a state with a way into the step of the scene host's, which takes it on from there (see PlayOnInAFrame;
        // review of e1c2f4c: a state that went on at once could take it into the step itself, which it would then be
        // set into once more, or round a way that comes back to where it started)
        if (_playOn is { } playOn && playOn.Fsm == self && !PlaysOnInto(playOn, toState)) {
            MachineSwitchToStateField?.SetValue(self, null);
            return;
        }

        // The creature, or the part of it that takes its steps as it does
        var creature = machine.gameObject;
        NoteSetOff(self, false);

        // What the checks of a move found in the game of the player whose thing set it off, as it goes out of the move
        // (see CoopSave.OwnToolChecks)
        ForgetToolChecks(self, toState);

        // One that played a death that it comes back from has health again, and its next death is told again: a
        // death of such a creature was told once, and the creature, back in the game that killed it, was killed there
        // again with no word of it to the others
        if (OwnCreatures.IsMarkedDead(creature) && creature != _stepsBeforeDeathOf &&
            creature.TryGetComponent<HealthManager>(out var lives) && HasHealthBack(lives)) {
            OwnCreatures.MarkAlive(creature);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' has {lives.hp} health again in " +
                $"'{toState.Name}' of '{self.Name}', after a death that it comes back from"
            );
        }

        // In a move of another player's, which the game of that player leads, and what the move lets out, which goes as
        // the state machine in the move tells it (see CoopSave.OwnLedMoves). The others wait for a step of the move that
        // the scene host's game takes from the game that leads it, as they follow the move
        var ledStep = _ledStep is { } led && led.Fsm == self && led.Into == toState.Name;
        if (_ledMoves.Count > 0 && !ToldInLedMove(self, toState) && HoldsInLedMove(self, toState)) {
            MachineSwitchToStateField?.SetValue(self, null);
            return;
        }

        // What it does to the body of the hero who extracts, kept off here in another player's extraction, as it goes
        // on past it (see CoopSave.OwnExtracts), by a switch that the extraction lets through (review of 62fef77)
        LetHeroMovesBackIn(self, toState);

        // A combo that the creature starts as it feels this game's player, who cannot be hurt just now: the game goes
        // into it and out of it again (see RefuseCatch). Any other catch of this game's player takes them, whomever
        // the creature goes after (see CoopSave.OwnCatches)
        if (CatchesLocalPlayer(self, toState, creature) &&
            IsFeltCombo(self.ActiveState, self.LastTransition!.EventName, toState) &&
            !HeroController.instance.CanTakeDamage()) {
            RefuseCatch(self, creature, toState);
            return;
        }

        // The way into a step of the scene host's, which plays as it came: nothing holds it back, and the step itself
        // is that one, which nothing here keeps to be found again (see TakeOwnStep). On a way through the states
        // between, the first state of the part that the step goes round in that it comes to is the step, where it goes
        // on again as the scene host's did, as the states on the way may have moved it or rolled (see WalkInto)
        if (OwnCreatures.PlaysSceneHostsStep(self)) {
            var hostsStep = OwnCreatures.SceneHostsStep!.Value.State;
            if (_wayInLoop != null && toState.Name != hostsStep) {
                // A state on the way that sends it back where the way came through already, as the landing of a bug of
                // the maggot water that touches nothing here does, is left by the way that leads on
                if (toState.Name == _wayInFrom || _wayInStates.Contains(toState.Name)) {
                    MachineSwitchToStateField?.SetValue(self, null);
                    return;
                }

                if (_wayInLoop.Contains(toState.Name)) {
                    toState = self.GetState(hostsStep);
                }
            }

            var isTheStep = toState.Name == hostsStep;
            List<FsmStateAction> keptOn = [];
            if (isTheStep) {
                OwnCreatures.SceneHostsStep = null;

                // The step itself, which a creature got up into, plays as the game has it (see WalkInto)
                _gettingUpFrom = null;
                if (_wayInStep != null) {
                    PutAtSceneHostsStep(self, _wayInStep, StaysAtPut(self, _wayInStep));

                    // What the states that it is set past switched there, for a member who has just come in (see
                    // CoopSave.OwnSwitches). A creature that this game runs already has what it switches as its own
                    // states switched it, on a way into a step as well (the user, 12-06)
                    if (_wayInStep.PartCount == OwnToldPart) {
                        keptOn = PutSwitches(self, _switchesThere, hostsStep);
                    }
                }
            } else if (_wayInLoop != null) {
                _wayInStates.Add(toState.Name);
            }

            // A step of the scene host's that plays as the game has it as this game sets the creature through steps in
            // one go plays so from the way into it on, but for the states that it is set through on the way there (see
            // WalkInto)
            if ((isTheStep || _wayInLoop == null) && _stepsAsIs.Contains(_wayInStep!)) {
                _atStepAsIs.Add(self);
            }

            PutClipAsThere(self, toState);
            _heldOwnSteps.Remove(self);
            _ownWays.Remove(self);

            // The step itself may be a leap at this game's player, which this game plays from there, but for one before
            // the last of the steps that it goes through in a frame (see CatchesUpInAFrame), or a look at the silk of a
            // player, whose game leads the move from it (see CoopSave.OwnSilkLooks), and never a talk, which each
            // game's player has with the creature by themselves (see CoopSave.OwnTalks). A state on the way into it
            // does what it does as it is entered, but on the way into the creature's fight, which may go through its
            // talk, and to where it waits to be talked to, for a line of the talk or a prompt, which would take this
            // game's player into a talk that the way leaves at once (review: a member who came in after the talk went
            // through it on the way, and played every step after it by itself)
            if (isTheStep) {
                if (!CatchesUpInAFrame(self, toState)) {
                    StartsOwnLeap(machine, toState);
                }

                FollowsSilkLookAsTold(machine, toState, _wayInStep!, _stepsHost);
                try {
                    EnterOwnState(orig, self, toState);
                } finally {
                    LetPutBack(keptOn, true);
                }

                return;
            }

            var muted = _waySkipsTalk && Entity.Talks.Runs(toState) ? MuteTalk(toState) : null;

            // The rest of a creature that gets up on the way does not look where the players are as it is entered: it
            // gets up there by what it finds itself, the save among it, or by a word from outside, never by where this
            // game has the players (see WalkInto)
            if (toState == _gettingUpFrom) {
                muted ??= [];
                foreach (var action in toState.Actions) {
                    if (action.Enabled && LooksWherePlayersAre(action)) {
                        action.Enabled = false;
                        muted.Add(action);
                    }
                }
            }

            try {
                EnterOwnState(orig, self, toState);
            } finally {
                if (muted != null) {
                    foreach (var action in muted) {
                        action.Enabled = true;
                    }
                }
            }

            return;
        }

        // The rest of a way into a step of the scene host's through a state between that does its part over a while
        // and then finishes into the step, like the move of a blade of the boss at the end of the second act to where
        // it strikes from: the step plays as it came, as on the way into a step (see OnOwnCreature). It waited for the
        // step once more, which had come already, hung where it had moved to for 2.3 s, and was then set straight back
        // into its hand, having struck nothing (the user's log of 11-21, 21:52:01.581). What the step looks at the
        // player it goes after for, like a mark that it puts where they are, looks where the scene host's game had
        // them, as there (see SeeTargetAsTold)
        if (_waysThrough.Count > 0 && _waysThrough.Remove(self, out var through) &&
            toState.Name == through.StateName) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' gets from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}', the step of the scene host's that it went on its way into"
            );
            _heldOwnSteps.Remove(self);
            _ownWays.Remove(self);
            ReachKeptStep(self, toState.Name);
            PutAtSceneHostsStep(self, through, StaysAtPut(self, through));
            StartsOwnLeap(machine, toState);
            FollowsSilkLookAsTold(machine, toState, through, _stepsHost);
            SeeTargetAsTold(self, through);
            try {
                EnterOwnState(orig, self, toState);
            } finally {
                OwnCreatures.SeeTargetHere();
            }

            return;
        }

        // The start of a state machine, as its object is switched on or made, which what does so does in every game: it
        // starts here at once, and no game tells another of it. What switched it on runs as it starts, and so it waited
        // for the scene host's word of the start, as of a step that another state machine told it, and started by
        // itself the next frame, as the game has it, to be put by that word, a moment after, where it was there and as
        // fast as it went before it was sent on its way: the shield that a boss throws flew off the way of its last
        // flight, and the boss, which comes out where the shield is, 16.4 from where it came out there (the user's log
        // of 11-29, 20:44:12.880)
        if (self.LastTransition == null && self.ActiveState == toState) {
            _statesBehind.Remove(self);
            SharedDice.NameOwn(creature);
            EnterOwnState(orig, self, toState);
            return;
        }

        // One whose object was switched off is in no state. The state that it was sent to as it stopped, it goes into
        // at the next word that reaches it, switched off as it is, which is no step of the creature's: no game waits
        // with it or tells it. Every thief tells the others as it dies, the dead ones too, and waiting with one of
        // those threw in the middle of the death that told it: dead in the partner's game, that thief stayed out here
        // with no health left, and hurt who touched it (the user's log of 01-02, 00:39:28.634)
        if (self.ActiveState == null) {
            orig(self, toState);
            return;
        }

        // A state machine that only shows the creature goes in each game as the game has it, by how the creature flies
        // and where the player that it goes after is here, and as the creature's moves start and stop it here: no game
        // waits for a step of another's, or tells one but to a member who has just come in (see OnlyShows)
        if (OnlyShows(self)) {
            EnterOwnState(orig, self, toState);
            return;
        }

        // A step that goes by where the players are or by a count that each game keeps for itself, or that another
        // state machine told it, is the scene host's, but for one that ends a run at the player it goes after or that
        // the state takes by what the creature does itself (see EndsRun, GoesOnByItself): it waits for that, which has
        // mostly come already, as this game is a moment behind. So is a step into a state that tells a part of the room
        // which it picks by where a player is, after which the scene host's game tells which part it picked (see
        // CoopSave.OwnPicks), and one into a state that puts something where the player it goes after is, like the mark
        // that it aims at, which goes where the scene host's game had the player as it starts the step here (see
        // PlacesByPlayer). So is the first one after it was handed to another game, by a way of its own, into a state
        // in which it keeps after a player (see WaitsForStart). The switch that the game was to make is let go of, as
        // the game tries it again at once until it is made. A leap at this game's player is this game's to play, to its
        // end (see CoopSave.OwnCatches), and so is a talk, at the end of which it waits for the scene host's to come as
        // far, and so is a step before the fight into a state whose steps of the scene host's this game lets go of,
        // which nothing comes to wait for (see CoopSave.OwnTalks). So is what a strike of this game's player sets off
        // as it is made, as in a game of one: a wound, a block or a tink, a touch of it that a state machine of the
        // creature feels itself, and what they tell the other state machines of the creature at once, though not where
        // a state that it went into chooses its way on by where the players are or by a count, which stays the scene
        // host's. The scene host's game is told of the strike as it was taken here, and its creature answers it as the
        // game does, which every other game takes as a step of the scene host's (the user, 11-17; a blade of the boss
        // at the end of the second act that the player tinked did nothing, as it went by where the players are, until
        // the scene host's step came). So is what something outside the creature tells it here, like a part of the room
        // that this game's player came into, which the scene host's game is told of and plays too (see
        // CoopSave.OwnTells)
        //
        // Nor is anything of a creature that dances to a machine of the room that every game runs to a beat of its own:
        // each game's goes by that game's dance (see CoopSave.BeatMachines)
        //
        // Nor is what another creature that every game runs by itself, or another state machine of its own or of a part
        // of it, tells it alike in every game, which every game plays at once by itself, as its teller tells it at the
        // same step there, and no game tells another of (see TellsInEveryGame; the user, 12-08), but for one out of a
        // state that goes by where the players are or by a count, or that it is held in for a step of the scene host's,
        // which may have left that state there already by its own choice (review of the tells of every game: a summon
        // told to fall back as it chased here would have stayed in the strike that the scene host's chose first there),
        // and one into a state that puts something where the player it goes after is, which goes where the scene host's
        // game had them still
        var dances = DancesTo(creature) != null;
        var teller = Fsm.EventData?.SentByFsm;
        var toldInEveryGame = teller != null && teller != self && self.LastTransition is { } toldWay &&
                              toldWay.ToState == toState.Name && TellsInEveryGame(teller);
        var waitedFor = !dances && (IsWaitedFor(self, toldInEveryGame) || ledStep);

        // The end of a run at the player it goes after, as it gets past them or near enough, and a way on that the
        // state takes by what the creature does itself, as it turns at a point of its own patrol or at a wall, or as a
        // thing that is no player touches it, like the ground it lands on, which each game takes by itself (see
        // EndsRun, GoesOnByItself, TouchedByAThing). Not once a way of the state waits for the scene host's step: that
        // game may have taken it, as the players stood there (review of 26d9231). The way is the transition that the
        // state machine takes now, out of its state: one that it is set into goes by none, and the last one that it
        // took then is of another state (review of 26d9231)
        var current = self.ActiveState;
        var taken = self.LastTransition is { } last && last.ToState == toState.Name &&
                    (Array.IndexOf(current.Transitions, last) >= 0 || Array.IndexOf(self.GlobalTransitions, last) >= 0)
            ? last.EventName
            : null;
        var way = teller == null || teller == self ? taken : null;
        var endsRun = waitedFor && way != null && EndsRun(self, way);
        var isHeld = IsHeld(self);
        var byItself = waitedFor && !endsRun && way != null && !isHeld &&
                       (GoesOnByItself(current, way) || TouchedByAThing(self, toState));

        // A way on that a check of what the creature hears sends as it heard a noise, which no song reached, each game
        // takes by itself: the noise is made at the same place in every game, by the copies that show the moves of the
        // player who made it or by the word of their game (see CoopHits.Noises), and every game hears it by the screen
        // of any player (see GamePatcher.ReactsToANoise). The way that a song sends stays the scene host's, as it goes
        // by where the players who play are and who began last (the user, 12-05). On 12-03 the friend struck the caged
        // roach of Dust_11, and her game held it at its waking step for 11.4 s, waiting for the scene host's, which
        // never came. Where the scene host's creature left the state in which it hears before the word of the noise
        // came there, its next step, which this one took no step for, sets this one onto it (review of the split)
        var byNoise = waitedFor && !endsRun && !byItself && way != null && !isHeld &&
                      GamePatcher.ReactsToANoise(self, way);

        // Out of a check of a blow that the creature repeats by itself, the scene host's step is the one where it came
        // here before the check and goes the other way: it is taken at once, as one that a held state machine kept (see
        // UpdateKeptSteps)
        var otherwise = GoesOtherwiseThere(self, toState.Name);

        // What a machine of the room that every game runs to a beat of its own tells it, each game's machine tells its
        // own creature: it goes at once, and no other game is told (see CoopSave.BeatMachines)
        var byBeat = ToldByBeatMachine(self, toState);

        // Its wave calls it out here, as each game's wave does its own: it comes out at once, in every game as that
        // game's wave calls it. It waited for the scene host's step, which had mostly come already and was let go of,
        // as the creature was not out here yet (see ComesOutAsThere): the sentry that drops in hung at the top, seen by
        // nobody, until the scene host's had long landed (the user, 11-29: 37 of the 395 calls of that log waited
        // longer than 0.2 s, up to 2 s)
        var byWave = ArenaCoop.IsCallingWaveOut &&
                     self.LastTransition is { EventName: ArenaCoop.WaveStartEvent } called &&
                     called.ToState == toState.Name;

        // A touch of this game's player that the state machine felt itself (see CoopSave.OwnTells): a strike of theirs
        // goes to the others as the touch that it was, which they replay, and nothing more (review of fab59c0). So does
        // a blow of theirs that a state machine of their own makes, like their harpoon, in a step of which it lands
        var felt = FeltByLocalPlayer(self, toState, creature);
        var setOffByStrike = Blow.IsLocalPlayers && (teller != self || felt);

        // Whose touch took it into the state, if one did, which the scene host's game tells with the step, as the
        // touch is still the latest that the state machine felt (see TouchKeyOf)
        var touchKey = OwnCreatures.RunsHere(self.GameObject) ? TouchKeyOf(self, toState) : 0UL;

        // A step of its death, which every game's creature takes as it dies there: it goes at once, whatever killed it
        // (see OnOwnCreatureDie)
        var dies = IsStepOfDeath(self, creature);
        var setOffHere = !dies && !dances && !byBeat && !LeadsMove(self) &&
                         !CatchesLocalPlayer(self, toState, creature) &&
                         (ToldFromOutside(self, toState, creature) &&
                          !(Blow.IsLocalPlayers && CoopHits.IsLocalPlayers(teller)) ||
                          felt && !Blow.IsLocalPlayers);
        var follows = OwnCreatures.FollowsSceneHost(creature);
        var picks = PicksAPart(toState);
        var places = PlacesByPlayer(toState);

        // A blow of another player does not set off what it did not set off in the game that runs the creature, nor what
        // is behind that game, whose step at the blow comes right behind (see CoopSave.OwnBlows)
        if (follows && !dies && WhyNotSetOff(
                self, !OwnCreatures.IsPart(creature) || waitedFor || picks || places || toldInEveryGame
            ) is { } why) {
            MachineSwitchToStateField?.SetValue(self, null);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' is not set off from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' by blow {Blow.Now!.Number} of the player {Blow.Now.Player}, {why}"
            );
            return;
        }

        // A move that a thing of this game's player sets off, which a state machine of theirs, or one that each game
        // runs by itself for its own player, tells it of, finds what they have on here, which every other game is told
        // (see CoopSave.OwnToolChecks)
        var byLocalThing = setOffHere && ToldByLocalPlayer();
        if (byLocalThing) {
            FindToolChecks(self, toState);
        }

        // A tell from outside that the scene host's game played at the word of another game a moment before, which
        // every game had, is played once, but one that only this game has of its player (see ToldByLocalPlayer). So is
        // one whose step of the scene host's came here a moment before, and so is a tell that every game has of its own
        if (setOffHere && !byLocalThing &&
            (OwnCreatures.RunsHere(self.GameObject) && TellTakenAlready(self, self.LastTransition!.EventName, false) ||
             follows && !felt && ToldAsThereAlready(self, self.LastTransition!.EventName)) ||
            toldInEveryGame && follows && ToldAsThereAlready(self, self.LastTransition!.EventName)) {
            MachineSwitchToStateField?.SetValue(self, null);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' is told to go from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' here, which it was told at the word of another game a moment before"
            );
            return;
        }

        // A way that a hurt of a player takes it plays at once where it is. A game that follows the scene host's tells
        // that game of a hurt of its own player, and plays the rest of the move by itself, as it does at the word of
        // another game (see CoopSave.OwnHits)
        var hit = IsHitWay(self, toState, creature);
        if (hit && _takingHit != self && follows) {
            TellOwnHit(machine, toState, OwnHitPart);
            StartOwnHit(self, self.ActiveState);
        }

        // In the game that runs it, whom it goes after from a step on that it takes by itself is settled before the
        // step, which tells it. One that goes after another player by then, into a state in which it keeps after them,
        // is handed to their game first, which takes the step, and this game follows that one from the step on (see
        // HandsOverBefore)
        if (!follows && !dies && !hit && way != null && !setOffByStrike && !setOffHere && !byWave &&
            !CatchesLocalPlayer(self, toState, creature) && !StrikesBackAtLocalBlow(self, toState)) {
            follows = HandsOverBefore(machine, toState);
        }

        // Out of a state whose way on the scene host's game chooses, as it does by a look at the ground from where the
        // creature may not stand here (see PicksFromElsewhere), or only into one that waits for that game. While
        // nothing comes of that game, it goes on by itself, by the way that it picked here, its own or the one that
        // another state machine of the creature tells it (see CoopSave.OwnAlone)
        var forChoice = waitedFor && !endsRun && !byItself && !byNoise && !byBeat && !byWave ||
                        otherwise && !toldInEveryGame ||
                        follows && way != null && !toldInEveryGame && PicksFromElsewhere(self, way);
        var forStart = follows && way != null && !byNoise && !byWave && WaitsForStart(self, toState) ||
                       follows && WaitsAhead(self, toState);

        // Nor does one that waits in its state already go on by another way out of it: held back from the way that it
        // picked, it came to the end of the state, which the game never comes to, and went on by that. A knight that
        // was to dive out of its leap fell to the ground here instead, and was put 7.7 back up to dive (two test games,
        // 2027-01-01)
        var waitsOn = isHeld && way != null && !endsRun && !byWave;
        var waitsHere = follows && !dies && !dances && !PlaysOwnLeap(machine, toState) &&
                        !GoesByItselfBeforeFight(self, toState) &&
                        (WaitsAfterOwnTalk(self) ||
                         (forChoice || places || forStart || waitsOn) && !setOffByStrike && !setOffHere || picks);
        var picked = way ?? (ToldByItsOwn(teller, creature) ? taken : null);
        var mayGoAlone = waitsHere && picked != null && !picks && !otherwise && !WaitsAfterOwnTalk(self) &&
                         MayGoAlone(self, toState);
        var alone = self == _sentAlone || mayGoAlone && GoesOnAlone(self, picked!, way == null);
        if (alone) {
            _sentAlone = null;
        }

        if (waitsHere && !alone) {
            MachineSwitchToStateField?.SetValue(self, null);
            _ownWays.Remove(self);
            var clip = ClipAtItsFrame(self.ActiveState, way);
            var isOver = way != null && PicksByItself(self, way) &&
                         (forStart || !StandsStill(self) &&
                             !(KeepsAfterAPlayer(self.ActiveState) && EndsAtALook(self)));
            if (!_heldOwnSteps.TryGetValue(self, out var waits) || waits.In != self.ActiveStateName) {
                _heldOwnSteps[self] = new OwnHold(
                    self.ActiveStateName, forChoice || WaitsAfterOwnTalk(self) ? null : toState.Name,
                    mayGoAlone ? picked : null, way == null, Time.unscaledTime, Clip: clip
                );
                var still = HoldStillAtCheck(self, isOver)
                    ? $", held still at a speed of {_heldStill[self].Speed.x:F1}, {_heldStill[self].Speed.y:F1}"
                    : "";
                if (clip is { } at) {
                    still += $", with '{at.Clip.name}' held at its frame {at.Frame}";
                }

                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' would go from '{self.ActiveStateName}' to " +
                    $"'{toState.Name}' of '{self.Name}' here, and waits for the scene host's step{still}" +
                    FacingChecksOf(self.ActiveState)
                );
            } else {
                if (mayGoAlone && picked == FsmEvent.Finished.Name && waits.Way != picked &&
                    waits.At < Time.unscaledTime) {
                    _heldOwnSteps[self] = waits with { Ends = true };
                }

                // Its state is through only now
                if (isOver && !_heldStill.ContainsKey(self) && HoldStillAtCheck(self, true)) {
                    Logger.Info(
                        $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' is through '{self.ActiveStateName}' of " +
                        $"'{self.Name}' here as it waits, and is held still at a speed of " +
                        $"{_heldStill[self].Speed.x:F1}, {_heldStill[self].Speed.y:F1}"
                    );
                }

                // It waited for another way out of that state before the clip got to the frame
                if (clip != null) {
                    _heldOwnSteps[self] = _heldOwnSteps[self] with { Clip = clip };
                }

                if (toldInEveryGame) {
                    Logger.Info(
                        $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' is told by '{teller!.Name}' to go from " +
                        $"'{self.ActiveStateName}' to '{toState.Name}' of '{self.Name}' here as in every game, and " +
                        "waits on for the scene host's step"
                    );
                }
            }

            return;
        }

        if (alone) {
            GoOnFromCheck(self);
            _ownWays.Remove(self);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' goes from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' by '{picked}' here by itself, as nothing has come of the game that " +
                $"runs it for {QuietFor(self):F2}s"
            );
        } else if (endsRun && follows) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' ends its run at the player it goes after here, " +
                $"and goes from '{self.ActiveStateName}' to '{toState.Name}' of '{self.Name}' by '{way}' by itself"
            );
        } else if (byItself && follows) {
            CreatureMoves.Mark(self, "itself");
        } else if (byNoise && follows) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' goes from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' by '{way}' here by itself, as it heard a noise"
            );
        } else if (byBeat && follows) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' goes from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' by '{self.LastTransition!.EventName}', as '{teller!.Name}' of " +
                $"'{teller.GameObject.name}' tells it here to its own beat"
            );
        } else if (waitedFor && byWave && follows) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' goes from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}', as its wave calls it out here"
            );
        } else if (toldInEveryGame && follows) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' goes from '{self.ActiveStateName}' to " +
                $"'{toState.Name}' of '{self.Name}' by '{self.LastTransition!.EventName}', as '{teller!.Name}' of " +
                $"'{teller.GameObject.name}' tells it here as in every game"
            );
        }

        // What a thing of this game's player sets off, it answers at them, as a blow of theirs, from the step on (see
        // CoopSave.OwnTells)
        var kind = new StepKind(
            waitedFor, hit, picks, places, byBeat, setOffHere, toldInEveryGame, byLocalThing, touchKey, alone
        );
        if (byLocalThing && HeroController.SilentInstance is { } player) {
            TakeStepAt(player.gameObject, orig, machine, toState, kind);
        } else {
            TakeStepHere(orig, machine, toState, kind);
        }
    }

    /// <summary>
    /// What a step of a creature that every game runs by itself is, as this game takes it (see
    /// <see cref="OnOwnCreatureStep"/>).
    /// </summary>
    /// <param name="WaitedFor">Whether the others wait for the scene host's step out of the state it is in.</param>
    /// <param name="Hit">Whether it is a way that a hurt of a player takes it.</param>
    /// <param name="Picks">Whether the state picks a part of the room by where a player is.</param>
    /// <param name="Places">Whether the state puts something where the player it goes after is.</param>
    /// <param name="ByBeat">Whether a machine of the room that every game runs to its own beat told it.</param>
    /// <param name="SetOffHere">Whether something outside it told it here, or it felt this game's player.</param>
    /// <param name="ToldInEveryGame">Whether what told it tells it alike in every game (see TellsInEveryGame).</param>
    /// <param name="ByLocalThing">Whether what told it is of this game's player.</param>
    /// <param name="TouchKey">Whose touch took it into the state, in the scene host's game (see TouchKeyOf).</param>
    /// <param name="Alone">Whether it goes on by itself as nothing comes of the game that runs it (see
    /// CoopSave.OwnAlone).</param>
    private readonly record struct StepKind(
        bool WaitedFor,
        bool Hit,
        bool Picks,
        bool Places,
        bool ByBeat,
        bool SetOffHere,
        bool ToldInEveryGame,
        bool ByLocalThing,
        ulong TouchKey,
        bool Alone
    );

    /// <summary>
    /// Takes a step of a creature that every game runs by itself (see <see cref="TakeStepHere"/>) as an answer to a
    /// player (see GamePatcher.AnswerWound).
    /// </summary>
    private void TakeStepAt(
        GameObject player,
        Action<Fsm, FsmState> orig,
        PlayMakerFSM machine,
        FsmState toState,
        StepKind kind
    ) {
        GamePatcher.AnswerWound(machine.gameObject, player, () => TakeStepHere(orig, machine, toState, kind));
    }

    /// <summary>
    /// Takes a step of a creature that every game runs by itself as this game has it (see
    /// <see cref="OnOwnCreatureStep"/>): keeps it to be found again as the scene host's game tells it, tells the others
    /// what they are to know of it, and plays it.
    /// </summary>
    private void TakeStepHere(Action<Fsm, FsmState> orig, PlayMakerFSM machine, FsmState toState, StepKind kind) {
        var self = machine.Fsm;

        // A state on what is left of a way of its own that it goes through in a frame is on a way that the scene
        // host's did not go: it is kept as no step of its own for a step of that game to find later, nor does it reach
        // a step kept or one that it is set onto (see PlayOnInAFrame; review of e1c2f4c: a later step of the
        // scene host's into the same state would be taken for it and go by, with the rolls counted twice)
        if (_playOn?.Fsm == self) {
            EnterOwnState(orig, self, toState);
            return;
        }

        var creature = machine.gameObject;
        var teller = Fsm.EventData?.SentByFsm;
        var (waitedFor, hit, picks, places, byBeat, setOffHere, toldInEveryGame, byLocalThing, touchKey, alone) = kind;

        // A step that a blow sets off here, of this game's player, by no player in the scene host's game or of
        // another's as it comes, and the steps that its state machine takes from there by itself, come at another
        // moment of its way than in the scene host's game, after other rolls: the scene host's are found among them by
        // their states (see TakeOwnStep)
        _heldOwnSteps.Remove(self);
        var blow = Blow.Now is { Number: > 0 } now ? now : null;
        var struck = blow != null;
        if (struck || setOffHere) {
            _ownWays.Add(self);
        }

        if (setOffHere && OwnCreatures.FollowsSceneHost(creature)) {
            TellOwnTell(machine, toState);
        }

        // A part tells only the steps that the others wait for, which it took by where the players are, by a count or
        // as it was told, or into a state that picks a part of the room or puts something where the player is, and
        // those that what tells it in every game told it, which the others take by themselves where they can, and
        // otherwise as they come (review of the tells of every game: one held here for another step would have waited
        // for good): the rest of them the others take by themselves, and a part steps on many times in each move
        var tells = !OwnCreatures.IsPart(creature) || waitedFor || picks || places || toldInEveryGame;

        // A blow of this game's player sets it off on a way of its own here a round trip before the scene host's game
        // has the blow: the steps that that game took before go by (see AwaitsLocalBlow), and so do the steps of the
        // scene host's that it kept to get to by itself (review of a0d1558). Only where that game tells its answer: a
        // step that a part takes by itself, like a tink, waits for none (review of 45dad32)
        if (Blow.IsLocalPlayers && OwnCreatures.FollowsSceneHost(creature) && tells) {
            var strike = blow!.Number;
            var into = _awaitedBlows.TryGetValue(self, out var armed) && armed.Strike == strike
                ? armed.Into
                : toState.Name;
            _awaitedBlows[self] = (Time.unscaledTime + LocalBlowAnswerWait, strike, into);
            _keptOwnSteps.Remove(self);
            NoteFight(creature);
        }

        SharedDice.NameOwn(creature);
        var fought = FoughtHere(self);
        var target = fought != null ? fought
            : OwnCreatures.TargetThere is { } told && told.Creature == creature ? told.There
            : AimedAtHere(creature);
        var looks = LooksAtPlayersAt(self.ActiveState, toState);
        var body = OwnCreatures.BodyOf(creature);
        if (KeptOwnSteps(self) is not { } steps) {
            steps = [];
            _ownSteps[self] = steps;
        }

        var step = new OwnStep(
            toState.Name, SharedDice.RollCounts(creature), body.position, body.localScale.x,
            target != null ? target.transform.position.x - body.position.x : 0f, _ownWays.Contains(self),
            Time.unscaledTime, looks, self.ActiveStateName, alone || steps.Exists(before => before.Alone),
            Blow.IsLocalPlayers && tells ? blow?.Number ?? 0 : 0, fought != null
        );
        steps.Add(step);

        // A step of the scene host's that it was to get to by itself, which it gets to now (see KeepOwnStep): that step
        // answers this one and the steps before it, which a later step of the scene host's to the same state is not to
        // be taken for (see TakeOwnStep; review of 26d9231). It looks at the player that it goes after where that game
        // had them, as at a step that it takes as it comes (see SeeTargetAsTold), and at a step that looks at the
        // players it starts facing as there (see LooksAtPlayersAt): the fat fly, at whose feet the player stood, turned
        // to one side of itself in each game and rolled off that way, and was put back 11.1 at its next move (the
        // user's log of 11-29, 20:15:36.375; the user, 11-25)
        var kept = ReachKeptStep(self, toState.Name);
        if (kept != null) {
            CreatureMoves.Mark(self, $"itself, told {Time.unscaledTime - kept.CameAt:F2} s before");
            steps.Clear();
            ReachRound(self, kept, body.position);

            // Got there after other rolls and tells of its own than the scene host's had there, it goes on from theirs
            // (the user, 12-09): taken by its state alone, the hunter of the bone town here called its spikes as its
            // eighth call, which was the seventh there, and they came up elsewhere (the user's log of 12-06,
            // 21:31:03.930). And with all that the state it leaves worked out there: one that rolls where to leap to
            // until the roll fits rolled twice here and four times there, as it stood 0.6 from its place there, and
            // leapt a third as fast, 7.0 apart in the air (two test games, 2027-01-01)
            var rolledOtherwise = !SharedDice.SameRollsOf(self, step.Counts, kept.Amounts);
            if (rolledOtherwise) {
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' gets to '{toState.Name}' of '{self.Name}' " +
                    "by itself after other rolls or tells of its own than the scene host's, and goes on from theirs"
                );
                SharedDice.SetRollCountsOf(creature, self, kept.Amounts);
            }

            TakeLooksAsTold(self, kept, rolledOtherwise);
            var level = StartsPickedMove(self, self.ActiveStateName, kept);
            var place = new Vector2(kept.Values[0], kept.Values[1]);
            NoteStood(creature, Vector2.Distance(body.position, place), Time.unscaledTime);
            if (level) {
                if (Vector2.Distance(body.position, place) is > OwnCreatureDrift and var off) {
                    Logger.Info(
                        $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' gets to '{toState.Name}' of " +
                        $"'{self.Name}' by itself {off:F1} away from where it did there, and is put level as it " +
                        "starts a move"
                    );
                }

                PutAt(creature, place);
            }

            if ((MovesAt(self, kept) && looks && !TurnsByItself(creature, kept) || level ||
                 TurnsInRound(self, toState.Name)) &&
                !Mathf.Approximately(body.localScale.x, kept.Values[2])) {
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' gets to '{toState.Name}' of '{self.Name}' by " +
                    "itself and faces as the scene host's did"
                );
                var turned = body.localScale;
                turned.x = kept.Values[2];
                body.localScale = turned;
            }
        }

        // Where this game decides whom it goes after, it goes after the player it caught through the catch (see
        // GamePatcher.GoAfterForMove), and the player whose blow it strikes back at through the strike back (see
        // CoopSave.OwnStrikeBacks), which the step tells every game: the move is that player's
        if (!OwnCreatures.FollowsSceneHost(creature) && HeroController.SilentInstance is { } hero) {
            if (CatchesLocalPlayer(self, toState, creature)) {
                GamePatcher.GoAfterForMove(creature, hero.gameObject, self, MoveOf(self, toState), "caught");
            } else if (StrikesBackAtLocalBlow(self, toState)) {
                GamePatcher.GoAfterForMove(creature, hero.gameObject, self, MoveOf(self, toState), "strikes back at");
            }
        }

        // The way that a hurt of a player takes it is told as the hurt, which every other game plays where its own
        // creature is (see CoopSave.OwnHits)
        if (OwnCreatures.RunsHere(self.GameObject) && hit) {
            TellOwnHit(machine, toState, OwnHostHitPart);
        }

        // One that a blow set off is told as such, of another player, with whose it was, or of this game's own, and so is
        // one of a strike back at a blow of another player that this game takes at the word of their game (see
        // MovesAt). One that dances tells none but those that a blow sets off and those of its death (see
        // CoopSave.BeatMachines). Nor does one into the third round of a search within a frame, from which on it goes
        // round silently (see Search)
        var dances = DancesTo(creature) != null;
        if (OwnCreatures.RunsHere(self.GameObject) && !hit && tells &&
            (!dances || struck || CoopHits.TakesAnothersBlow || _dyingOfBlow != null || DyingOf(creature) != null) &&
            !StartsSilentRounds(self, toState, creature, teller, struck)) {
            CreatureMoves.Mark(self, $"told{FacingChecksOf(self.ActiveState)}");
            NoteSetOff(self, true);

            // With what another state machine that told it to go on set on it there, which the others take with the
            // step: the nest that drops a worm sets on it which nest it is, which it comes out of, and in a game that
            // follows, whose nest had picked another worm of the pool or none, the worm came out of a nest it went out
            // of before, or none (review of 5670703). So goes what told it in the game of another player set on it
            // there (see _toldOnWord)
            var setOnIt = (_toldOnWord ?? (teller != null && teller != self
                ? ToldValues.SetBy(teller, creature, machine)
                : [])).ToList();
            _toldOnWord = null;

            // With what the rounds before that it stands for worked with, and the pieces of the creature that they put
            // somewhere
            var put = new HashSet<string>();
            var rounds = RoundsBefore(self, toState);
            foreach (var before in rounds) {
                setOnIt.AddRange(before.SetOnIt);
                if (before.Left is { } left) {
                    setOnIt.AddRange(WorkedWith(left));
                    put.UnionWith(PiecesPutBy(left, creature));
                }
            }

            // And with those of a search that it went round silently, of whose last state the others are not told
            // either (see Search)
            var endsSearch = _searched is { } last && last.Fsm == self && last.Frame == Time.frameCount;
            if (endsSearch) {
                setOnIt.AddRange(_searched!.Worked);
                put.UnionWith(_searched.Put);
                _searched = null;
            }

            var update = OwnCreatureUpdate(machine, step, setOnIt, waitedFor || endsSearch, put);

            // A step of a death that another game told is the answer to the blow that it died of there
            var othersBlow = blow is { Told: not null } ? (blow.Player, blow.Number) : _dyingOfBlow;
            if (othersBlow is var (striker, strike)) {
                update.PartCount = OwnStruckPart;
                update.Key = striker;
                update.Sequence = strike;
            } else {
                if (struck || CoopHits.TakesAnothersBlow) {
                    update.PartCount = OwnHostStruckPart;

                    // The number of the blow of this game's player, or of one by no player, by which every game knows
                    // the steps at one blow (see CoopSave.OwnBlows)
                    if (blow != null) {
                        update.Key = blow.Number;
                    }
                }

                // A look at the silk of another player, whose game leads the move from it under this number (see
                // CoopSave.OwnSilkLooks)
                update.Sequence = StartsOthersSilkLook(self, toState, creature);

                // A step that a touch took it into says whose touch it was (see TouchKeyOf), and one that another
                // creature told it to take, as in every game, says that (see ToldKey)
                if (update.PartCount == 0) {
                    update.Key = toldInEveryGame && OwnCreatures.Owning(teller!.GameObject) is { } other &&
                                 other != OwnCreatures.Owning(creature)
                        ? ToldKey
                        : touchKey;
                }
            }

            // What the checks of what the player has on in a move that a thing of this game's player sets off find
            // here (see CoopSave.OwnToolChecks)
            if (byLocalThing) {
                update.Names = ToolChecksOf(self);
            }

            // In a death that this game tells, after the word of it (see OnOwnCreatureDie)
            if (DyingOf(creature) is { } dying && _dying[dying] is { } inDeath) {
                inDeath.Add(
                    (update, HandedInDeath(self) && Array.IndexOf(self.GlobalTransitions, self.LastTransition) >= 0)
                );
            } else if (update is { PartCount: 0, Sequence: 0 }) {
                TellInARow(self, toState, setOnIt, update, rounds);
            } else {
                SendToRoomMembers(update);
            }
        }

        // The state of a step of the scene host's that plays as the game has it as this game sets the creature through
        // steps in one go (see _stepsAsIs), which it gets to by itself on the way, plays so, and the step, if it is
        // still to come, finds it there (review of 4362d0d: the last step kept, got to by itself as the one before it
        // finished at once, made no sound)
        if (_stepsAsIs.Count > 0 && IsStateOfStepAsIs(self, toState)) {
            _atStepAsIs.Add(self);
        }

        // What the machine of the room that every game runs to its own beat tells it out of a blow, like the fall of a
        // stunned dancer, and what another creature tells it out of a blow on that one, like the surprise of the other
        // dancer, look where the one who struck stood as the blow landed, in every game where it plays at once (see
        // GamePatcher.WoundLookOf; the user, 11-29)
        var lookAt = byBeat ? GamePatcher.WoundLookOf(creature)
            : (setOffHere || toldInEveryGame || dances) && teller?.GameObject is { } tellerObject &&
              OwnCreatures.Owning(tellerObject) is { } telling && telling != creature
                ? GamePatcher.WoundLookOf(telling)
                : null;
        var outer = OwnCreatures.TargetSeen;
        if (lookAt is { } there) {
            OwnCreatures.SeeTargetThere(creature, there);
        } else if (kept != null) {
            SeeTargetAsTold(self, kept);
        }

        try {
            EnterOwnState(orig, self, toState);
        } finally {
            if (lookAt != null || kept != null) {
                OwnCreatures.SeeTargetHere(outer);
            }
        }

        TakeEarlyWord(self, toState);
    }

    /// <summary>
    /// The steps told in a row (see <see cref="_toldInARow"/>) that a step of the same state machine into a state
    /// stands for, as it searches for a place and goes round in a loop within one frame: those of the rounds between
    /// the first and the one that starts with it. A search does nothing but try one place after another, up to 50 in a
    /// frame, the last of which is the one it goes on with: the grasshoppers of the clover woods that come out of their
    /// leaps told 260 steps at once so, which came to the user's game 0.3 to 0.9 s late, as that much does, and they
    /// slashed up to 1.5 s later there (both logs of 11-29, 19:55:56). The first round is told as it goes, and from the
    /// third on it goes round silently, its step out of the search standing for the rounds after the first (see
    /// <see cref="Search"/>). A step into the third that a blow or something else told it is told as ever, and stands
    /// for the round before, whose step into the state has as many rolls as there and what the states of the rounds
    /// between worked with. Not a loop that does something in each round, like the white stag's, which throws a pair of
    /// sickles in each, but for one that goes round more often than any does for that (see
    /// <see cref="MostRoundsInOneGo"/>): the fly of the depths told 3000 steps in a frame, which took that game 1.2 s,
    /// filled the line to the other, and came to more than a packet holds there (both logs of 12-26, 22:35:49.508).
    /// </summary>
    private List<(FsmState? Left, FsmState State, List<string> SetOnIt, int WordsBefore)> RoundsBefore(
        Fsm fsm,
        FsmState state
    ) {
        if (_toldInARowOf != (fsm, Time.frameCount, _netClient.UpdateManager.CoopSaveUpdatesSet)) {
            _toldInARow.Clear();
        }

        var first = _toldInARow.FindIndex(told => told.State == state);
        var second = first < 0 ? -1 : _toldInARow.FindIndex(first + 1, told => told.State == state);
        if (second < 0) {
            return [];
        }

        var rounds = _toldInARow.GetRange(second, _toldInARow.Count - second);
        return rounds.TrueForAll(told => Searches(told.State)) ||
               _toldInARow.FindAll(told => told.State == state).Count >= MostRoundsInOneGo
            ? rounds
            : [];
    }

    /// <summary>
    /// Whether a state does nothing but search for a place, or pick another, for what comes after it, found once for
    /// each state: one that is gone through again leaves nothing of the time before.
    /// </summary>
    private bool Searches(FsmState state) {
        if (!_searches.TryGetValue(state, out var searches)) {
            searches = state.Actions.All(
                action => !action.Enabled || SearchActionTypes.Contains(action.GetType().Name) ||
                          action is HutongGames.PlayMaker.Actions.SendEvent {
                              eventTarget.target: FsmEventTarget.EventTarget.Self
                          }
            );
            _searches[state] = searches;
        }

        return searches;
    }

    /// <summary>
    /// Whether a state does nothing but search (see <see cref="Searches"/>), and leaves nothing to be seen of it until
    /// the next frame, as one does that puts or shows something.
    /// </summary>
    private bool TriesUnseen(FsmState state) {
        return Searches(state) &&
               !Array.Exists(state.Actions, action => action.Enabled && SearchPutTypes.Contains(action.GetType().Name));
    }

    /// <summary>
    /// The states of the round before of a state machine that goes into the state that this round started with, as it
    /// waited for this frame to try once more (see <see cref="TriesUnseen"/>), from that state on; none where it does
    /// not.
    /// </summary>
    private List<FsmState> TriesBefore(Fsm fsm, FsmState state) {
        if (fsm.ActiveState is not { } at || !WaitsAFrame(at) || !_ownSteps.TryGetValue(fsm, out var steps) ||
            steps.Count < 2) {
            return [];
        }

        // The last of them is the step into the state itself
        var first = steps.FindLastIndex(steps.Count - 2, step => step.State == state.Name);
        if (first < 0) {
            return [];
        }

        var round = steps.GetRange(first, steps.Count - 1 - first).ConvertAll(step => fsm.GetState(step.State));
        return round[^1] == at && round.TrueForAll(TriesUnseen) ? round : [];
    }

    /// <summary>
    /// Tells the members in the room a step of a state machine, rather than the steps of the rounds before that it
    /// stands for (see <see cref="RoundsBefore"/>), of those that have not gone out yet.
    /// </summary>
    private void TellInARow(
        Fsm fsm,
        FsmState state,
        List<string> setOnIt,
        CoopSaveUpdate update,
        List<(FsmState? Left, FsmState State, List<string> SetOnIt, int WordsBefore)> rounds
    ) {
        var updates = _netClient.UpdateManager;
        if (rounds.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' goes round to '{state.Name}' of '{fsm.Name}' once more in " +
                $"this frame, as it searches: the {rounds.Count} step(s) of the round before are not told"
            );
            updates.TakeBackCoopSaveUpdates(updates.CoopSaveUpdatesSet - rounds[0].WordsBefore);
            _toldInARow.RemoveRange(_toldInARow.Count - rounds.Count, rounds.Count);
        }

        _toldInARow.Add((fsm.ActiveState, state, setOnIt, updates.CoopSaveUpdatesSet));
        SendToRoomMembers(update);
        _toldInARowOf = (fsm, Time.frameCount, updates.CoopSaveUpdatesSet);
    }

    /// <summary>
    /// Whether a step of a state machine of a creature that every game runs by itself, in the scene host's game, goes
    /// round to the state of its search that it went round to twice before in this frame (see
    /// <see cref="RoundsBefore"/>) by nothing but its own way, as no blow and nothing else told it, and not into its
    /// death or a look at the silk of a player: if so, the steps of the round before are taken out of the packet again,
    /// as long as they have not gone out, this step is not told either, and the state machine goes round silently from
    /// here on (see <see cref="Search"/>). So does one that tries once more in each frame, from its second round on
    /// (see <see cref="TriesBefore"/>). Not one of a part, which tells only some of its steps (see TakeStepHere): its
    /// step out of the search may be told to nobody, and what the rounds worked with with it (review of 9ef5710).
    /// </summary>
    private bool StartsSilentRounds(Fsm fsm, FsmState state, GameObject creature, Fsm? teller, bool struck) {
        if (struck || CoopHits.TakesAnothersBlow || _dyingOfBlow != null || _toldOnWord != null ||
            teller != null && teller != fsm || OwnCreatures.IsPart(creature) || LooksAtSilk(state) ||
            DyingOf(creature) != null) {
            return false;
        }

        var updates = _netClient.UpdateManager;
        var rounds = RoundsBefore(fsm, state);
        if (rounds.Count == 0) {
            var tries = TriesBefore(fsm, state);
            if (tries.Count == 0) {
                return false;
            }

            var trying = new Search(fsm, state, true) {
                Frame = Time.frameCount, WordsAfter = updates.CoopSaveUpdatesSet, Rounds = 1
            };
            tries.ForEach(trying.Leaves);
            _searching[fsm] = trying;
            return true;
        }

        updates.TakeBackCoopSaveUpdates(updates.CoopSaveUpdatesSet - rounds[0].WordsBefore);
        _toldInARow.RemoveRange(_toldInARow.Count - rounds.Count, rounds.Count);
        _toldInARowOf = (fsm, Time.frameCount, updates.CoopSaveUpdatesSet);
        var search = new Search(fsm, state, false) {
            Frame = Time.frameCount, WordsAfter = updates.CoopSaveUpdatesSet, StoodIn = _toldInARow[0].Left,
            Rounds = rounds.FindAll(before => before.State == state).Count + 1
        };
        foreach (var before in rounds) {
            search.Worked.UnionWith(before.SetOnIt);
            search.Leaves(before.Left);
            search.States.Add(before.State);
        }

        search.Leaves(fsm.ActiveState);
        _searching[fsm] = search;
        return true;
    }

    /// <summary>
    /// Whether a state machine that goes round silently in its search (see <see cref="Search"/>) goes on in it into a
    /// state: in the frame in which it went round, with nothing told meanwhile, from a state of the search into another
    /// by a way out of the one, which nothing else told it, and not at a blow. One that waits for the next frame, as it
    /// tried often enough in this one, goes on in that one, as long as this game runs it: the head of the centipede in
    /// the arena of the bells comes out nowhere within 10 of its tail, and tries 100 places in each frame, for up to 6
    /// s with the tail in the middle. Its search ended at each such wait and was told anew from there, 4000 steps a
    /// second, which took that game from 38 to 28 frames a second (two test games, 12-24). One that tries once in each
    /// frame goes on only into the states that leave nothing to be seen (see <see cref="TriesUnseen"/>). So does one go
    /// on in a later frame that came back to the state that it stood in (see <see cref="Search.StoodIn"/>).
    /// </summary>
    private bool GoesRoundSilently(Search search, FsmState toState) {
        var fsm = search.Fsm;
        var teller = Fsm.EventData?.SentByFsm;
        if (fsm.ActiveState is not { } at || !GoesRoundIn(search, at) || !GoesRoundIn(search, toState) ||
            fsm.LastTransition is not { } way || way.ToState != toState.Name ||
            Array.IndexOf(at.Transitions, way) < 0 || teller != null && teller != fsm || Blow.Now != null ||
            search.OverFrames && !TriesUnseen(toState)) {
            return false;
        }

        if (WaitsAFrame(at) || at == search.StoodIn) {
            if (!OwnCreatures.RunsHere(fsm.GameObject)) {
                return false;
            }

            search.Frame = Time.frameCount;
            search.WordsAfter = _netClient.UpdateManager.CoopSaveUpdatesSet;
        }

        return search.Frame == Time.frameCount && _netClient.UpdateManager.CoopSaveUpdatesSet == search.WordsAfter;
    }

    /// <summary>
    /// Whether a state is part of a search: one of those that it went round in, or one that does nothing but search.
    /// </summary>
    private bool GoesRoundIn(Search search, FsmState state) => search.States.Contains(state) || Searches(state);

    /// <summary>
    /// Whether a state goes on only in the next frame (NextFrameEvent).
    /// </summary>
    private static bool WaitsAFrame(FsmState state) {
        return Array.Exists(
            state.Actions, action => action is HutongGames.PlayMaker.Actions.NextFrameEvent { Enabled: true }
        );
    }

    /// <summary>
    /// Ends the silent rounds of a search (see <see cref="Search"/>), as its state machine goes into a state otherwise
    /// than on a round of it: the step into that state, told, stands for them.
    /// </summary>
    private void EndSearch(Search search, FsmState toState) {
        _searching.Remove(search.Fsm);
        _searched = search;
        search.Frame = Time.frameCount;
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(search.Fsm.GameObject)}' went round to '{search.First.Name}' of " +
            $"'{search.Fsm.Name}' {search.Rounds} time(s) after its first round as it searched, which the members in " +
            $"the room are not told: its step to '{toState.Name}' stands for them"
        );
    }

    /// <summary>
    /// A search that a state machine of a creature that every game runs by itself goes round in within one frame in the
    /// scene host's game, from its third round on (see StartsSilentRounds), and on in the frames after where it waits
    /// for one between its tries (see <see cref="GoesRoundSilently"/>): each state goes as the game has it, and nothing
    /// of it is kept, told or written down. The members in the room are told its first round as it goes, and the step
    /// out of the search stands for the rest, with as many rolls as it rolled, what every state of its rounds worked
    /// with, as it last did, and where they put the pieces of the creature; the second round, told as it went, is taken
    /// out of the packet again as the third begins, as long as it has not gone out. Told round by round and taken out
    /// again, each step with what all the rounds before had worked with, which piled up from round to round, a search
    /// slowed down as it went on: the grasshopper fly of the seventh wave of the arena of the clover woods, which tries
    /// up to 990 places in a frame before it waits for the next, went round some 990 times in each of two frames of the
    /// partner's game, which took 2.6 s each, its last rounds up to 4 ms each (12-06, 21:46:49.720 to 52.338 and
    /// 21:46:58.080 to 47:00.616).
    /// The packets that went out meanwhile took its twin in the user's game through 291 steps of rounds that were then
    /// taken back, 39 of them through its splash, and the dragonflies of the fight, which flew on in the user's game as
    /// hers stood still, were out of step with hers for the rest of it (the user, 12-07; the last round is not told
    /// step by step: the step out of the search stands for it, as it does for the rounds before it).
    ///
    /// So does one that tries once more in each frame until a place fits, from its second round on (see
    /// <see cref="TriesBefore"/>). A creature that lurks in the water comes out beside the player it goes after, and
    /// tries that, unseen, in every frame for as long as they are not where it can reach: it told four steps a frame,
    /// and after 15 s of it everything that either game told came 1.5 s late (two test games, 12-23).
    /// </summary>
    private sealed class Search(Fsm fsm, FsmState first, bool overFrames) {
        /// <summary>
        /// The state machine.
        /// </summary>
        public readonly Fsm Fsm = fsm;

        /// <summary>
        /// The state that each round of it starts with.
        /// </summary>
        public readonly FsmState First = first;

        /// <summary>
        /// Whether it waits a frame between its rounds.
        /// </summary>
        public readonly bool OverFrames = overFrames;

        /// <summary>
        /// The states that it went round in before it went silent.
        /// </summary>
        public readonly HashSet<FsmState> States = [];

        /// <summary>
        /// The state that the state machine stood in as it began, which its rounds may come through (see
        /// OnOwnCreatureStep).
        /// </summary>
        public FsmState? StoodIn;

        /// <summary>
        /// How often it goes from the state that it stood in into the same state in one go: once in each frame after
        /// the one in which it did so more often than any does.
        /// </summary>
        public int MostInOneGo = MostRoundsInOneGo;

        /// <summary>
        /// What the states of its rounds worked with, and what was set on it in the round before the third.
        /// </summary>
        public readonly HashSet<string> Worked = [];

        /// <summary>
        /// The variables of the pieces of the creature that the states of its rounds put somewhere (see
        /// <see cref="PiecesPutBy"/>).
        /// </summary>
        public readonly HashSet<string> Put = [];

        /// <summary>
        /// The states whose work is in <see cref="Worked"/>.
        /// </summary>
        private readonly HashSet<FsmState> _left = [];

        /// <summary>
        /// The frame in which it goes round, or in which it went out of the search, and how many words there were as it
        /// went on in that frame (see _toldInARowOf).
        /// </summary>
        public int Frame, WordsAfter;

        /// <summary>
        /// How many times it went round to its first state after its first round.
        /// </summary>
        public int Rounds;

        /// <summary>
        /// Notes what a state of the search worked with and put somewhere, as the state machine leaves it.
        /// </summary>
        public void Leaves(FsmState? state) {
            if (state != null && _left.Add(state)) {
                Worked.UnionWith(WorkedWith(state));
                Put.UnionWith(PiecesPutBy(state, Fsm.GameObject));
            }
        }
    }

    /// <summary>
    /// Hook for the death of a creature, which tells the members in the room that a creature that every game runs by
    /// itself died here, and where, unless it died as another game told. Its health goes the same way in every game (see
    /// CoopHits.Losses), so that the last blow kills it in each as it comes there, which the game of the player who
    /// struck it tells, or the scene host's, and this one not, as it plays a blow of another player. Where the blows of
    /// two players cross on their way, it may die here of one of theirs that it lived through there, and their game has
    /// it die of this player's as that comes.
    ///
    /// One whose own state machines play its death, like a boss, that has no health left here by what another game
    /// told, in a game that follows the scene host's, plays it as that game does, at the word of it, like its stuns and
    /// falls (the user, 11-30): the steps that it took there before are still on their way here, and would take it out
    /// of its death again. The map seller, beaten in the scene host's game, where she fell and came back by herself,
    /// was told dead there by a member's game that took the blow late after a stall of the network, and fell once more
    /// (the user's log of 11-21, 21:41:49). One that looks at its health by itself goes by the scene host's word that
    /// its health came to none (review of a0d1558: no game told it where a member's blow emptied it, and in theirs the
    /// boss at the end of the second act went on in its phase for good).
    ///
    /// The word of the death alone has it die in the other games: what the game hands its state machines as it has it
    /// die (see DeathEvents), it hands them there too, as it dies there, and no step of it is told (the user, 11-30).
    /// What they went on to within it is told after the word of a death that they play, and not at all of one for good.
    /// Told as they were taken, before the word of the death, they put the creature into its death there ahead of it:
    /// it was played twice, 35 of the 226 times of the user's log of 11-29, and a mosquito of the swamp, which that
    /// state marks dead, was dead already as the word of its death came: it left no corpse that blows up, and its wave
    /// still counted it, so that no wave after it started by itself in the user's game, and the trap that swings in one
    /// of them never did (both logs of 11-29, 20:21:18).
    /// </summary>
    private void OnOwnCreatureDie(
        Action<HealthManager, float?, AttackTypes, NailElements, GameObject, bool, float, bool, bool> orig,
        HealthManager self,
        float? attackDirection,
        AttackTypes attackType,
        NailElements nailElements,
        GameObject source,
        bool ignoreEvasion,
        float corpseFlingMultiplier,
        bool overrideSpecialDeath,
        bool disallowDropFlying
    ) {
        // A part with health of its own, like the chomper under the lily pad of the clover woods, dies in every game
        // too, which tells its own death to its lily pad: struck to death in one game, it lived on in another, where
        // the blow that killed it came as it had sunk back under the water, and bit there at the next landing
        var own = !self.isDead && OwnCreatures.RollsUnderPlace(self.gameObject);
        var tells = own && !_dyingAsTold;

        // A death at a blow of another player that is played here, or by what it lost in the scene host's game, is the
        // scene host's game's to tell, but for one that a state machine outside the creature deals as it hears of the
        // blow, which that game may hold for this game's word: the controller of the fight with the two drillers of the
        // coral, which follows the scene host's (see CoopSave.DirectedFights), kills the last of them as it is struck
        // with no health left
        var othersToTell = (Blow.IsReplayed || _takingToldLoss) &&
                           !OwnCreatures.RunsHere(self.gameObject) && !DealtFromOutside(self);

        // Nor does it die here at the blow that it died of in the game that tells the blow, in whichever game: the word
        // of the death comes right behind, with where it looked and which way it fell there (see CoopHitUpdate.Killed)
        if (tells && (CoopHits.TakesWhatKilledItThere(self) ||
                      othersToTell && self.hasSpecialDeath && !overrideSpecialDeath &&
                      OwnCreatures.FollowsSceneHost(self.gameObject) && !OwnCreatures.IsMarkedDead(self.gameObject) &&
                      HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm == null && HearsNoHealth(self))) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(self.gameObject)}' has no health left here, {self.hp}, at a " +
                "blow of another player, and plays its death as the scene host's game or theirs tells it"
            );
            self.NonFatalHit(ignoreEvasion);
            return;
        }

        var steps = tells && !othersToTell ? new List<(CoopSaveUpdate Word, bool Handed)>() : null;
        var starts = own && _dying.TryAdd(self, steps);
        CoopSaveUpdate? told;
        try {
            told = DieHere(
                () => orig(
                    self, attackDirection, attackType, nailElements, source, ignoreEvasion, corpseFlingMultiplier,
                    overrideSpecialDeath, disallowDropFlying
                ),
                self, tells, othersToTell, attackDirection, corpseFlingMultiplier, overrideSpecialDeath
            );
        } finally {
            if (starts) {
                _dying.Remove(self);
            }
        }

        // What they went on to in it, and what the game handed them too where no word of a death has it die in the
        // others, as it was made to play its death with health left
        if (starts && steps != null && told?.Key != 1) {
            var diesThere = told != null || OwnCreatures.IsMarkedDead(self.gameObject);
            foreach (var (word, handed) in steps) {
                if (!handed || !diesThere) {
                    SendToRoomMembers(word);
                }
            }
        }
    }

    /// <summary>
    /// The creature that dies now whose death a step of a state machine of an object is of, as it is on the creature,
    /// on a part under it, or on what the game tells in the creature's place that it has no health, or null.
    /// </summary>
    private HealthManager? DyingOf(GameObject creature) {
        foreach (var dying in _dying.Keys) {
            if (creature.transform.IsChildOf(dying.transform) || dying.zeroHPEventOverride == creature) {
                return dying;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the game hands a state machine the death of its creature now (see DeathEvents).
    /// </summary>
    private static bool HandedInDeath(Fsm fsm) {
        return fsm.LastTransition is { } way && DeathEvents.Contains(way.EventName);
    }

    /// <summary>
    /// Whether a step of a state machine is of the death that its creature dies now: one that the game hands it, or, in
    /// a death that another game told, any, as it looks where that one's looked and rolls what that one's rolled. So is
    /// any in a death that this game tells, at whose word every other game plays it. The boss of the last fight checks
    /// as it is handed its death whether it may die, and lets the game have it die by the next step: held for the
    /// scene host's in the game of the player who struck the last blow, it stood up again there with no health left and
    /// fought on until they struck it once more, 5 s after the other player had won, 4 of 4 times (two test games,
    /// 12-24 and 2027-01-01).
    /// </summary>
    private bool IsStepOfDeath(Fsm fsm, GameObject creature) {
        return _dying.Count > 0 && DyingOf(creature) is { } dying &&
               (_dyingAsTold || _dying[dying] != null || HandedInDeath(fsm));
    }

    /// <summary>
    /// Has a creature die as the game has it (see <see cref="OnOwnCreatureDie"/>), and tells the members in the room of
    /// its death, where this game tells it: as the game marks the creature dead (see
    /// <see cref="TellDeathAsMarkedDead"/>), or, for one whose state machines play its death, once the game is done
    /// with it. The word of the death, or null.
    /// </summary>
    private CoopSaveUpdate? DieHere(
        Action die,
        HealthManager self,
        bool tells,
        bool othersToTell,
        float? attackDirection,
        float corpseFlingMultiplier,
        bool overrideSpecialDeath
    ) {
        // Where it is and how it is turned as the blow kills it, where every other game has it die too, and where its
        // death looks, which its death here looks at too, as every other game's does (see DeathLookHere)
        var transform = OwnCreatures.BodyOf(self.gameObject);
        var where = transform.position;
        var facing = transform.localScale.x;
        var turned = transform.eulerAngles.z;
        var (lookedAt, look) = tells && !othersToTell && !OwnCreatures.IsMarkedDead(self.gameObject)
            ? DeathLookHere(self.gameObject)
            : (ThrownThings.NoPlayer, where);
        var beside = lookedAt != ThrownThings.NoPlayer ? look - where : Vector3.zero;
        if (lookedAt != ThrownThings.NoPlayer) {
            OwnCreatures.SeeTargetAtDeath(self.gameObject, look);
        }

        // How fast it goes and falls, which a death that its state machines play goes on with, and, in the scene host's
        // game, how many times it rolled, from which that death rolls on
        var body = transform.GetComponent<Rigidbody2D>();
        var speed = body != null ? body.linearVelocity : Vector2.zero;
        var fall = body != null ? body.gravityScale : 0f;
        List<int> counts = [
            (int) (Blow.Now is { Told: null } made ? made.Number : 0)
        ];
        if (tells && OwnCreatures.RunsHere(self.gameObject)) {
            SharedDice.NameOwn(self.gameObject);
            counts.AddRange(SharedDice.RollCounts(self.gameObject));
        }

        // Whether its state machines play this death, as the game hands it to them (ZERO HP) for one with a death of
        // its own, which one of them may mark as dead at once: the boss of the shrine of the bell town goes into its
        // death at that word and marks itself dead there, and its end then plays on, with the strike of the player that
        // ends it (the user, 11-29)
        var playsItsDeath = self.hasSpecialDeath && !overrideSpecialDeath;

        // The word of the death goes as the game marks the creature dead, before which the game tells nothing of the
        // death, and right after which it tells the arena of the creature's wave, which starts the next wave at once
        // where the creature was the last of its wave. Told once the game was done with the death, the start of that
        // wave went to the others before the death, and the other game started the wave while that creature still lived
        // there, and again as it died there a moment later (both logs of 12-12, 20:41:33.312; the user, 12-15). One
        // whose state machines play its death is not marked dead (see below), and is told once the game is done with it
        CoopSaveUpdate? told = null;
        var telling = tells && !othersToTell;
        if (telling) {
            _deathsToTell.Add((self, Tell));
        }

        try {
            die();
        } finally {
            if (telling) {
                _deathsToTell.RemoveAt(_deathsToTell.Count - 1);
            }
        }

        var died = self.isDead || self.hasSpecialDeath && self.hp <= 0 && HearsNoHealth(self);

        // No death came of it, like at the end of a phase of a boss (see below): nothing of it looks there
        if (!died) {
            OwnCreatures.ForgetDeathLook(self.gameObject);
        }

        // A boss that dies here, at a blow or as told, stands the local player up if they lie in their cocoon (see
        // StandUpAsABossDies): the end of a boss that takes the character found the player lying there, as each game
        // plays it on its own player (see BossRoomCoop.Endings)
        if (OwnCreatures.Has(self.gameObject) && died) {
            StandUpAsABossDies(self);
        }

        // One whose state machines play its death, like a boss, is never marked dead, and dies again at each blow that
        // finds it with no health: it is told once, where they play it as the game tells them that it has none. One
        // whose state machines go on by their own look at its health, like the boss at the end of the second act
        // through its phases, comes to no health at the end of each phase, which is no death: every game takes every
        // blow, and its own look plays its phases and its death, as the scene host's game tells that it has none (see
        // CoopSave.OwnHealth; the user, 11-17: the end of its first phase would go to the others as its death, and
        // their game would play a death of it that did nothing but let go of the blows that it still had to take)
        if (tells && !self.isDead && self.hasSpecialDeath && self.hp <= 0 && !HearsNoHealth(self)) {
            TellOwnEmptied(self);
            return null;
        }

        if (telling && died && told == null) {
            Tell();
        }

        return told;

        // Tells the members in the room that the creature died here, unless it is marked dead already
        void Tell() {
            if (!OwnCreatures.MarkDead(self.gameObject)) {
                return;
            }

            var creature = self.gameObject;
            var place = OwnCreatures.PlaceOf(creature);
            var death = OwnCreatures.CountDeath(creature);
            Logger.Info(
                $"[Own creatures] '{place}' died here at ({where.x:F1}, {where.y:F1}), its death {death} here, as " +
                "the members in the room are told" + (lookedAt != ThrownThings.NoPlayer
                    ? $", its death looking at the player {beside.x:F1}, {beside.y:F1} from it"
                    : "")
            );
            told = new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.OwnCreature,
                Scene = creature.scene.name,
                ObjectPath = place,
                PartCount = 2,
                Sequence = death,
                Key = self.isDead && !playsItsDeath ? 1UL : 0UL,
                Part = lookedAt,
                Amounts = counts,
                Values = [
                    where.x, where.y, facing, turned, beside.x, beside.y, corpseFlingMultiplier, speed.x, speed.y, fall
                ]
            };
            if (attackDirection is { } direction) {
                told.Values.Add(direction);
            }

            SendToRoomMembers(told);
        }
    }

    /// <summary>
    /// Has the game call <see cref="TellDeathAsMarkedDead"/> in the death of a creature as it marks the creature dead
    /// (HealthManager.Die), before it tells the creature's arena, its state machines or anything else of the death.
    /// </summary>
    private void TellDeathAsMarked(ILContext il) {
        var c = new ILCursor(il);
        c.GotoNext(
            MoveType.After,
            i => i.MatchLdcI4(1),
            i => i.MatchStfld<HealthManager>(nameof(HealthManager.isDead))
        );
        c.Emit(Mono.Cecil.Cil.OpCodes.Ldarg_0);
        c.EmitDelegate<Action<HealthManager>>(TellDeathAsMarkedDead);
    }

    /// <summary>
    /// Tells the death of a creature that this game tells as the game marks it dead (see <see cref="DieHere"/>): the
    /// innermost of the deaths that the game has it die now, as one whose state machines play its death may have it
    /// die once more inside the first.
    /// </summary>
    private void TellDeathAsMarkedDead(HealthManager health) {
        for (var i = _deathsToTell.Count - 1; i >= 0; i--) {
            if (_deathsToTell[i].Health == health) {
                _deathsToTell[i].Tell();
                return;
            }
        }
    }

    /// <summary>
    /// Whether the death of a creature, or of a part of one with health of its own, is dealt by a state machine that
    /// is not of the creature, nor of a part of it, which runs now (InstaDeath), like the controller of a fight. A part
    /// of the creature, taken for one from outside, told a death of its own that the replay of a partner's blow dealt
    /// here, which the partner's game tells (review of 1d687b9).
    /// </summary>
    private static bool DealtFromOutside(HealthManager health) {
        return HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm?.GameObject is { } dealer && dealer != null &&
               OwnCreatures.Owning(dealer) != OwnCreatures.Owning(health.gameObject);
    }

    /// <summary>
    /// Whether a state machine of a creature goes on as the game tells it that it has no health left (ZERO HP), by
    /// which it plays its death, like the boss whose fight lets rocks fall.
    /// </summary>
    internal static bool HearsNoHealth(HealthManager health) {
        foreach (var machine in health.GetComponents<PlayMakerFSM>()) {
            var fsm = machine.Fsm;
            if (fsm.GlobalTransitions.Concat(fsm.States.SelectMany(state => state.Transitions))
                .Any(transition => transition.EventName == "ZERO HP")) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The player whom the actions of a creature that every game runs by itself aim at here, for the word of its step
    /// or death: the player it goes after, or, while it goes after no one in particular, this game's own, at whom the
    /// game's actions aim then. Told as no one, it went after no one in particular in the other games too, where it
    /// aimed at each game's own player: the bone flyers of the arena that came out in the last wave charged at the user
    /// in the user's game and at the partner in the partner's, which ran the room; one flew on into another in the
    /// user's game and was put back 5.1 to where the partner's had stopped (the user, 11-29).
    /// </summary>
    /// <param name="creature">The creature.</param>
    private static GameObject? AimedAtHere(GameObject creature) {
        if (GamePatcher.TargetOf(creature) is { } target) {
            return target;
        }

        var hero = HeroController.SilentInstance;
        return hero != null ? hero.gameObject : null;
    }

    /// <summary>
    /// The player at whom the death of a creature that every game runs by itself looks as it dies here, as the word of
    /// a player names them (see ThrownThings.CodeOf), and where, which the word of its death tells every other game,
    /// whose death looks there, as it does here (see OwnCreatures.SeeTargetAtDeath): the player whose blow kills it,
    /// where they stood from it as the blow landed, whomever it goes after; this game's player where they stand, and
    /// another where their game had them beside it, on that side of it (see CoopHits.HitRoomObject). One that no blow
    /// of a player kills looks at the player it goes after, as the game has its death look. The game's own death of a
    /// creature looks at the player that it goes after, who in a game of one is the one who strikes: the stick insect
    /// of a boss's fight, which a blow of the user's killed in the partner's game as it flew over them, looked there to
    /// where the user stood a hair to its left and flung its body to the right, while the word told the user's game
    /// that the player it went after stood 3.6 to its right, where it had flown on to by then, and the body flew off
    /// the other way there, 15.7 apart (both logs of 12-01, 21:34:00.085 and 21:34:00.617; the user, 12-03).
    /// </summary>
    /// <param name="creature">The creature, or a part of one with health of its own.</param>
    private static (ushort Player, Vector3 Place) DeathLookHere(GameObject creature) {
        if (Blow.IsLocalPlayers && HeroController.SilentInstance is { } hero) {
            return (ThrownThings.ThrowersPlayer, hero.transform.position);
        }

        if (Blow.Now is { Told: not null } replayed && OwnCreatures.TargetSeen is { } seen &&
            seen.Creature == OwnCreatures.Owning(creature)) {
            return (replayed.Player, seen.Place);
        }

        var target = AimedAtHere(creature);
        return target != null
            ? (ThrownThings.CodeOf?.Invoke(target) ?? ThrownThings.NoPlayer, target.transform.position)
            : (ThrownThings.NoPlayer, creature.transform.position);
    }

    /// <summary>
    /// The word of a step that a creature that every game runs by itself took here, with how fast it went and fell,
    /// what the state that it leaves worked with, what its picks at random kept of their past picks (see
    /// SharedDice.WritePastPicks) and where its walk is (see GamePatcher.WriteWalk), which a game that waits for the
    /// step takes it with: a boss reckons the speed of its jump from where the player it goes after stands, which each
    /// game has a little elsewhere, and jumped as far as its own game had it, to be moved where the scene host's landed
    /// as it landed (the user, 11-15, of that fight). So does where the player that it goes after was beside it, which
    /// the start of the step turns to and measures by in every game (see SeeTargetAsTold). The variables named in
    /// <paramref name="setOnIt"/> go with what the state worked with, and so do the times that the state of the step
    /// checks as it starts (see <see cref="TimesOf"/>). A step out of a state that the others stop short in, or never
    /// go into, goes with where that state put the pieces of the creature that it let go into the room, which they
    /// never put there (see <see cref="PiecesPutBy"/>).
    /// </summary>
    /// <param name="machine">The state machine that takes the step.</param>
    /// <param name="step">The step.</param>
    /// <param name="setOnIt">The names of the variables that something else set on it.</param>
    /// <param name="goesUnseen">Whether the others do not go through the state that it leaves as this game did: they
    /// wait in it for the step (see <see cref="IsWaitedFor"/>), or it ended a search that they are not told of (see
    /// <see cref="Search"/>).</param>
    /// <param name="put">The names of the variables of the pieces that states before that one put somewhere, which the
    /// others are not told of either.</param>
    private CoopSaveUpdate OwnCreatureUpdate(
        PlayMakerFSM machine,
        OwnStep step,
        IEnumerable<string>? setOnIt = null,
        bool goesUnseen = false,
        IEnumerable<string>? put = null
    ) {
        var transform = OwnCreatures.BodyOf(machine.gameObject);
        var speed = transform.TryGetComponent<Rigidbody2D>(out var body) ? body.linearVelocity : Vector2.zero;
        var fall = body != null ? body.gravityScale : 0f;
        var fsm = machine.Fsm;

        // Where the player that it goes after is beside it, as this game has them, or as the game whose step it takes
        // had them (see OwnCreatures.TargetThere)
        var target = OwnCreatures.TargetThere is { } there && there.Creature == machine.gameObject
            ? there.There
            : AimedAtHere(machine.gameObject);
        var beside = target != null ? target.transform.position - step.Place : Vector3.zero;

        // The first step of a state machine leaves no state. With what the state worked with goes with every step the
        // creature that it fights, if it fights the room's creatures (see CoopSave.OwnFighters), and never its note of
        // a grab of this game's player (see GrabNotesOf)
        var fought = FoughtBy(fsm);
        var worked = fsm.ActiveState is { } state
            ? ToldValues.Of(
                fsm,
                WorkedWith(state).Concat(TimesOf(fsm, step.State)).Concat(setOnIt ?? []).Concat(fought)
                    .Except(GrabNotesOf(fsm)),
                fought,
                (goesUnseen ? PiecesPutBy(state, machine.gameObject) : []).Union(put ?? [])
            )
            : ToldValues.None;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            worked.Write(writer);
            SharedDice.WritePastPicks(writer, fsm);
            writer.Write(SharedDice.BouncesOf(machine.gameObject));
            WriteSwitches(writer, fsm);
            GamePatcher.WriteWalk(writer, machine.gameObject);
            WriteFoughtPlace(writer, fsm, step.Place);
        }

        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = machine.gameObject.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(machine.gameObject),
            FsmName = MachineKeys.Of(machine),
            StateName = step.State,
            Amounts = step.Counts,
            Part = ThrownThings.CodeOf?.Invoke(AimedAtHere(machine.gameObject)) ?? ThrownThings.NoPlayer,
            Values = [
                step.Place.x, step.Place.y, transform.localScale.x, transform.eulerAngles.z,
                SharedDice.SongOf(machine.gameObject), speed.x, speed.y, fall, beside.x, beside.y
            ],
            Bytes = stream.ToArray()
        };
    }

    /// <summary>
    /// The word of what a state machine of a creature that every game runs by itself did here first by something of this
    /// game's player - a catch, a strike back at their blow, a hurt, something that their thing told it, a step of a
    /// move that this game leads, a strike that frees another player - for the game that takes it to have its own do:
    /// as the step into the state that it is still in, with the rolls up to then, where it is and how it goes.
    /// </summary>
    /// <param name="machine">The state machine.</param>
    /// <param name="part">What kind of word it is, in <see cref="CoopSaveUpdate.PartCount"/>.</param>
    /// <param name="names">What the word tells in <see cref="CoopSaveUpdate.Names"/>.</param>
    /// <param name="setOnIt">The names of the variables that something else set on it.</param>
    private CoopSaveUpdate FirstStepWord(
        PlayMakerFSM machine,
        ushort part,
        List<string> names,
        IEnumerable<string>? setOnIt = null
    ) {
        var creature = machine.gameObject;
        var body = OwnCreatures.BodyOf(creature);
        SharedDice.NameOwn(creature);
        var word = OwnCreatureUpdate(
            machine,
            new OwnStep(
                machine.Fsm.ActiveStateName, SharedDice.RollCounts(creature), body.position, body.localScale.x
            ),
            setOnIt
        );
        word.PartCount = part;
        word.Names = names;
        return word;
    }

    /// <summary>
    /// Has a state machine that gets by itself to a step of the scene host's go on with what the looks at the players
    /// of the state that it leaves found there, with what it picked there by counting (see ToldValues.PickedByCount)
    /// and from the past picks there. A state that aims some time after it starts and ends after a while by itself
    /// aimed where each game had the player: the great jellyfish of the coral tower charged up to 29° apart in the two
    /// games, and ended its charge up to 5.0 apart (both logs of 11-29, 19:52:36.697 and 20:25:41.415), though the
    /// scene host's step had come before its own in all 18 of those logs.
    /// </summary>
    /// <param name="fsm">The state machine, in the state that it leaves.</param>
    /// <param name="step">The step, which holds what that state worked with there.</param>
    /// <param name="all">Whether it goes on with all that the state worked out there, not its looks alone.</param>
    private void TakeLooksAsTold(Fsm fsm, CoopSaveUpdate step, bool all) {
        if (fsm.ActiveState is not { } left) {
            return;
        }

        HashSet<string> names = [.. all ? WorkedWith(left) : LookedUpBy(left), .. ToldValues.PickedByCount(fsm)];
        var before = names.ToDictionary(name => name, name => fsm.Variables.GetVariable(name)?.ToString());
        using var reader = new BinaryReader(new MemoryStream(step.Bytes));
        ToldValues.Read(reader).ApplyTo(fsm, names);
        SharedDice.PutPastPicks(reader, fsm);
        var changed = names.Where(name => fsm.Variables.GetVariable(name)?.ToString() != before[name])
            .Select(name => $"'{name}' {fsm.Variables.GetVariable(name)} rather than {before[name]}").ToList();
        if (changed.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes on from '{left.Name}' of " +
                $"'{fsm.Name}' with what its looks at the players found or it counted or rolled in the scene host's " +
                $"game: {string.Join(", ", changed)}"
            );
        }
    }

    /// <summary>
    /// Has a state machine that took the scene host's step by itself, before the word of it came, go on in it with the
    /// objects that the looks at the players of the state before found there (see <see cref="FoundByLooksIn"/>), with
    /// what it picked there by counting (see ToldValues.PickedByCount) and from the past picks there, but for what this
    /// state finds, counts and picks anew. The boss that slams down floor by floor goes for the one nearest the
    /// player between two slams: each game went for the one of its own, and slammed down up to 19 from where it did
    /// there (both logs of 12-01, 21:01:45 to 21:01:52; the user). A look for one blow alone waits for no word (the
    /// user, 11-30), and is put right by it. What it does now that aims at a player, or keeps after one, goes after the
    /// one of the step from here on, not from the next step or word of where it is there (see CoopSave.OwnFollows): a
    /// jelly that turns at the player all through its wind-up went on turning at the one before to the end of it.
    /// </summary>
    /// <param name="fsm">The state machine, in the state of the step.</param>
    /// <param name="step">The step, which holds what the state before worked with there.</param>
    private void TakeFoundAsTold(Fsm fsm, CoopSaveUpdate step) {
        GamePatcher.PointNow(fsm.FsmComponent);
        if (fsm.PreviousActiveState is not { } left) {
            return;
        }

        var names = FoundByLooksIn(left);
        names.UnionWith(ToldValues.PickedByCount(fsm));
        foreach (var action in fsm.ActiveState.Actions) {
            names.ExceptWith(ToldValues.ObjectsStoredBy(action));
            names.ExceptWith(Entity.Action.FsmReader.ValueVariablesStoredBy(action));
        }

        using var reader = new BinaryReader(new MemoryStream(step.Bytes));
        ToldValues.Read(reader).ApplyTo(fsm, names);
        SharedDice.PutPastPicks(reader, fsm, fsm.ActiveState);
    }

    /// <summary>
    /// The variables of the objects that a state finds by where a player is (see <see cref="LooksAtPlayersAtTimes"/>),
    /// or by where the creature is itself, as the nearest of a kind, which each game has a little elsewhere as well: a
    /// fly whose work was done went on to another spot than there (two test games, 12-23). And those that it then sets
    /// to one of them, like the floor that a boss goes for next.
    /// </summary>
    private static HashSet<string> FoundByLooksIn(FsmState state) {
        var found = new HashSet<string>();
        foreach (var action in state.Actions) {
            if (!action.Enabled) {
                continue;
            }

            if (LooksAtPlayersAtTimes(action) || action is HutongGames.PlayMaker.Actions.FindClosest) {
                found.UnionWith(ToldValues.ObjectsStoredBy(action));
            } else if (action is HutongGames.PlayMaker.Actions.SetGameObject {
                           variable: { UseVariable: true, Name.Length: > 0 } kept, gameObject: { UseVariable: true } set
                       } && found.Contains(set.Name)) {
                found.Add(kept.Name);
            }
        }

        return found;
    }

    /// <summary>
    /// The variables in which a state keeps what its looks at the players find, and what it works out from that, found
    /// once for each state. None of one that does something to a player, whose looks are about that player.
    /// </summary>
    private HashSet<string> LookedUpBy(FsmState state) {
        if (!_lookedUpBy.TryGetValue(state, out var names)) {
            names = [];
            if (!IsAboutAPlayer(state)) {
                foreach (var action in state.Actions) {
                    if (action.Enabled && (IsPlayerLook(action) || WorksOutItself(action) &&
                            Entity.Action.FsmReader.ValueVariablesOf(action).Any(names.Contains))) {
                        names.UnionWith(Entity.Action.FsmReader.ValueVariablesStoredBy(action));
                    }
                }

                names.UnionWith(FoundByLooksIn(state));
            }

            _lookedUpBy[state] = names;
        }

        return names;
    }

    /// <summary>
    /// The kinds of actions that put an object somewhere at once, which they are given in their field 'gameObject' or
    /// 'GameObject' (see <see cref="PiecesPutBy"/>).
    /// </summary>
    private static readonly HashSet<string> PieceMoverTypes = [
        "Translate", "TranslateRandom", "SetPosition", "SetPosition2d", "SetPosition2D", "SetPositionToObject",
        "SetPositionToObject2D", "SetPositionToObject2DV2"
    ];

    /// <summary>
    /// The field of the object of each kind of action that puts an object somewhere, or null for a kind without one,
    /// by type (see <see cref="PiecesPutBy"/>).
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo?> PutObjectFields = new();

    /// <summary>
    /// The name of an object with nothing in it that a state machine makes for itself to mark a place with
    /// (CreateEmptyObject), as those of 16 kinds of creatures do as they start.
    /// </summary>
    private const string MadeMarkName = "EmptyObjectFromNull";

    /// <summary>
    /// The names of the variables of a state machine that hold a piece of its creature that it let go into the room and
    /// that the state puts somewhere, like the mark that a grasshopper of the clover woods casts its rays from and
    /// pushes out once they hit nothing (see ToldValues' PlacedAt). A step that the others wait for goes with where it
    /// stands, and the game that takes the step puts its own there, whatever its own state found: the user's game had
    /// its rays hit where those of the partner's game did not, stopped short of the push for the scene host's step,
    /// which went on, and the grasshopper came out on the mark where it lay, 8.4 from where it came out there (both
    /// logs of 12-01, 22:13:43.476 and 22:13:44.007; the user, 12-03). So does the step out of a search, which stands
    /// for all that its states did: one that had found no place put the mark at its resting place there and went home,
    /// and the user's game, told of the step alone, had it come out where the mark lay, over the water, into which it
    /// sank for 2 s until it was put back (the user's log of 12-31, 21:04:48.7 to 21:04:51.07). A mark that the state
    /// machine made for itself is one of them (see <see cref="MadeMarkName"/>): a hunter of the coral tower tries
    /// places for it until one fits, went to the last one that the user's game had tried, landed there, and landed once
    /// more 0.1 s later 17 from there, where it was in the partner's game (the same log, 22:57:02.282 to 02.594). Not
    /// the creature itself, whose place goes with each step, nor what hangs under it, which goes with it.
    /// </summary>
    /// <param name="state">The state that the step leaves.</param>
    /// <param name="creature">The creature.</param>
    private static List<string> PiecesPutBy(FsmState state, GameObject creature) {
        var names = new List<string>();
        foreach (var action in state.Actions) {
            var type = action.GetType();
            if (!action.Enabled || !PieceMoverTypes.Contains(type.Name)) {
                continue;
            }

            // The game's own kinds name it 'GameObject', and may give it as a plain variable
            if (!PutObjectFields.TryGetValue(type, out var field)) {
                field = Array.Find(
                    type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                    each => string.Equals(each.Name, "gameObject", StringComparison.OrdinalIgnoreCase) &&
                            (each.FieldType == typeof(FsmOwnerDefault) || each.FieldType == typeof(FsmGameObject))
                );
                PutObjectFields[type] = field;
            }

            var held = field?.GetValue(action) switch {
                FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner => owner.GameObject,
                FsmGameObject variable => variable,
                _ => null
            };
            if (held is { UseVariable: true, Name.Length: > 0, Value: { } thing } && thing != null &&
                (OwnCreatures.PieceOf(thing) != null || thing.name == MadeMarkName) &&
                !thing.transform.IsChildOf(creature.transform) && !names.Contains(held.Name)) {
                names.Add(held.Name);
            }
        }

        return names;
    }

    /// <summary>
    /// The names of the variables of the times that a state works with (see ToldValues.TimesHeldBy), which go with the
    /// step into it, so that whether one of them is past comes out there as it did here, however long the word was on
    /// its way: a pilgrim asks at every other frame whether it may leap again, and goes on or leaps by that.
    /// </summary>
    private static IEnumerable<string> TimesOf(Fsm fsm, string stateName) {
        var times = ToldValues.TimesHeldBy(fsm);
        return times.Count == 0 || fsm.GetState(stateName) is not { } state
            ? []
            : state.Actions.SelectMany(Entity.Action.FsmReader.ValueVariablesOf).Where(times.Contains);
    }

    /// <summary>
    /// The names of the variables of what a state worked with, which go with the step out of it: what it worked out,
    /// the objects that it found by where a player is (see <see cref="FoundByLooksIn"/>) or picked at random, and what
    /// of the creature it holds, like the point of its round that it makes for (see ToldValues.OwnPiecesHeldBy). A pick
    /// comes out alike in every game by the same dice, but one of a round of a search that goes silently is made by the
    /// game that runs the creature alone (see <see cref="Search"/>): the white stag of the clover woods, which picks a
    /// point to come out at once more while that is too near to the player, came out at another than there in 25 of 140
    /// of its leaps, the one that it had picked first here, up to 24 away (two test games, 12-23). What the state
    /// machine picks by counting goes with every step, whatever the state worked with (see ToldValues.PickedByCount).
    /// </summary>
    private static IEnumerable<string> WorkedWith(FsmState state) {
        return state.Actions.Where(action => action.Enabled).SelectMany(
            action => Entity.Action.FsmReader.ValueVariablesOf(action).Concat(ToldValues.OwnPiecesHeldBy(action))
                .Concat(SharedDice.Rolls(action) ? ToldValues.ObjectsStoredBy(action) : [])
        ).Concat(FoundByLooksIn(state)).Concat(ToldValues.PickedByCount(state.Fsm));
    }

    /// <summary>
    /// Tells a member who has come into the room where each creature that every game runs by itself is here and what
    /// it does, or that it is dead, in the scene host's game. Their game has them where the room starts them.
    /// </summary>
    /// <param name="player">The member.</param>
    private void SendOwnCreaturesTo(ClientPlayerData player) {
        if (OwnCreatures.Count == 0) {
            return;
        }

        // Whether the creature of a walk here sees a player, which this game tells as it changes (see
        // CoopSave.OwnWalks), is told again at its next look, to the member as to the others in the room
        GamePatcher.RetellOwnWalks();

        // What made each summon that is alive here, before what any creature here does, which their game makes as it
        // did here (see CoopSave.OwnSummons), and which its maker there takes for its own as the step of its own here
        // takes it there through the state that made it (see OwnCreatures.MakesSummon; review of 3653911)
        foreach (var pair in OwnCreatures.All) {
            var summon = pair.Key;
            if (summon != null && OwnCreatures.MakerOf(summon) is { } maker &&
                !(summon.TryGetComponent<HealthManager>(out var health) && health.isDead)) {
                TellOwnMade(player, pair.Value.Scene, pair.Value.Place, maker);
            }
        }

        // A dead one is taken away there, but for one whose end each game plays by itself, which dies there too, as it
        // died here, so that their game plays the end on its player as well (the user, 11-26; see
        // OwnCreatures.EachGameFrom): the widow, who marks herself dead as her end begins, was taken away there, and
        // the member who came in neither bound her nor went into the memory that her end sends them to (review of
        // b18af06..c5de11d). So does one that is dead in a death that it comes back from, like a bug of the maggot
        // water that bursts and falls back into its pool: taken away there, it never came back in that game, which had
        // one fewer of them than the others. One that died in another game while it is not out here, which dies here as
        // it comes out (see UpdateDeathsOwed), is dead (review of the birds that are handed to who has them out: one
        // that the member had killed before they died and came back was handed to them alive)
        foreach (var pair in OwnCreatures.All) {
            var creature = pair.Key;
            if (creature == null || _deathsOwed.ContainsKey(creature) ||
                creature.TryGetComponent<HealthManager>(out var health) && health.isDead &&
                !(OwnCreatures.IsMarkedDead(creature) &&
                  (OwnCreatures.PlaysEndInEachGame(creature) || ComesBackFromDeath(creature)))) {
                Logger.Info($"[Own creatures] {player.Username} is told that '{pair.Value.Place}' is dead here");
                TellTakenAway(player, pair.Value.Scene, pair.Value.Place);
                continue;
            }

            // What the third act does to it, out or not, before its steps: the health that comes with them has what
            // the game doubles for one that turns already
            if (OwnThreads.WordFor(creature) is { } thread) {
                thread.TargetId = player.Id;
                Send(thread);
            }

            if (health != null) {
                TellHealthTo(player, health);
            }

            // One that has not come out of where the room keeps it, as the save has it, does nothing yet, and a summon
            // that is gone here, like a fly that flies off once the conductor is dead, is taken away there: their game
            // had made it, and it flew about there, as nothing told it what it does (review of 3653911). One that has
            // not come out yet, like the fly that a cocoon keeps until it lets it out, waits there as here, as their
            // maker made it so too (see OwnCreatures.HasBeenOut): taken away, it died there as it came out (see
            // UpdateDeathsOwed). A flyer of a flock that flew off here, or is on its way off, is taken away there too,
            // where it has come out as the room loaded it, and so is an ally that left the room here, which waits there
            // to fight (see NoteLeaving)
            var flyerIsGone = GamePatcher.IsFlyerGone(creature);
            if (flyerIsGone || !creature.activeInHierarchy) {
                if (flyerIsGone || _gone.Contains(creature) ||
                    OwnCreatures.MakerOf(creature) != null && OwnCreatures.HasBeenOut(creature)) {
                    Logger.Info($"[Own creatures] {player.Username} is told that '{pair.Value.Place}' is gone here");
                    TellTakenAway(player, pair.Value.Scene, pair.Value.Place);
                }

                continue;
            }

            // One that lies dead here, of a death that it comes back from, like a fly of the conductor's until it is
            // called back, dies there as it died here: set straight into the state where it lies, it stood there as
            // the states before had left it, seen and in the way of the players (review of 3653911). Not one that has
            // its health back already and waits in the state that gave it back, like a bug of the maggot water in its
            // pool, where it lies as the room starts too
            if (health != null && OwnCreatures.IsMarkedDead(creature) && !HasHealthBack(health)) {
                TellLyingDead(player, pair.Value.Scene, pair.Value.Place, creature);
                continue;
            }

            TellOwnStates(player, creature, health);
        }

        // The health of the parts with one of their own, and the parts that take their steps as their creatures do, of
        // those that are alive and out here
        foreach (var (part, creature) in OwnCreatures.AllParts()) {
            if (part != null && part.TryGetComponent<HealthManager>(out var partsHealth)) {
                TellHealthTo(player, partsHealth);
            }

            if (part == null || creature == null || !creature.activeInHierarchy || !part.activeInHierarchy ||
                creature.TryGetComponent<HealthManager>(out var health) && health.isDead) {
                continue;
            }

            foreach (var machine in part.GetComponents<PlayMakerFSM>()) {
                if (TakesOwnSteps(machine) && !OwnCreatures.RunsInEachGame(machine)) {
                    TellOwnState(player, machine, null);
                }
            }
        }
    }

    /// <summary>
    /// Tells a member which state each state machine of a creature that every game runs by itself is in here (see
    /// <see cref="TellOwnState"/>). One that waits here for a player to talk to the creature is told last, as the game
    /// has it: the map seller's talk waits for a player once her fight machine is home and tells it that she is ready.
    /// Their game walks each machine into its step through the states between (see WalkInto), and the way of another
    /// machine may switch off what the talk needs: her fight machine, still at the start of her stay away there, went
    /// through it on its way home, which switched off her prompt and her look at the player, and the states of her
    /// coming back that switch them on again lie beyond where the way ends. Told first, her talk machine was left so,
    /// and the member could not talk to her (the partner's log of 11-28, 16:12:52.180). One that takes the creature
    /// from where it stood as its state started comes after those that don't, each of which puts the creature where it
    /// is now.
    /// </summary>
    /// <param name="player">The member.</param>
    /// <param name="creature">The creature.</param>
    /// <param name="health">Its health, for a member who has just come in, or null.</param>
    private void TellOwnStates(ClientPlayerData player, GameObject creature, HealthManager? health) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>().OrderBy(WaitsForTalkHere).ThenBy(
                     machine => machine.Fsm.ActiveState is { } state && MovesItselfFromStart(state)
                 )) {
            if (!OwnCreatures.RunsInEachGame(machine)) {
                TellOwnState(player, machine, health);
                TellHovers(player, machine);
            }
        }
    }

    /// <summary>
    /// Whether a state machine of a creature is in a state where the creature waits for a player to talk to it (see
    /// Talks.WaitsForOne), which a member who has come into the room is told after the creature's other state
    /// machines (see <see cref="TellOwnStates"/>).
    /// </summary>
    private static bool WaitsForTalkHere(PlayMakerFSM machine) {
        return machine.Fsm.ActiveState is { } state && Entity.Talks.WaitsForOne(state);
    }

    /// <summary>
    /// Tells a member who has come into the room that a creature that every game runs by itself is not out here, dead
    /// or gone, at which their game takes it away (see OnOwnCreature).
    /// </summary>
    private void TellTakenAway(ClientPlayerData player, string scene, string place) {
        Send(new CoopSaveUpdate {
            TargetId = player.Id,
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = scene,
            ObjectPath = place,
            PartCount = 1
        });
    }

    /// <summary>
    /// Tells a member who has come into the room of the death of a creature that every game runs by itself that lies
    /// dead here, of a death that it comes back from, where it lies, which their game plays as one that it was just
    /// told of, by its number here (see OnOwnCreature), but for what it drops and the kill in the journal, which are
    /// those of the players who were here as it died (see <see cref="OwnLyingDeadKey"/>).
    /// </summary>
    private void TellLyingDead(ClientPlayerData player, string scene, string place, GameObject creature) {
        var lying = OwnCreatures.BodyOf(creature);
        var at = lying.position;
        Logger.Info($"[Own creatures] {player.Username} is told that '{place}' lies dead here, and dies there too");
        Send(new CoopSaveUpdate {
            TargetId = player.Id,
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = scene,
            ObjectPath = place,
            PartCount = 2,
            Sequence = OwnCreatures.DeathsOf(creature),
            Key = OwnLyingDeadKey,
            Part = ThrownThings.NoPlayer,
            Values = [at.x, at.y, lying.localScale.x, lying.eulerAngles.z, 0f, 0f]
        });
    }

    /// <summary>
    /// Whether a creature that every game runs by itself that died has health again (see OwnCreatures.MarkAlive).
    /// </summary>
    private static bool HasHealthBack(HealthManager health) {
        return health.hp > 0 && !health.isDead;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself that is dead comes back from the death that it is in: one of
    /// its state machines goes on from its state, by the ways out of the states, to one that gives it its health back
    /// (HealthManager.RefillHP) or marks it as dead no more (SetIsDead). Not one that has come to a state for good, as
    /// the muckman does that is not to come up again, or that was switched off as it died.
    /// </summary>
    private static bool ComesBackFromDeath(GameObject creature) {
        if (!creature.activeInHierarchy) {
            return false;
        }

        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (machine.Fsm.ActiveState is not { } now) {
                continue;
            }

            var seen = new HashSet<FsmState> { now };
            var toGo = new Queue<FsmState>(seen);
            while (toGo.Count > 0) {
                var state = toGo.Dequeue();
                if (state.Actions.Any(GivesHealthBack)) {
                    return true;
                }

                foreach (var way in state.Transitions) {
                    if (machine.Fsm.GetState(way.ToState) is { } next && seen.Add(next)) {
                        toGo.Enqueue(next);
                    }
                }
            }
        }

        return false;

        static bool GivesHealthBack(FsmStateAction action) {
            return action is HutongGames.PlayMaker.Actions.CallMethodProper { methodName.Value: "RefillHP" } or
                HutongGames.PlayMaker.Actions.SetIsDead { setValue.Value: false };
        }
    }

    /// <summary>
    /// Tells a member who has come into the room which state a state machine of a creature that every game runs by
    /// itself, or of a part of one, is in here and for how long, what it keeps of all that it did so far (see
    /// <see cref="ToldValues.KeptBy"/>), whether it is shown here, and the creature's health. Not of one that is in
    /// none, as the game never ran it: the word of one that has not even an empty name of a state could not be written,
    /// and all that went with it was lost, so that the user, who came into a room of eight such guards, was told
    /// nothing of any creature there (the partner's log of 11-29, 19:55:46.956).
    /// </summary>
    private void TellOwnState(ClientPlayerData player, PlayMakerFSM machine, HealthManager? health) {
        var fsm = machine.Fsm;
        if (fsm.ActiveState is not { } state) {
            return;
        }

        var thing = machine.gameObject;
        var body = OwnCreatures.BodyOf(thing);
        var into = _ownSteps.TryGetValue(fsm, out var steps) && steps.Count > 0 && steps[^1].State == state.Name
            ? steps[^1]
            : (OwnStep?) null;

        // Its own rolls as it went into the state, which their game rolls the state from, and the rest as they are now,
        // which no step of the scene host's sets for them (see SharedDice.WithOwnFrom)
        var now = SharedDice.RollCounts(thing);
        var counts = into is { } began ? SharedDice.WithOwnFrom(fsm, began.Counts, now) : now;

        // One that the state moves by a tween or an ease is told where it stood as that began, which theirs begins from
        // too, to be run on as far as here (see GoOnInStateAsThere)
        var fromStart = into != null && !OwnCreatures.HangsOn(thing) && MovesItselfFromStart(state);
        var update = OwnCreatureUpdate(
            machine,
            new OwnStep(state.Name, counts, fromStart ? into!.Value.Place : body.position, FacingToTell(thing)),
            ToldValues.KeptBy(fsm)
        );
        update.TargetId = player.Id;
        update.PartCount = OwnToldPart;

        // The player whose move it is in here, which their own follows as it goes into it (see FollowExtractAsTold)
        update.Key = LeaderCodeOf(fsm);

        // Whether it is shown here, as the states that show it and hide it made it (see OnOwnCreature)
        var shown = thing.TryGetComponent<Renderer>(out var look) && look.enabled;
        update.Values.Add(shown ? 1f : 0f);
        update.Values.Add(state.StateTime);
        update.Values.Add(fromStart ? 1f : 0f);

        // Their own has all its health, which the blows before they came took here, and counts its deaths from as many
        // as it had here, of one that came back from them (see OwnCreatures.TakeDeath)
        if (health != null) {
            update.Values.Add(health.hp);
            update.Sequence = OwnCreatures.DeathsOf(thing);
        }

        Logger.Info(
            $"[Own creatures] {player.Username} is told that '{OwnCreatures.PlaceOf(thing)}' is in " +
            $"'{state.Name}' of '{fsm.Name}' here" + (look != null && !shown ? ", out of sight" : "") +
            (health != null ? $", with {health.hp} health" : "") + $", in {update.Bytes.Length} bytes"
        );
        Send(update);
    }

    /// <summary>
    /// The creatures that every game runs by itself which died in another player's game, or were dead there as the
    /// local player came in, whose death waits here (see <see cref="DeathWaits"/>), with the word of it (see
    /// <see cref="UpdateDeathsOwed"/>).
    /// </summary>
    private readonly Dictionary<GameObject, (ClientPlayerData Player, CoopSaveUpdate Word)> _deathsOwed = new();

    /// <summary>
    /// Whether the death of a creature in another player's game waits here: until the creature is on here, however it
    /// comes out, by its wave or otherwise, and until its cage lets go of the local player. One still on its way to
    /// where it killed itself there gets there at the word (see <see cref="TakeStepsBeforeDeath"/>).
    /// </summary>
    private bool DeathWaits(GameObject creature) {
        return !creature.activeInHierarchy || CagesLocalPlayer(creature);
    }

    /// <summary>
    /// Has the creatures whose death in another player's game waited here (see <see cref="DeathWaits"/>) die here by
    /// the word that told of it once it waits no more (see <see cref="OnOwnCreature"/>), and lets go of the word for
    /// those that died here by themselves meanwhile.
    /// </summary>
    private void UpdateDeathsOwed() {
        if (_deathsOwed.Count == 0) {
            return;
        }

        foreach (var pair in _deathsOwed.ToList()) {
            var creature = pair.Key;
            if (creature != null && !OwnCreatures.IsMarkedDead(creature) && DeathWaits(creature)) {
                continue;
            }

            _deathsOwed.Remove(creature!);
            if (creature != null && !OwnCreatures.IsMarkedDead(creature)) {
                OnOwnCreature(pair.Value.Player, pair.Value.Word);
            }
        }
    }

    /// <summary>
    /// Keeps a creature that every game runs by itself to a step that the scene host's took, or to its death there.
    /// </summary>
    /// <param name="player">The player whose game is the scene host's.</param>
    /// <param name="update">The update.</param>
    private void OnOwnCreature(ClientPlayerData player, CoopSaveUpdate update) {
        var place = update.ObjectPath;

        // Where a creature is in a move after a player in the scene host's game, a few times a second, which nothing
        // waits for and nothing keeps: the next one tells it again (see CoopSave.OwnFollows)
        if (update.PartCount == OwnFollowPart) {
            if (OwnCreatures.Find(update.Scene, place) is { } moving) {
                TakeOwnFollow(player, moving, update);
            }

            return;
        }

        // A game that has a creature out asks for it, as it waits there for a step of this game's (see
        // CoopSave.OwnRunners)
        if (update.PartCount == OwnAskPart) {
            OnAskedFor(player, update);
            return;
        }

        // Or as it came into what kills it there, which it does in the game that runs it alone
        if (update.PartCount == OwnLostPart) {
            OnLost(player, update);
            return;
        }

        // Where the player that a creature goes after was as a part of the room that it set off went into a look of
        // its own in the scene host's game, which the part here may wait for (see CoopSave.PartLooks)
        if (update.PartCount == OwnPartLookPart) {
            OnPartLook(update);
            return;
        }

        // A summon that is not made or started here yet waits for it (see CoopSave.OwnSummons)
        if (OwnCreatures.IsSummonPlace(place) && KeepsSummonWord(player, update)) {
            return;
        }

        // The game that ran a creature handed it to the game of the player it goes after now (see CoopSave.OwnRunners):
        // a summon not made here yet waits for it, like any word of it
        if (update.PartCount == OwnRunnerPart) {
            if (OwnCreatures.Find(update.Scene, place) is { } handed) {
                TakeRunnerWord(player, handed, update);
            } else {
                Logger.Info($"[Own creatures] {player.Username}'s game handed over '{place}', which does not run here");
            }

            return;
        }

        // Its health there, or that of a part of it with health of its own, whether it is out here or not (see
        // CoopSave.OwnLosses)
        if (update.PartCount is OwnLossPart or OwnSetPart or OwnHealPart) {
            TakeWordOfHealth(player, update);
            return;
        }

        if (OwnCreatures.Find(update.Scene, place) is not { } creature) {
            Logger.Info($"[Own creatures] {player.Username}'s game told of '{place}', which does not run here");
            return;
        }

        // A turn of its walk to and fro there, which is no step of a state machine either (see CoopSave.OwnTurns)
        if (update.PartCount == OwnTurnPart) {
            TakeTurnThere(player, creature, update);
            return;
        }

        // A step or the walk of a creature that this game runs, which it decides itself, from another game: a game that
        // handed it over tells all that it did with it before the word of the handover (see CoopSave.OwnRunners)
        if (update.PartCount is 0 or OwnStruckPart or OwnHostStruckPart or OwnHostHitPart or OwnWalkPart &&
            OwnCreatures.RunsHere(creature)) {
            var what = update.PartCount == OwnWalkPart
                ? $"the walk of '{place}'"
                : $"a step of '{place}' to '{update.StateName}'";
            Logger.Info(
                $"[Own creatures] {player.Username}'s game told of {what}, which this game runs, and it is let go of"
            );
            return;
        }

        // What only the game that runs a creature takes, sent to this game as the player's game had not heard yet that
        // another runs it: that game plays it by itself, a catch, a strike back or a hurt of its own player, or the
        // move that it leads, and it reaches every other game in its steps (see CoopSave.OwnRunners)
        if (update.PartCount is OwnCatchPart or OwnStrikeBackPart or OwnHitPart or OwnLedStepPart &&
            !OwnCreatures.RunsHere(creature)) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game told the game that runs '{place}' of what it did from " +
                $"'{update.StateName}' (part {update.PartCount}), which this game does not run: let go of"
            );
            return;
        }

        // What the third act does to it there, whether it is out here yet or not: one that comes out later is set up
        // by it as it starts
        if (update.PartCount == OwnThreads.WordPart) {
            OwnThreads.Take(creature, update, player.Username);
            return;
        }

        // The rocks that a fight lets fall have no health, and never die (see OwnCreatures)
        var hasHealth = creature.TryGetComponent<HealthManager>(out var health);

        // One that is not out here yet dies here as it comes out (see UpdateDeathsOwed): let go of, it came out alive
        // later and fought on in this game alone, as a member came in after it died there, or as the wave that lets it
        // out started there a moment before it did here (11-24 review; the user, 11-25). So does one whose cage has the
        // local player, which the game keeps from harm until the capture takes them away, and whose death in the game
        // lets go of them only by halves, as it never comes then: they were left hidden, floating and unable to save,
        // as the partner killed it in their game, where it had caught nobody (review of 59f478f)
        if (update.PartCount is 1 or 2 && hasHealth && !health.isDead && DeathWaits(creature)) {
            if (_deathsOwed.TryAdd(creature, (player, update))) {
                ForgetWordsForComingOut(creature);
                var told = update.PartCount == 1 ? "is dead" : "died";
                Logger.Info(
                    $"[Own creatures] '{place}' {told} in {player.Username}'s game, and " +
                    (CagesLocalPlayer(creature)
                        ? "has the local player in its cage here: it dies here if it lets go of them"
                        : "is not out here yet: it dies here as it comes out")
                );
            }

            return;
        }

        // A creature that fights the room's creatures beside the players, or another that comes out so, like the flea
        // whose cage a member who came in later still has whole, is out where it is out in another game (see
        // CoopSave.OwnFighters), and goes on as there once it runs. So does one that is out there and not here yet
        if (update.PartCount is not (1 or 2 or OwnStrikeDonePart) && ComesOutAsThere(player, update, creature)) {
            return;
        }

        if (!creature.activeInHierarchy || hasHealth && health.isDead) {
            // Its death there counts here too: one that had died here of a blow of theirs, which tells no death, and came
            // back, would take the next one that this game tells for this one there, and live on (review of 99a44067)
            if (update.PartCount == 2) {
                OwnCreatures.TakeDeath(creature, update.Sequence);
            }

            Logger.Info(
                $"[Own creatures] {player.Username}'s game told of '{place}', which is dead or not out here" +
                (update.PartCount is 1 or 2 ? ", and dead there too" : $", and went to '{update.StateName}' there")
            );
            return;
        }

        // How it flies about a place of its own there, for a member who has just come in (see CoopSave.OwnHovers), after
        // the word of the state that it does so in, which one that is not out here yet waits for too
        if (update.PartCount == OwnHoverPart) {
            TakeHovers(player, creature, update);
            return;
        }

        // Dead there before the member came in: taken away, as the room has it there
        if (update.PartCount == 1) {
            Logger.Info(
                $"[Own creatures] '{place}' is dead or gone in {player.Username}'s game and is taken away here"
            );
            _gone.Add(creature);
            creature.SetActive(false);
            return;
        }

        // Died there just now: it dies here too, as the game has a creature die, though the blow that killed it there
        // did not here
        if (update.PartCount == 2) {
            ForgetAwaitedBlows(creature);
            if (!OwnCreatures.TakeDeath(creature, update.Sequence)) {
                Logger.Info(
                    $"[Own creatures] '{place}' died in {player.Username}'s game, its death {update.Sequence} there, " +
                    $"which it played here already, of {OwnCreatures.DeathsOf(creature)} here"
                );
                return;
            }

            // The words kept for it until it comes out here are of the life that ended there: taken as the wait for the
            // summoner here ran out, they sent a creature of the summoner out of it alive, which had come back under
            // it dead (review of 78abd6ef)
            ForgetWordsForComingOut(creature);

            // It goes into the journal of the local player, as into that of the player who killed it there (see
            // OwnCreatures.AwardJournalKill), also where it dies of its own steps here (review of 986fb1d2: of the
            // creatures that kill themselves, only the pirate's state records its kill by itself, as it does in a game
            // of one, once more after a blow of the player)
            var lay = update.Key == OwnLyingDeadKey;
            if (!lay) {
                OwnCreatures.AwardJournalKill(health);
            }

            // What it did there before its death, it does before it here, and one that its own state killed there dies
            // of it here too, as there: the pirate that leaps at a player and blows itself up as it lands, 0.1 s behind
            // here, died of the word with no blast 8 of the 12 times that it blew up in the scene host's game (both
            // logs of 12-12, as at 20:39:43.263), and held for its blast up to half a second from then on, its death
            // let the start of the next wave of its fight, which came after it, go before it (found reading; the user,
            // 12-15)
            TakeStepsBeforeDeath(creature, player, update.Frame);
            if (health.isDead) {
                Logger.Info(
                    $"[Own creatures] '{place}' died in {player.Username}'s game, and here too of its own steps there"
                );
                return;
            }

            // Where it is here, turned as there, and it falls the way that it fell there (see below), also one whose
            // state machines play its death, like the boss that falls, talks and leaps away after the fight: that the
            // two games' went apart was that each fell its own way (the user, 11-20; the user, 12-01). One out of sight
            // here, like a driller under the ground, dies where it died there, as its corpse comes out where it is, and
            // one that lies dead, for a member who came in, where it lies
            var dying = OwnCreatures.BodyOf(creature);
            var diedAt = new Vector3(update.Values[0], update.Values[1], dying.position.z);
            var isPut = lay || IsUnseen(creature);
            var lookedAt = update.Part != ThrownThings.NoPlayer;
            Logger.Info(
                $"[Own creatures] '{place}' died in {player.Username}'s game, its death {update.Sequence} there, and " +
                $"dies here too, where it {(isPut ? "did there" : "is here")}, " +
                $"{Vector2.Distance(dying.position, diedAt):F1} away, with {health.hp} health here" + (lookedAt
                    ? $", its death looking at the player {update.Values[4]:F1}, {update.Values[5]:F1} from it there"
                    : "")
            );
            if (isPut) {
                dying.position = diedAt;
                dying.rotation = Quaternion.Euler(0f, 0f, update.Values[3]);
            }

            // Its death looks where that game's looked, at the player whose blow killed it there, where they stood from
            // it as the blow landed, or at the player that it went after (see DeathLookHere), and falls the way it fell
            // there, unless it plays its move through first
            var goOnInMove = HowItGoesInItsMove(creature);
            var scale = dying.localScale;
            scale.x = update.Values[2];
            dying.localScale = scale;
            if (lookedAt) {
                OwnCreatures.SeeTargetAtDeath(
                    creature, dying.position + new Vector3(update.Values[4], update.Values[5], 0f)
                );
            }

            // It has no health here either, as there, where the blow that killed it did not land here: the health that
            // it still had here was taken for health that it has again after a death that it comes back from at the
            // first step of its death, and a blow of this game's player in it told a death of it once more (review of
            // cfaf69f)
            health.hp = 0;

            // One that died there for good, not by a death of its own that its state machines play, dies so here too:
            // the last of the two drillers of the coral, which have such a death, is killed by the controller of
            // their fight, which takes that death off the one struck with no health left and kills it, and the
            // controller here, going into that state at the scene host's word, has no one struck to kill, so that
            // the driller here only took the blow and fought on. One whose state machines played its death there,
            // which marked it dead, plays it here too as it is told (see OnOwnCreatureDie): the boss of the shrine of
            // the bell town, killed here for good at that word, was gone at once, its end and its last strike never
            // played
            if (update.Key == 1 && health.hasSpecialDeath) {
                health.hasSpecialDeath = false;
                Logger.Info($"[Own creatures] '{place}' died for good there, and so here too");
            }

            // A death that its state machines play goes on as fast as it went there, and from as many rolls as the
            // scene host's
            if (update.Key == 0) {
                GoOnAsThere(OwnCreatures.BodyOf(creature), update, 7);
                if (update.Amounts.Count > 1) {
                    SharedDice.NameOwn(creature);
                    SharedDice.SetRollCounts(creature, update.Amounts.GetRange(1, update.Amounts.Count - 1));
                }

                if (update.Amounts[0] > 0) {
                    _dyingOfBlow = (player.Id, (uint) update.Amounts[0]);
                }
            }

            // Its corpse flies off the way the blow there had it fly, and as far
            _dyingAsTold = true;
            try {
                health.Die(
                    update.Values.Count > DeathWayValue ? update.Values[DeathWayValue] : null, AttackTypes.Generic,
                    NailElements.None, null, true, lay ? 1f : update.Values[6], false, lay
                );
            } finally {
                _dyingAsTold = false;
                _dyingOfBlow = null;
            }

            goOnInMove();
            return;
        }

        // How the try of the player of that game went at a moment of the fight where each player has their own, of
        // which one success is everyone's (see CoopSave.OwnTries)
        if (update.PartCount == OwnTryPart) {
            TakeTry(player, creature, update);
            return;
        }

        // Where its walk is in the scene host's game as it comes to see a player or no longer does, or turns to face
        // one, which is no step of a state machine (see CoopSave.OwnWalks)
        if (update.PartCount == OwnWalkPart) {
            TakeOwnWalk(player, creature, update);
            return;
        }

        // A step into a move that a thing of the scene host's player set off there tells what the checks of what the
        // player has on in it found there (see CoopSave.OwnToolChecks)
        if (update.PartCount is 0 or OwnStruckPart or OwnHostStruckPart) {
            NoteToolChecks(creature, update, update.StateName, 0);
        }

        // One that comes while steps of the scene host's before it wait for the creature here to play its move through
        // waits behind them, as it came, whatever takes it then: a step, what a step did there, a hurt of a player, a
        // catch, a strike back or a pick (see KeepsForAfterMove; review of 06e0bad: a hurt that came was looked at in
        // the move before here, and let go of), and whichever state machine of the creature or of a part of it it is
        // of, as one of them tells another what to do there, in the order that they took their steps. The silk boss,
        // still turning here in the state machine of its moves, which kept the step there into its next attack for
        // after the turn, took the step there of the state machine of its attacks into its cast of the web at once,
        // which the other had told it there as it went into that attack: the turn here then ended into its rest, whose
        // look took the place of the cast, and the boss waited in its lift for a moment of the cast that never came,
        // until it was set on 10 s later (the user's log of 11-23, 20:07:35.097 to 20:07:45.433; the user). Not one for
        // a state machine that waits for the answer to a blow of this game's player, which is looked at as it comes
        // against what the blow set off here (see AwaitsLocalBlow): the word that the scene host's game is through with
        // the blow, which goes at once, went past the steps there from before the blow, which waited behind the move,
        // and these were then taken over what the blow set off here, and its answer played that again from its start
        // (review of 1397e10). Nor the word that another player struck it free of the local player, which is of the
        // move that it plays here (see CoopSave.OwnStruckFree). The word that its health came to none waits for no
        // move, but behind a blow of another player that waits here, which may have been the one that took the last of
        // it, as does everything that that game told after such a blow (see CoopSave.OwnBlows)
        if (!_takingStepsAfterMove && update.PartCount is not (OwnStrikeDonePart or OwnStruckFreePart) &&
            LineOf(creature) is { } waitsIn && (update.PartCount == OwnEmptiedPart
                ? WaitsBehindBlow(waitsIn, player, update.Order)
                : WaitsBehind(waitsIn, player, update.Order)) &&
            (MachineKeys.FindOn(creature, update.FsmName) is not { } its || !AwaitsLocalBlow(its.Fsm))) {
            var at = PlaceInLine(waitsIn, player, update);
            waitsIn.Steps.Insert(at, (player, update));
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{update.FsmName}' in " +
                $"{player.Username}'s game (part {update.PartCount}), which waits behind {at} word(s) of that game " +
                (waitsIn.MoveThrough is var (waiting, _)
                    ? $"until its move in '{waiting.Name}' is through here"
                    : "for a blow of another player that waits here")
            );
            return;
        }

        // A part of its own caught the player of that game, which plays the catch by itself
        if (update.PartCount == OwnCatchPart) {
            TakeWhatStepDid(update, () => TakeOwnCatch(player, creature, update));
            return;
        }

        // It struck back at a blow of the player of that game that it blocked there, which that game plays by itself
        if (update.PartCount == OwnStrikeBackPart) {
            TakeWhatStepDid(update, () => TakeOwnStrikeBack(player, creature, update));
            return;
        }

        // It hurt a player there, which it plays here too, where it is (see CoopSave.OwnHits)
        if (update.PartCount is OwnHitPart or OwnHostHitPart) {
            TakeWhatStepDid(update, () => TakeOwnHit(player, creature, update));
            return;
        }

        // Something outside it told it to go on there, which it is told here too (see CoopSave.OwnTells)
        if (update.PartCount == OwnTellPart) {
            TakeOwnTell(player, creature, update);
            return;
        }

        // It went on in a move that the game of the player it acts on leads (see CoopSave.OwnLedMoves)
        if (update.PartCount == OwnLedStepPart) {
            TakeLedStep(player, creature, update);
            return;
        }

        // The player of that game struck it free of the player it holds: their game lets them go (see
        // CoopSave.OwnStruckFree)
        if (update.PartCount == OwnStruckFreePart) {
            TakeStruckFree(player, creature, update);
            return;
        }

        // It told a part of the room there that it picked by where a player is, which it tells here too
        if (update.PartCount == OwnPickPart) {
            TakeWhatStepDid(update, () => TakeOwnPick(player, creature, update));
            return;
        }

        // Its health came to none there, after which the next blow, of any player, plays here as the game has it
        if (update.PartCount == OwnEmptiedPart && hasHealth) {
            TakeOwnEmptied(player, health);
            return;
        }

        // That game is through with a blow of a player on it, whatever the blow set off there
        if (update.PartCount == OwnStrikeDonePart) {
            TakeStrikeDone(player, update);
            return;
        }

        // A step of the scene host's in or before the end of a talk, before the fight here, which the creature here
        // goes through by itself as this game's player talks to it, but for one to where it waits to be talked to,
        // which it goes to as well when it is neither there nor in a talk here, or one while this game plays a leap at
        // its own player or a talk by itself (see CoopSave.OwnTalks, CoopSave.OwnCatches) One with no state machine of
        // that name here: two words of the user's game found none as the partner came into a room, between those of its
        // stick insects, and threw (the partner's log of 11-29, 14:26:35.681)
        if (MachineOfStep(creature, update) is not { } stepMachine) {
            Logger.Info(
                $"[Own creatures] {player.Username}'s game told of '{update.StateName}' of '{update.FsmName}' of " +
                $"'{place}' (part {update.PartCount}), which has no state machine of that name here"
            );
            return;
        }

        var fsm = stepMachine.Fsm;

        // One that each game runs by itself here from the end of a boss on goes as this game's player plays it, and a
        // step of the scene host's, whose end began later there, is of that game's player (see
        // OwnCreatures.BeginsEachGamePart)
        if (OwnCreatures.RunsInEachGame(fsm.FsmComponent)) {
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                "game, which each game runs by itself for its own player here"
            );
            return;
        }

        // The answer of the scene host's game to a blow of this game's player that set it off on a way of its own here:
        // what that game takes from then on comes after the blow there (see AwaitsLocalBlow), whatever takes this one
        // (review of 45dad32: one that came in a leap was kept for its end, and the wait went on). One to an earlier
        // blow comes from before this one there, and is let go of as such, or found among the steps that it took here
        // (review of f2a55f9: the answer to the first of two blows let go of the wait for the second, and the steps of
        // that game from before the second played over what it set off here)
        var answersOwnBlowOtherwise = false;
        var isAtOwnBlow = update.PartCount == OwnStruckPart && IsLocalPlayersBlow(player, update);
        if (isAtOwnBlow && _awaitedBlows.TryGetValue(fsm, out var awaited) && awaited.Strike == update.Sequence) {
            _awaitedBlows.Remove(fsm);
            _stepsBeforeBlow.Remove(fsm);
            answersOwnBlowOtherwise = !HasOwnStep(fsm, update);
        }

        // What a move that this game leads let out goes with it here to the end of its own move (see GoesWithLedMove),
        // which the scene host's game takes from this one: a step of it there answers the one that it took here, and
        // takes it nowhere
        if (_letOut.ContainsKey(fsm)) {
            var answered = TakeOwnStep(fsm, update, out _) != null;
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                "game, as what a move that this game leads let out, " +
                (answered ? "as it did here" : $"and goes on from '{fsm.ActiveStateName}' here")
            );
            return;
        }

        var toTalk = GoesToTalkAsThere(player, fsm, update);
        if (!toTalk && (LetsGoOfSceneHostsTalk(player, fsm, update) || WaitsForOwnMove(player, fsm, update))) {
            return;
        }

        // One out of a state that it went on from by itself another way here, as nothing came of that game (see
        // CoopSave.OwnAlone), is none of the steps that it took since, and takes it out of those at once
        var wentOtherwise = WentOtherwiseAlone(fsm, update);

        // One more round of a search that it is through here, as it went on by itself, is none of them either, and
        // leaves them as they are: what comes after the search is found among them
        if (SearchedOnThere(fsm, update)) {
            Logger.Info(
                $"[Own creatures] '{place}' went round to '{update.StateName}' of '{fsm.Name}' once more in " +
                $"{player.Username}'s game, in a search that it is through here by itself, and goes on from " +
                $"'{fsm.ActiveStateName}'"
            );
            return;
        }

        // One into a state that the creature here is past for good, like its coming out, which a game that called its
        // wave out a moment sooner has it through already, is let go of, and the creature goes on from where it is (the
        // user, 12-01: the ones of the last two waves came out twice, one of them put 13.0 back to where it came in, as
        // the steps here that would have answered the scene host's had gone out of its last ones, at the blows of this
        // game's player)
        if (!toTalk && !wentOtherwise && update.PartCount != OwnToldPart && IsPast(fsm, update)) {
            TakeWhomItGoesAfter(player, creature, update);
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                $"game, which it is past here, in '{fsm.ActiveStateName}', where it goes on"
            );
            return;
        }

        // A step of the answer of the scene host's game to a blow of this game's player that the creature did not take
        // here is let go of while the answer has yet to come to one that the blow set off here, among which its next
        // steps are found, and the wait for the answer goes on. The one here had held still at the blow before a step
        // that waits for that game's, which there it went through, and the same blow took both on from there. Taken,
        // that step put it back before what the blow had set off here, and what came after it was found to be played
        // already: the great gull of the tavern, which the partner's blow had stunned to fly off, was put back into its
        // fight in her game, which ran it from then on for both, and as its stun had put it out of reach, no needle
        // reached it any more (both logs of 12-22, 22:47:42.404; the user). Where the answer never comes to it, the
        // last one let go of is taken (see TakeStepLetGo)
        var strikeThere = (uint) update.Sequence;
        if (isAtOwnBlow && !HasOwnStep(fsm, update) && FirstOwnStepAt(fsm, strikeThere) is { } yetToCome) {
            if (!_awaitedBlows.ContainsKey(fsm)) {
                _awaitedBlows[fsm] = (Time.unscaledTime + LocalBlowAnswerWait, strikeThere, yetToCome.State);
            }

            _stepsBeforeBlow[fsm] = (player, update);
            TakeWhomItGoesAfter(player, creature, update);
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                $"game at the blow of this game's player on its way to '{yetToCome.State}', which the blow took it " +
                $"to here already, and goes on from '{fsm.ActiveStateName}'"
            );
            return;
        }

        // One that the scene host's game took before it had a blow of this game's player that set it off on a way of
        // its own here is let go of (see AwaitsLocalBlow), and leaves the steps that it took here as they are, among
        // which the answer finds the one that the blow set off, as the blow turns the creature there into that way as
        // well. One into a state from which no blow turns it into that way is its way there, which the blow, coming
        // later, leaves as it is: it is taken at once, and the wait ends, as what the blow set off here was behind the
        // scene host's creature (the user, 11-22). The map seller that the user struck in her stun at 16:42:26.849,
        // woken there by the partner's blow, lay in it here until 27.846, as her waking came at 27.038 and her next
        // move after it, which struck the partner there at 27.268 (the user's log and the partner's of 11-22)
        if (update.PartCount != OwnToldPart && AwaitsLocalBlow(fsm) && !HasOwnStep(fsm, update)) {
            var (_, strike, into) = _awaitedBlows[fsm];
            if (CanTurnInto(fsm, update.StateName, into) || WasTurnedFromAnywhere(fsm, strike)) {
                _stepsBeforeBlow[fsm] = (player, update);
                Logger.Info(
                    $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                    "game before that game had the blow of this game's player that set it off on a way of its own " +
                    "here, which it goes on with"
                );
                return;
            }

            _awaitedBlows.Remove(fsm);
            _stepsBeforeBlow.Remove(fsm);
            ForgetOwnWay(fsm, strike);
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                $"game before that game had the blow of this game's player that set it off into '{into}' here, " +
                "into which no blow turns it from there, and takes the step"
            );
        }

        // The answer of the scene host's game to a blow of this game's player that set it off on a way of its own here
        // (see above), into a state that the blow did not take it into here, as it was in another state there as the
        // blow came: the creature played its own answer here already, which the next steps of the answer there find
        // among the steps that it took here, and this one is let go of. Walked to, it took the creature back out of the
        // way that the blow set off here: a called gull that the partner's blow had sent back to wait for its call,
        // which the scene host's answer took through 'Dmg Response' on its way there, was called in again for it, and
        // flew in her game alone for 25 s, as the steps that came after it there were found among those that it took
        // here (the partner's log of 12-20, 20:56:35.762; the user)
        if (answersOwnBlowOtherwise) {
            TakeWhomItGoesAfter(player, creature, update);
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                "game at the blow of this game's player, which it answered here already another way, and goes on " +
                $"from '{fsm.ActiveStateName}'"
            );
            return;
        }

        var transform = OwnCreatures.BodyOf(creature);
        var there = new Vector3(update.Values[0], update.Values[1], transform.position.z);
        var newest = false;
        var found = wentOtherwise ? null : TakeOwnStep(fsm, update, out newest);

        // A member who has just come in has one that the state moves by a tween or an ease go into it once more, also
        // where theirs took that step here already, a while after the one there (see staysInIt below)
        if (update.PartCount == OwnToldPart && update.Values[OwnFromStartValue] > 0f) {
            found = null;
        }

        // The first step of the game that it was handed to that it did not take here already is the start that it waits
        // for (see WaitsForStart): it goes on behind that game from there, by itself where it did before
        if (found == null) {
            _awaitsStart.Remove(fsm);
        }

        // One that it did not take here already, and that came after a step there of another state machine of the
        // creature, or of a part of it, that that one has not got to here yet, as it is on its way there or plays a
        // move here by itself meanwhile, waits behind that one unlooked at, and so does every one that comes after it,
        // as they came: it is looked at once nothing before it is held here any more, when what the steps before it
        // tell it is told (see WaitsInLine)
        if (found == null && WaitsInLine(player, creature, fsm, update)) {
            return;
        }

        // One that it gets to here by itself is kept until it gets there (see below). The steps of the scene host's
        // before this one that it was to get to by itself, and has not, are taken first, as they came, before this one
        // tells whom it goes after and that its fight is on, and one that it played here already is past them (see
        // TakeKeptSteps; review of a0d1558: whom the last kept step went after stood, and the first step into the
        // fight, kept, ran the talk on the way), but while it is still on its way to them, as it plays its move
        // through, which this one waits for (see KeepsForAfterMove). Not in a move that another player's game leads,
        // where it goes on by the scene host's steps only (see HoldsInLedMove). Nor one that a blow there cut short the
        // state for that it is in here too (see CutShortThere), nor one that a touch of a player took it into there,
        // which no player of another game makes here (see PlayerTouchKey). One that a thing touched it into there, like
        // the ground it fell on, it gets to by itself as it touches the thing here too (see ThingTouchKey), and one
        // that another creature told it to take there, as that one tells it here too (see ToldKey)
        var touch = update is { PartCount: 0, Key: not ToldKey } ? update.Key : 0UL;
        var keeps = found == null && !wentOtherwise && update.PartCount != OwnToldPart && !_takingKeptSteps &&
                    !_settingOntoLatest && !_ledMoves.ContainsKey(fsm) && !CutShortThere(fsm, update) &&
                    touch != PlayerTouchKey && ReachesByItself(fsm, update.StateName, update);

        // A thing that flies by itself, which a touch there took into a state that nothing takes it to here any more,
        // touched something else here already: the step is let go of, with the steps of the scene host's that it kept
        // to get to by itself, which it gets to no more either (the user, 12-08; see IsFlyingThing). One that can still
        // get there, by its own way or another, takes it as before
        if (found == null && !keeps && touch != 0 && IsFlyingThing(creature) &&
            !GetsTo(fsm, fsm.ActiveState, update.StateName)) {
            _keptOwnSteps.Remove(fsm);
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                $"game as {(touch == PlayerTouchKey ? "a player" : "a thing")} touched it, which nothing takes it to " +
                $"from '{fsm.ActiveStateName}' here any more, and goes on from here"
            );
            return;
        }

        if (found != null && !_takingKeptSteps) {
            // Past those before it that still wait in line as well, and what was let go of before it
            _keptOwnSteps.Remove(fsm);
            _stepsBeforeBlow.Remove(fsm);
            if (LineOf(creature) is { } itsLine) {
                LetGoOfInLine(OwnCreatures.Owning(creature)!, itsLine, LinedUpBefore(itsLine, player, update));
            }
        } else if (found == null && !keeps) {
            if (!wentOtherwise && KeepsForAfterMove(player, fsm, update)) {
                return;
            }

            TakeKeptStepsBefore(fsm, player, update);
            TakeLinedUpBefore(creature, fsm, player, update);
            LetGoOfStepsAlone(fsm);
        }

        // The step is taken, or was played here already, and the fight of the creature is on here, but for one to
        // where it waits to be talked to: a way into it from the talk here runs none of the talk, and nothing of a talk
        // is looked at for it after (see CoopSave.OwnTalks)
        var intoFight = !keeps && !toTalk && BeforeFight(fsm);
        if (!keeps && !toTalk) {
            _fightsOn[fsm] = player.Id;
        }

        // At a blow that it answered here too, each game turned it to the player of the blow, and back by itself where
        // the blow took it nowhere (see GamePatcher.AnswerWound): the count of a boss's blows, which goes up and back
        // to where it was at each, told this game to have it go after the player of the last one, and for the 0.27 s
        // until the next word it went on after them here, leapt at them, and came down 6.5 from where it leapt to in
        // the game that ran it (two test games, 2027-01-01)
        if (found is not { OwnWay: true } || update.PartCount is not (OwnHostStruckPart or OwnStruckPart)) {
            TakeWhomItGoesAfter(player, creature, update);
        }

        // The health that it has there, for a member who has just come in
        if (update.Values.Count > OwnHealthValue && hasHealth) {
            OwnLosses.PutBack(health, (int) update.Values[OwnHealthValue]);

            // And the deaths that it came back from there, from which the next is counted here as there: a death of
            // it by the blow of this game's player was told by a number that the scene host's game played already
            if (update.Sequence > 0) {
                Logger.Info(
                    $"[Own creatures] '{place}' died {update.Sequence} time(s) in {player.Username}'s game before"
                );
                OwnCreatures.SetDeaths(creature, update.Sequence);
            }

            OwnThreads.TookHealth(creature);
        }

        if (found is { } took) {
            if (took is { OwnWay: false, Alone: false } && update.PartCount != OwnToldPart) {
                CompareRound(player, fsm, update, took);
            }

            CompareStruck(player, fsm, update, took.Place);

            // Played here already, from a blow that came here at another moment, or as nothing came of that game (see
            // CoopSave.OwnAlone). What the scene host's game rolled and told on its way there between the blow here and
            // the blow there, this one never does, as the blow stopped it before, and what this one rolled before a
            // blow that came later here, that one never does: it goes on from as many as there, and so do the steps
            // that it took since, so that what comes after rolls the same in every game (the user, 11-17)
            var apart = took.OwnWay || took.Alone ? SharedDice.CountsApart(fsm, update.Amounts, took.Counts) : [];
            if (apart.Count > 0) {
                SharedDice.NameOwn(creature);
                SharedDice.SetRollCounts(creature, SharedDice.AddCounts(SharedDice.RollCounts(creature), apart));
                AddToOwnWays(creature, apart);
            }

            // From a blow, where it is and the way it faces are its own, until it next waits for a step of the scene
            // host's. Not for a member who has just come in: a goomba that a wall holds back walked out of it at once
            // here, as the wall was broken already, and walked up and down up to 17 from where it was in the game of
            // the player who had been there all along (two test games, 2027-01-01)
            if (took.OwnWay && update.PartCount != OwnToldPart) {
                Logger.Info(
                    $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                    $"game, which it played here already, as a blow or a hurt set it off, {apart.Count / 2} kinds " +
                    "of rolls otherwise there"
                );

                // The last that a blow of another player set off here, as there: it goes on from here by the steps of
                // that game again, with what that game's worked with and turned as there (see CoopSave.OwnBlows). Not
                // by a state machine that makes no move of it: the count of a boss's stun turned it back to how it
                // had stood there at the blow, as it had turned to the player here already for its next stab, which
                // went the other way, 7.1 from where it went there (two test games, 12-23)
                if (newest && IsAtOthersBlow(player, update)) {
                    _ownWays.Remove(fsm);
                    TakeFoundAsTold(fsm, update);
                    if (MakesMoves(fsm) && FacesOtherwiseThere(took)) {
                        TurnAsThere();
                    }
                }

                return;
            }

            // Where it stood as it took the step is its own: a creature is put where the scene host's is only as it
            // makes a move, which a step that the others wait for tells, and goes on from there by itself, as fast as
            // there, through its knockbacks, flights and landings (the user, 11-18). A member who has just come in is
            // put where it is there, wherever their own is (review), by where it is here now, as the word tells where
            // it is there now: it took the step before the state moved it. The silk boss, which its sleep puts down
            // below the room, was put as far again down and to the left, 21.4, and rose there as its fight began once
            // that game ran the room (the user's log of 11-22, 20:44:54.061; the user), and a member who came in on it
            // after was put twice as far (42.8, the partner's log, 20:47:06.595)
            var off = there - (update.PartCount == OwnToldPart ? transform.position : took.Place);
            off.z = 0f;
            NoteStood(creature, off.magnitude, took.At);

            // While it is still at the start of the move, which it may have come to through states that do nothing
            var level = _ownSteps[fsm].TrueForAll(later => later.At <= took.At) &&
                        StartsPickedMove(fsm, took.From, update);
            if (update.PartCount == OwnToldPart) {
                // And goes as there: a gull that had turned round a moment before in the scene host's game, and was
                // still slowing down, flew on the new way at its full speed here, 5.2 ahead of it until it turned
                // again (two test games, 12-22)
                Logger.Info(
                    $"[Own creatures] '{place}' is in '{update.StateName}' as in {player.Username}'s game, which " +
                    $"told how it stands there, {off.magnitude:F1} away from where it is there, and is moved by that"
                );
                PutAsThere(fsm, update, OwnCreatures.HangsOn(creature));
            } else if (off.magnitude > OwnCreatureDrift) {
                Logger.Info(
                    $"[Own creatures] '{place}' went to '{update.StateName}' as in {player.Username}'s game, " +
                    $"{off.magnitude:F1} away from where it did there, and " +
                    (level ? "is put level as it starts a move" : "goes on from where it is to its next move")
                );
            }

            if (level) {
                PutAt(creature, transform.position + off);
            }

            // A member who has just come in: its walk goes on where the scene host's walks now, rather than from the
            // fresh start that the room gave it as it came in, which took it to the same step within a few frames
            // (review), and so do its picks at random from what the scene host's kept, where it has none, and so does
            // what it keeps there of all that it did, as at a step that it takes as it comes (see PutAtSceneHostsStep):
            // the creature it fights, if it fights the room's creatures (see CoopSave.OwnFighters), and the point of
            // its round that a flyer makes for, which its own picked anew from the start of the round
            if (newest && update.PartCount == OwnToldPart) {
                _ownWays.Remove(fsm);
                using var reader = new BinaryReader(new MemoryStream(update.Bytes));
                ToldValues.Read(reader);
                SharedDice.PutPastPicks(reader, fsm);
                SharedDice.SetBounces(creature, reader.ReadInt32());
                ReadSwitches(reader);
                GamePatcher.PutWalk(reader, creature, AgeOf(update));
                GoOnInStateAsThere(fsm, update);
            }

            if (newest && update.PartCount != OwnToldPart) {
                TakeFoundAsTold(fsm, update);
            }

            if (took.Alone) {
                Logger.Info(
                    $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
                    $"game, as here by itself while nothing came of that game, {apart.Count / 2} kinds of rolls " +
                    "otherwise there" + (newest ? ", and is as far as there again" : "")
                );
            }

            // Turned to the player as the state started, by itself here a moment before the word of it came, and they
            // were on its other side there: it turns round, and goes the other way with it. A step of the scene host's
            // that it takes as it comes may take it on at once through states that do nothing, before the words of
            // those come, the choice of whom its next move goes after among them: the boss with the whirl, which went
            // after the partner here for that moment, whirled off away from the user, and was 16 from where it was in
            // her game as it caught them (the user's log of 11-29, 21:08:52.617). One that fights the room's creatures
            // turns to the one that it fights, if that is still there in both games
            var foughtThere = FoughtBeside(fsm, update);
            var side = foughtThere?.x ?? update.Values[OwnBesideValue];
            if (newest && update.PartCount != OwnToldPart && update.Part != ThrownThings.NoPlayer &&
                took.Fights == (foughtThere != null) && took.Side * side < 0f && MovesAt(fsm, update) &&
                TurnsToThePlayerOnce(fsm.ActiveState)) {
                TurnTo(creature, fsm.ActiveState, -transform.localScale.x);
                Logger.Info(
                    $"[Own creatures] '{place}' turned in '{update.StateName}' of '{fsm.Name}' to whom it goes after " +
                    $"{took.Side:F1} across from it here, who is {side:F1} across from it in {player.Username}'s " +
                    "game, and turns round"
                );
            } else if (update.PartCount != OwnToldPart &&
                       (newest && (took.Looks || TurnsInRound(fsm, update.StateName)) || level) &&
                       FacesOtherwiseThere(took)) {
                // Facing the way it faced there as it took the step, when that is the step it is at, the step looks at
                // the players (see LooksAtPlayersAt), starts a move that it picked (see StartsPickedMove) or is one of
                // a round that it turns in by itself (see TurnsInRound), it does not crawl turned by itself (see
                // TurnsByItself) and the state has not turned it here since: it faced the player it went after where
                // this game has them, or turned once more than there. A state that turns it as it starts, toward the
                // player it goes after, was turned back to the facing it had before, which the word tells, and turned
                // again at the next step that came (review). The speed that the state gave it the way it faced turns
                // with it: turned alone, a flying pilgrim charged on backwards the way it had set off here, 7.5 to the
                // right, as the partner's charged 7.3 to the left, and died 18.9 from where it died there (the user's
                // log of 12-01, 21:23:25.720). Not for a member who has just come in, whose was put turned as there a
                // moment before: a crawler put at the end of its ground turned round at once, and turned back from that
                // it crawled on backwards, its rays behind it, off its ledge (two test games, 12-24)
                TurnAsThere();
            }

            return;

            // Whether it faced the other way there as it took the step, does not crawl turned by itself, and was not
            // turned here since
            bool FacesOtherwiseThere(OwnStep step) {
                return !TurnsByItself(creature, update) && !Mathf.Approximately(step.Facing, update.Values[2]) &&
                       Mathf.Approximately(transform.localScale.x, step.Facing);
            }

            void TurnAsThere() {
                Logger.Info($"[Own creatures] '{place}' faces the way it does in {player.Username}'s game");
                TurnTo(creature, fsm.ActiveState, update.Values[2]);
            }
        }

        // A step that it gets to by itself from where it is, a moment behind, as fast and as far as there, does not
        // move it there before it does (the user, 11-18): put there as the step came, a stunned knight was put down
        // where the scene host's had landed while it was still in the air here (the user's log, 20:42:05.971, 3.1
        // away). A member who has just come in is put where it is there, wherever their own is. The step is kept until
        // it gets there (see KeepOwnStep)
        if (keeps) {
            KeepOwnStep(fsm, player, update);
            CompareRound(player, fsm, update, null);
            return;
        }

        // At a blow of another player, which set it off another way here, if at all (see CoopSave.OwnBlows): what it
        // took on that way is no step of that game's
        if (IsAtOthersBlow(player, update) && _ownSteps.TryGetValue(fsm, out var taken)) {
            taken.RemoveAll(step => step.OwnWay);
        }

        // One into a state that the creature here is past on its way, as the two games went on from the same state by
        // two of its ways, and the way on from the scene host's leads to where it is here (see PassedOnItsWay), is let
        // go of, and it goes on from where it is. Set back from the end of its stab into the second half of it, where
        // the scene host's went as its stab missed there, while the one here caught the user, the boss with the shield
        // went on with the box of the first half switched on, as the state that switches it off never ran here, and
        // struck the user with it four times, their first death among them (the user's log of 12-06, 21:35:26.577)
        if (PassedOnItsWay(fsm, update)) {
            Logger.Info(
                $"[Own creatures] '{place}' went to '{update.StateName}' of '{fsm.Name}' out of " +
                $"'{update.LeftThere}' in {player.Username}'s game, which it left here by another way, and which goes " +
                $"on by itself to '{fsm.ActiveStateName}', where it is here already, and goes on from here"
            );
            return;
        }

        // Put where the scene host's was as it makes a move, however near; a state machine that makes no move of it
        // leaves it where it is, and so does a step that a blow set off there (see StaysWhereItIs). What a
        // blow set off there plays here as the creature's own, but for the moment that the game stands still, which is
        // the feel of the blow of the player who struck, unless every game stands still for it, as for a parry (see
        // CoopHits.TakesAnothersBlow), and which this game plays when that player is its own: the knight a moment
        // behind here, still on its way to the guard that parried a blow of this game's player there (review)
        _waysThrough.Remove(fsm);

        // A step that it did not get to by itself is a move of its fight (see CoopSave.OwnRounds): not one of a state
        // machine that makes no move of it, which no blow set off there and which leaves it where it is here, like the
        // walk of an automaton, which stops after a count of its steps. What a blow put it apart by it still makes up,
        // unless the step puts it there
        if (_roundsOff.TryGetValue(fsm, out var round) && !round.Struck) {
            _roundsOff.Remove(fsm);
        }

        if (update.PartCount != OwnToldPart && !_settingOntoLatest && !_takingKeptSteps &&
            (MakesMoves(fsm) || update.PartCount is OwnStruckPart or OwnHostStruckPart)) {
            NoteFight(creature);
        }

        var from = fsm.ActiveStateName;

        // What is left of a way of its own here goes on in this frame first, as it would, and then it is put where the
        // scene host's is (see PlayOnInAFrame), but for a member who has just come in
        var playedOn = update.PartCount == OwnToldPart ? [] : PlayOnInAFrame(fsm, update.StateName);

        // A member who has just come in finds it in the state that it is in there already: it stays in it, rather than
        // go out of it and back by a way round. The automatons of the understore, asleep, each went through the push of
        // a blow and back ('Hit Right' of 'Recoil Bounce', which sets it going at 5 to the right), as the partner's
        // game was told for the user, who had come in, and slid 65 to 190 away until their wave called them out (the
        // user's log of 12-01, 22:19:59.402). One that the state moves by a tween or an ease goes into it once more,
        // straight, from where that began there (see TellOwnState): a dragonfly of the clover woods flew on to the
        // point that its own had set out for as the room started, 10.0 from the one there (two test games, 2027-01-01).
        // So does one whose state rolls as it starts, by the rolls of the one there: a crab of the crawl stood for as
        // long as it had rolled here, and was a roll behind from then on, so that the next walk of the one there was
        // none that it had set off on here already, and it took that walk twice, 2.2 apart (two test games, 2027-01-01)
        var inItAlready = update.PartCount == OwnToldPart && fsm.ActiveStateName == update.StateName;
        var staysInIt = inItAlready && !(update.Values[OwnFromStartValue] > 0f) &&
                        !Array.Exists(fsm.ActiveState.Actions, each => each.Enabled && SharedDice.Rolls(each));
        var way = inItAlready ? null : WayInto(fsm, update.StateName);

        // A grab takes it from wherever it is, but for where it lies away, which it comes out of first (see WalkInto)
        if (way != null && LiesSoon(fsm.ActiveState) && IsGrabState(fsm, fsm.GetState(update.StateName)) &&
            !Array.Exists(fsm.ActiveState.Transitions, each => each.EventName == way.Name)) {
            way = null;
        }

        if (way != null) {
            if (!_tellsTaken.TryGetValue(fsm, out var events)) {
                _tellsTaken[fsm] = events = new();
            }

            events[way.Name] = (Time.unscaledTime, true);
        }

        var stays = StaysAtPut(fsm, update);
        var putThere = PutsThere(fsm, update, stays);
        var away = Vector2.Distance(transform.position, there);

        // Drawn to the character of the player who extracts from it, of an extraction that the step goes into
        FollowExtractAsTold(player, fsm, update);
        PutAtSceneHostsStep(fsm, update, stays);
        if (!isAtOwnBlow) {
            CompareStruck(player, fsm, update, transform.position);
        }

        OwnCreatures.SceneHostsStep = (fsm, update.StateName);
        _stepsHost = player.Id;

        // Where it turns to the player that it goes after and how far it has them is the scene host's game's too
        SeeTargetAsTold(fsm, update);
        CoopHits.TakesAnothersBlow = update.PartCount == OwnHostStruckPart ||
                                     update.PartCount == OwnStruckPart && !IsLocalPlayersBlow(player, update);
        _waySkipsTalk = intoFight || toTalk;
        bool gotThere;
        try {
            if (way != null) {
                // It goes on again as the scene host's did as it gets to the step, as on a way through the states
                // between (see WalkInto): a state that finishes into the step does what it does on the way, and a hand
                // of a boss worked out there again where to strike by where this game has the player
                _wayInStep = update;
                fsm.Event(way);
            } else if (staysInIt) {
                // What the states before it switched there, as on a way into it (see CoopSave.OwnSwitches), with what
                // the state here puts back as it ends left as it is (review of 0ee718b)
                LetPutBack(PutSwitches(fsm, _switchesThere, update.StateName), true);
                Logger.Info(
                    $"[Own creatures] '{place}' is in '{update.StateName}' of '{fsm.Name}' as in " +
                    $"{player.Username}'s game, which told how it stands there, and stays in it"
                );
            } else {
                WalkInto(fsm, update);
            }
        } finally {
            gotThere = OwnCreatures.SceneHostsStep == null;
            OwnCreatures.SceneHostsStep = null;
            _wayInStep = null;
            _waySkipsTalk = false;
            CoopHits.TakesAnothersBlow = false;
            OwnCreatures.SeeTargetHere();
        }

        HoldForTheFrame(fsm);
        if (update.PartCount == OwnToldPart) {
            // As there once more, now that the state has started here: what turns it round or sets it going as the
            // state starts did so there a while before the word. The grub of the fields, which sets off on its walk the
            // other way every other time, turned round once more here and walked off the other way, 6.6 apart by the
            // end of that walk, and a skater of the ponds pushed itself off anew, 1.6 too far (two test games,
            // 2027-01-01)
            if (!staysInIt && fsm.ActiveStateName == update.StateName) {
                PutAsThere(fsm, update, stays);
            }

            GoOnInStateAsThere(fsm, update);
        }

        // A creature that came out on the way here may have been given its health anew by it, like a crawler that a boss
        // calls out
        if (hasHealth && update.Values.Count > OwnHealthValue) {
            OwnLosses.PutBack(health, (int) update.Values[OwnHealthValue]);
        }

        // A state between that does its part over a while finishes into the step after this, as the step of the scene
        // host's that it is (see OnOwnCreatureStep). One that it went on into by itself from the step, which it was
        // through with at once, is a step of its own: a bat that found the ground under it as it flapped down flapped
        // up again, and its next flap down was taken for the step once more, so it flapped down as the one there
        // flapped up, and called twice for each time (two test games, 12-23)
        var through = way != null && !gotThere && fsm.ActiveState is { Transitions: [var only] } &&
                      only.EventName == FsmEvent.Finished.Name && only.ToState == update.StateName;
        if (through) {
            _waysThrough[fsm] = update;
        }

        // A member who has just come in: shown or out of sight as it is there, as the states that show it and hide it
        // made it there, which the way here leaves out in the part of its state machine that the step goes round in
        // (see WalkInto). The map seller, whom a member came in on in a spar, stayed out of sight for them until she
        // next came back from a leap (review of 3d2f970)
        if (update.PartCount == OwnToldPart && creature.TryGetComponent<Renderer>(out var look) &&
            look.enabled != (update.Values[OwnShownValue] > 0f)) {
            look.enabled = !look.enabled;
            Logger.Info(
                $"[Own creatures] '{place}' is {(look.enabled ? "shown" : "out of sight")} as in {player.Username}'s " +
                "game, which told how it stands there"
            );
        }

        var how = way != null ? $"by '{way.Name}'" + (through ? $", on its way through '{fsm.ActiveStateName}'" : "")
            : _wayInStates.Count > 0 ? $"through '{string.Join("', '", _wayInStates)}'"
            : "straight";
        var on = playedOn.Count > 0 ? $"on through '{string.Join("', '", playedOn)}' in this frame, then " : "";
        Logger.Info(
            $"[Own creatures] '{place}' goes from '{from}' {on}to '{update.StateName}' {how} as in " +
            $"{player.Username}'s game" +
            (update.PartCount is OwnStruckPart or OwnHostStruckPart ? " at a blow there" : "") + ", where it " +
            $"{(putThere ? "was there" : "is here")}, {away:F1} away" +
            (wentOtherwise ? ", as it went on another way here by itself while nothing came of that game" : "") +
            (KeepsItsPlace(fsm, update) ? ", as its move puts it at a place of its own" : "") +
            BesideAsTold(fsm, update)
        );
    }

    /// <summary>
    /// Has a state machine that a step of another game's has just put into a state go on in it from the next frame on,
    /// as in a state that it gets to by itself, which the game first goes on with a frame later, after the physics of
    /// that one. The step comes before the state machines of the game go on in this frame, and the state would count
    /// the whole time of the frame that is over: after one of 0.3 s, as this game had stood still, that is more than a
    /// boss takes to leap up out of the ground, whose leap ended where it began, in the ground, which it was stuck in
    /// from then on, for 19 s (two test games, 12-23). So does the clip that the state began, which the game goes on
    /// with at the end of this frame, by the whole time of the one that is over: a dash that a clip of 0.1 s ends was
    /// over as it began after a frame of 0.09 s, 3.0 short of where it got to there (two test games, 12-23).
    /// </summary>
    private void HoldForTheFrame(Fsm fsm) {
        if (!fsm.ManualUpdate) {
            fsm.ManualUpdate = true;
            _heldForFrame.Add(fsm);
        }

        foreach (var action in fsm.ActiveState?.Actions ?? []) {
            if ((ClipDoneEvent(action) ?? ClipFrameEvent(action)) != null &&
                ClipOf(action) is { Playing: true, clipTime: 0f } animator) {
                animator.clipTime = -Time.deltaTime * animator.ClipFps;
            }
        }
    }

    /// <summary>
    /// Lets the state machines that this frame's steps held go on again (see <see cref="HoldForTheFrame"/>), once the
    /// state machines of the game went on in this frame.
    /// </summary>
    private void LetGoOfTheFrame() {
        foreach (var fsm in _heldForFrame) {
            fsm.ManualUpdate = false;
        }

        _heldForFrame.Clear();
    }

    /// <summary>
    /// The state machine of a creature that every game runs by itself, or of a part of one, that a step of another
    /// game's is of, by the name by which every game knows it (see MachineKeys), in place of the one of its name that
    /// has the state (ae5d86e): a child of the hunters has two of one name, and the step of one, taken for the
    /// other's, threw (the user's log of 11-29, 20:28:44.516).
    /// </summary>
    private static PlayMakerFSM? MachineOfStep(GameObject creature, CoopSaveUpdate step) {
        return MachineKeys.FindOn(creature, step.FsmName);
    }

    /// <summary>
    /// Whether the blow of another player than the scene host's that set off a step of the scene host's (see
    /// <see cref="OwnStruckPart"/>) was this game's player's.
    /// </summary>
    /// <param name="sceneHost">The scene host, whose step it is.</param>
    /// <param name="update">The step.</param>
    private static bool IsLocalPlayersBlow(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return HeroController.SilentInstance is { } hero &&
               ThrownThings.FigureOf?.Invoke((ushort) update.Key, sceneHost.Id) == hero.gameObject;
    }

    /// <summary>
    /// Has a creature that every game runs by itself, as it starts a step that another game took, look at the player
    /// that it goes after where that game had them (see OwnCreatures.TargetThere): as it makes a move, where they stood
    /// there, so that a move made from a little elsewhere comes at them all the same, or, where it stands on another
    /// side of that place here, as far beside it as there, as its move goes the way that it went there. One whose move
    /// takes it to a place of its own, or that puts something where they are, looks where they stood all the same (see
    /// KeepsItsPlace, PlacesByPlayer). At a blow, a catch, a strike back or what something outside it told it, which
    /// plays where it is or where it was put, beside it, so that it falls the way that it fell there. What it sets off
    /// of the room as it starts the step looks where they stood there (see OwnCreatures.TargetStood). One that fights
    /// the room's creatures looks so at the one that it fights, too (see OwnCreatures.FoughtThere).
    /// </summary>
    /// <param name="fsm">The state machine of the creature that starts the step.</param>
    /// <param name="step">The step.</param>
    private void SeeTargetAsTold(Fsm fsm, CoopSaveUpdate step) {
        if (step.Part == ThrownThings.NoPlayer) {
            return;
        }

        var here = OwnCreatures.BodyOf(fsm.GameObject).position;
        var there = new Vector3(step.Values[0], step.Values[1], here.z);
        var beside = new Vector3(step.Values[OwnBesideValue], step.Values[OwnBesideValue + 1], 0f);
        var moves = step.PartCount == 0 && MovesAt(fsm, step);
        var goesByPlace = moves && (KeepsItsPlace(fsm, step) || PlacesByPlayer(fsm.GetState(step.StateName)));
        OwnCreatures.SeeTargetThere(
            fsm.GameObject, Seen(beside), there + beside, FoughtBeside(fsm, step) is { } fought ? Seen(fought) : null
        );

        Vector3 Seen(Vector3 from) {
            return goesByPlace ? there + from
                : moves ? OwnCreatures.OnTheSideTold(here, there + from, from)
                : here + from;
        }
    }

    /// <summary>
    /// Where a step that another game took says that the player that its creature goes after was beside it, and the
    /// creature that it fights, for the log, or nothing for one that went after no one.
    /// </summary>
    /// <param name="fsm">The state machine of the creature here.</param>
    /// <param name="step">The step.</param>
    private static string BesideAsTold(Fsm fsm, CoopSaveUpdate step) {
        return step.Part == ThrownThings.NoPlayer
            ? ""
            : $", the player it goes after {step.Values[OwnBesideValue]:F1}, " +
              $"{step.Values[OwnBesideValue + 1]:F1} from it there" + (FoughtBeside(fsm, step) is { } fought
                  ? $", what it fights {fought.x:F1}, {fought.y:F1}"
                  : "");
    }

    /// <summary>
    /// What has a creature go on as it goes here now, turned, as fast and falling, once it took the word of its death,
    /// if that death took it out of no move, as no state machine that makes its moves went on by it. The boss that
    /// catches a player at its end hears of its last blow in a state machine of its own, and plays the move that it is
    /// in through first: set going as it had gone a moment before in the game of the player who struck, it fell to the
    /// ground here in the middle of its throw, which it hung in the air for there, 5.5 apart for 0.6 s (two test games,
    /// 2027-01-01).
    /// </summary>
    /// <param name="creature">The creature.</param>
    private Action HowItGoesInItsMove(GameObject creature) {
        var movers = creature.GetComponents<PlayMakerFSM>().Where(machine => MakesMoves(machine.Fsm))
            .Select(machine => (machine.Fsm, In: machine.Fsm.ActiveStateName)).ToList();
        var moves = OwnCreatures.BodyOf(creature);
        var side = moves.localScale;
        var body = moves.GetComponent<Rigidbody2D>();
        var speed = body != null ? body.linearVelocity : Vector2.zero;
        var fall = body != null ? body.gravityScale : 0f;
        return () => {
            if (movers.Count == 0 || movers.Exists(mover => mover.Fsm.ActiveStateName != mover.In)) {
                return;
            }

            moves.localScale = side;
            if (body != null) {
                body.linearVelocity = speed;
                body.gravityScale = fall;
            }

            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' plays its move '{movers[0].In}' of " +
                $"'{movers[0].Fsm.Name}' through here before its death, going as it went here"
            );
        };
    }

    /// <summary>
    /// Has a creature go on as fast as it went in the game of a word of it, and fall as there.
    /// </summary>
    /// <param name="moves">What moves of the creature.</param>
    /// <param name="update">The word.</param>
    /// <param name="at">Where in its values the speed is, with how it falls after it.</param>
    private static void GoOnAsThere(Transform moves, CoopSaveUpdate update, int at) {
        if (moves.TryGetComponent<Rigidbody2D>(out var body)) {
            body.linearVelocity = new Vector2(update.Values[at], update.Values[at + 1]);
            body.gravityScale = update.Values[at + 2];
        }
    }

    /// <summary>
    /// Puts a creature that every game runs by itself where the scene host's was as it took a step, turned the way it
    /// was turned there, going as fast and falling as it fell there, with the rolls and the song that it took the step
    /// with, with what its picks at random kept of their past picks there (see SharedDice.PutPastPicks), with what the
    /// state that its state machine left worked with there, and with its walk where it was there (see
    /// GamePatcher.PutWalk). One that stays where it is (see <see cref="StaysWhereItIs"/>) is neither put there nor
    /// leant as there, but faces as there. A state machine that makes no move of it, like the count of the knight's
    /// stun, takes the step where the creature is here, and so does a step that a blow of another player than the scene
    /// host's set off there (see <see cref="MovesAt"/>), but turned as there, as its move goes the way it faces: the
    /// conductor that a slash of the user's from below set off into its call drew back to the right here and to the
    /// left there, 5.1 apart, as each game had the user on another side of it before (both logs of 11-29,
    /// 20:31:44.168). So does a step of a round that the state machine turns it in (see <see cref="TurnsInRound"/>).
    /// Not one that walks by itself, which goes on the way it walks. A thing that flies by itself is put where it was
    /// there at a touch of a player, which it goes off at there (see IsFlyingThing), and one that goes from point to
    /// point as it is set onto the latest step of that game (see <see cref="GoesFromPointToPoint"/>).
    /// </summary>
    /// <param name="fsm">The state machine that takes the step.</param>
    /// <param name="update">The step.</param>
    /// <param name="stays">Whether the creature stays where it is.</param>
    private void PutAtSceneHostsStep(Fsm fsm, CoopSaveUpdate update, bool stays) {
        GoOnFromCheck(fsm);
        var creature = fsm.GameObject;
        var transform = OwnCreatures.BodyOf(creature);
        using var reader = new BinaryReader(new MemoryStream(update.Bytes));
        var worked = ToldValues.Read(reader);
        SharedDice.PutPastPicks(reader, fsm);
        SharedDice.NameOwn(creature);
        SharedDice.SetBounces(creature, reader.ReadInt32());
        _switchesThere = ReadSwitches(reader);
        if (MovesAt(fsm, update)) {
            // The walk first: the game's own steps of it turn the creature and set it going, which the rest then puts
            // as it was there
            GamePatcher.PutWalk(reader, creature, update.PartCount == OwnToldPart ? AgeOf(update) : null);
            if (TurnsByItself(creature, update)) {
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' crawls on here, turned otherwise than the " +
                    "scene host's, and turns where its ground ends by itself"
                );
            } else {
                PutAsThere(fsm, update, stays);
            }
        } else {
            if (MakesMoves(fsm) && !creature.TryGetComponent<Walker>(out _) &&
                !creature.TryGetComponent<WalkerV2>(out _) && !TurnsByItself(creature, update) ||
                TurnsInRound(fsm, update.StateName)) {
                var scale = transform.localScale;
                NoteTurnAsThere(creature, fsm, update, scale.x);
                scale.x = update.Values[2];
                transform.localScale = scale;
                ClimbOnFromPut(creature);
            }

            // A thing that flies by itself, which a player touched there, goes off where it was there (see
            // IsFlyingThing), and one that goes from point to point goes on from the point where that one was
            if (PutsThere(fsm, update, stays)) {
                PutAt(creature, new Vector2(update.Values[0], update.Values[1]));
            }
        }

        // The rolls and tells of its own state machine alone, the rest of the creature's going on from here as the
        // steps of their own state machines set them, but for a member who has just come in, whose creature takes all
        // that no other word sets too (the user, 12-09)
        if (update.PartCount == OwnToldPart) {
            SharedDice.SetRollCountsAtJoin(creature, fsm, update.Amounts);
        } else {
            SharedDice.SetRollCountsOf(creature, fsm, update.Amounts);
        }

        SharedDice.SetSong(creature, (int) update.Values[4]);
        if (update.PartCount == OwnToldPart) {
            worked.ApplyAtJoin(fsm);
        } else {
            worked.ApplyTo(fsm);
        }
    }

    /// <summary>
    /// Puts a creature that every game runs by itself where it was in the game of a step of it, unless it stays where
    /// it is, turned, going and falling as there.
    /// </summary>
    private void PutAsThere(Fsm fsm, CoopSaveUpdate update, bool stays) {
        var creature = fsm.GameObject;
        var transform = OwnCreatures.BodyOf(creature);
        if (!stays) {
            PutAt(creature, new Vector2(update.Values[0], update.Values[1]));
            transform.rotation = Quaternion.Euler(0f, 0f, update.Values[3]);
        }

        var scale = transform.localScale;
        NoteTurnAsThere(creature, fsm, update, scale.x);
        scale.x = update.Values[2];
        transform.localScale = scale;

        // Its fall too, which a state that the way here left out may have switched off: the knight's choice of a slash
        // of wind in the air did, and the jump that it was then set into never came down (the partner's log of 11-19,
        // 20:39:34.777)
        GoOnAsThere(transform, update, OwnSpeedValue);
        ClimbOnFromPut(creature);
        if (update.PartCount == OwnToldPart) {
            CrawlOnFromPut(creature);
        }
    }

    /// <summary>
    /// The fields of the facing check of the game that it fills as its state starts: the transform of the one whom it
    /// watches, and the creature whose facing it checks.
    /// </summary>
    private static readonly FieldInfo? FacingWatched = typeof(HutongGames.PlayMaker.Actions.CheckFacingTarget)
            .GetField("targetTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
        FacingCreature = typeof(HutongGames.PlayMaker.Actions.CheckFacingTarget)
            .GetField("self", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    /// <summary>
    /// What the facing checks of a state see, for the log: whom each watches, which it took as the state started, where
    /// they are and where the creature is, and which way it faces; empty for a state with none. The user's game would
    /// have let the shield of the boss of the tenth fight down and waited 6.5 s for the scene host's, where it stood
    /// up, and nothing in the log said whom it watched or where (the user's log of 12-06, 21:36:52.957; the user,
    /// 12-07).
    /// </summary>
    private static string FacingChecksOf(FsmState? state) {
        if (state == null) {
            return "";
        }

        var seen = "";
        foreach (var action in state.Actions) {
            if (action is not HutongGames.PlayMaker.Actions.CheckFacingTarget { Enabled: true } check ||
                FacingCreature?.GetValue(check) is not GameObject creature || creature == null) {
                continue;
            }

            var scale = creature.transform.lossyScale.x;
            var right = check.spriteFacesRight ? scale >= 0f : scale < 0f;
            seen += FacingWatched?.GetValue(check) is Transform watched && watched != null
                ? $"; its facing check watches '{watched.name}' at x {watched.position.x:F1}"
                : "; its facing check watches nothing";
            seen += $" from x {creature.transform.position.x:F1}, turned {(right ? "right" : "left")}";
        }

        return seen;
    }

    /// <summary>
    /// Says where a step of the scene host's that a creature takes as it comes turns it round, as it is turned as the
    /// scene host's was there (see <see cref="PutAtSceneHostsStep"/>), the one turn of a creature by the mod that said
    /// nothing. The shield of the boss of the tenth fight went down in the user's game while both players stood on the
    /// side that the boss faced there, so it had turned the other way, and nothing in the log said what turned it (the
    /// user's log of 12-06, 21:36:52.957; the user, 12-07).
    /// </summary>
    private static void NoteTurnAsThere(GameObject creature, Fsm fsm, CoopSaveUpdate update, float facing) {
        if (Mathf.Sign(facing) == Mathf.Sign(update.Values[2])) {
            return;
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' turns round for '{update.StateName}' of " +
            $"'{fsm.Name}', as the scene host's was turned there"
        );
    }

    /// <summary>
    /// Whether a step of a creature that every game runs by itself looks at the players, which alone turns the creature
    /// the way the scene host's faced as it took the step (the user, 12-08): its state has a look at them (see
    /// <see cref="HasLookAtPlayers"/>), or the state that it came from had, like the wind-up of the flying pilgrim that
    /// turns it to the player before the charge, which goes the way it faces. The way it faces at any other step is its
    /// own: a small crawler, a little further along its walk here, had turned round at the end of its ground before it
    /// set off on its next walk, which the scene host's did a moment later; that walk's step turned it back, it walked
    /// on backwards, set off the other way on the walk after, and was up to 11.9 from the scene host's within 20 s,
    /// never put back, as it makes no move (the partner's log of 12-06, 21:01:57.750).
    /// </summary>
    private bool LooksAtPlayersAt(FsmState? from, FsmState to) {
        return HasLookAtPlayers(to) || from != null && HasLookAtPlayers(from);
    }

    /// <summary>
    /// Whether a state turns its creature to the player that it goes after as it starts, and not all along.
    /// </summary>
    private static bool TurnsToThePlayerOnce(FsmState state) {
        return Array.Exists(
            state.Actions,
            action => action.Enabled && action.GetType().Name.StartsWith("Face", StringComparison.Ordinal) &&
                      GamePatcher.LooksOnce(action) && GivenAPlayer(action)
        );
    }

    /// <summary>
    /// Turns a creature to a facing (its scale across), and if that turns it round, the speed with it that a state of
    /// it gave it the way it faced, if the state did.
    /// </summary>
    private static void TurnTo(GameObject creature, FsmState state, float facing) {
        var transform = OwnCreatures.BodyOf(creature);
        var scale = transform.localScale;
        var turnsRound = Mathf.Sign(scale.x) != Mathf.Sign(facing);
        scale.x = facing;
        transform.localScale = scale;
        if (turnsRound && Array.Exists(
                state.Actions,
                action => action is HutongGames.PlayMaker.Actions.SetVelocityByScale { Enabled: true }
            ) && transform.TryGetComponent<Rigidbody2D>(out var body)) {
            body.linearVelocity = new Vector2(-body.linearVelocity.x, body.linearVelocity.y);
        }
    }

    /// <summary>
    /// Whether a crawler flips over as its turn starts, rather than at the end of it.
    /// </summary>
    private static readonly FieldInfo? CrawlerFlipsFirst = typeof(Crawler).GetField("flipBeforeTurn", InstanceFlags);

    /// <summary>
    /// Which way a creature faces (its scale across), as a member who has just come in is told: one that crawls (see
    /// Crawler) and is in a turn that flips it over at its end alone, as it will then, which way theirs crawls on.
    /// </summary>
    private static float FacingToTell(GameObject creature) {
        var facing = OwnCreatures.BodyOf(creature).localScale.x;
        return creature.TryGetComponent<Crawler>(out var crawler) && crawler.IsTurning &&
               CrawlerFlipsFirst?.GetValue(crawler) is false
            ? -facing
            : facing;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself crawls here (see Crawler) turned otherwise than the scene
    /// host's was as it took a step, or turns now: a crawler turns where its ground ends and goes round its corners by
    /// itself, as the game has it, which it does here a moment before or after the scene host's. Turned as that one
    /// was, which had turned at the top of its wall there, it went on the way that it had set off, up the wall
    /// backwards, its rays looking down the wall behind it, past the top and into the air, and was put back 3.4 at its
    /// next step (the little blade spider, the user's log of 11-29, 14:43:33.569; the user). Not that of a member who
    /// has just come in, which sets off anew from where it is put (see <see cref="CrawlOnFromPut"/>).
    /// </summary>
    private static bool TurnsByItself(GameObject creature, CoopSaveUpdate update) {
        if (update.PartCount == OwnToldPart || !creature.TryGetComponent<Crawler>(out var crawler)) {
            return false;
        }

        var transform = creature.transform;
        return crawler.IsTurning || crawler.IsCrawling &&
            (Mathf.Sign(transform.localScale.x) != Mathf.Sign(update.Values[2]) ||
             Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.z, update.Values[3])) > 1f);
    }

    /// <summary>
    /// Has a creature that climbs round its ground (Climber) set off anew from where a step put it, the way the game
    /// stops and starts its climb (StopClimber, StartClimber): which way round it goes and where it heads it takes from
    /// how the put turned it, as it starts (Climber.Setup), and a turn at a corner that it was in ends. Put as the
    /// scene host's was while it kept its own way round, a tar slug went round its block the other way, and at the next
    /// corner took the turn of an inner corner, whose clip says nothing at its end, which that turn waits for: it never
    /// ended, and the slug slid on straight past the end of its block into the air, put back every 1.6 s (the user's
    /// log of 12-05, 21:24:45 to 21:25:44; the user, 12-06).
    /// </summary>
    private static void ClimbOnFromPut(GameObject creature) {
        if (!creature.TryGetComponent<Climber>(out var climber) || !climber.isActiveAndEnabled) {
            return;
        }

        if (climber.IsTurning) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' leaves the turn that it was in at the put, and " +
                "climbs on from where it was put"
            );
        }

        climber.enabled = false;
        climber.enabled = true;
    }

    /// <summary>
    /// Has a creature that crawls along its ground (Crawler) set off anew from where a member who has just come in finds
    /// it, the way the game stops and starts its crawl (StopCrawler, StartCrawler): which way it goes it takes from how
    /// it is turned as it starts (Crawler.UpdateCrawlerType). Left on the way it had set off here by itself, it was up
    /// to 13.2 from the one of the game in the room, and one that waits for a player before it sets off stood still for
    /// that member for good (see SwitchKind.Crawls; two test games, 12-23).
    /// </summary>
    private static void CrawlOnFromPut(GameObject creature) {
        if (creature.TryGetComponent<Crawler>(out var crawler) && crawler.IsCrawling) {
            crawler.StopCrawling();
            crawler.StartCrawling(scheduleTurn: false);
        }
    }

    /// <summary>
    /// Takes a state machine into a step of the scene host's creature that no way out of its state leads to, the way
    /// the game goes there: through the states between, each of which does what it does as it is entered and is left by
    /// the way that leads on, so that what they do on the way is done here too. A boss that a member found in the
    /// room's hiding place as they came in was set straight into its move, and the states that show it in the room, on
    /// its way into the fight in the scene host's game, never ran here (the user, 11-15). Of the part of the state
    /// machine that the step goes round in, the first state that it would go to is the step itself, and where no way
    /// leads on it is set to the step.
    ///
    /// Where a creature lies away until it is told on (see <see cref="LiesUntilTold"/>), a round of it ends and the next
    /// one begins: from there, and from where it goes on to lie by itself, it goes through the states of its next round
    /// that lead to the step, as they bring it out. A bug of the maggot water that a member who came in found in its
    /// pool, set straight into its fall as the round goes by way of the pool, hung in the air there, out of touch
    /// (review of 2b56b7d). Into a catch, which takes it from wherever it is, it comes out first as well.
    ///
    /// A creature that has not got up yet (see <see cref="WayUp"/>) gets up as the game has it, in this frame (the
    /// user, 12-03): the part that the step goes round in is taken without the state that it rests in, so that it goes
    /// through the rest, where what the rest does as it is entered may get it up, but for its looks at where the
    /// players are, and on through the states that get it up, every one doing what it does as it is entered, with no
    /// sound and no shake (see <see cref="EnterQuietOnTheWay"/>), into the step where they come into that part, never
    /// through a move before it. That it gets up is the scene host's, and the way that it gets up by is never by where
    /// this game has the players: by its range here, a great reed that a boss calls in with a target of its own would
    /// have woken and roared, where the scene host's got up by its target (review of 8217605). Where a state of its
    /// start or its rest does not send it on here by itself, it goes by the shortest way to the step of those that the
    /// state does not take by what it finds itself (see <see cref="GetsUpBy"/>), by its wake rather than by the target
    /// that such a reed is given, or a mark of the save of a later round. Set straight from its rest into the step,
    /// such a reed kept the box that it rests on, which getting up takes away, and its stomps slid along the floor
    /// instead of landing, put back by up to 38.4 (the user's log of 12-01, 21:25:47.026).
    /// </summary>
    private void WalkInto(Fsm fsm, CoopSaveUpdate update) {
        var step = update.StateName;
        var lies = LiesSoon(fsm.ActiveState);
        var up = lies ? null : WayUp(fsm, step);
        _wayInLoop = up?.Loop ?? LoopOf(fsm, step, false);
        if (up == null && (lies || !_wayInLoop.Contains(fsm.ActiveStateName))) {
            _wayInLoop = LoopOf(fsm, step, true);
        }

        var comesOut = lies && CatchStateOf(fsm, fsm.GetState(step)) != null;
        _wayInStep = update;
        _wayInFrom = fsm.ActiveStateName;
        _wayInStates.Clear();
        _gettingUpFrom = up?.Rest;
        var place = OwnCreatures.PlaceOf(fsm.GameObject);
        if (up is { Rest: var rest }) {
            Logger.Info(
                $"[Own creatures] '{place}' has not got up in '{fsm.Name}' here, and gets up from '{rest.Name}' as " +
                $"the game has it, with no sound and no shake, into '{step}'"
            );
        }

        try {
            for (var i = 0; i < MaxWayInSteps && OwnCreatures.PlaysSceneHostsStep(fsm) &&
                 !_wayInLoop.Contains(fsm.ActiveStateName); i++) {
                var at = fsm.ActiveState;
                var wake = up != null ? FirstStepOfWay(fsm, step, way => GetsUpBy(at, way)) : null;
                if (wake != null && at == up?.Rest) {
                    Logger.Info(
                        $"[Own creatures] '{place}' does not get up from '{at.Name}' of '{fsm.Name}' here by itself, " +
                        $"and is got up by '{wake.Name}', which it does not find itself"
                    );
                }

                var next = wake ?? FirstStepOfWay(fsm, step) ?? (comesOut ? FirstStepOut(at) : null);
                if (next == null) {
                    break;
                }

                fsm.Event(next);
            }

            if (OwnCreatures.PlaysSceneHostsStep(fsm)) {
                fsm.SetStateAsItRuns(update.StateName);
            }
        } finally {
            _wayInLoop = null;
            _wayInStep = null;
            _gettingUpFrom = null;
        }
    }

    /// <summary>
    /// Where a creature that has not got up yet rests, and the part of its state machine that a step of the scene
    /// host's goes round in without it, or null for one that is up. It has not got up in one of the states that its
    /// state machine starts with and goes on through by itself, from state to state as each one finishes, up to the
    /// first that does not: the rest, where it waits for something to get it up, like a great reed in its web or the
    /// boss of the falling rocks asleep in its cave. The step is not one of those, it goes round without the rest, and
    /// every way that the rest may be got up by (see <see cref="GetsUpBy"/>), of which there is one at least, goes into
    /// that part through states that get it up (see <see cref="GetsUpInto"/>). A state that picks a way at random
    /// waits for nothing, and a state that a creature waits in as it is up, out of which a way goes into a check or a
    /// pick, is no rest either: on a way out of it, the stun watch of a boss would have checked its hits by this game's
    /// own count and set it stunned, and a pilgrim that charges, which sits in its idle as it is up, would have played
    /// the start of a charge, with the noise that it makes, by this game's own look (review of 8217605); a hunter of
    /// the coral, whose pick of a throw or a leap comes at the end of the states that it starts with, would have been
    /// put into its cross over, the one way out of the pick that it does not pick.
    /// </summary>
    private static WayUpFrom? WayUp(Fsm fsm, string step) {
        var first = fsm.GetState(fsm.StartState);
        var start = Entity.Action.FsmReader.StatesAfter(first).Prepend(first).ToList();
        var rest = start[^1];

        // Its start goes round or leads nowhere, it is up, the step is on its way to the rest, or the rest is a pick
        if (Array.Exists(rest.Transitions, way => way.EventName == FsmEvent.Finished.Name) ||
            !start.Contains(fsm.ActiveState) || start.Exists(state => state.Name == step) || Array.Exists(
                rest.Actions, action => action.GetType().Name.StartsWith("SendRandomEvent", StringComparison.Ordinal)
            )) {
            return null;
        }

        var loop = LoopOf(fsm, step, true, rest.Name);
        var ways = Array.FindAll(rest.Transitions, way => GetsUpBy(rest, way));
        return loop.Count > 1 && ways.Length > 0 && Array.TrueForAll(ways, way => GetsUpInto(fsm, way.ToState, loop))
            ? new WayUpFrom(rest, loop)
            : null;
    }

    /// <summary>
    /// Whether a creature may be got up by a way out of a state that it starts with or rests in, on a way into a step
    /// (see WalkInto): not by one that the state takes by what it finds itself, but for a look at where the players
    /// are, like a target of its own or a mark of the save, which it took as it was entered there if it found it, and
    /// never by one whose action is off (the user, 12-03). Asleep in its cave the first time, the boss of the falling
    /// rocks takes the ways of its later rounds by marks of the save, and the shortest way from its sleep to its fight,
    /// a step shorter than its waking, went by one of those, which marks a character of the town as killed by it for a
    /// player who has not been to the citadel yet (the user). A test of the save is no look at where the players are,
    /// though it is of the player of the game (see LooksAtWhatPlayerHas): taken for one, the ways of those rounds
    /// stayed, and the boss went by the old shortest way still, and the mother of the moss, met for the first time,
    /// came back as one met before, out of sight up high, past the start of its fight (review of 4464d3a).
    /// </summary>
    private static bool GetsUpBy(FsmState state, FsmTransition way) {
        return !Array.Exists(
            state.Actions, action => SendsIn(action, way.EventName) == false && !LooksWherePlayersAre(action)
        );
    }

    /// <summary>
    /// Whether an action looks at where the players are, at what touches it, or at a player that it is given (see
    /// IsPlayerLook), and not at what the player of the game has (see LooksAtWhatPlayerHas).
    /// </summary>
    private static bool LooksWherePlayersAre(FsmStateAction action) {
        return IsPlayerLook(action) && !LooksAtWhatPlayerHas(action);
    }

    /// <summary>
    /// Whether a way out of where a creature rests goes into a part of its state machine through states that get it
    /// up: at least one, and each with one way on alone, whether it goes on as it finishes, after a while or as it
    /// lands, like the wake and the roar of a great reed, or the leap out of the stones of the boss of the falling
    /// rocks, its landing and its roar (see <see cref="WayUp"/>).
    /// </summary>
    private static bool GetsUpInto(Fsm fsm, string first, HashSet<string> loop) {
        var through = new HashSet<string>();
        var at = fsm.GetState(first);
        while (at != null && !loop.Contains(at.Name)) {
            if (!through.Add(at.Name) || at.Transitions is not [var only]) {
                return false;
            }

            at = fsm.GetState(only.ToState);
        }

        return at != null && through.Count > 0;
    }

    /// <summary>
    /// Where a creature that has not got up yet rests, and the part of its state machine that a step goes round in
    /// without it (see <see cref="WayUp"/>).
    /// </summary>
    private readonly record struct WayUpFrom(FsmState Rest, HashSet<string> Loop);

    /// <summary>
    /// Goes on in this frame through what is left here of a way that the scene host's creature did not go, before the
    /// state machine is put where the scene host's is and set into a step of the scene host's that no way out of its
    /// state leads to (the user, 12-02): from state to state as each finishes, into states that it gets to only through
    /// the state that it is in, every one doing what it does as it is entered, with no sound and no shake (see
    /// <see cref="EnterQuietOnTheWay"/>), until it comes to one whose way on waits for the scene host's step, or that
    /// finishes into no such state, or from which a way leads into the step, and not into the end of such a way that
    /// would leave the creature away (see <see cref="LeaveOutGoingAway"/>). Set straight past them, the lace of the
    /// tower, whose dive missed the floor here and flashed her away as the scene host's landed, never came out of the
    /// flash, where her body takes weight and touch again: her next dives went through the floor, and a bounce took her
    /// off at 45 degrees for 18.7 s (the user's log of 12-01, 20:35:19.823, 20:35:27.663 and 20:35:35.670).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="step">The state of the step of the scene host's.</param>
    /// <returns>The states that it went through.</returns>
    private List<string> PlayOnInAFrame(Fsm fsm, string step) {
        _playedOn.Clear();
        if (fsm.ActiveState is not { } from || from.Name == step || WayInto(fsm, step) != null) {
            return [];
        }

        var left = Entity.Action.FsmReader.StatesOnlyThrough(fsm, from);
        LeaveOutGoingAway(from, left);
        _playOn = new PlayOn(fsm, from, step, left);
        try {
            for (var i = 0; i < MaxWayInSteps && fsm.ActiveState is { } at; i++) {
                var on = Array.Find(at.Transitions, way => way.EventName == FsmEvent.Finished.Name);
                if (on == null) {
                    break;
                }

                fsm.Event(on.FsmEvent);

                // It goes on no further (see PlaysOnInto), or its way on waits for the scene host's step there
                if (fsm.ActiveState == at) {
                    break;
                }
            }
        } finally {
            _playOn = null;
        }

        return [.._playedOn];
    }

    /// <summary>
    /// Leaves out of what is left of a way of a creature's own the end of it that would leave the creature out of sight
    /// or out of reach (see <see cref="TakesAway"/>): the states after the last one at which all that the way took of
    /// it is back, up to where it would wait for the scene host's step, like the one in which it picks where it comes
    /// out. The boss that flashes about, struck as it was to cast, leapt off into a flash for the one who had struck
    /// it, while it had begun to cast in the other game: it was gone in that frame, set into its cast from where it was
    /// to pick its place, and cast for 1.1 s with nothing to be seen or struck of it, 2 to 5 times in a fight of 40 s
    /// (two test games, 12-23).
    /// </summary>
    /// <param name="from">The state that the way goes on from.</param>
    /// <param name="left">The states that are left of the way.</param>
    private void LeaveOutGoingAway(FsmState from, HashSet<FsmState> left) {
        var seen = new HashSet<FsmState> { from };
        var away = new HashSet<SwitchKind>();
        var gone = new List<FsmState>();
        for (var at = from;;) {
            var next = Array.Find(at.Transitions, way => way.EventName == FsmEvent.Finished.Name)?.ToFsmState;
            if (next == null || !left.Contains(next) || !seen.Add(next) || GoesByPlayers(at) ||
                ChoosesByOwnValue(at) || PicksAPart(next) || PlacesByPlayer(next)) {
                break;
            }

            foreach (var action in next.Actions) {
                if (!action.Enabled || TakesAway(action) is not { } takes) {
                    continue;
                }

                var kind = SwitchOf(action)!.Value.Kind;
                if (takes) {
                    away.Add(kind);
                } else {
                    away.Remove(kind);
                }
            }

            gone.Add(next);
            if (away.Count == 0) {
                gone.Clear();
            }

            at = next;
        }

        left.ExceptWith(gone);
    }

    /// <summary>
    /// Whether a state machine that goes on in a frame through what is left of a way of its own goes on into a state
    /// (see <see cref="PlayOnInAFrame"/>): as the state that it is in finishes, into one that it gets to only through
    /// the state that it started from, and that it was not in yet on the way, out of a state from which no way leads
    /// into the step of the scene host's (see <see cref="WayInto"/>), and so into the step itself neither.
    /// </summary>
    private bool PlaysOnInto(PlayOn playOn, FsmState toState) {
        var fsm = playOn.Fsm;
        return fsm.LastTransition is { } way && way.EventName == FsmEvent.Finished.Name &&
               way.ToState == toState.Name && playOn.Only.Contains(toState) && toState != playOn.From &&
               !_playedOn.Contains(toState.Name) && WayInto(fsm, playOn.Step) == null;
    }

    /// <summary>
    /// Whether a state machine goes in this frame through steps that it is behind on, where nothing of its own starts
    /// that plays over a while, like a leap at this game's player (see PlaysOwnLeap): on what is left of a way of its
    /// own (see <see cref="PlayOnInAFrame"/>), and on the way to the scene host's latest steps, but at those of them
    /// that play as the game has them, where it gets to them by itself too, and in what they set off (see
    /// <see cref="_stepsAsIs"/>, <see cref="EnterQuietOnTheWay"/>). Review of e1c2f4c: a leap from a step in the middle
    /// of those would play here at this game's player a whole leap that the scene host's made long before, and the
    /// steps after it would wait for that leap. And on all the steps before a death that another game told, which it
    /// dies of at once (see <see cref="TakeStepsBeforeDeath"/>; review of 986fb1d2: one struck dead there in the frame
    /// of a grab would have caught the local player here as it died).
    /// </summary>
    private bool CatchesUpInAFrame(Fsm fsm, FsmState toState) {
        return _playOn != null ||
               _stepsBeforeDeathOf != null && OwnCreatures.Owning(fsm.GameObject) == _stepsBeforeDeathOf ||
               _settingOntoLatest && _playingAsIs == 0 && !_atStepAsIs.Contains(fsm) &&
               !IsStateOfStepAsIs(fsm, toState);
    }

    /// <summary>
    /// Has a creature that lies away in the scene host's game, or goes on to lie so by itself (see
    /// <see cref="LiesSoon"/>), come out, through the states of its next round that bring it out (see
    /// <see cref="FirstStepOut"/>), for a step that comes right after, which every other game's comes out for by itself
    /// (see <see cref="WalkInto"/>): none of these states is told.
    /// </summary>
    private void ComeOut(Fsm fsm) {
        OwnCreatures.SceneHostsStep = (fsm, "");
        _wayInLoop = [];
        _wayInFrom = fsm.ActiveStateName;
        _wayInStates.Clear();
        try {
            for (var i = 0; i < MaxWayInSteps && FirstStepOut(fsm.ActiveState) is { } next; i++) {
                fsm.Event(next);
            }
        } finally {
            OwnCreatures.SceneHostsStep = null;
            _wayInLoop = null;
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' comes out from '{_wayInFrom}' through " +
            $"'{string.Join("', '", _wayInStates)}' of '{fsm.Name}'"
        );
    }

    /// <summary>
    /// Whether a creature that every game runs by itself lies away in a state until something outside its state machine
    /// tells it on, like a bug of the maggot water in its pool: the state puts it out of sight, out of touch or away
    /// (see <see cref="PutsAway"/>), and none of its actions sends it on.
    /// </summary>
    private static bool LiesUntilTold(FsmState state) {
        return state.Transitions.Length > 0 && state.Actions.Any(PutsAway) &&
               !state.Actions.Any(
                   action => action.GetType().Name.StartsWith("SendEvent", StringComparison.Ordinal)
               ) &&
               state.Transitions.All(
                   way => way.EventName != FsmEvent.Finished.Name &&
                          state.Actions.All(action => SendsIn(action, way.EventName) == null)
               );
    }

    /// <summary>
    /// Whether a creature lies away in a state until it is told on (see <see cref="LiesUntilTold"/>), or goes on to lie
    /// so by itself, as it finishes.
    /// </summary>
    private static bool LiesSoon(FsmState state) => LiesUntilTold(state) || Entity.Action.FsmReader.StatesAfter(state).Any(LiesUntilTold);

    /// <summary>
    /// Whether an action puts the creature whose state machine runs it out of sight, its renderer off, out of touch, a
    /// collider of it off or its body one that nothing moves, or away, at a place across that it is given as a number.
    /// </summary>
    private static bool PutsAway(FsmStateAction action) {
        var thing = action switch {
            HutongGames.PlayMaker.Actions.SetMeshRenderer { active.Value: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetSpriteRenderer { active.Value: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetCollider { active.Value: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetPolygonCollider { active.Value: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetCircleCollider { active.Value: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetIsKinematic2d { isKinematic.Value: true } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetPosition { x.UseVariable: false } set => set.gameObject,
            HutongGames.PlayMaker.Actions.SetPosition2d { x.UseVariable: false } set => set.gameObject,
            _ => null
        };
        return thing != null && action.Fsm.GetOwnerDefaultTarget(thing) == action.Fsm.GameObject;
    }

    /// <summary>
    /// The event of the way on of a creature that comes out of where it lies away (see <see cref="LiesUntilTold"/>): the
    /// one that it is told on by, and after it what the states finish by, or null for a state that does not.
    /// </summary>
    private static FsmEvent? FirstStepOut(FsmState state) {
        var lies = LiesUntilTold(state);
        return Array.Find(state.Transitions, way => lies || way.EventName == FsmEvent.Finished.Name)?.FsmEvent;
    }

    /// <summary>
    /// The states of the part of a state machine that a state goes round in: those that it can go to from the state
    /// and come back to it from, by the ways out of the states, the state among them.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="stateName">The state.</param>
    /// <param name="inOneRound">Whether not by way of where the creature lies away until it is told on, at which the next
    /// round begins (see <see cref="LiesUntilTold"/>).</param>
    /// <param name="restingIn">A state that it is not by way of either: where the creature rests until it gets up (see
    /// <see cref="WayUp"/>).</param>
    private static HashSet<string> LoopOf(Fsm fsm, string stateName, bool inOneRound, string? restingIn = null) {
        var lying = inOneRound
            ? fsm.States.Where(state => state.Name != stateName && LiesUntilTold(state))
                .Select(state => state.Name).ToHashSet()
            : [];
        if (restingIn != null) {
            lying.Add(restingIn);
        }

        var sources = new Dictionary<string, List<string>>();
        foreach (var state in fsm.States) {
            if (lying.Contains(state.Name)) {
                continue;
            }

            // A way out that leads nowhere, which the game's state machines have, leads to no state
            foreach (var transition in state.Transitions) {
                if (transition.ToState is not { } to) {
                    continue;
                }

                if (!sources.TryGetValue(to, out var list)) {
                    list = [];
                    sources[to] = list;
                }

                list.Add(state.Name);
            }
        }

        var after = new HashSet<string> { stateName };
        var queue = new Queue<string>(after);
        while (queue.Count > 0) {
            foreach (var transition in fsm.GetState(queue.Dequeue()).Transitions) {
                if (fsm.GetState(transition.ToState) != null && !lying.Contains(transition.ToState) &&
                    after.Add(transition.ToState)) {
                    queue.Enqueue(transition.ToState);
                }
            }
        }

        // What it comes back to the state from, of what it goes to from it, is all of what leads back
        var loop = new HashSet<string> { stateName };
        queue.Enqueue(stateName);
        while (queue.Count > 0) {
            if (!sources.TryGetValue(queue.Dequeue(), out var list)) {
                continue;
            }

            foreach (var source in list) {
                if (after.Contains(source) && loop.Add(source)) {
                    queue.Enqueue(source);
                }
            }
        }

        return loop;
    }

    /// <summary>
    /// The event of the first step of the shortest way from the state that a state machine is in to the given state, by
    /// the ways out of the states, or null if none leads there. An event that a global transition of the state machine
    /// takes too leads no way: the game goes by the global transition first, wherever the state machine is.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="target">The given state.</param>
    /// <param name="firstStep">Which ways out of the state that it is in a way may start with, or null for any.</param>
    private static FsmEvent? FirstStepOfWay(Fsm fsm, string target, Predicate<FsmTransition>? firstStep = null) {
        var globalEvents = fsm.GlobalTransitions.Select(transition => transition.EventName).ToHashSet();
        var start = fsm.ActiveStateName;
        var firstSteps = new Dictionary<string, FsmEvent>();
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0) {
            var name = queue.Dequeue();
            foreach (var transition in fsm.GetState(name).Transitions) {
                if (globalEvents.Contains(transition.EventName) || fsm.GetState(transition.ToState) is not { } next ||
                    next.Name == start || firstSteps.ContainsKey(next.Name) ||
                    name == start && firstStep?.Invoke(transition) == false) {
                    continue;
                }

                var first = name == start ? transition.FsmEvent : firstSteps[name];
                if (next.Name == target) {
                    return first;
                }

                firstSteps[next.Name] = first;
                queue.Enqueue(next.Name);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a state goes by where the players are: it has a look at them (see <see cref="HasLookAtPlayers"/>), but
    /// for one that only checks whether a blow that its creature repeats by itself goes on, which each game checks for
    /// itself (see <see cref="ChecksRepeat"/>). A way out of such a state that the state takes by what its creature
    /// does itself, like a turn at a point of its own patrol, is each game's own (see <see cref="GoesOnByItself"/>),
    /// and so is the end of a run at the player it goes after (see <see cref="EndsRun"/>).
    /// </summary>
    private bool GoesByPlayers(FsmState state) {
        return HasLookAtPlayers(state) && !ChecksRepeat(state);
    }

    /// <summary>
    /// Whether one of the actions of a state looks at the players (see <see cref="LooksAtPlayers"/>), or goes on by
    /// what an action of those kinds of its state machine stored, like the look of a boss before it charges at whether
    /// the player it goes after hid, which it saw a state before. What any of them stored counts here, whatever it
    /// looked at. An action that only runs its course by it, like a flight over a time by how far it goes, chooses
    /// nothing (see Entity.Action.FsmReader.ChoosesWhereItGoes): the flight ends into the same state in every
    /// game. So does the pick of the creature that a creature that fights the room's creatures goes for (see
    /// CoopSave.OwnFighters).
    /// </summary>
    private bool HasLookAtPlayers(FsmState state) {
        var fsm = state.Fsm;
        var stored = PlayerWayValuesOf(fsm);
        var fought = FoughtBy(fsm);
        return Array.Exists(
            state.Actions,
            action => action.Enabled && (GoesByLook(action, stored) || PicksFought(action, fought))
        );
    }

    /// <summary>
    /// Whether an action looks at the players (see <see cref="LooksAtPlayers"/>), or sends its state on by what an
    /// action that does stored.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="stored">The variables that such actions of its state machine store (see PlayerWayValuesOf).</param>
    private static bool GoesByLook(FsmStateAction action, HashSet<string> stored) {
        return LooksAtPlayers(action) || Entity.Action.FsmReader.ChoosesWhereItGoes(action) &&
            Entity.Action.FsmReader.ValueVariablesOf(action).Any(stored.Contains);
    }

    /// <summary>
    /// The variables of a state machine of a creature that every game runs by itself that its actions which look at
    /// where the players are store, found once for each (see <see cref="HasLookAtPlayers"/>).
    /// </summary>
    private HashSet<string> PlayerWayValuesOf(Fsm fsm) {
        if (!_playerWayValues.TryGetValue(fsm, out var stored)) {
            stored = [];
            foreach (var state in fsm.States) {
                foreach (var action in state.Actions) {
                    if (PlayerWayActionTypes.Contains(action.GetType().Name) || LooksAtPlayersAtTimes(action)) {
                        stored.UnionWith(Entity.Action.FsmReader.ValueVariablesOf(action));
                    }
                }
            }

            _playerWayValues[fsm] = stored;
        }

        return stored;
    }

    /// <summary>
    /// Whether a state checks whether a blow that its creature repeats by itself goes on: it is on the way of that blow
    /// back to itself (see <see cref="RepeatsOf"/>), and chooses where it goes by how often the creature did it, by
    /// nothing else that each game has for itself (see <see cref="OwnValuesOf"/>), and by where the player it goes
    /// after is only as it starts, by how far they are or on which side, if at all. Each game checks it for itself: the
    /// check matters for the next blow alone, and the scene host's step sets right a creature that went the other way
    /// here, or is taken rather than that way where it came before (the user, 11-30). The great bone flyer slams the
    /// ground up to three times, and ends at the third or as the player is more than 10 from it: at the third landing
    /// it waited for the scene host's step, 0.2 to 0.5 s behind, as that game had stood still for a moment at each hurt
    /// there, and was put back 5.3 to 7.7 (the user's log of 11-29, 21:04:52.436, 21:05:02.2 and 21:05:14.1; the user).
    /// Found once for each state.
    /// </summary>
    private bool ChecksRepeat(FsmState state) {
        if (_checksRepeat.TryGetValue(state, out var checks)) {
            return checks;
        }

        var counts = RepeatsOf(state.Fsm).Where(repeat => repeat.Value.Contains(state)).Select(repeat => repeat.Key)
            .ToHashSet();
        if (counts.Count > 0) {
            var stored = PlayerWayValuesOf(state.Fsm);
            var own = OwnValuesOf(state.Fsm);
            var foundHere = new HashSet<string>();
            var choosing = new List<FsmStateAction>();
            foreach (var action in state.Actions) {
                if (!action.Enabled) {
                    continue;
                }

                if (IsPlaceLookOnce(action)) {
                    foundHere.UnionWith(Entity.Action.FsmReader.ValueVariablesOf(action));
                } else if (Entity.Action.FsmReader.ChoosesWhereItGoes(action)) {
                    choosing.Add(action);
                }
            }

            checks = choosing.Exists(action => Tests(action, counts.Contains)) && !choosing.Exists(
                action => LooksAtPlayers(action) || LooksAtWhatPlayerHas(action) || Tests(
                    action,
                    name => stored.Contains(name) && !foundHere.Contains(name) ||
                            own.Contains(name) && !counts.Contains(name)
                )
            );
        }

        _checksRepeat[state] = checks;
        return checks;

        static bool Tests(FsmStateAction action, Func<string, bool> each) {
            return Entity.Action.FsmReader.ValueVariablesOf(action).Any(each);
        }
    }

    /// <summary>
    /// Whether a state machine at a check of a blow that its creature repeats by itself (see
    /// <see cref="ChecksRepeat"/>) goes another way here than the scene host's did out of it, whose step came here
    /// before the check (see <see cref="KeepOwnStep"/>).
    /// </summary>
    private bool GoesOtherwiseThere(Fsm fsm, string toState) {
        return fsm.ActiveState is { } check && _keptOwnSteps.TryGetValue(fsm, out var kept) &&
               kept[0].Step.StateName != toState && ChecksRepeat(check) &&
               Array.Exists(check.Transitions, way => way.ToState == kept[0].Step.StateName);
    }

    /// <summary>
    /// Whether a state checks whether the health of its creature is under a mark, like that of the next part of its
    /// fight, which a blow may have it under in one game and not yet in the other: a value that each game has for
    /// itself, by which the games that follow wait for the step of the game that runs the creature (see
    /// <see cref="ChoosesByOwnValue"/>). Whether it has any left goes by the scene host's word (see
    /// CoopSave.OwnHealth).
    /// </summary>
    private static bool ChecksHealth(FsmState state) {
        return Array.Exists(
            state.Actions,
            action => action.Enabled && action switch {
                HutongGames.PlayMaker.Actions.CompareHP check => check.integer2.Value > 0,
                HutongGames.PlayMaker.Actions.CompareHPBool check => check.compareTo.Value > 0,
                _ => false
            }
        );
    }

    /// <summary>
    /// Whether an action looks, only as its state starts, how far the player is whom the creature goes after, on which
    /// side of it they are, or whether it has passed them (see <see cref="PlaceLookActionTypes"/>).
    /// </summary>
    private static bool IsPlaceLookOnce(FsmStateAction action) {
        return PlaceLookActionTypes.Contains(action.GetType().Name) && GamePatcher.LooksOnce(action);
    }

    /// <summary>
    /// The blows that a state machine of a creature that every game runs by itself repeats by itself, like its slams,
    /// spits or slashes, by the count that it keeps of each (see HitCounters.CountedBy), with the states on the way of
    /// the blow back to itself (see <see cref="RepeatLoopOf"/>). Every game counts such a blow alike, as its creature
    /// does the same: a state that adds to the count is come to by the creature alone, as one that counts the blows
    /// that it took is not (see ChoosesByOwnValue), and each time that the creature comes to the blow from elsewhere,
    /// the count is set anew (see <see cref="ComesInAsItWas"/>). Not the rounds that a pond skater swims until it goes
    /// under, where it hears songs, nor the flaps of a crow, each of which goes after the player anew. Found once for
    /// each state machine.
    /// </summary>
    private Dictionary<string, HashSet<FsmState>> RepeatsOf(Fsm fsm) {
        if (_repeats.TryGetValue(fsm, out var repeats)) {
            return repeats;
        }

        var adding = new Dictionary<string, List<FsmState>>();
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (HitCounters.CountedBy(action) is not { Length: > 0 } count) {
                    continue;
                }

                if (!adding.TryGetValue(count, out var states)) {
                    states = [];
                    adding[count] = states;
                }

                states.Add(state);
            }
        }

        repeats = new Dictionary<string, HashSet<FsmState>>();
        foreach (var (count, states) in adding) {
            if (!states.TrueForAll(ComesToAlone)) {
                continue;
            }

            foreach (var state in states) {
                if (RepeatLoopOf(state, count) is not { } loop || ComesInAsItWas(loop, count)) {
                    continue;
                }

                if (!repeats.TryGetValue(count, out var on)) {
                    on = [];
                    repeats[count] = on;
                }

                on.UnionWith(loop);
            }
        }

        _repeats[fsm] = repeats;
        return repeats;
    }

    /// <summary>
    /// The states by which a state machine comes back to a state that adds to a count by ways that its creature takes
    /// alone (see <see cref="WaysAlone"/>), that state among them, or null if it comes back by none, or by none that
    /// takes a while, as tries that run on within a moment do, like those of a place to come out at.
    /// </summary>
    private HashSet<FsmState>? RepeatLoopOf(FsmState state, string count) {
        var ways = new Dictionary<FsmState, List<(FsmState To, bool AsItRuns)>>();
        var next = new Queue<FsmState>();
        next.Enqueue(state);
        while (next.Count > 0) {
            var at = next.Dequeue();
            if (ways.ContainsKey(at)) {
                continue;
            }

            ways[at] = WaysAlone(at, count);
            foreach (var (to, _) in ways[at]) {
                next.Enqueue(to);
            }
        }

        var loop = new HashSet<FsmState>();
        for (var more = true; more;) {
            more = false;
            foreach (var (at, on) in ways) {
                more |= on.Exists(way => way.To == state || loop.Contains(way.To)) && loop.Add(at);
            }
        }

        return loop.Contains(state) && loop.Any(at => ways[at].Exists(way => way.AsItRuns && loop.Contains(way.To)))
            ? loop
            : null;
    }

    /// <summary>
    /// Whether a state machine that left the states on the way of a repeated blow comes into them again, by whatever
    /// way, through no state that sets the count of it: such a count goes on over the moves of the creature, and one
    /// that is another in one game stays so there, as that of a member who has just come in.
    /// </summary>
    private static bool ComesInAsItWas(HashSet<FsmState> loop, string count) {
        var seen = new HashSet<FsmState>(loop);
        var next = new Queue<FsmTransition>();
        foreach (var state in loop) {
            foreach (var way in state.Transitions.Concat(state.Fsm.GlobalTransitions)) {
                next.Enqueue(way);
            }
        }

        var fsm = loop.First().Fsm;
        while (next.Count > 0) {
            var way = next.Dequeue();
            if ((way.ToFsmState ?? fsm.GetState(way.ToState)) is not { } to || !seen.Add(to) ||
                to.Actions.Any(
                    action => CountSetActionTypes.Contains(action.GetType().Name) &&
                              Entity.Action.FsmReader.ValueVariablesOf(action).Contains(count)
                )) {
                continue;
            }

            foreach (var onward in to.Transitions) {
                if ((onward.ToFsmState ?? fsm.GetState(onward.ToState)) is { } target && loop.Contains(target)) {
                    return true;
                }

                next.Enqueue(onward);
            }
        }

        return Array.Exists(
            fsm.GlobalTransitions,
            way => (way.ToFsmState ?? fsm.GetState(way.ToState)) is { } target && loop.Contains(target)
        );
    }

    /// <summary>
    /// The states that a state goes to by ways that its creature takes alone, and whether it takes each as the course
    /// of the state runs, like the end of its animation: by itself (see <see cref="TakenByItself"/>), not by a blow or
    /// what the player presses (see <see cref="IsSentByAPlayer"/>), and none of a state that looks at the players or
    /// hears a song. A state that goes by the count of the blow may follow a player (see GamePatcher.IsFollowMover) and
    /// look, as it starts, how far or on which side they are (see <see cref="ChecksRepeat"/>).
    /// </summary>
    private List<(FsmState To, bool AsItRuns)> WaysAlone(FsmState state, string count) {
        var checks = state.Actions.Any(
            action => action.Enabled && Entity.Action.FsmReader.ChoosesWhereItGoes(action) &&
                      Entity.Action.FsmReader.ValueVariablesOf(action).Contains(count)
        );
        var ways = new List<(FsmState To, bool AsItRuns)>();
        if (!checks && HasLookAtPlayers(state) || state.Actions.Any(
                action => action.Enabled &&
                          (LooksAtPlayers(action) || PlayerLookActionTypes.Contains(action.GetType().Name)) &&
                          !(checks && (GamePatcher.IsFollowMover(action) || IsPlaceLookOnce(action)))
            )) {
            return ways;
        }

        foreach (var way in state.Transitions) {
            if ((way.ToFsmState ?? state.Fsm.GetState(way.ToState)) is { } to && TakenByItself(state, way) &&
                !IsSentByAPlayer(state, way)) {
                ways.Add((to, Array.Exists(state.Actions, action => SendsIn(action, way.EventName) == true)));
            }
        }

        return ways;
    }

    /// <summary>
    /// Whether a state machine goes into a state only by ways that a state takes by what it does itself (see
    /// <see cref="TakenByItself"/>), and none by a blow or what the player presses (see
    /// <see cref="IsSentByAPlayer"/>).
    /// </summary>
    private static bool ComesToAlone(FsmState state) {
        return !Array.Exists(state.Fsm.GlobalTransitions, way => way.ToState == state.Name) && state.Fsm.States.All(
            from => from.Transitions.All(
                way => way.ToState != state.Name || TakenByItself(from, way) && !IsSentByAPlayer(from, way)
            )
        );
    }

    /// <summary>
    /// Whether an action of a state sends it on by a way as it feels a blow, or hears what the player of the game
    /// presses.
    /// </summary>
    private static bool IsSentByAPlayer(FsmState state, FsmTransition way) {
        return Array.Exists(
            state.Actions,
            action => (action is HutongGames.PlayMaker.Actions.ReceivedDamageBase ||
                       action.GetType().Name.StartsWith("ListenFor", StringComparison.Ordinal)) &&
                      SendsIn(action, way.EventName) != null
        );
    }

    /// <summary>
    /// Whether a state moves its creature after a player all along (see GamePatcher.MovesAfterAPlayer): where it is
    /// there adds up over the state by where each game has the player, and so the state is wholly the scene host's,
    /// which tells where its creature is (see CoopSave.OwnFollows) and takes every way out of it, the end of a while or
    /// of an animation too (the user, 11-30), but for the check of a blow that the creature repeats by itself (see
    /// <see cref="ChecksRepeat"/>).
    /// </summary>
    private static bool KeepsAfterAPlayer(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && GamePatcher.MovesAfterAPlayer(action));
    }

    /// <summary>
    /// Whether an action looks at where the players are: one of the kinds that do (see
    /// <see cref="PlayerWayActionTypes"/>) that decides where its state goes by what it reads, or looks at anything
    /// else than its creature (see Entity.Action.FsmReader.LooksOnlyAtItsCreature). A needle of the boss at the end of
    /// the second act, which reads where it is itself as it flies to where it strikes from, waited there for the scene
    /// host's step and was put where the scene host's was, after it had stopped there or while it was still on its way,
    /// up to 2.3 away, and so as it flew back to its hand, up to 11.7 away (the user's log of 11-22; the user). Where
    /// it strikes from is where its hand aimed, which the hand did as the scene host's. So does one of the kinds that
    /// look at a player only now and then, where it does (see <see cref="LooksAtPlayersAtTimes"/>).
    /// </summary>
    private static bool LooksAtPlayers(FsmStateAction action) {
        return PlayerWayActionTypes.Contains(action.GetType().Name) &&
               (Entity.Action.FsmReader.ChoosesWhereItGoes(action) ||
                !Entity.Action.FsmReader.LooksOnlyAtItsCreature(action)) ||
               LooksAtPlayersAtTimes(action);
    }

    /// <summary>
    /// Whether an action of the kinds that look at a player only now and then, like where an object is, how high it
    /// stands or what a ray cast from it hits (see Entity.Action.ActionRegistry.TargetedWherePlayerActionTypes), looks
    /// at the player whom the creature goes after to choose where its state goes or to work out a number of its state
    /// machine (see Entity.Action.FsmReader.ValueVariablesOf): one made to look at that player (see
    /// GamePatcher.LooksAtAPlayerByMake), in a state that does nothing to a player. One in a state that does is about
    /// the player that the state acts on, like the hold of a knight that keeps a caught player within its room as it
    /// lets them go, which reads where they are and puts them back within it. A creature that digs under the ground
    /// bursts out where the player is along it, which each game has a little elsewhere: it would come out in another
    /// place in each game until the scene host's next step put it where the scene host's came out (11-16 survey; the
    /// user, 11-24). So does one that finds an object by where that player is, like the platform nearest them that the
    /// small bone hunter comes up out of, which the step tells (see Entity.ToldValues): each game would find its own,
    /// by where it has the player, and the hunter would come up out of another platform where the player stands between
    /// two, until the scene host's next step put it where the scene host's was. One that only keeps an object, like a
    /// player in a variable, works out nothing to tell.
    /// </summary>
    private static bool LooksAtPlayersAtTimes(FsmStateAction action) {
        return Entity.Action.ActionRegistry.TargetedWherePlayerActionTypes.Contains(action.GetType().Name) &&
               (Entity.Action.FsmReader.ChoosesWhereItGoes(action) ||
                Entity.Action.FsmReader.ValueVariablesOf(action).Any() ||
                ToldValues.ObjectsStoredBy(action).Any()) &&
               GamePatcher.LooksAtAPlayerByMake(action) && !IsAboutAPlayer(action.State);
    }

    /// <summary>
    /// Whether a state puts something where the player that its creature goes after is, like the mark that a boss aims
    /// its dash or throw at, the point by which a grasshopper of the clover woods comes out of its jump or the creature
    /// itself: each game would put it where it has that player, a little elsewhere in each, and the creature would come
    /// at another place in each game until the scene host's next step put it where the scene host's was. Its step in is
    /// the scene host's, whose first look at the player looks where the scene host's game had them (see
    /// OwnCreatures.TargetThere): what looks at the players goes by the scene host's game (the user, 11-25). So does
    /// one that reads once, as it starts, where that player is, and puts something by that, at once or over a while,
    /// like the strings that fall on them, the cross of slashes, the place that a digger comes up at: where this game
    /// got to the state before the word of it came, a string fell 5.0 from where it fell there (both logs of 11-29,
    /// 20:53:50.567). Not in a state that does something to the player, like a catch that puts a stand-in of the caught
    /// player where they are, which is about the player caught (see GamePatcher.LooksAtAPlayerByMake), found once for
    /// each state.
    /// </summary>
    private bool PlacesByPlayer(FsmState state) {
        if (!_placesByPlayer.TryGetValue(state, out var places)) {
            places = PutsSomethingByAPlayer(state);
            _placesByPlayer[state] = places;
        }

        return places;
    }

    /// <inheritdoc cref="PlacesByPlayer"/>
    private static bool PutsSomethingByAPlayer(FsmState state) {
        // What the state keeps of where the player is, and works out from that
        var found = new HashSet<string>();
        foreach (var action in state.Actions) {
            switch (action) {
                case { Enabled: false }:
                    break;
                case HutongGames.PlayMaker.Actions.SetPositionToObject
                    or HutongGames.PlayMaker.Actions.SetPositionToObject2D
                    or HutongGames.PlayMaker.Actions.SetPositionToObject2DV2
                    when GamePatcher.LooksAtAPlayerByMake(action):
                    return true;
                case HutongGames.PlayMaker.Actions.GetPosition or HutongGames.PlayMaker.Actions.GetPosition2d
                    or HutongGames.PlayMaker.Actions.GetPosition2D
                    when GamePatcher.LooksOnce(action) && GamePatcher.LooksAtAPlayerByMake(action):
                    found.UnionWith(VariablesOf(action, true));
                    break;
                case not null when VariablesOf(action, false).Any(found.Contains):
                    if (PutActionTypes.Contains(action.GetType().Name)) {
                        return !IsAboutAPlayer(state);
                    }

                    found.UnionWith(VariablesOf(action, true));
                    break;
            }
        }

        return false;
    }

    /// <summary>
    /// The kinds of actions that put something at a place that they are given, at once or over a while (see
    /// PlacesByPlayer).
    /// </summary>
    private static readonly HashSet<string> PutActionTypes = [
        "SetPosition", "SetPosition2d", "SetPosition2D", "AnimatePositionTo", "AnimatePositionToV2"
    ];

    /// <summary>
    /// Whether the others wait for a step that a state machine of a creature that every game runs by itself takes now,
    /// in the games that follow the scene host's: one out of a state that goes by where the players are or by a value
    /// that each game has for itself (see <see cref="ChoosesByOwnValue"/>), or one that another state machine told it.
    /// Not one that what tells it alike in every game told it (see TellsInEveryGame), which every game takes at once,
    /// but out of such a state, or out of one that it is held in for a step of the scene host's.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="toldInEveryGame">Whether what tells it alike in every game told it to take the step.</param>
    private bool IsWaitedFor(Fsm fsm, bool toldInEveryGame) {
        return fsm.ActiveState is { } from &&
               (GoesByPlayers(from) || ChoosesByOwnValue(from) || toldInEveryGame && IsHeld(fsm)) ||
               !toldInEveryGame && Fsm.EventData?.SentByFsm is { } sender && sender != fsm;
    }

    /// <summary>
    /// Whether a state machine waits in the state that it is in for a step of the scene host's (see
    /// <see cref="_heldOwnSteps"/>).
    /// </summary>
    private bool IsHeld(Fsm fsm) => _heldOwnSteps.TryGetValue(fsm, out var held) && held.In == fsm.ActiveStateName;

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself ends a run at the player it goes after by a
    /// way out of its state, as the creature runs past them or comes near enough to them (see <see cref="RunEndOf"/>,
    /// <see cref="RunsPastSpeed"/>). Each game takes it by itself, against the same player, whom the scene host's game
    /// chose: where the creature stops is where it gets past them, which comes out a little elsewhere only where that
    /// player moves within a moment, and what it does next goes by the scene host's again, like whether it turns round
    /// to them. Waiting for the scene host's step, it ran on past them until the step came, and was put back where the
    /// scene host's had stopped: the big pilgrim that charges ran on 0.26 s in the user's game after it had passed the
    /// partner's figure by two, as her game stood still for a moment at the hurt that it gave her there, and was put
    /// back 2.9 (the user's log of 11-29, 14:48:54.689 and 14:48:54.947; the user; the user, 11-30). Not in a state
    /// that moves it after a player all along (see <see cref="KeepsAfterAPlayer"/>).
    /// </summary>
    /// <param name="fsm">The state machine, in the state that the way goes out of.</param>
    /// <param name="eventName">The event of the way.</param>
    private bool EndsRun(Fsm fsm, string eventName) {
        if (fsm.ActiveState is not { } state) {
            return false;
        }

        var ends = RunEndOf(state, eventName);
        var creature = OwnCreatures.BodyOf(OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject);
        if (ends == RunEnd.None || KeepsAfterAPlayer(state) ||
            !creature.TryGetComponent<Rigidbody2D>(out var body)) {
            return false;
        }

        var speed = body.linearVelocity;
        return (ends & RunEnd.EitherWay) != 0 && speed.magnitude >= RunsPastSpeed ||
               (ends & RunEnd.Across) != 0 && Mathf.Abs(speed.x) >= RunsPastSpeed ||
               (ends & RunEnd.Upright) != 0 && Mathf.Abs(speed.y) >= RunsPastSpeed;
    }

    /// <summary>
    /// How a state ends a run of its creature at the player it goes after by an event: the event is sent by a look made
    /// every frame at whether the creature has passed them (CheckPassedTarget, MovedPastTargetEvent), or by a test made
    /// every frame of what such a look stored, or of the side of the player looked at every frame
    /// (CheckTargetDirection) against the side that a look as the state starts stored, as the bone flyers of the arena
    /// do.
    ///
    /// So is one sent by a test made every frame of the side of the player alone, as the creature goes the way along
    /// which that side changes, of how far the player is, like the dash of the coral warrior that ends 6 from them, or
    /// of a switch that the state works out from how far or where the player is every frame, like the swoop of the
    /// great moss flyer that ends 2 past them, where the test goes by nothing else of the players, and the state that
    /// the event goes to leads on to one state alone, as the stop after a run does: a state with several ways on picks
    /// the next move, which stays the scene host's, and so does one whose looks at the player lead elsewhere, for such
    /// a switch (see <see cref="PicksByPlayers"/>). Waiting for the scene host's step, the swoop went on until it came,
    /// and was put back by up to 9.9, 12 times in the partner's log of 11-29 (20:05:14.069 and after).
    ///
    /// A look made once, by which the state picks its way on, is a pick like any other, which stays the scene host's
    /// too: whether a creature has passed the player as it turns to charge again or stops. Found once for each state
    /// and event.
    /// </summary>
    private RunEnd RunEndOf(FsmState state, string eventName) {
        if (_runEnds.TryGetValue((state, eventName), out var ends)) {
            return ends;
        }

        var passed = new HashSet<string>();
        var across = new HashSet<string>();
        var upright = new HashSet<string>();
        var sideAtStart = new HashSet<string>();
        var distances = new HashSet<string>();
        var places = new HashSet<string>();
        var workedOut = new HashSet<string>();
        foreach (var action in state.Actions) {
            switch (action) {
                case HutongGames.PlayMaker.Actions.CheckPassedTarget { EveryFrame: true } look when GivenAPlayer(look):
                    if (look.PassedEvent?.Name == eventName) {
                        ends |= RunEnd.EitherWay;
                    }

                    AddVariable(passed, look.StoreResult);
                    break;
                case HutongGames.PlayMaker.Actions.MovedPastTargetEvent when SendsIn(action, eventName) != null:
                    ends |= RunEnd.EitherWay;
                    break;
                case HutongGames.PlayMaker.Actions.CheckTargetDirection side when GivenAPlayer(side):
                    AddVariable(side.everyFrame ? across : sideAtStart, side.rightBool);
                    AddVariable(side.everyFrame ? across : sideAtStart, side.leftBool);
                    AddVariable(side.everyFrame ? upright : sideAtStart, side.aboveBool);
                    AddVariable(side.everyFrame ? upright : sideAtStart, side.belowBool);
                    break;
                case HutongGames.PlayMaker.Actions.FloatTestToBool { everyFrame: true } test
                    when distances.Contains(test.float1.Name) || places.Contains(test.float1.Name) ||
                         places.Contains(test.float2.Name):
                    AddVariable(workedOut, test.equalBool);
                    AddVariable(workedOut, test.lessThanBool);
                    AddVariable(workedOut, test.greaterThanBool);
                    break;
                case HutongGames.PlayMaker.Actions.GetPosition { everyFrame: true } when GivenAPlayer(action):
                    places.UnionWith(VariablesOf(action, true));
                    break;
                default:
                    if (DistanceLookActionTypes.Contains(action.GetType().Name) && !GamePatcher.LooksOnce(action) &&
                        GivenAPlayer(action)) {
                        distances.UnionWith(VariablesOf(action, true));
                    }

                    break;
            }
        }

        var stops = LeadsOnToOneState(state, eventName);
        var stored = PlayerWayValuesOf(state.Fsm);
        var looked = new HashSet<string>([..across, ..upright, ..distances, ..places, ..workedOut]);
        foreach (var action in state.Actions) {
            if (!TestActionTypes.Contains(action.GetType().Name) || GamePatcher.LooksOnce(action) ||
                SendsIn(action, eventName) == null) {
                continue;
            }

            var tested = Entity.Action.FsmReader.ValueVariablesOf(action).ToList();
            var testsAcross = tested.Exists(across.Contains);
            var testsUpright = tested.Exists(upright.Contains);
            if (tested.Exists(passed.Contains) ||
                (testsAcross || testsUpright) && tested.Exists(sideAtStart.Contains)) {
                ends |= RunEnd.EitherWay;
            } else if (stops && !tested.Exists(name => stored.Contains(name) && !looked.Contains(name))) {
                ends |= testsAcross ? RunEnd.Across : RunEnd.None;
                ends |= testsUpright ? RunEnd.Upright : RunEnd.None;
                if (action is HutongGames.PlayMaker.Actions.FloatCompare && tested.Exists(distances.Contains) ||
                    tested.Exists(workedOut.Contains) && !PicksByPlayers(state, eventName, workedOut)) {
                    ends |= RunEnd.EitherWay;
                }
            }
        }

        _runEnds[(state, eventName)] = ends;
        return ends;

        static void AddVariable(HashSet<string> names, FsmBool? variable) {
            if (variable is { UseVariable: true, Name.Length: > 0 }) {
                names.Add(variable.Name);
            }
        }
    }

    /// <summary>
    /// Whether a state takes another way than that of an event, to another state, by a look at the players or by what
    /// one found, so that it picks among them by where the players are.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="eventName">The event.</param>
    /// <param name="workedOut">The switches that the state works out from how far or where the player is.</param>
    private bool PicksByPlayers(FsmState state, string eventName, HashSet<string> workedOut) {
        var stored = PlayerWayValuesOf(state.Fsm);
        var target = Array.Find(state.Transitions, way => way.EventName == eventName)?.ToState;
        return Array.Exists(
            state.Transitions,
            way => way.ToState != target && Array.Exists(
                state.Actions,
                action => SendsIn(action, way.EventName) == false &&
                          (LooksAtPlayers(action) || Entity.Action.FsmReader.ValueVariablesOf(action).Any(
                              name => stored.Contains(name) || workedOut.Contains(name)
                          ))
            )
        );
    }

    /// <summary>
    /// Whether the state that an event takes a state to leads on to one state alone, whichever of its ways it takes.
    /// </summary>
    private static bool LeadsOnToOneState(FsmState state, string eventName) {
        var way = Array.Find(state.Transitions, each => each.EventName == eventName) ??
                  Array.Find(state.Fsm.GlobalTransitions, each => each.EventName == eventName);
        return way != null && (way.ToFsmState ?? state.Fsm.GetState(way.ToState)) is { Transitions.Length: > 0 } to &&
               Array.TrueForAll(to.Transitions, each => each.ToState == to.Transitions[0].ToState);
    }

    /// <summary>
    /// Whether a state that goes by where the players are (see GoesByPlayers) goes on by an event by what its creature
    /// does itself, which each game takes by itself, as its own creature does it (the user, 11-29): every action of the
    /// state that sends the event is one of the kinds that test a number or a switch, where the creature is against a
    /// mark, what a wall or the ground does to it, or the end of a while (see <see cref="OwnWayActionTypes"/>), or
    /// sends it as it runs its course, given no player (see IsPlayerLook) and testing no value that may hold what a
    /// look at a player found, a roll or a value that each game has for itself (see ValuesNotOfItsOwn). The conch
    /// flyers of the coral patrol between two points of their own, turning as they come within a unit of one, as they
    /// look out for a player to strike at: waiting for the scene host's step to turn, they flew on past their point and
    /// were put back where the scene host's turned, 2 to 7 away, 50 times in the user's log of 11-29, and the skater of
    /// the ponds where it bumps into a wall, 3.9. A blow that takes the same way is told apart as it is made (see
    /// CoopHits), like that which breaks a stalactite as it falls. So is one that the state takes as all its actions
    /// are through, where none of them looks at a player or chooses by such a value: the spider that hangs from a roof
    /// looks once where that home of its own is, and leaps back to it. Its leap had caught the player of one game and
    /// missed them in the game that ran it, where it landed: through with its catch, it hung in the air in the first
    /// for 0.68 s, as that look waited for the step of the other, which had yet to get up from the ground there, and
    /// was put where that one stood, 3.5 away (the user's log of 12-31, 20:54:54.499). What the state picks by where
    /// the players are, at random or by such a value, stays the scene host's, and so does a way that something else
    /// tells it (see IsWaitedFor), and every way out of a state that moves the creature after a player all along (see
    /// KeepsAfterAPlayer). So does what such a pick left: a way by a test made once, after a look at the players, a
    /// test of what one found, of its health or of a value that something else gives each game (see
    /// LookedOrGivenValuesOf) that may have sent the state on elsewhere, or as the state finishes, where such a one was
    /// made once. A creature that did not evade the player near it recovers so, and the foreman of the docks, in a game
    /// that still had the lava coming where the scene host's had it gone, would go into its combo by where it stood.
    /// Found once for each state and event, but anew each time that the state machine is in the state, as it may be
    /// given something only as it goes there.
    /// </summary>
    private bool GoesOnByItself(FsmState state, string eventName) {
        if (KeepsAfterAPlayer(state)) {
            return false;
        }

        var inSince = state == state.Fsm.ActiveState ? state.RealStartTime : -1f;
        if (_goesOnByItself.TryGetValue((state, eventName), out var kept) &&
            (inSince < 0f || kept.InSince == inSince)) {
            return kept.Goes;
        }

        var values = ValuesNotOfItsOwn(state.Fsm);
        var others = LookedOrGivenValuesOf(state.Fsm);
        var facing = FacingValuesOf(state);
        var sent = false;
        var lasts = false;
        var looked = false;
        var lookedOnce = false;
        var goesByOthers = false;
        var goes = true;
        for (var at = 0; goes && at < state.Actions.Length; at++) {
            var action = state.Actions[at];
            if (action is HutongGames.PlayMaker.Actions.ReceivedDamageBase) {
                continue;
            }

            if (SendsIn(action, eventName) is not { } asItRuns) {
                if (action.Enabled &&
                    (GoesByLook(action, others) || action is HutongGames.PlayMaker.Actions.CompareHP) &&
                    !IsOwnWay(action, at, false)) {
                    goesByOthers |= Entity.Action.FsmReader.ChoosesWhereItGoes(action) || !WorksOutItself(action);
                    if (SendsElsewhere(state, action, eventName)) {
                        looked = true;
                        lookedOnce |= GamePatcher.LooksOnce(action);
                    }
                }

                continue;
            }

            var once = !asItRuns && GamePatcher.LooksOnce(action);
            sent = true;
            lasts |= !once;
            goes = IsOwnWay(action, at, asItRuns) && !(once && looked);
        }

        // One that no action sends is taken as all of them are through: not in a state machine that looks at a creature
        // that it fights, which stands a little elsewhere in each game as a player does (see CoopSave.OwnFighters)
        var finishes = eventName == FsmEvent.Finished.Name;
        goes = sent
            ? goes && (lasts || !lookedOnce || !finishes)
            : finishes && !goesByOthers && !ChoosesByOwnValue(state) && FoughtBy(state.Fsm).Count == 0;
        _goesOnByItself[(state, eventName)] = (goes, inSince);
        return goes;

        // Whether an action sends the state on by what the creature does itself
        bool IsOwnWay(FsmStateAction action, int at, bool asItRuns) {
            return (asItRuns || OwnWayActionTypes.Contains(action.GetType().Name)) && !IsPlayerLook(action) &&
                   Entity.Action.FsmReader.ValueVariablesOf(action).All(
                       name => !facing.Contains(name) &&
                               (!values.Contains(name) || WorksOutAnew(state, at, name, values))
                   );
        }
    }

    /// <summary>
    /// Whether an action sends a state on by what it finds, to another state than an event takes it to, by a way out of
    /// the state or by one that its state machine takes from anywhere.
    /// </summary>
    private static bool SendsElsewhere(FsmState state, FsmStateAction action, string eventName) {
        FsmTransition[] ways = [..state.Fsm.GlobalTransitions, ..state.Transitions];
        var target = Array.Find(ways, way => way.EventName == eventName)?.ToState;
        return Array.Exists(ways, way => way.ToState != target && SendsIn(action, way.EventName) == false);
    }

    /// <summary>
    /// The variables in which a state works out the way that its creature faces after it turned the creature to a
    /// player, which is the side that they are on, like where a boss that steps back from the player looks whether the
    /// wall is behind it (see GoesOnByItself).
    /// </summary>
    private static HashSet<string> FacingValuesOf(FsmState state) {
        var facing = new HashSet<string>();
        var faces = false;
        foreach (var action in state.Actions) {
            faces |= action.Enabled && action.GetType().Name.StartsWith("Face", StringComparison.Ordinal) &&
                     GivenAPlayer(action);
            if (faces && (action is HutongGames.PlayMaker.Actions.GetScale || WorksOutItself(action) &&
                    Entity.Action.FsmReader.ValueVariablesOf(action).Any(facing.Contains))) {
                facing.UnionWith(Entity.Action.FsmReader.ValueVariablesStoredBy(action));
            }
        }

        return facing;
    }

    /// <summary>
    /// Whether a state works out a variable anew before one of its actions goes by it, from what its creature does
    /// itself alone, whatever an action of another state stored in it, like a flyer how far it is from the point of its
    /// own patrol that it flies to, where it keeps how far the player is as it fights.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="at">Which of its actions goes by the variable.</param>
    /// <param name="name">The variable.</param>
    /// <param name="values">The variables of the state machine that may hold something else (see ValuesNotOfItsOwn).
    /// </param>
    private static bool WorksOutAnew(FsmState state, int at, string name, HashSet<string> values) {
        var anew = false;
        for (var i = 0; i < state.Actions.Length; i++) {
            var action = state.Actions[i];
            if (!Entity.Action.FsmReader.ValueVariablesStoredBy(action).Contains(name)) {
                continue;
            }

            if (!WorksOutItself(action) || Entity.Action.FsmReader.ValueVariablesOf(action).Any(
                    each => each != name && values.Contains(each)
                )) {
                return false;
            }

            anew |= i < at && (action.GetType().Name.StartsWith("Get", StringComparison.Ordinal) ||
                               action is HutongGames.PlayMaker.Actions.CheckTargetDirection);
        }

        return anew;
    }

    /// <summary>
    /// Whether an action works out what it stores from what it is given alone, and is given no player (see
    /// <see cref="OwnValueActionTypes"/>, <see cref="OwnWayActionTypes"/>, IsPlayerLook).
    /// </summary>
    private static bool WorksOutItself(FsmStateAction action) {
        var kind = action.GetType().Name;
        return (OwnValueActionTypes.Contains(kind) || OwnWayActionTypes.Contains(kind)) && !IsPlayerLook(action);
    }

    /// <summary>
    /// Whether an action is given an event to send its state on with: null for one that is not, true for one that
    /// sends it only as it runs its course, as it finishes or as its animation ends or comes to a frame, and false for
    /// one that sends it as it finds something.
    /// </summary>
    private static bool? SendsIn(FsmStateAction action, string eventName) {
        bool? sends = null;
        foreach (var field in EventFieldsOf(action.GetType())) {
            var given = field.GetValue(action) switch {
                FsmEvent each => each.Name == eventName,
                FsmEvent[] events => Array.Exists(events, each => each?.Name == eventName),
                _ => false
            };
            if (given) {
                sends = (sends ?? true) && IsCourseField(field.Name);
            }
        }

        if (Array.Exists(
                NamedEventFieldsOf(action.GetType()),
                field => field.GetValue(action) is FsmString { IsNone: false } named && named.Value == eventName
            )) {
            sends = false;
        }

        return sends;

        static bool IsCourseField(string name) {
            return name.Equals("finishEvent", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("animationCompleteEvent", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("animationTriggerEvent", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The fields of a kind of look that hold the name of an event that it sends its state on with (see
    /// <see cref="NamedEventLookTypes"/>), and none of any other kind.
    /// </summary>
    private static FieldInfo[] NamedEventFieldsOf(Type type) {
        if (!NamedEventFields.TryGetValue(type, out var fields)) {
            fields = NamedEventLookTypes.Contains(type.Name)
                ? Array.FindAll(
                    type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                    field => field.FieldType == typeof(FsmString) &&
                             field.Name.EndsWith("Event", StringComparison.OrdinalIgnoreCase)
                )
                : [];
            NamedEventFields[type] = fields;
        }

        return fields;
    }

    /// <summary>
    /// The variables of a state machine of a creature that every game runs by itself that may hold what a look at a
    /// player found, a roll, or a value that each game has for itself (see <see cref="OwnValuesOf"/>): every one that
    /// an action may store in that does not work out what it stores from what it is given alone (see
    /// <see cref="WorksOutItself"/>), and every one in which an action that does stores what it works out from one of
    /// them. Not one that an action only reads: the bells that the beast of the bellways throws up waited at the ground
    /// for the scene host's step, as something is put at the height of it too, and so did the stalactites of the great
    /// moss flyer, the cages that come down in the arena of the great bone flyer and the giant driller at the wall that
    /// it flies to, and were put back by up to 7.5, 14.5, 16.6 and 32.9 (the logs of 11-29). Found once for each state
    /// machine.
    /// </summary>
    private HashSet<string> ValuesNotOfItsOwn(Fsm fsm) {
        if (_valuesNotOfItsOwn.TryGetValue(fsm, out var values)) {
            return values;
        }

        values = [..OwnValuesOf(fsm)];
        foreach (var (machine, variable) in RoomSetValues(fsm.GameObject.scene)) {
            if (machine == fsm.Name) {
                values.Add(variable);
            }
        }

        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (!WorksOutItself(action)) {
                    values.UnionWith(Entity.Action.FsmReader.ValueVariablesStoredBy(action));
                }
            }
        }

        AddWorkedOut(fsm, values);
        _valuesNotOfItsOwn[fsm] = values;
        return values;
    }

    /// <summary>
    /// The variables of a state machine of a creature that every game runs by itself that may hold what a look at the
    /// players found (see PlayerWayValuesOf) or a value that something else gives each game (see GivenValuesOf), and
    /// what it works out from one of them, like whether the player is far off. Found once for each state machine.
    /// </summary>
    private HashSet<string> LookedOrGivenValuesOf(Fsm fsm) {
        if (!_lookedOrGivenValues.TryGetValue(fsm, out var values)) {
            values = [..PlayerWayValuesOf(fsm), ..GivenValuesOf(fsm)];
            AddWorkedOut(fsm, values);
            _lookedOrGivenValues[fsm] = values;
        }

        return values;
    }

    /// <summary>
    /// Adds to some variables of a state machine every one in which an action that works out what it stores from what
    /// it is given alone (see <see cref="WorksOutItself"/>) stores what it works out from one of them.
    /// </summary>
    private static void AddWorkedOut(Fsm fsm, HashSet<string> values) {
        var worked = new List<(string[] Given, string[] Stored)>();
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                var stored = Entity.Action.FsmReader.ValueVariablesStoredBy(action).ToArray();
                if (stored.Length > 0 && WorksOutItself(action)) {
                    worked.Add((Entity.Action.FsmReader.ValueVariablesOf(action).ToArray(), stored));
                }
            }
        }

        for (var more = true; more;) {
            more = false;
            foreach (var (given, stored) in worked) {
                if (given.Any(values.Contains) && !stored.All(values.Contains)) {
                    values.UnionWith(stored);
                    more = true;
                }
            }
        }
    }

    /// <summary>
    /// Whether an action looks at a player: one of the kinds that do whatever they are given (see
    /// <see cref="PlayerLookActionTypes"/>), one that feels what touches it, one that looks at what the player of the
    /// game has (see LooksAtWhatPlayerHas), or one that is given a player (see GivenAPlayer).
    /// </summary>
    private static bool IsPlayerLook(FsmStateAction action) {
        var kind = action.GetType().Name;
        return PlayerLookActionTypes.Contains(kind) || kind.StartsWith("Trigger", StringComparison.Ordinal) ||
               kind.StartsWith("Collision", StringComparison.Ordinal) || LooksAtWhatPlayerHas(action) ||
               GivenAPlayer(action);
    }

    /// <summary>
    /// Whether an action is given a player in an object of it: by how the state is made, a variable named for a player
    /// (see GamePatcher.IsTargetVariableName), or no object where the game points it at the player its creature goes
    /// after (see Entity.Action.ActionRegistry.IsRetargeted); or as it holds now a player, something one carries, or
    /// the camera that follows this game's player.
    /// </summary>
    private static bool GivenAPlayer(FsmStateAction action) {
        var type = action.GetType();
        if (!GivenObjectFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => (field.FieldType == typeof(FsmOwnerDefault) || field.FieldType == typeof(FsmGameObject)) &&
                         !field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)
            );
            GivenObjectFields[type] = fields;
        }

        var retargeted = Entity.Action.ActionRegistry.IsRetargeted(type.Name);
        foreach (var field in fields) {
            var held = field.GetValue(action) switch {
                FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner => owner.GameObject,
                FsmGameObject { IsNone: false } each => each,
                _ => null
            };
            if (held == null) {
                continue;
            }

            // Nothing yet, in a variable or not, is where the game points it at the player as the action starts (see
            // GamePatcher.ShouldWriteDirectTarget; review of 26d9231)
            if (held.UseVariable && GamePatcher.IsTargetVariableName(held.Name) || held.Value == null && retargeted) {
                return true;
            }

            if (held.Value is { } thing && thing != null && IsPlayersThing(thing)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object is a player, a figure of one, something one carries, or the camera that follows this game's
    /// player, which each game has for its own player.
    /// </summary>
    private static bool IsPlayersThing(GameObject thing) {
        var hero = HeroController.SilentInstance;
        var cameras = GameCameras.instance;
        return PlayerTargetRegistry.IsHeroLikeObject(thing) ||
               hero != null && thing.transform.IsChildOf(hero.transform) ||
               cameras != null && thing.transform.IsChildOf(cameras.transform);
    }

    /// <summary>
    /// The variables that the machines of a room that run by the scene host's word set on other state machines, by the
    /// name of the state machine and of the variable (see CoopSave.PacedMachines, CoopSave.DirectedFights), and those
    /// that the creatures of the room that every game runs by itself, and their parts, set so, found once for the room
    /// (the room's creatures are taken as it loads, see OwnCreatures.Take). Not what one of them marks what it makes
    /// with, which every game's does alike (see <see cref="MarksWhatItMakes"/>).
    /// </summary>
    private HashSet<(string Fsm, string Variable)> MachineSetValues(UnityEngine.SceneManagement.Scene room) {
        if (_machineSetValues.TryGetValue(room.name, out var set)) {
            return set;
        }

        set = [];
        foreach (var machine in RoomParts.All<PlayMakerFSM>(room)) {
            if (FindMachineKind(machine.gameObject, machine.FsmName) == null &&
                OwnCreatures.Owning(machine.gameObject) == null) {
                continue;
            }

            foreach (var each in StatesOf(machine)) {
                foreach (var action in each.Actions) {
                    if (VariableSetOnAnother(action) is { } written && !MarksWhatItMakes(each, action)) {
                        set.Add(written);
                    }
                }
            }
        }

        _machineSetValues[room.name] = set;
        return set;
    }

    /// <summary>
    /// The variables that any state machine of a loaded room sets on other state machines, by the name of the state
    /// machine and of the variable: a zone of the room that each game runs for its own player may set what a creature
    /// tests, as a player comes into it (see ValuesNotOfItsOwn). Found once for the room.
    /// </summary>
    private HashSet<(string Fsm, string Variable)> RoomSetValues(UnityEngine.SceneManagement.Scene room) {
        if (_roomSetValues.TryGetValue(room.name, out var set)) {
            return set;
        }

        set = [];
        foreach (var machine in RoomParts.All<PlayMakerFSM>(room)) {
            foreach (var each in StatesOf(machine)) {
                foreach (var action in each.Actions) {
                    if (VariableSetOnAnother(action) is { } written) {
                        set.Add(written);
                    }
                }
            }
        }

        _roomSetValues[room.name] = set;
        return set;
    }

    /// <summary>
    /// The states of a state machine of a room, those of its template where it has one: it is built from that only as
    /// it is first switched on (PlayMakerFSM.Init), and holds a stand-in without them until then (review of 26d9231).
    /// Those of a template are made to be read first (see Entity.Action.FsmReader.ReadableFsmOf).
    /// </summary>
    private static FsmState[] StatesOf(PlayMakerFSM machine) {
        return machine.FsmTemplate != null
            ? Entity.Action.FsmReader.ReadableFsmOf(machine.FsmTemplate).States
            : machine.FsmStates;
    }

    /// <summary>
    /// Whether an action sets a value that is written in it on what its state makes, as every game's does on its own:
    /// the beast of the abyss marks each of its flies so, as it makes them, as one that comes back from its death. One
    /// that a player had struggled free of, which kills it, waited at the end of its death for a step of the scene
    /// host's in the other game, which let go of that step, as the fly was dead there: it came back in one game alone
    /// (both logs of 12-26, 22:33:08.468).
    /// </summary>
    private static bool MarksWhatItMakes(FsmState state, FsmStateAction action) {
        var (on, value) = action switch {
            HutongGames.PlayMaker.Actions.SetFsmBool set => (set.gameObject, (NamedVariable) set.setValue),
            HutongGames.PlayMaker.Actions.SetFsmInt set => (set.gameObject, set.setValue),
            HutongGames.PlayMaker.Actions.SetFsmFloat set => (set.gameObject, set.setValue),
            _ => (null, null)
        };
        return value is { UseVariable: false } && on?.GameObject is { UseVariable: true } made && state.Actions.Any(
            each => each is HutongGames.PlayMaker.Actions.CreateObject or
                        HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPool &&
                    ToldValues.ObjectsStoredBy(each).Contains(made.Name)
        );
    }

    /// <summary>
    /// The state machine and the variable of it that an action sets a switch or a number of, or adds to a number of,
    /// on another state machine than its own, or null for an action that sets none.
    /// </summary>
    private static (string Fsm, string Variable)? VariableSetOnAnother(FsmStateAction action) {
        var (fsmName, variableName) = action switch {
            HutongGames.PlayMaker.Actions.SetFsmBool set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.SetFsmInt set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.SetFsmFloat set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.FsmIntAdd add => (add.fsmName, add.variableName),
            _ => (null, null)
        };
        return fsmName?.Value is { Length: > 0 } fsm && variableName?.Value is { Length: > 0 } variable
            ? (fsm, variable)
            : null;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself makes moves of it: one with a state that
    /// goes by where the players are, whose steps tell where the creature is as it makes a move, the only ones that may
    /// put it where the scene host's is (the user, 11-18). One that makes none, like the count of the knight's stun,
    /// took a step of the scene host's at each blow, which put the creature where the scene host's was as it counted
    /// the blow there, a moment on in its move and before the knockback of a blow of this game's player there (the
    /// user, 11-18; the user's log: 33 of the 67 puts of a unit or more were the count's). Nor does one that only
    /// watches the players for the moves of another, like how long a player stands above a roach, whose own state
    /// machine reads it as it makes its moves (see <see cref="OnlyWatches"/>): it went in and out as a player came over
    /// and left, and put the roach where the scene host's was each time, in the middle of its moves, once 29.1 away
    /// (the partner's log of 11-28, 16:39:43.675).
    /// </summary>
    private bool MakesMoves(Fsm fsm) {
        if (!_makesMoves.TryGetValue(fsm, out var makes)) {
            makes = fsm.States.Any(HasLookAtPlayers) && !OnlyWatches(fsm);
            _makesMoves[fsm] = makes;
        }

        return makes;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself is of the kinds of actions alone that look
    /// where the players are and do nothing to the body of their creature (see <see cref="WatchingActionTypes"/>), or
    /// that do what they do to another object (see <see cref="ActsOnAnotherObject"/>), which moves nothing of it: the
    /// shield of the guard with the spear and shield, which its own state machine holds up while the guard faces the
    /// player it goes after, put the guard where the scene host's was each time it turned to or from them, in the
    /// middle of its moves, up to 3.7 away (the user's log of 11-29, 14:39:15.766; the user). The silk sucker's suck,
    /// which puts its threads and their glow on the player it sucks, put it 0.7 to 3.1 away every quarter of a second
    /// while it sucked (the user's log of 11-29, 14:48:05.851 on). The roach keeper's guard against nails from below,
    /// up as the player it goes after comes under it, put it 1.0 away (the user's log of 11-28, 16:43:59.927). And the
    /// shots of a mosquito, which the state that fires it off tells it before it does, set it going as it went before
    /// that, and so stopped it (from the game's files, 12-01). So did what throws seekers at a player who stays over
    /// the head of a boss, which the head's own state machine tells to stop as its charge starts: the head lost the
    /// speed that it draws back with first in the game that followed, 16 of its charges of one kind ended 9 further on
    /// there and 7 of 8 of the other kind 7 further, and it was at the wall 0.4 to 0.9 s sooner, and so were the rocks
    /// that it brings down (both logs of 12-21). And so did what lays the ring of slashes of the boss of the bell
    /// tower, which its stun tells to stop before it throws the boss off: 2 of 7 stuns went another way or nowhere in
    /// the game that followed, up to 16 apart (two test games, 2027-01-01).
    /// </summary>
    private static bool OnlyWatches(Fsm fsm) {
        return fsm.States.All(
            state => state.Actions.All(
                action => WatchingActionTypes.Contains(action.GetType().Name) || ActsOnAnotherObject(action) ||
                          action is HutongGames.PlayMaker.Actions.SendMessage {
                              functionCall.FunctionName: NailImmunityMessage
                          }
            )
        );
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself looks at a player and only shows the
    /// creature by it (see <see cref="ShowingActionTypes"/>), while the creature's own one makes its moves: the one
    /// that turns a flyer of the pirates to the player it goes after and plays how it flies. Each game runs it by
    /// itself, at the player whom the creature goes after in every game. Its steps were the scene host's before and put
    /// the flyer where that one was at each turn and each change of how it flew, also in the middle of a move that it
    /// played here by itself: three times within one slash, 1.0, 1.6 and 2.8 away, as its clip of flying began there
    /// (the partner's log of 12-12, 20:27:53.955 on; the user).
    /// </summary>
    private bool OnlyShows(Fsm fsm) {
        if (!_onlyShows.TryGetValue(fsm, out var shows)) {
            shows = fsm.States.Any(HasLookAtPlayers) && fsm.States.All(
                state => state.Actions.All(action => ShowingActionTypes.Contains(action.GetType().Name))
            );
            _onlyShows[fsm] = shows;
        }

        return shows;
    }

    /// <summary>
    /// Whether an action does what it does to another object than its creature and the object of its state machine,
    /// as one of the kinds that do it to the object they are given alone (see <see cref="ObjectActionTypes"/>).
    /// </summary>
    private static bool ActsOnAnotherObject(FsmStateAction action) {
        return ObjectActionTypes.Contains(action.GetType().Name) && IsGivenAnotherObject(action);
    }

    /// <summary>
    /// Whether the object that an action is given is another than its creature and the object of its state machine.
    /// </summary>
    private static bool IsGivenAnotherObject(FsmStateAction action) {
        var type = action.GetType();
        if (!ObjectFields.TryGetValue(type, out var field)) {
            field = type.GetField(
                "gameObject", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase
            );
            ObjectFields[type] = field;
        }

        var owner = action.Fsm.GameObject;
        var thing = field?.GetValue(action) switch {
            FsmOwnerDefault each => action.Fsm.GetOwnerDefaultTarget(each),
            FsmGameObject each => each.Value,
            _ => owner
        };
        return thing != owner && thing != (OwnCreatures.Owning(owner) ?? owner);
    }

    /// <summary>
    /// Whether a creature that every game runs by itself goes on from a step of the scene host's as the scene host's
    /// did, turned, as fast, falling and walking as there, and put where that one was, unless it stays where it is (see
    /// <see cref="StaysWhereItIs"/>): a step of a state machine that makes its moves (see MakesMoves), which no blow of
    /// another player than the scene host's set off there. The game takes what a blow sets off at once, the stun that
    /// it counts too, as the knockback of the blow starts, which moves the creature only over the next moment: as it
    /// was there as it took such a step is as it was before the knockback. The game of the player who struck had the
    /// blow and its knockback a moment before the step came, and so had every other game, which that player's game told
    /// of the blow at once: each goes on from such a step as its creature goes (the user, 11-19). So does a thing that
    /// makes no moves, at a step that another creature told it to take, which had put it in place for it there (see
    /// <see cref="IsThrown"/>), and whatever a member who has just come in finds, which their room put where it starts.
    /// </summary>
    private bool MovesAt(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount == OwnToldPart || MakesMoves(fsm) && update.PartCount != OwnStruckPart ||
               IsThrown(fsm, update);
    }

    /// <summary>
    /// Whether a step of the scene host's is that of a thing that makes no moves by itself, as another creature told it
    /// to go there (see <see cref="ToldKey"/>, <see cref="MakesNoMoves"/>), like what a boss puts in place and throws.
    /// </summary>
    private bool IsThrown(Fsm fsm, CoopSaveUpdate update) {
        return update is { PartCount: 0, Key: ToldKey } && MakesNoMoves(fsm.GameObject);
    }

    /// <summary>
    /// Whether a creature that every game runs by itself takes a step of the scene host's that it goes on from as that
    /// one did (see <see cref="MovesAt"/>) where it is here: a step that a blow of the scene host's player set off
    /// there or that strikes back at a blow, but of one out of sight here (see <see cref="IsUnseen"/>), and one whose
    /// move puts it at a place of its own (see <see cref="KeepsItsPlace"/>). Any other is put where that one was,
    /// however near: one within 3 of it kept its place before, drifted a little at each move and was set back by 3 and
    /// more at once (the user, 12-04). The knight that a slash of the user's stunned in its run-up had run on past the
    /// user in the partner's game, faced the other way there and was thrown off the other way into its stun (the
    /// partner's log of 11-19, 20:39:14.575; the user): it faces as there now, and looks at the player beside it as
    /// there.
    ///
    /// A part that hangs on its creature with no body of its own is put nowhere (see OwnCreatures.HangsOn), also for a
    /// member who has just come in: the head of a great machine swings on its neck by a round of its own, and at its
    /// steps was put up to 1.9 off its neck, where it was in the other game's room, and stayed beside it until the next
    /// (the partner's log of 12-27, 21:00:15.270).
    /// </summary>
    private bool StaysWhereItIs(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount is OwnHostStruckPart or OwnStrikeBackPart && !IsUnseen(fsm.GameObject) ||
               KeepsItsPlace(fsm, update) || OwnCreatures.HangsOn(fsm.GameObject);
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is left where it is here as it takes a step of the scene
    /// host's that it would be put at: as it stays where it is (see <see cref="StaysWhereItIs"/>), or as it would touch
    /// the local player there (see <see cref="WouldTouchAt"/>). It then makes the move from where it is, and a later
    /// move puts it there. Not where a member who has just come in is told of it, nor in a catch, which plays where the
    /// player it holds is, nor a thing that is thrown (see <see cref="IsThrown"/>), which lies away from the room here.
    /// </summary>
    private bool StaysAtPut(Fsm fsm, CoopSaveUpdate update) {
        if (StaysWhereItIs(fsm, update)) {
            return true;
        }

        if (update.PartCount == OwnToldPart || !MovesAt(fsm, update) && !IsSetOntoItsWay(fsm) ||
            IsThrown(fsm, update) || IsOfACatch(fsm, update)) {
            return false;
        }

        var creature = fsm.GameObject;
        var place = new Vector2(update.Values[0], update.Values[1]);
        if (!WouldTouchAt(creature, place)) {
            return false;
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' stays where it is here for '{update.StateName}' of " +
            $"'{fsm.Name}': put where the scene host's was, " +
            $"{Vector2.Distance(OwnCreatures.BodyOf(creature).position, place):F1} away, it would touch the local player"
        );
        return true;
    }

    /// <summary>
    /// Whether a creature in a fight starts a move with a step of the scene host's that it takes by itself, as it
    /// picked that move at random by the same dice as there: it is put level with the scene host's there, like at a
    /// move that looks where the players are, which waits for that game's (the user, 12-22). What goes round by itself
    /// outside a fight is made level as it goes on (see CoopSave.OwnRounds). A hunter that was stunned in the air came
    /// down 4.7 from where it did there, and leapt, dived and called its spikes up there for 3.3 s (two test games,
    /// 12-23).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="left">The state that it leaves with the step.</param>
    /// <param name="update">The step of the scene host's.</param>
    private bool StartsPickedMove(Fsm fsm, string? left, CoopSaveUpdate update) {
        return update.PartCount == 0 && FoughtLately(fsm.GameObject) && fsm.GetState(left) is { } from &&
               GamePatcher.PicksAMove(from) && MovesAt(fsm, update) && !TurnsByItself(fsm.GameObject, update) &&
               !StaysAtPut(fsm, update);
    }

    /// <summary>
    /// Whether a creature here, put at a place where another game has it, would touch the local player there with a
    /// part of it that hurts them (see Catches.WouldTouchTheLocalPlayer): it is not put there, and goes on from where
    /// it is, at the start of a move (see <see cref="StaysAtPut"/>), in one after a player (see CoopSave.OwnFollows),
    /// at what something outside told it (see <see cref="StaysNear"/>) and where it is moved on by as much as it is
    /// late (see CoopSave.OwnCatchUp). Of the hurts of the user's game of 12-05 that came after a creature was put half
    /// a unit and more, four came from its body within 0.06 s, after a put of up to 4.6 (19:36:40.668) (the user,
    /// 12-06; of a creature after the partner that is put more than 3 units off, onto a player who stands by, 12-22).
    /// Not asked where a member who has just come in is told where it is, in a catch or another move that a player's
    /// game leads, which plays where that player is, nor of a thing that flies by itself and goes off where it hit a
    /// player (see <see cref="IsFlyingThing"/>).
    /// </summary>
    private static bool WouldTouchAt(GameObject creature, Vector2 place) {
        var by = place - (Vector2) OwnCreatures.BodyOf(creature).position;
        return by.sqrMagnitude >= 0.0001f && Catches.WouldTouchTheLocalPlayer(creature, by);
    }

    /// <summary>
    /// Whether a step of the scene host's takes a creature that every game runs by itself through a catch of a player,
    /// or another move that the game of the player it acts on leads (see CoopSave.OwnLedMoves): it plays where the
    /// scene host's was, as that player is there with it.
    /// </summary>
    private bool IsOfACatch(Fsm fsm, CoopSaveUpdate update) {
        return _ledMoves.ContainsKey(fsm) || CatchStateOf(fsm, fsm.GetState(update.StateName)) != null;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is near enough to where that of another game was, as something
    /// outside told it of something there, to be told the same where it is here (see <see cref="OwnCreatureNear"/>; the
    /// user, 12-01), or would touch the local player there (see <see cref="WouldTouchAt"/>). Not one out of sight here
    /// (see <see cref="IsUnseen"/>). What is wrong of where it is does not grow: it is put where the scene host's was
    /// as it makes its next move (see <see cref="StaysWhereItIs"/>).
    /// </summary>
    private static bool StaysNear(GameObject creature, CoopSaveUpdate update) {
        var place = new Vector2(update.Values[0], update.Values[1]);
        return !IsUnseen(creature) &&
               (Vector2.Distance(OwnCreatures.BodyOf(creature).position, place) <= OwnCreatureNear ||
                WouldTouchAt(creature, place));
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is out of sight here, its picture switched off, like one under
    /// the ground or in the middle of a leap out of the room: nobody sees it put where the scene host's was, and what
    /// it does next comes out there, as a stun or a corpse.
    /// </summary>
    private static bool IsUnseen(GameObject creature) {
        return creature.TryGetComponent<Renderer>(out var look) && !look.enabled;
    }

    /// <summary>
    /// Whether a step of the scene host's that a creature goes on from as the scene host's did (see MovesAt) leaves it
    /// where it is, however far from there, and leant as it is, as its move puts it at a place of its own (see
    /// <see cref="PutsItselfOnItsWay"/>): not one that tells a member who has just come in where it is.
    /// </summary>
    private bool KeepsItsPlace(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount != OwnToldPart && MovesAt(fsm, update) && PutsItselfOnItsWay(fsm, update.StateName);
    }

    /// <summary>
    /// Whether a step of the scene host's into a state takes a state machine, on the one way that it goes on from there
    /// by itself and through no state whose way on the others wait for, to an action that puts its creature at a place
    /// of its own, as a whole: a place in the values of its state machine, which come as in every game, or by where a
    /// part of its own is, which is where it is there too, and none that an action on the way found by where a player
    /// is or where it is itself (see <see cref="FindsAPlace"/>). The move takes it there from where it is here, as from
    /// where it was there: put where the scene host's was as the step came, a blade of the boss at the end of the
    /// second act, a moment behind, still on its way back to its hand here as its next strike came, jumped to where it
    /// was there, up to 9.7 away, and flew from there to where it strikes from, which its hand had set as there (the
    /// partner's log of 11-22, 20:48:39.133; the user, 11-23).
    /// </summary>
    private bool PutsItselfOnItsWay(Fsm fsm, string stateName) {
        if (!_putsItself.TryGetValue((fsm, stateName), out var puts)) {
            puts = PutsItselfAtItsOwnPlace(fsm, stateName);
            _putsItself[(fsm, stateName)] = puts;
        }

        return puts;
    }

    /// <summary>
    /// See <see cref="PutsItselfOnItsWay"/>: what an action on the way finds of where a player or the creature itself
    /// is, and what the actions after it work out from that, is followed to the first action that puts the creature
    /// at a place.
    /// </summary>
    private bool PutsItselfAtItsOwnPlace(Fsm fsm, string stateName) {
        var owner = fsm.GameObject;
        var found = new HashSet<string>();
        var seen = new HashSet<FsmState>();
        for (var state = fsm.GetState(stateName); state != null && seen.Count < MaxWayInSteps && seen.Add(state);) {
            foreach (var action in state.Actions) {
                if (!action.Enabled) {
                    continue;
                }

                if (PlaceItPutsItselfAt(action, owner) is { } place) {
                    return !place.Exists(found.Contains);
                }

                if (FindsAPlace(action, owner) || VariablesOf(action, false).Any(found.Contains)) {
                    found.UnionWith(VariablesOf(action, true));
                }
            }

            var ways = state.Transitions.Where(each => TakenByItself(state, each)).ToList();
            if (GoesByPlayers(state) || ChoosesByOwnValue(state) || ways.Count != 1) {
                return false;
            }

            state = ways[0].ToFsmState ?? fsm.GetState(ways[0].ToState);
        }

        return false;
    }

    /// <summary>
    /// The variables of the place where an action puts the creature whose state machine runs it, at once or over a
    /// while, as a whole and not only along one side, or null for an action that does not: none for a place that the
    /// action is given as it is.
    /// </summary>
    private static List<string>? PlaceItPutsItselfAt(FsmStateAction action, GameObject owner) {
        var (thing, place) = action switch {
            HutongGames.PlayMaker.Actions.SetPosition set => (set.gameObject, WholePlace(set.vector, set.x, set.y)),
            HutongGames.PlayMaker.Actions.SetPosition2d set => (set.gameObject, WholePlace(set.vector, set.x, set.y)),
            HutongGames.PlayMaker.Actions.AnimatePositionTo animate => (animate.gameObject,
                animate.toValue.IsNone ? null : new NamedVariable[] { animate.toValue }),
            _ => ((FsmOwnerDefault?) null, (NamedVariable[]?) null)
        };
        if (thing == null || place == null || action.Fsm.GetOwnerDefaultTarget(thing) != owner) {
            return null;
        }

        return place.Where(each => each.UseVariable && each.Name.Length > 0).Select(each => each.Name).ToList();
    }

    /// <summary>
    /// The variables of a place that an action is given as a whole or along both sides, or null for one that it is
    /// given only along one side, or not at all.
    /// </summary>
    private static NamedVariable[]? WholePlace(NamedVariable whole, FsmFloat x, FsmFloat y) {
        return !whole.IsNone || !x.IsNone && !y.IsNone ? [whole, x, y] : null;
    }

    /// <summary>
    /// Whether what an action keeps may come of something that each game has elsewhere: where a player is, by an action
    /// that looks at the players (see <see cref="LooksAtPlayers"/>), or anything that it reads of the creature itself,
    /// like where it is or what a ray cast from it hits, or of a thing that is not its own. What it reads of a part of
    /// its own, like where the hand of a blade is, is as there (review of 06e0bad: only where a thing is counted).
    /// </summary>
    private static bool FindsAPlace(FsmStateAction action, GameObject owner) {
        if (LooksAtPlayers(action)) {
            return true;
        }

        var creature = OwnCreatures.Owning(owner);
        foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            if (field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            GameObject? thing;
            switch (field.GetValue(action)) {
                case FsmOwnerDefault each:
                    thing = action.Fsm.GetOwnerDefaultTarget(each);
                    break;
                case FsmGameObject { IsNone: false } each:
                    thing = each.Value;
                    break;
                default:
                    continue;
            }

            if (thing == null || thing == owner || OwnCreatures.Owning(thing) != creature) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The variables that an action is given, or of those only the ones that it keeps what it works out in: where it
    /// keeps a result, like storeResult, the one that it works on, like floatVariable, and every one of an action that
    /// reads something, like where a thing is, but for how deep a thing is, which is no place.
    /// </summary>
    private static IEnumerable<string> VariablesOf(FsmStateAction action, bool kept) {
        var type = action.GetType();
        var reads = type.Name.StartsWith("Get", StringComparison.Ordinal);
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            if (field.GetValue(action) is not NamedVariable { UseVariable: true, Name.Length: > 0 } variable ||
                kept && field.Name.Equals("z", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            if (!kept || reads || field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase) ||
                field.Name.EndsWith("Result", StringComparison.OrdinalIgnoreCase) ||
                field.Name.EndsWith("Variable", StringComparison.OrdinalIgnoreCase)) {
                yield return variable.Name;
            }
        }
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself gets by itself from the state it is in to a
    /// state that the scene host's went to: by ways that the states take by what they do themselves, as their actions
    /// finish or as one of them sends them on, through no state whose way on the others wait for (see IsWaitedFor) but
    /// by the end of the run at the player it goes after that it is in now (see EndsRun), and into none that picks a
    /// part of the room or puts something where the player is, whose way in waits for the scene host's step (see
    /// PicksAPart, PlacesByPlayer). Not by a way out of the state it is in that only tests as the state starts take,
    /// which are through here, as the great bone flyer goes on slamming where the scene host's ended (see
    /// TestsOnlyAtStart). It is a moment behind, and goes the same way as fast. Kept to get to by itself, a step into a
    /// state that puts something where the player is would stand where its way in was held, as a state finishes only
    /// once, until the scene host's next step or a second later, and then jump on through it (review of eac9c4f).
    /// Or it gets there by a way that another state machine is on its way here to tell it (see
    /// <see cref="ToldOnTheWay"/>). A way that a thing touched it on there it takes by itself as it touches the thing
    /// here too (see <see cref="ThingTouchKey"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="stateName">The state.</param>
    /// <param name="step">The step that goes into it, for one that has just come.</param>
    private bool ReachesByItself(Fsm fsm, string stateName, CoopSaveUpdate? step = null) {
        var touched = step is { PartCount: 0, Key: ThingTouchKey };
        return Reaches(fsm, stateName, [], touched) ||
               ToldOnTheWay(fsm, step) is { Count: > 0 } told && Reaches(fsm, stateName, told, touched);
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself gets from the state it is in to another
    /// (see <see cref="ReachesByItself"/>), with the events that it is told on the way, each of which takes it on
    /// whatever its state goes by. Back into the state that it is in once it has gone all its round (see
    /// <see cref="GoesRound"/>).
    /// </summary>
    private bool Reaches(Fsm fsm, string stateName, HashSet<string> told, bool touched = false) {
        return fsm.ActiveState is { } from && !_heldOwnSteps.ContainsKey(fsm) &&
               (WayOnLeadsTo(fsm, from, stateName, told, true, touched) ||
                from.Name == stateName && GoesRound(fsm, from));
    }

    /// <summary>
    /// Whether a thing touched a state machine of a creature that every game runs by itself into a state in the scene
    /// host's game, by a step of that game's that it keeps to get to by itself (see <see cref="ThingTouchKey"/>): it
    /// gets there by itself as it touches the thing here too, and on from there.
    /// </summary>
    private bool KeptAsTouchedInto(Fsm fsm, string stateName) {
        return _keptOwnSteps.TryGetValue(fsm, out var kept) && kept.Exists(
            each => each.Step is { PartCount: 0, Key: ThingTouchKey } step && step.StateName == stateName
        );
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes on from a state to another by the ways
    /// that its states take by what they do themselves (see <see cref="ReachesByItself"/>), with the events that it is
    /// told on the way: from the state that it is in, whose run at the player it goes after it ends by itself (see
    /// EndsRun), or from the state of a step of the scene host's (see <see cref="PassedOnItsWay"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="from">The state that it goes on from.</param>
    /// <param name="stateName">The state that it goes on to.</param>
    /// <param name="told">The events that it is told on the way.</param>
    /// <param name="isIn">Whether it is in the state that it goes on from.</param>
    /// <param name="touched">Whether a thing touched it into the state that it goes on to there.</param>
    /// <param name="most">How many states are looked at at most.</param>
    private bool WayOnLeadsTo(
        Fsm fsm,
        FsmState from,
        string stateName,
        HashSet<string> told,
        bool isIn,
        bool touched = false,
        int most = MaxWayInSteps
    ) {
        var seen = new HashSet<FsmState> { from };
        var next = new Queue<FsmState>();
        next.Enqueue(from);
        while (next.Count > 0) {
            var state = next.Dequeue();

            // Out of a state that goes by where the players are, only by the end of the run at the player it goes after
            // that it is in now, or by a way that the state takes by what the creature does itself, which each game
            // takes by itself (see EndsRun, GoesOnByItself). So goes a way that a touch alone takes it on into a state
            // that a thing touched it into there, as it touches the thing here too (see ThingTouchKey)
            var byValue = ChoosesByOwnValue(state);
            var byPlayers = GoesByPlayers(state);
            IEnumerable<FsmTransition> ways = told.Count == 0
                ? state.Transitions
                : state.Transitions.Concat(fsm.GlobalTransitions.Where(each => told.Contains(each.EventName)));
            foreach (var transition in ways) {
                if ((transition.ToFsmState ?? fsm.GetState(transition.ToState)) is not { } to) {
                    continue;
                }

                var byTouch = (touched && to.Name == stateName || KeptAsTouchedInto(fsm, to.Name)) &&
                              SentByTouchAlone(state, transition.EventName);
                if (!told.Contains(transition.EventName) &&
                    (!byTouch &&
                     (byValue || byPlayers && !(isIn && state == from && EndsRun(fsm, transition.EventName)) &&
                      !GoesOnByItself(state, transition.EventName) || !TakenByItself(state, transition)) ||
                     state == from && TestsOnlyAtStart(state, transition.EventName) || PicksAPart(to) ||
                     PlacesByPlayer(to))) {
                    continue;
                }

                if (to.Name == stateName) {
                    return true;
                }

                if (seen.Count < most && seen.Add(to)) {
                    next.Enqueue(to);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The events that other state machines of a creature that every game runs by itself, or of its maker or a summon
    /// of it (see OwnCreatures.AreKin), tell a state machine of it in the steps of the scene host's that they kept (see
    /// <see cref="KeepOwnStep"/>), but for those on a way or in a move of their own, or in one that another player's
    /// game leads, whose kept steps may be past (review of 410e06d): it is told once they get there, and takes the step
    /// then, as what tells it alike in every game tells it (see TellsInEveryGame), or waits for the scene host's step
    /// where it does not, which it keeps until it does, or until they are past that here (see
    /// <see cref="UpdateKeptSteps"/>). Taken as it came, such a step was ahead of the creature: the brawler of the
    /// coral, 0.7 s behind, was told there to break the spikes in its way as it still drew itself up for its jump here,
    /// and to stop it again as it had just left the ground, and broke none of them in the jump (the partner's log of
    /// 11-29, 19:46:30.845 to 19:46:32.212). So were 74 steps of that evening more than 0.05 s ahead of what told them.
    /// So is what another creature told it there, by a step that it keeps or that has just come, which that one tells
    /// it here too (see <see cref="ToldKey"/>).
    /// </summary>
    private HashSet<string> ToldOnTheWay(Fsm fsm, CoopSaveUpdate? step = null) {
        var events = new HashSet<string>();
        var steps = _keptOwnSteps.TryGetValue(fsm, out var own) ? own.Select(each => each.Step) : [];
        foreach (var each in step != null ? steps.Append(step) : steps) {
            if (ToldEventOf(fsm, each) is { } told) {
                events.Add(told);
            }
        }

        foreach (var pair in _keptOwnSteps) {
            var teller = pair.Key;
            if (teller == fsm || teller.FsmComponent == null || _ownWays.Contains(teller) ||
                _ledMoves.ContainsKey(teller) || PlaysOwnMove(teller) || !OwnCreatures.AreKin(
                    OwnCreatures.Owning(teller.GameObject), OwnCreatures.Owning(fsm.GameObject)
                )) {
                continue;
            }

            foreach (var action in pair.Value.SelectMany(kept => teller.GetState(kept.Step.StateName).Actions)) {
                if (action.Enabled && TellOf(action) is ({ } target, { Length: > 0 } sent, _) &&
                    sent != FsmEvent.Finished.Name && GoesTo(teller, target, fsm)) {
                    events.Add(sent);
                }
            }
        }

        return events;
    }

    /// <summary>
    /// Whether what a state machine sends somewhere goes to another state machine, as it goes to the object of that
    /// one, or to it there by name.
    /// </summary>
    private static bool GoesTo(Fsm sender, FsmEventTarget target, Fsm fsm) {
        return target.target switch {
            FsmEventTarget.EventTarget.GameObject => true,
            FsmEventTarget.EventTarget.GameObjectFSM => target.fsmName?.Value == fsm.Name,
            _ => false
        } && sender.GetOwnerDefaultTarget(target.gameObject) == fsm.GameObject;
    }

    /// <summary>
    /// Whether a state takes a way only by tests that it makes once as it starts (see TestActionTypes), or by rays that
    /// it casts once as it starts, not as its actions finish too. Such a ray hit the ground in one game and not in the
    /// other: the sentry that scuttles off before a leap leapt at once there, scuttled on here, and was put back 5.1
    /// once it was through (the user's log of 11-29, 20:33:34.579).
    /// </summary>
    private static bool TestsOnlyAtStart(FsmState state, string eventName) {
        var sends = Array.FindAll(state.Actions, action => SendsIn(action, eventName) != null);
        return eventName != FsmEvent.Finished.Name && sends.Length > 0 && Array.TrueForAll(
            sends, action => (TestActionTypes.Contains(action.GetType().Name) ||
                              action is HutongGames.PlayMaker.Actions.RayCast2d
                                  or HutongGames.PlayMaker.Actions.RayCast2dV2) && GamePatcher.LooksOnce(action)
        );
    }

    /// <summary>
    /// Whether a state takes a way out of it by what it does itself: as its actions finish, as one of them sends it on
    /// that way, or as one of them picks one of its ways at random. Not as something touches it, which a trigger or a
    /// collision tells: what touches it may be a player, whom each game has elsewhere (review: a falling rock that
    /// broke on the scene host's player there fell on here).
    /// </summary>
    private static bool TakenByItself(FsmState state, FsmTransition transition) {
        if (transition.EventName == FsmEvent.Finished.Name) {
            return true;
        }

        foreach (var action in state.Actions) {
            var kind = action.GetType().Name;
            if (!action.Enabled || kind.StartsWith("Trigger", StringComparison.Ordinal) ||
                kind.StartsWith("Collision", StringComparison.Ordinal)) {
                continue;
            }

            if (action is HutongGames.PlayMaker.Actions.RandomEvent) {
                return true;
            }

            foreach (var field in EventFieldsOf(action.GetType())) {
                var value = field.GetValue(action);
                if (value is FsmEvent sent && sent.Name == transition.EventName ||
                    value is FsmEvent[] events && Array.Exists(events, each => each?.Name == transition.EventName)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state chooses its way on by a value that each game has for itself, other than the scene host's or at
    /// another moment: the scene host's is the one.
    ///
    /// A count: one of its actions decides where it goes by a number that a state of its state machine adds to once as
    /// it starts (see HitCounters.CountedBy), like the blows that the boss at the end of the second act took since it
    /// was last stunned, but at the check of a blow that the creature repeats by itself, whose count is alike in every
    /// game (see ChecksRepeat). Each game takes in the blows of every player, its own player's at once and the others'
    /// as they come, and counts some of them in another state than the others, so that a count is full at another blow
    /// in each game (review: the striker's game stunned the boss at a blow of its own, and played the stun again as the
    /// scene host's step came). So is how many objects there are under one (GetChildCount), like the flies that a
    /// conductor made, under the object of the dead ones, which each game has more or fewer of for a moment as a fly
    /// dies at another moment there, and calls back.
    ///
    /// Its health, as it reads it to choose a part of its fight by (GetHP), or checks it against a mark (see
    /// <see cref="ChecksHealth"/>): it comes under the mark of the next part at another blow in each game, and the
    /// giant driller, a blow short of it in one game, chose a move of its first part there while the scene host's
    /// roared into its second (review of d71f2ce; the user, 11-17). So at a check of the mark too, also where the
    /// creature repeats a blow by itself there: the last boss went on to the last part of its fight at 515 health in a
    /// game that followed the one in which it had picked another move at 575, as the check took the runner's step only
    /// where it had come already (two test games, 12-24; so went 4 of 3094 checks in all the fights; ruled 12-24). What
    /// it does as it has none goes by the scene host's word that it has none (see CoopSave.OwnHealth).
    ///
    /// The save of the player of the game (a test of PlayerData, or what GetPlayerData stores), which differs between
    /// players: the last judge, at the first sight of the player, threw its censer in a game whose player had never met
    /// it and waited in the other's (review of 556ca6e). So does what the player has on (CheckIfToolEquipped): the
    /// shaman of the swamp swallows a bomb into the burst of poison where the player has the pouch on, and a game whose
    /// player had not would burst it plain, to be put back into the swallow as the scene host's step came. Not in a
    /// move that a thing of a player's set off, like that swallow, once every game was told what that player has on
    /// (see <see cref="FindsAsInEveryGame"/>).
    ///
    /// A value that a machine of the room that runs by the scene host's word sets on its state machine (see
    /// <see cref="MachineSetValues"/>), like the flag by which the foremen of the docks leap out of the way of the lava
    /// that the fall of their fight pours. A game that follows the scene host's starts each round of such a machine at
    /// the scene host's word, a moment late, and sets the value as late: its foremen, back at their rest in that
    /// moment, found the lava still coming and leapt away from lava that the scene host's foremen knew was gone, to be
    /// put back at the scene host's next step (review of 790db7f). So too one that a creature that every game runs by
    /// itself sets on it at a moment of each game's own, as at its death: a juror of the court of the crows takes one
    /// off the count of the summoned as it falls, by which their father calls more, and a juror felled by a blow of
    /// one game's player a moment before the scene host's game had it fall, or after, made the father call there and
    /// not in the other.
    ///
    /// A value that it reads off a state machine of another object (GetFsmBool, GetFsmInt, GetFsmFloat), like one of
    /// the room that each game runs by itself: the flower boss of the dream room leaves its brambles where the platform
    /// that a player who fell on them comes back up on is up, which each game has for its own player. The scene host's
    /// boss, its player on the platform, left them, while the other game's went on to bring them down by itself, and
    /// was set onto the scene host's later steps past the step that brings them up again: the spikes on its walls
    /// stood otherwise than in the scene host's game until the next leap (review of b37f128).
    ///
    /// A value that it reads off a state machine of its own creature that watches the players (see
    /// <see cref="WatchedValueStoredBy"/>), like how long a player has stood above a roach, by which the roach chooses
    /// whether it barks up at them and then leaps up or runs off: the watcher goes in and out at the scene host's
    /// steps, but counts by the frames of each game, a moment behind there, and each game chose by its own count (the
    /// user, 11-29).
    /// </summary>
    private bool ChoosesByOwnValue(FsmState state) {
        if (ChecksHealth(state)) {
            return true;
        }

        if (ChecksRepeat(state)) {
            return false;
        }

        var own = OwnValuesOf(state.Fsm);
        foreach (var action in state.Actions) {
            if (action.Enabled && Entity.Action.FsmReader.ChoosesWhereItGoes(action) &&
                (LooksAtWhatPlayerHas(action) && !FindsAsInEveryGame(action) ||
                 Entity.Action.FsmReader.ValueVariablesOf(action).Any(own.Contains))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The variables of a state machine of a creature that every game runs by itself that hold a value that each game
    /// has for itself (see <see cref="ChoosesByOwnValue"/>), found once for each state machine.
    /// </summary>
    private HashSet<string> OwnValuesOf(Fsm fsm) {
        if (_ownValues.TryGetValue(fsm, out var own)) {
            return own;
        }

        own = [..GivenValuesOf(fsm)];
        foreach (var each in fsm.States) {
            foreach (var action in each.Actions) {
                if (HitCounters.CountedBy(action) is { Length: > 0 } name) {
                    own.Add(name);
                }
            }
        }

        _ownValues[fsm] = own;
        return own;
    }

    /// <summary>
    /// The variables of a state machine of a creature that every game runs by itself that hold a value that something
    /// else gives each game, rather than a count that its states keep (see <see cref="ChoosesByOwnValue"/>), found once
    /// for each state machine.
    /// </summary>
    private HashSet<string> GivenValuesOf(Fsm fsm) {
        if (_givenValues.TryGetValue(fsm, out var given)) {
            return given;
        }

        given = [];
        foreach (var each in fsm.States) {
            foreach (var action in each.Actions) {
                if (OwnValueStoredBy(action) is { UseVariable: true, Name.Length: > 0 } stored) {
                    given.Add(stored.Name);
                }

                if (WatchedValueStoredBy(action, fsm) is { UseVariable: true, Name.Length: > 0 } watched) {
                    given.Add(watched.Name);
                }
            }
        }

        foreach (var (machineFsm, variable) in MachineSetValues(fsm.GameObject.scene)) {
            if (machineFsm == fsm.Name) {
                given.Add(variable);
            }
        }

        _givenValues[fsm] = given;
        return given;
    }

    /// <summary>
    /// Whether an action looks at what the player of the game has: their save (a test of PlayerData) or what they have
    /// on (CheckIfToolEquipped).
    /// </summary>
    private static bool LooksAtWhatPlayerHas(FsmStateAction action) {
        return action.GetType().Name.IndexOf("PlayerData", StringComparison.OrdinalIgnoreCase) >= 0 ||
               action is HutongGames.PlayMaker.Actions.CheckIfToolEquipped;
    }

    /// <summary>
    /// Whether a state chooses its way on by what the player of the game has (see <see cref="LooksAtWhatPlayerHas"/>).
    /// </summary>
    private static bool ChoosesByWhatPlayerHas(FsmState state) {
        return state.Actions.Any(
            action => action.Enabled && Entity.Action.FsmReader.ChoosesWhereItGoes(action) &&
                      LooksAtWhatPlayerHas(action)
        );
    }

    /// <summary>
    /// The variable in which an action stores a value that each game has for itself (see
    /// <see cref="ChoosesByOwnValue"/>), or null for one that stores none.
    /// </summary>
    private static NamedVariable? OwnValueStoredBy(FsmStateAction action) {
        return action switch {
            HutongGames.PlayMaker.Actions.GetChildCount get => get.storeResult,
            HutongGames.PlayMaker.Actions.GetHP get => get.storeValue,
            HutongGames.PlayMaker.Actions.GetPlayerDataBool get => get.storeValue,
            HutongGames.PlayMaker.Actions.GetPlayerDataInt get => get.storeValue,
            HutongGames.PlayMaker.Actions.GetPlayerDataFloat get => get.storeValue,
            HutongGames.PlayMaker.Actions.GetFsmBool get when ReadsAnother(get.gameObject) => get.storeValue,
            HutongGames.PlayMaker.Actions.GetFsmInt get when ReadsAnother(get.gameObject) => get.storeValue,
            HutongGames.PlayMaker.Actions.GetFsmFloat get when ReadsAnother(get.gameObject) => get.storeValue,
            _ => null
        };
    }

    /// <summary>
    /// The variable in which an action stores a value that it reads off another state machine of its own creature that
    /// only watches the players (see <see cref="OnlyWatches"/>), with a state that goes by where they are (see
    /// <see cref="ChoosesByOwnValue"/>), or null for one that stores none.
    /// </summary>
    private NamedVariable? WatchedValueStoredBy(FsmStateAction action, Fsm fsm) {
        if (MachineRead(action) is not { } read || ReadsAnother(read.Owner) ||
            read.Machine.Value is not { Length: > 0 } name || name == fsm.Name) {
            return null;
        }

        foreach (var machine in fsm.GameObject.GetComponents<PlayMakerFSM>()) {
            if (machine.FsmName == name && OnlyWatches(machine.Fsm) && machine.Fsm.States.Any(HasLookAtPlayers)) {
                return read.Stored;
            }
        }

        return null;
    }

    /// <summary>
    /// The object and the state machine that an action reads a variable off (GetFsmBool, GetFsmInt, GetFsmFloat), with
    /// the variable that it stores the value in, or null for an action that reads none.
    /// </summary>
    private static (FsmOwnerDefault Owner, FsmString Machine, NamedVariable Stored)? MachineRead(
        FsmStateAction action
    ) {
        return action switch {
            HutongGames.PlayMaker.Actions.GetFsmBool get => (get.gameObject, get.fsmName, get.storeValue),
            HutongGames.PlayMaker.Actions.GetFsmInt get => (get.gameObject, get.fsmName, get.storeValue),
            HutongGames.PlayMaker.Actions.GetFsmFloat get => (get.gameObject, get.fsmName, get.storeValue),
            _ => null
        };
    }

    /// <summary>
    /// Whether an action that reads a variable of a state machine reads one of another object than its own.
    /// </summary>
    private static bool ReadsAnother(FsmOwnerDefault owner) {
        return owner.OwnerOption != OwnerDefaultOption.UseOwner;
    }

    /// <summary>
    /// Whether a part of a creature that every game runs by itself takes the steps of a state machine of its own as the
    /// creature does (see <see cref="OnOwnCreatureStep"/>): one that looks at a player, like a hand of the boss at the
    /// end of the second act, which aims its blades where the player it goes after stands, and might take the other
    /// side of them in another game, which has them a little elsewhere, or that picks the creature that its creature
    /// fights (see StandsForFought). The rest of them, which roll the same in every game and do what the creature tells
    /// them, go as the game has them.
    /// </summary>
    private static bool TakesOwnSteps(PlayMakerFSM machine) {
        return OwnCreatures.IsPart(machine.gameObject) &&
               (SharedDice.Aims(machine) || FoughtBy(machine.Fsm).Count > 0);
    }

    /// <summary>
    /// Holds a creature that every game runs by itself still as a state machine of it waits for the scene host's step
    /// in a check, which the game goes on from as it comes to it, with nothing of it running that would move the
    /// creature: the body went on as fast as the state before had it, out of the dash of the phantom of the organ 9.8
    /// in a quarter of a second, and was put back by the scene host's step (the user's log of 12-01, 21:17:12.605; the
    /// user). The next step starts as fast as the creature went (see <see cref="GoOnFromCheck"/>). A state that moves
    /// it, like one that goes after a player, goes on with that. So is one held as its state is through, at its end or
    /// by what the state checks of the creature itself, like how high it flew (see <see cref="PicksByItself"/>): where
    /// it ends is where the scene host's goes on from. One that leapt off here a moment before the scene host's flew on
    /// for the 0.15 s that the step out of its leap took to come, and was put back 4.4 to where it had leapt off, to
    /// leap once more (both logs of 12-31, 23:09:08.402 and seven more). A knockback plays on meanwhile,
    /// which moves it from place to place and not by its speed (see Recoil): left to fly on for one, a flyer of the
    /// coral flew 6.3 on in 0.2 s (two test games, 2027-01-01). Unless it waits for the game that it was handed to to
    /// start it (see <see cref="WaitsForStart"/>), not one that walks (see <see cref="StandsStill"/>), whose stop shows
    /// more than the little that it walks on, nor one that keeps after a player where a look at them may have ended
    /// that, as the scene host's may go on after them (see <see cref="EndsAtALook"/>). One that only set off at them is
    /// held where its look ended the run: a boss dashed on for the 0.22 s that the step took over a bad line, and was
    /// put back 7.2 (two test games, 2027-01-01). Not by a state machine that never moves the creature,
    /// while the one that does goes on: the last boss of the second act, whose attacks are a state machine of their own
    /// that waited there for its hands, stood where it was for 3.9 s of its other one's moves, and dashed 18 in the
    /// game that ran it and 1 in the other (two test games, 12-23). One at rest in the air is held too, which would
    /// fall: one that was woken above its room fell 463 through it as it waited, and died below it (the user's log of
    /// 12-31, 21:13:19.350). Whether it holds it.
    /// </summary>
    /// <param name="fsm">The state machine, in the state that it waits in.</param>
    /// <param name="through">Whether that state is through.</param>
    private bool HoldStillAtCheck(Fsm fsm, bool through) {
        var check = fsm.ActiveState;
        var stands = through || _cameInFrame.TryGetValue(fsm, out var frame) && frame == Time.frameCount &&
            !check.ActiveActions.Exists(action => !action.Finished);
        if (!stands || !MakesMoves(fsm) ||
            !OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body) ||
            body.linearVelocity == Vector2.zero && (FallOf(body) == Vector2.zero || StandsOnGround(body)) ||
            !MovesItsCreature(fsm)) {
            return false;
        }

        _heldStill[fsm] = (check, body, body.linearVelocity);
        body.linearVelocity = Vector2.zero;
        return true;
    }

    /// <summary>
    /// Whether a look at the players may be what ends the state that a state machine is in (FINISHED), like the flight
    /// of a flyer that stops as it comes near the one it goes after, rather than its clock, its clip or all that it
    /// does being done.
    /// </summary>
    private bool EndsAtALook(Fsm fsm) {
        var stored = PlayerWayValuesOf(fsm);
        return Array.Exists(
            fsm.ActiveState.Actions,
            action => action.Enabled && SendsIn(action, FsmEvent.Finished.Name) != null && GoesByLook(action, stored)
        );
    }

    /// <summary>
    /// Has a creature that was held still at a check go on as fast as it went there (see
    /// <see cref="HoldStillAtCheck"/>), as its state machine goes on.
    /// </summary>
    private void GoOnFromCheck(Fsm fsm) {
        if (_heldStill.Remove(fsm, out var held) && held.Body != null) {
            held.Body.linearVelocity = held.Speed;
        }
    }

    /// <summary>
    /// Starts a state of a state machine of a creature with the creature as fast as it went where another state
    /// machine of it holds it still at a check (see <see cref="HoldStillAtCheck"/>), and holds it still again after,
    /// to go on from there as fast as it goes by then. The wings of a bat beat by a state machine of their own, which
    /// had it go up while it was held still here: it went on down as before, up to 10 away from where the other game
    /// had it, until its next move (two test games, 12-23).
    /// </summary>
    private void StartWhileHeld(Fsm fsm, Action start) {
        var waiting = _heldStill.Where(held => held.Key != fsm && held.Value.Body != null &&
                                               OwnCreatures.Owning(held.Key.GameObject) == _stepOf).ToList();
        waiting.ForEach(held => GoOnFromCheck(held.Key));
        start();
        foreach (var (waits, held) in waiting) {
            if (waits.ActiveState != held.Check || held.Body == null ||
                _heldStill.Values.Any(other => other.Body == held.Body)) {
                continue;
            }

            var speed = held.Body.linearVelocity;
            if (speed != held.Speed) {
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(waits.GameObject)}' goes at {speed.x:F1}, {speed.y:F1} " +
                    $"by '{fsm.ActiveStateName}' of '{fsm.Name}', not at {held.Speed.x:F1}, {held.Speed.y:F1}, once " +
                    $"it goes on from '{held.Check.Name}' of '{waits.Name}', where it is held still"
                );
            }

            _heldStill[waits] = held with { Speed = speed };
            held.Body.linearVelocity = Vector2.zero;
        }
    }

    /// <summary>
    /// Keeps the creatures held still at a check so (see <see cref="HoldStillAtCheck"/>), which fall meanwhile.
    /// </summary>
    private void UpdateHeldStill() {
        if (_heldStill.Count == 0) {
            return;
        }

        foreach (var pair in _heldStill.ToList()) {
            if (pair.Value.Body == null || pair.Key.ActiveState != pair.Value.Check) {
                _heldStill.Remove(pair.Key);
            } else {
                pair.Value.Body.linearVelocity = Vector2.zero;
            }
        }
    }

    /// <summary>
    /// Lets the creatures that wait here for a step of the game that runs them go on once this game runs them, as the
    /// scene host left the room or as one was handed to this game (see CoopSave.OwnRunners): each takes its state
    /// again, which decides once more where it goes. What it waited at had told it once, like a roll of its next move
    /// or a frame of its clip, and would not again. One that waited only to go into the state that its own way leads to
    /// goes into it. And has those of them go on the way that they picked here that may, once nothing comes of the game
    /// that runs them (see CoopSave.OwnAlone), asks that game for those that wait for long, which it may not have out
    /// (see CoopSave.OwnRunners), and keeps the clip whose frame one waits at there (see <see cref="PutClipAsThere"/>).
    /// </summary>
    private void UpdateOwnCreatureHolds() {
        if (_heldOwnSteps.Count == 0) {
            return;
        }

        foreach (var pair in _heldOwnSteps.ToList()) {
            var fsm = pair.Key;
            if (fsm.FsmComponent == null) {
                _heldOwnSteps.Remove(fsm);
                continue;
            }

            var held = pair.Value;
            if (!OwnCreatures.RunsHere(fsm.FsmComponent.gameObject)) {
                if (held.Clip is { IsThere: true } clip && held.In == fsm.ActiveStateName) {
                    PlayClipFrom(clip.Animator, clip.Frame);
                }

                AskForIt(fsm, held);
                GoOnAlone(fsm, held);
                continue;
            }

            _heldOwnSteps.Remove(fsm);
            if (fsm.ActiveStateName != held.In) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] '{fsm.FsmComponent.gameObject.name}' " + (held.Into != null
                    ? $"goes from '{held.In}' to '{held.Into}' of '{fsm.Name}'"
                    : $"takes '{held.In}' of '{fsm.Name}' again") + " by itself, as this game runs it now"
            );
            if (held is { Into: null, Clip: { IsThere: true } again }) {
                again.Animator.previousFrame = again.Frame - 1;
            }

            fsm.SetStateAsItRuns(held.Into ?? held.In);
        }
    }

    /// <summary>
    /// The event by which a state machine goes from the state it is in to the given state, the way the game has it:
    /// straight, or through a state that does its part and finishes into it, like the step that stops a crab's walk
    /// before its song. A way straight there goes first: the map seller's throw back finishes into her leaving, which
    /// her look at the player she goes after takes her to straight, and a game that went through it threw a ring that
    /// the scene host's never did (the user's log of 11-21). Null when no way out of its state, nor out of every state,
    /// leads there.
    /// </summary>
    private static FsmEvent? WayInto(Fsm fsm, string target) {
        // A way out that leads nowhere, which the game's state machines have, is no way there
        var ways = fsm.ActiveState.Transitions.Concat(fsm.GlobalTransitions).ToList();
        foreach (var transition in ways) {
            if (transition.ToState == target && fsm.GetState(target) != null) {
                return transition.FsmEvent;
            }
        }

        foreach (var transition in ways) {
            if (fsm.GetState(transition.ToState) is { Transitions: [var only] } &&
                only.EventName == FsmEvent.Finished.Name && only.ToState == target) {
                return transition.FsmEvent;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a step of the scene host's of a state machine comes from before a blow of this game's player that set it
    /// off on a way of its own here (see _awaitedBlows): until the scene host's game answers the blow with a step that
    /// it set off there, or tells that it is through with the blow (see <see cref="TakeStrikeDone"/>), or for
    /// <see cref="LocalBlowAnswerWait"/> where neither comes, after which the newest of them is taken (see
    /// <see cref="UpdateAwaitedBlows"/>), or a later one as it comes. Such a step is let go of where a blow there can
    /// turn the creature from its state into what the blow set off here (see <see cref="CanTurnInto"/>), as that is
    /// this game's to play (the user, 11-17): the boss at the end of the second act, killed by the user's blow here,
    /// rose and roared once more, moved 14 units, and two of its blades set off to strike, by steps of its fight that
    /// the partner's game took in the 0.36 s before it had the blow (the user's log of 11-21, 21:52:36.194 to 36.656).
    /// </summary>
    private bool AwaitsLocalBlow(Fsm fsm) {
        if (!_awaitedBlows.TryGetValue(fsm, out var awaited)) {
            return false;
        }

        if (Time.unscaledTime < awaited.Until) {
            return true;
        }

        _awaitedBlows.Remove(fsm);
        _stepsBeforeBlow.Remove(fsm);
        return false;
    }

    /// <summary>
    /// Whether anything, a blow among them, can turn a state machine from a state into another at once: by a way on
    /// from that state or from any (see <see cref="_awaitedBlows"/>). The map seller goes into 'Stun Damage' only from
    /// 'Stunned', and into 'Defeat Start' from any state.
    /// </summary>
    private static bool CanTurnInto(Fsm fsm, string from, string into) {
        return fsm.GetState(from).Transitions.Concat(fsm.GlobalTransitions).Any(way => way.ToState == into);
    }

    /// <summary>
    /// Whether a blow of this game's player set a state machine off here into a state that it can be turned into from
    /// any, further on its way than the first: the gull that flinched at the blow that stunned it, which a step of its
    /// attack from before the blow there would have taken out of the stun (review of a68515d3).
    /// </summary>
    private bool WasTurnedFromAnywhere(Fsm fsm, uint strike) {
        return KeptOwnSteps(fsm) is { } steps && steps.Exists(
            step => step.Strike == strike && fsm.GlobalTransitions.Any(way => way.ToState == step.State)
        );
    }

    /// <summary>
    /// Lets go of the steps that a state machine here took from a blow of this game's player on, as the game that runs
    /// its creature went another way at it: found among them, a later step of that game's would count as played here.
    /// </summary>
    private void ForgetOwnWay(Fsm fsm, uint strike) {
        if (_ownSteps.TryGetValue(fsm, out var own) &&
            own.FindIndex(step => step.Strike == strike) is >= 0 and var from) {
            own.RemoveRange(from, own.Count - from);
        }
    }

    /// <summary>
    /// Lets the state machines of a creature that died in another game wait no longer for the answer of the scene
    /// host's game to a blow of this game's player (see <see cref="_awaitedBlows"/>), nor keep what that game did
    /// before it had the blow, which is from before the death. Where each of two players killed it in their own game,
    /// that game has no answer to the blow, and as it was through with the blow, the creature went from its death here
    /// into what it had done there last before (review of a9a34d8).
    /// </summary>
    private void ForgetAwaitedBlows(GameObject creature) {
        foreach (var fsm in _awaitedBlows.Keys.ToList()) {
            if (fsm.FsmComponent != null && OwnCreatures.Owning(fsm.GameObject) == creature) {
                _awaitedBlows.Remove(fsm);
                _stepsBeforeBlow.Remove(fsm);
            }
        }
    }

    /// <summary>
    /// Has each state machine whose wait for the answer to a blow of this game's player ran out with no answer take the
    /// newest step of the scene host's that was let go of meanwhile (see <see cref="_stepsBeforeBlow"/>).
    /// </summary>
    private void UpdateAwaitedBlows() {
        if (_awaitedBlows.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var heldUp = _netClient.UpdateManager.UntakenSeconds > LinkHeldUpAfter || GetCheckedMembers().Exists(
            member => member.IsInLocalScene && now - member.HeardAt > LinkHeldUpAfter
        );
        foreach (var pair in _awaitedBlows.ToList()) {
            if (heldUp) {
                _awaitedBlows[pair.Key] = pair.Value with { Until = now + LocalBlowAnswerWait };
                continue;
            }

            if (now < pair.Value.Until) {
                continue;
            }

            _awaitedBlows.Remove(pair.Key);
            if (!_stepsBeforeBlow.Remove(pair.Key, out var newest)) {
                continue;
            }

            TakeStepLetGo(
                pair.Key, pair.Value.Strike, newest.Player, newest.Step,
                $"had no answer of {newest.Player.Username}'s game to blow {pair.Value.Strike} of this game's player " +
                $"in {LocalBlowAnswerWait:F0}s"
            );
        }
    }

    /// <summary>
    /// Has a state machine take the newest step of the scene host's that it let go of as it waited for the answer to a
    /// blow of this game's player (see <see cref="_stepsBeforeBlow"/>), which takes the creature out of what the blow set
    /// off here: that game went another way at it. Not one of a creature that the blow killed here, which that game
    /// answers with its death: the step is from before that. A crawler that a boss had called died in the user's game,
    /// went on into its next bounce, which it had made there before the blow, by way of being called out once more, and
    /// fell from the ceiling again for a second (two test games, 12-23).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="strike">The number of the blow.</param>
    /// <param name="player">The player whose game told the step.</param>
    /// <param name="step">The step.</param>
    /// <param name="why">Why it waits for the answer no longer, for the log.</param>
    private void TakeStepLetGo(Fsm fsm, uint strike, ClientPlayerData player, CoopSaveUpdate step, string why) {
        var died = KeptOwnSteps(fsm) is { } steps && steps.Exists(
            own => own.Strike == strike && own.From is { } from &&
                   fsm.GetState(from).Transitions.Concat(fsm.GlobalTransitions)
                       .Any(way => way.ToState == own.State && DeathEvents.Contains(way.EventName))
        );
        Logger.Info(
            $"[Own creatures] '{step.ObjectPath}' {why}, " + (died
                ? $"which killed it here, and does not take '{step.StateName}' of '{fsm.Name}' from before it"
                : $"and takes the newest step of '{fsm.Name}' that it let go of meanwhile, '{step.StateName}'")
        );
        if (died) {
            return;
        }

        ForgetOwnWay(fsm, strike);
        if (step.PartCount == OwnStruckPart && IsLocalPlayersBlow(player, step)) {
            ForgetOwnWay(fsm, (uint) step.Sequence);
        }

        OnOwnCreature(player, step);
    }

    /// <summary>
    /// Tells the game of another player that this one, the scene host's, is through with a blow or touch of theirs on a
    /// creature that every game runs by itself, or on a part of it, after the steps that it set off here, if any (see
    /// <see cref="OwnStrikeDonePart"/>). A blow that came after the creature had left what it set off in the game of
    /// the player who struck, like a stun that a blow of this game's player had ended, set off nothing here, and that
    /// game waited for an answer for a second, its creature held in the stun: the map seller that the user struck at
    /// 16:42:26.849, which the partner's blow had woken at 26.899 there, rose only at 27.850 in the user's game and
    /// leapt 14 units, and the boss at the end of the second act, struck at 16:32:00.807, lay there until 01.807, while
    /// its hands struck from both sides by the partner's steps (the user's log of 11-22; the user). What is left of a
    /// creature that is gone, like the ball that a bomber lets go of as it dies, takes strikes for as long as it is
    /// there, and has no creature that would wait. Told on every way that this game gets through a strike, not only
    /// where it played it: where the part was switched off or could not be struck here, or the replay threw, the other
    /// game waited a second for it and then put its creature back into a step from before the blow (see CoopHits.Take;
    /// ruled 12-24).
    /// </summary>
    /// <param name="struck">What the blow or touch reached, of a creature that this game runs, or ran as the strike
    /// began here.</param>
    /// <param name="striker">The player who struck.</param>
    /// <param name="strike">The number of the strike in the game of that player.</param>
    private void TellStrikeDone(GameObject struck, ushort striker, uint strike) {
        if (OwnCreatures.Owning(struck) is not { } creature || creature == null) {
            return;
        }

        SendToMember(striker, new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(creature),
            PartCount = OwnStrikeDonePart,
            Sequence = strike
        });
    }

    /// <summary>
    /// The scene host's game is through with a blow of this game's player on a creature that every game runs by itself
    /// (see <see cref="TellStrikeDone"/>), after the steps that it set off there, which came before: each state machine
    /// that still waits for an answer to that blow, by its number, had none, and takes the newest step of the scene
    /// host's that it let go of meanwhile, as when the wait runs out (see <see cref="UpdateAwaitedBlows"/>). One that waits for a later blow waits on: the word of the first of two blows
    /// let go of the wait for the second, and the step of that game from before the second played over what it set
    /// off here (review of f2a55f9).
    /// </summary>
    private void TakeStrikeDone(ClientPlayerData player, CoopSaveUpdate update) {
        foreach (var pair in _awaitedBlows.ToList()) {
            if (pair.Value.Strike != update.Sequence) {
                continue;
            }

            var fsm = pair.Key;
            _awaitedBlows.Remove(fsm);
            if (!_stepsBeforeBlow.Remove(fsm, out var newest)) {
                continue;
            }

            TakeStepLetGo(
                fsm, pair.Value.Strike, newest.Player, newest.Step,
                $"had all that {player.Username}'s game set off by blow {update.Sequence} of this game's player"
            );
        }
    }

    /// <summary>
    /// Keeps a step of the scene host's that a state machine gets to here by itself from where it is, until it does
    /// (see <see cref="ReachKeptStep"/>), to be taken as it came before a later step that it does not get to by itself
    /// (see <see cref="TakeKeptSteps"/>).
    /// </summary>
    private void KeepOwnStep(Fsm fsm, ClientPlayerData player, CoopSaveUpdate update) {
        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            kept = [];
            _keptOwnSteps[fsm] = kept;
        }

        kept.Add((player, update, Reaches(fsm, update.StateName, [], update is { PartCount: 0, Key: ThingTouchKey })));
    }

    /// <summary>
    /// A state machine got by itself to the state of a step of the scene host's that it kept, which goes, with those
    /// before it: the step, or null if it kept none.
    /// </summary>
    private CoopSaveUpdate? ReachKeptStep(Fsm fsm, string stateName) {
        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            return null;
        }

        var index = kept.FindIndex(each => each.Step.StateName == stateName);
        if (index < 0) {
            return null;
        }

        var step = kept[index].Step;
        kept.RemoveRange(0, index + 1);
        if (kept.Count == 0) {
            _keptOwnSteps.Remove(fsm);
        }

        return step;
    }

    /// <summary>
    /// Takes the steps of the scene host's that a state machine kept, as it was to get to them by itself and has not
    /// (see <see cref="KeepOwnStep"/>), one after another as they came, before a step that it does not get to by
    /// itself, once it does not get to them by itself any more, or goes on a way of its own from a blow or a hurt
    /// here: while it is on its way to them, it plays its move through, and that step waits (see
    /// <see cref="KeepsForAfterMove"/>). Many come at once after a stall of the network, and the state machine, a
    /// moment behind, was set straight to the later one where it goes round in a part of it with that one (see
    /// WalkInto), past the states that it was to go through by itself: the map seller went past the one where she sets
    /// herself to go home, and waited for good for a step of her fight in a game whose fight was over (the user's log
    /// of 11-21, 21:42:03). The states that it is set through on the way make no noise (see
    /// <see cref="EnterQuietOnTheWay"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="takes">Which of them to take, up to the first that it does not, or null for all of them.</param>
    private void TakeKeptSteps(Fsm fsm, Func<CoopSaveUpdate, bool>? takes = null) {
        if (_takingKeptSteps || !_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            return;
        }

        if (takes == null) {
            Logger.Info(
                $"[Own creatures] '{fsm.GameObject.name}' takes {kept.Count} step(s) of '{fsm.Name}' of the scene " +
                "host's that it was to get to by itself, as they came: " +
                string.Join(", ", kept.Select(each => $"'{each.Step.StateName}'"))
            );
        }

        _takingKeptSteps = true;
        try {
            // One that is taken may take the state machine on by itself into the state of the next, which then goes
            // (see ReachKeptStep; review of a0d1558: it was taken again)
            while (_keptOwnSteps.TryGetValue(fsm, out kept) && takes?.Invoke(kept[0].Step) != false) {
                var (player, step, _) = kept[0];
                kept.RemoveAt(0);
                if (kept.Count == 0) {
                    _keptOwnSteps.Remove(fsm);
                }

                OnOwnCreature(player, step);
            }
        } finally {
            _takingKeptSteps = false;
        }
    }

    /// <summary>
    /// Has a state machine take the steps of the scene host's that it kept (see <see cref="TakeKeptSteps"/>) before a
    /// step of that game's that it does not get to by itself: those that that game made in the frame of that step play
    /// as the game has them, as the step does (see <see cref="_stepsAsIs"/>), and the rest are on the way. Where the
    /// step is one of those that wait for a move of the creature, which this game sets it through in one go, they play
    /// so where it plays so (see <see cref="UpdateKeptSteps"/>, <see cref="TakeStepsBeforeDeath"/>). The frames of
    /// another game, the scene host's before another's, count for nothing here.
    /// </summary>
    private void TakeKeptStepsBefore(Fsm fsm, ClientPlayerData player, CoopSaveUpdate step) {
        if (_takingKeptSteps || !_keptOwnSteps.TryGetValue(fsm, out var kept) ||
            _settingOntoLatest && !_stepsAsIs.Contains(step)) {
            TakeKeptSteps(fsm);
            return;
        }

        var asIs = kept.Where(each => each.Player.Id == player.Id && each.Step.Frame == step.Frame)
            .Select(each => each.Step).Where(_stepsAsIs.Add).ToList();
        var atStep = _atStepAsIs.Contains(fsm);
        try {
            TakeKeptSteps(fsm);
        } finally {
            _stepsAsIs.ExceptWith(asIs);
            if (!atStep) {
                _atStepAsIs.Remove(fsm);
            }
        }
    }

    /// <summary>
    /// Has a state machine take the steps of the scene host's of it that wait in the line of its creature before a step
    /// at a blow there, which came after them and waits behind none of them (see <see cref="WaitsInLine"/>), one after
    /// another as they came, on its way to that one, like those that it kept (see <see cref="TakeKeptSteps"/>). Left in
    /// line, they came after the answer to the blow, and took the state machine back out of it: a swordswoman who had
    /// blocked a blow went back into her stance, was struck in it anew, and stood still for it twice, 0.5 s behind from
    /// there on (12-21, a test of two games).
    /// </summary>
    private void TakeLinedUpBefore(GameObject creature, Fsm fsm, ClientPlayerData player, CoopSaveUpdate step) {
        if (step.PartCount is not (OwnStruckPart or OwnHostStruckPart) || LineOf(creature) is not { } line) {
            return;
        }

        var before = LinedUpBefore(line, player, step);
        if (before.Count == 0) {
            return;
        }

        LetGoOfInLine(OwnCreatures.Owning(creature)!, line, before);
        _keptOwnSteps[fsm] = before.ConvertAll(each => (each.Player, each.Step, false));
        TakeKeptStepsBefore(fsm, player, step);
    }

    /// <summary>
    /// The steps in the line of a creature that that game took of the same state machine before a step of it.
    /// </summary>
    private static List<(ClientPlayerData Player, CoopSaveUpdate Step)> LinedUpBefore(
        InLine line,
        ClientPlayerData player,
        CoopSaveUpdate step
    ) {
        return line.Steps.FindAll(
            each => each.Player.Id == player.Id && each.Step.Order < step.Order &&
                    each.Step.ObjectPath == step.ObjectPath && each.Step.FsmName == step.FsmName
        );
    }

    /// <summary>
    /// Takes steps of one state machine of a creature out of its line, which is no more once it is empty, and waits for
    /// no move of that state machine any longer (see <see cref="InLine.MoveThrough"/>).
    /// </summary>
    private void LetGoOfInLine(
        GameObject creature,
        InLine line,
        List<(ClientPlayerData Player, CoopSaveUpdate Step)> steps
    ) {
        if (steps.Count == 0) {
            return;
        }

        line.Steps.RemoveAll(steps.Contains);
        if (line.Steps.Count == 0) {
            _stepsInLine.Remove(creature);
        } else if (line.MoveThrough?.Fsm is { } moving && moving == FsmOf(steps[0].Step)) {
            line.MoveThrough = null;
        }
    }

    /// <summary>
    /// Whether a step of the scene host's that a blow set off there leads straight out of the state that a state
    /// machine is in here, or into that one once more: the blow cut that state short there, or took it round at once,
    /// and the step is taken at once, also where the state machine would get to it by itself in its time, though not
    /// before a step of that game's before it that another state machine of its creature still holds here (see
    /// WaitsInLine). A boss that a blow of the scene host's player woke from its rest rested on here to the end of the
    /// rest, 0.3 s behind from there on, and was put into the air of its next jump as it left the ground; others
    /// rested on for up to a second (the user's log of 11-29, 20:58:45.754: 25 of the steps at blows there were kept so
    /// for longer than a tenth of a second). A bat that a blow took from flapping up through flapping down and up again
    /// there hung in the air here until it had flapped down and up by itself, 0.5 s (two test games, 12-23).
    /// </summary>
    private static bool CutShortThere(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount is OwnStruckPart or OwnHostStruckPart && fsm.ActiveState is { } at &&
               (at.Name == update.StateName || Array.Exists(at.Transitions, each => each.ToState == update.StateName));
    }

    /// <summary>
    /// Keeps a step of the scene host's that a state machine does not get to by itself while it is still on its way to
    /// steps of the scene host's before it that it gets to by itself (see <see cref="KeepOwnStep"/>), in a line with
    /// every step after it of the creature's state machines and of its parts, as they came (see <see cref="InLine"/>),
    /// until it is through its move here (see <see cref="UpdateStepsInLine"/>), or is set onto them half a second after
    /// the first of the steps before it came (see <see cref="UpdateKeptSteps"/>), and every blow of another player on
    /// its creature too (see <see cref="LinesUp"/>). Taken as it came, after the steps before it, all at once, the map
    /// seller, still in the air in her stomp here a moment behind, was put down where the scene host's had landed, 6.7
    /// away, and set into her next move (the partner's log of 11-22, 20:39:03.332; the user, 11-23). So does one that
    /// is still on its way to where the scene host's was (see <see cref="StillOnItsWay"/>). Not one on a way of its own
    /// from a blow or a hurt here, nor one that does not get to the first of the steps before it by itself any more,
    /// whose steps are taken as they came at once (see <see cref="TakeKeptSteps"/>). Whether it keeps the step.
    /// </summary>
    private bool KeepsForAfterMove(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update) {
        if (_takingKeptSteps || _settingOntoLatest || update.PartCount == OwnToldPart || _ownWays.Contains(fsm)) {
            return false;
        }

        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            if (!StillOnItsWay(fsm, update)) {
                return false;
            }

            PlayMoveThrough(fsm, player, update);
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, {update.StayedThere:F2}s after it went to '{update.LeftThere}' there, " +
                $"where it has been for {TimeIn(fsm.ActiveState):F2}s here, still on its way: it plays that " +
                "through first"
            );
            return true;
        }

        if (!ReachesByItself(fsm, kept[0].Step.StateName)) {
            return false;
        }

        // Behind one that a state machine of another creature is on its way to tell it, its maker's or a summon's (see
        // ToldOnTheWay), only the steps of this one wait, and the creature goes on, the blows on it too (review of
        // 410e06d: the whole brawler of the coral would have waited, and the blows on it, up to 0.3 s, for its
        // breaking of the spikes to be told); behind one of the creature's own, it waits in line already, and the
        // blows go on as well (see WaitsInLine). Not one at a blow, which played here just now and left this one where
        // it was for it (see CoopSave.OwnBlows): those before it go with it, as they came
        if (!Reaches(fsm, kept[0].Step.StateName, [])) {
            if (update.PartCount is OwnStruckPart or OwnHostStruckPart) {
                return false;
            }

            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, which waits here until it is told to go to '{kept[0].Step.StateName}', a " +
                "step there before it"
            );
            KeepOwnStep(fsm, player, update);
            return true;
        }

        PlayMoveThrough(fsm, player, update);
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
            $"{player.Username}'s game, which it does not get to by itself, while it is still on its way here to " +
            $"'{kept[0].Step.StateName}', a step there before it: it plays its move through first"
        );
        return true;
    }

    /// <summary>
    /// Puts a step of the scene host's that a state machine does not get to by itself, as it plays its move through
    /// first (see <see cref="KeepsForAfterMove"/>), into the line of its creature, which waits for that move from then
    /// on (see <see cref="InLine.MoveThrough"/>): a line that the creature has already, of steps that came after this
    /// one there, stays, with the step put into it by its number (review of 3c95bf49: a new line took the place of
    /// the one there, whose steps were never taken).
    /// </summary>
    private void PlayMoveThrough(Fsm fsm, ClientPlayerData player, CoopSaveUpdate update) {
        PutInLine(OwnCreatures.Owning(fsm.GameObject)!, [(player, update)]).MoveThrough ??= (fsm, update);
    }

    /// <summary>
    /// Has a step of the scene host's of a state machine of a creature that every game runs by itself, which it did not
    /// take here already, wait in the creature's line unlooked at (see <see cref="InLine"/>): behind the steps of that
    /// game's there that came before it, or, before every one there or with none, behind a step of that game's that
    /// came before it of another state machine of the creature, or of a part of it, that that one still holds here (see
    /// <see cref="HeldBefore"/>). The steps of a creature go in the order that the scene host's game took them,
    /// whichever of its state machines took each (the user, 12-09), and one is looked at, whether the state machine
    /// gets to it by itself or is put there, once what the steps before it tell it is told (the user, 12-16). Looked at
    /// as it came, a step was looked at before what told it: the second state machine of a pirate on wings, which the
    /// first tells to beat them as it rises from its slam, was not to be told so any more, as the first played its slam
    /// at the local player here by itself, its steps out of the slam held for the end of it; it was put at once, its
    /// clip of the flight in place of that of the slam, by the end of which the first rises from it, and the pirate lay
    /// in the slam on the ground for 2.4 to 5.4 s, hurt whoever touched it there, and was then put up to 10.6 away (the
    /// partner's log of 12-12, 20:26:30, 20:27:53 and 20:28:19.203). And put ahead of the creature here, a step took
    /// the counts of the rolls of its object there with it, which the steps that were yet to come here counted once
    /// more: the hunter of the bone town called its spikes up elsewhere than there (the user's log of 12-06,
    /// 21:31:03.894). A step at a blow waits only behind a step that another state machine is on its way to (see
    /// HeldBefore), not behind a move played here by itself nor the steps in line behind one (review of 3c95bf49: it
    /// joined those, and its state machine took the blow seconds late). Not while this game takes steps in one go, nor
    /// a step for a member who has just come in, nor one of a state machine on a way of its own or in a move that
    /// another player's game leads, which goes by the scene host's steps alone. Whether it waits.
    /// </summary>
    private bool WaitsInLine(ClientPlayerData player, GameObject creature, Fsm fsm, CoopSaveUpdate update) {
        if (_takingKeptSteps || _settingOntoLatest || update.PartCount == OwnToldPart || _ownWays.Contains(fsm) ||
            _ledMoves.ContainsKey(fsm)) {
            return false;
        }

        var line = LineOf(creature);
        var at = line == null ? 0 : PlaceInLine(line, player, update);
        var atBlow = update.PartCount is OwnStruckPart or OwnHostStruckPart;
        var held = at == 0 || atBlow ? HeldBefore(fsm, player, update) : null;
        if ((at == 0 || atBlow) && held == null) {
            return false;
        }

        PutInLine(OwnCreatures.Owning(fsm.GameObject)!, [(player, update)]);
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
            $"{player.Username}'s game, " + (held is var (machine, earlier)
                ? $"after '{OwnCreatures.PlaceOf(machine.GameObject)}' went to '{earlier.StateName}' of " +
                  $"'{machine.Name}' there, which it still holds here, and waits in line behind it" +
                  (at > 0 ? $" and {at} step(s) of that game" : "")
                : $"and waits in line behind {at} step(s) of that game")
        );

        return true;
    }

    /// <summary>
    /// Where a step of the scene host's goes into the line of a creature by the number that that game gave it in the
    /// order that it made its words (CoopSaveUpdate.Order): before the first step there of that game that came later,
    /// or last.
    /// </summary>
    private static int PlaceInLine(InLine line, ClientPlayerData player, CoopSaveUpdate step) {
        var at = line.Steps.FindIndex(each => each.Player.Id == player.Id && each.Step.Order > step.Order);
        return at < 0 ? line.Steps.Count : at;
    }

    /// <summary>
    /// Puts words of the scene host's into the line of a creature that every game runs by itself, each where it goes
    /// by its number (see <see cref="PlaceInLine"/>), into a new line if it has none: the line.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="words">The words.</param>
    /// <param name="since">When the line that the words waited in before began, if they did (see
    /// <see cref="InLine.Since"/>), but for one that this game takes now (see <see cref="_lineTaken"/>).</param>
    private InLine PutInLine(
        GameObject creature,
        IEnumerable<(ClientPlayerData Player, CoopSaveUpdate Step)> words,
        float? since = null
    ) {
        if (!_stepsInLine.TryGetValue(creature, out var line)) {
            line = new InLine();
            _stepsInLine[creature] = line;
        }

        if ((since ?? (_lineTaken?.Creature == creature ? _lineTaken?.Since : null)) is { } earlier &&
            earlier < line.Since) {
            line.Since = earlier;
        }

        foreach (var word in words) {
            line.Steps.Insert(PlaceInLine(line, word.Player, word.Step), word);
        }

        return line;
    }

    /// <summary>
    /// A step of the scene host's that another state machine of the creature of a state machine of a creature that
    /// every game runs by itself, or of a part of it, still holds here, and that came from the same game before a step
    /// of that game's of this one (CoopSaveUpdate.Order), with that state machine, or null: one that it is on its way
    /// to (see <see cref="KeepOwnStep"/>), but for one on a way of its own or in a move that another player's game
    /// leads, whose kept steps may be past (as for ToldOnTheWay). Those that wait for a move that the creature plays
    /// here by itself are in its line already (see <see cref="WaitsForOwnMove"/>). Not for one of a state machine on a
    /// way of its own or in a move that another player's game leads, which goes by the scene host's steps alone.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="player">The player whose game the step came from.</param>
    /// <param name="step">The step.</param>
    /// <param name="besides">A state machine whose steps are not looked at, as this game takes them now.</param>
    private (Fsm Machine, CoopSaveUpdate Step)? HeldBefore(
        Fsm fsm,
        ClientPlayerData player,
        CoopSaveUpdate step,
        Fsm? besides = null
    ) {
        if (_ownWays.Contains(fsm) || _ledMoves.ContainsKey(fsm) ||
            OwnCreatures.Owning(fsm.GameObject) is not { } creature) {
            return null;
        }

        foreach (var pair in _keptOwnSteps) {
            var (from, first, _) = pair.Value[0];
            if (IsOther(pair.Key) && !_ownWays.Contains(pair.Key) && !_ledMoves.ContainsKey(pair.Key) &&
                IsBefore(from, first)) {
                return (pair.Key, first);
            }
        }

        return null;

        bool IsOther(Fsm other) {
            return other != fsm && other != besides && other.FsmComponent != null &&
                   OwnCreatures.Owning(other.GameObject) == creature;
        }

        bool IsBefore(ClientPlayerData from, CoopSaveUpdate held) {
            return from.Id == player.Id && held.Order < step.Order;
        }
    }

    /// <summary>
    /// What a step in the line of a creature still waits for here, with its state machine, or null, also for a word of
    /// what a step did there, which goes where it is in line: the step of another state machine of the creature that
    /// that one still holds (see <see cref="HeldBefore"/>), or itself, for the end of a move that the creature plays
    /// here by itself (see <see cref="PlaysOwnMove"/>).
    /// </summary>
    private (Fsm Machine, CoopSaveUpdate Step)? HeldFor(
        (ClientPlayerData Player, CoopSaveUpdate Step) word,
        Fsm? besides = null
    ) {
        if (word.Step.PartCount is not (0 or OwnStruckPart or OwnHostStruckPart) ||
            FsmOf(word.Step) is not { } fsm) {
            return null;
        }

        return PlaysOwnMove(fsm) ? (fsm, word.Step) : HeldBefore(fsm, word.Player, word.Step, besides);
    }

    /// <summary>
    /// The state machine here that a step of the scene host's is of, or null where none is here any more.
    /// </summary>
    private static Fsm? FsmOf(CoopSaveUpdate step) {
        return OwnCreatures.Find(step.Scene, step.ObjectPath) is { } holder && holder != null
            ? MachineOfStep(holder, step)?.Fsm
            : null;
    }

    /// <summary>
    /// The line of steps of the scene host's of a creature that every game runs by itself, which an object is or is a
    /// part of (see <see cref="InLine"/>), or null.
    /// </summary>
    private InLine? LineOf(GameObject of) {
        return _stepsInLine.Count > 0 && OwnCreatures.Owning(of) is { } creature &&
               _stepsInLine.TryGetValue(creature, out var line)
            ? line
            : null;
    }

    /// <summary>
    /// Takes the steps of the scene host's in the line of a creature that every game runs by itself, which an object
    /// is or is a part of (see <see cref="InLine"/>), out of it, as they came, to be taken in one go now, up to the
    /// first that still waits behind a step held here of another state machine of the creature but for those of one
    /// state machine, which this game takes in that go, or for a move that it plays here by itself (see
    /// <see cref="HeldFor"/>): that one and those after it stay in line.
    /// </summary>
    /// <param name="of">The creature or a part of it.</param>
    /// <param name="besides">The state machine whose steps this game takes in that go.</param>
    /// <param name="since">When the line began (see <see cref="InLine.Since"/>), or null where it had none.</param>
    private List<(ClientPlayerData Player, CoopSaveUpdate Step)> TakeOutOfLine(
        GameObject of,
        Fsm? besides,
        out float? since
    ) {
        since = null;
        if (OwnCreatures.Owning(of) is not { } creature || !_stepsInLine.Remove(creature, out var line)) {
            return [];
        }

        since = line.Since;
        var steps = line.Steps;
        for (var count = 0; count < steps.Count; count++) {
            if (HeldFor(steps[count], besides) is var (machine, held)) {
                StayInLine(creature, steps.GetRange(count, steps.Count - count), machine, held, line.Since);
                return steps.GetRange(0, count);
            }
        }

        return steps;
    }

    /// <summary>
    /// Takes the steps of the scene host's in the line of a creature that every game runs by itself (see
    /// <see cref="InLine"/>), as they came, up to one that still waits behind a step held here of another state
    /// machine of the creature (see <see cref="HeldFor"/>), or after one that puts it into a line again, behind which
    /// the rest wait as they came, but for one that waits for a move that the creature plays here by itself, after which
    /// each of the rest is looked at still (see <see cref="WaitsForOwnMove"/>), or up to a blow of another player whose
    /// thing cannot take it yet (see <see cref="TakeWord"/>). The steps that the state machines of
    /// the creature took by themselves since the line began are looked at for them all the while (see
    /// <see cref="_lineTaken"/>).
    /// </summary>
    private void TakeLine(GameObject creature) {
        if (!_stepsInLine.Remove(creature, out var line)) {
            return;
        }

        var steps = line.Steps;
        var taken = _lineTaken;
        _lineTaken = (creature, line.Since);
        try {
            for (var i = 0; i < steps.Count; i++) {
                if (LineOf(creature) is { OwnMove: null } or { MoveThrough: not null }) {
                    PutInLine(creature, steps.Skip(i), line.Since);
                    return;
                }

                if (HeldFor(steps[i]) is var (machine, held) && held != steps[i].Step) {
                    StayInLine(creature, steps.GetRange(i, steps.Count - i), machine, held, line.Since);
                    return;
                }

                if (!TakeWord(steps[i].Player, steps[i].Step)) {
                    PutInLine(creature, steps.Skip(i), line.Since);
                    return;
                }
            }
        } finally {
            _lineTaken = taken;
        }
    }

    /// <summary>
    /// Has steps of the scene host's of a creature that every game runs by itself wait on in its line, behind a step
    /// of another state machine of it that that one still holds here, or for a move that it plays here by itself (see
    /// <see cref="HeldFor"/>).
    /// </summary>
    private void StayInLine(
        GameObject creature,
        List<(ClientPlayerData Player, CoopSaveUpdate Step)> steps,
        Fsm machine,
        CoopSaveUpdate held,
        float? since
    ) {
        PutInLine(creature, steps, since).OwnMove ??= OwnMoveOf(machine);
        Logger.Info(
            $"[Own creatures] '{steps[0].Step.ObjectPath}' waits on with {steps.Count} step(s) of the scene host's " +
            $"in line, from '{steps[0].Step.StateName}' of '{steps[0].Step.FsmName}' on, " + (held == steps[0].Step
                ? "for the end of a move that its creature plays here by itself"
                : $"behind '{held.StateName}' of '{machine.Name}', which " +
                  $"'{OwnCreatures.PlaceOf(machine.GameObject)}' still holds here")
        );
    }

    /// <summary>
    /// Notes of a step of the scene host's that came here the step of its state machine that came before it, with how
    /// long after that it came: as long as the scene host's creature was in the state between them (see
    /// <see cref="StillOnItsWay"/>).
    ///
    /// One that was taken there before that one is let go of, unless the later one waits in the line of its creature,
    /// where it goes in before it (see <see cref="PlaceInLine"/>): the creature here is past it, or gets to the later
    /// one without it. A direct connection brings what was lost on its way after what went out later, where Steam's
    /// brings all in order. Kept until the creature would get to it by itself, which it had already, it took a flyer
    /// a second back (two test games, 12-28).
    /// </summary>
    /// <returns>Whether the step still counts, as any other word does.</returns>
    private bool NoteStay(ClientPlayerData player, CoopSaveUpdate update) {
        if (update.PartCount is not (0 or OwnToldPart or OwnStruckPart or OwnHostStruckPart)) {
            return true;
        }

        var machine = (player, update.ObjectPath, update.FsmName);
        if (_stepsCame.TryGetValue(machine, out var last)) {
            if (update.Order < last.Order) {
                if (OwnCreatures.Find(update.Scene, update.ObjectPath) is { } creature &&
                    LineOf(creature) is { } line && PlaceInLine(line, player, update) < line.Steps.Count) {
                    return true;
                }

                Logger.Info(
                    $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{update.FsmName}' in " +
                    $"{player.Username}'s game before it went to '{last.State}' there, which came first: let go of"
                );
                return false;
            }

            update.LeftThere = last.State;
            update.StayedThere = update.CameAt - last.At;
        }

        _stepsCame[machine] = (update.StateName, update.CameAt, update.Order);
        return true;
    }

    /// <summary>
    /// Forgets the last steps that came of a creature, as another game runs it from now on: the first step of that one
    /// goes on from where the creature is there, and not from the last step that it made as it ran it before.
    /// </summary>
    private void ForgetStepsCame(GameObject creature) {
        var place = OwnCreatures.PlaceOf(creature);
        var of = _stepsCame.Keys.Where(each => each.Place == place || each.Place.StartsWith(place + "/")).ToList();
        foreach (var machine in of) {
            _stepsCame.Remove(machine);
        }
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is still on its way here, in the state that its state machine
    /// is in, to where the scene host's was as it took a step out of that state: away from there, it goes there at
    /// speed, and has not been in the state for as long as that one was. It plays that through before it takes the
    /// step, which cut its way short and put it there: of the 208 times that a creature was put more than 3 away in the
    /// logs of 11-29, 72 were out of a state that it had not been in for as long, as with a boss's jump of 0.4 s, to
    /// the end of which it was put as it began, 7.4 away (the user's log, 20:58:48.355; the user, 11-23). Not one that
    /// waits for the step, nor one out of sight here, nor one that catches a player with it (see
    /// <see cref="IsOfACatch"/>), nor one that keeps after a player, which goes after the player in each game and is
    /// put where the scene host's is when far from it (see CoopSave.OwnFollows).
    /// </summary>
    private bool StillOnItsWay(Fsm fsm, CoopSaveUpdate step) {
        if (step.PartCount != 0 || fsm.ActiveState is not { } state || state.Name != step.LeftThere ||
            TimeIn(state) >= step.StayedThere || Time.unscaledTime - step.CameAt >= MoveThroughWait ||
            _heldOwnSteps.ContainsKey(fsm) || OwnCreatures.IsPart(fsm.GameObject) || KeepsAfterAPlayer(state) ||
            !MovesAt(fsm, step) || StaysWhereItIs(fsm, step) || IsOfACatch(fsm, step) || IsUnseen(fsm.GameObject) ||
            !OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body)) {
            return false;
        }

        var way = new Vector2(step.Values[0], step.Values[1]) - (Vector2) body.transform.position;
        return body.linearVelocity.magnitude >= RunsPastSpeed && Vector2.Dot(body.linearVelocity, way) > 0f;
    }

    /// <summary>
    /// How long a state machine has been in a state that it is in, in seconds of real time, as the steps of the scene
    /// host's come. The time that the game keeps of a state stands still once its actions are through, and while the
    /// game does.
    /// </summary>
    private static float TimeIn(FsmState state) {
        return FsmTime.RealtimeSinceStartup - state.RealStartTime;
    }

    /// <summary>
    /// Sets each creature that every game runs by itself, one of whose state machines has not got by itself to the
    /// first of the steps of the scene host's that it kept within <see cref="MoveThroughWait"/> of when that step came,
    /// onto the scene host's latest: that state machine onto those steps, and then in the same go every step of the
    /// creature that waited in line behind them (see <see cref="InLine"/>), as they came, none of them kept to be got
    /// to by itself again nor waiting for a move (the user, 11-23; the user, 12-16), up to one that still waits behind
    /// a step that another state machine of the creature holds here (see <see cref="TakeOutOfLine"/>), with no noise on
    /// the way to those of each state machine that the scene host's game made in the frame of the last of them (see
    /// <see cref="_stepsAsIs"/>). The silk boss waited 4.5 s in its lift for a moment of a look that never came, with
    /// the steps there that it was to get to by itself kept, before a step came that it does not get to by itself, and
    /// 4.7 s more as that step and those after it, taken at the second of the move, waited once more behind the steps
    /// kept (the user's log of 11-23, 20:07:35.161 to 20:07:45.367). Not one that plays a move here by itself (see
    /// <see cref="PlaysOwnMove"/>), which goes on from the latest of the steps that come meanwhile once it is through:
    /// taken, the steps that it kept took the place of that one, as they came before it, and it went on from an older
    /// one (review of c0764ad).
    /// </summary>
    private void UpdateKeptSteps() {
        if (_keptOwnSteps.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        foreach (var fsm in _keptOwnSteps.Keys.ToList()) {
            if (fsm.FsmComponent == null) {
                _keptOwnSteps.Remove(fsm);
                continue;
            }

            // Set onto the latest, another state machine of the creature may have got to its own as well
            if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
                continue;
            }

            // One that waits here for the scene host's step out of where it is gets to none of them by itself (see
            // ReachesByItself). Nor does one that another one was to tell the first of them, which is past that here
            // and told it where it did not hear it, or was taken elsewhere, nor one whose next step came behind one
            // that it was told (see KeepsForAfterMove)
            var holds = _heldOwnSteps.TryGetValue(fsm, out var heldIn);
            var cutShort = CutShortThere(fsm, kept[0].Step);
            var toldNoMore = !kept[0].ByItself && !holds && !ReachesByItself(fsm, kept[0].Step.StateName);
            var inTime = now - kept[0].Step.CameAt < MoveThroughWait;
            if (!holds && !cutShort && !toldNoMore && inTime) {
                // Behind, it ends where it stands or winds up into that step sooner (see CatchUpBehind)
                CatchUpBehind(fsm, kept[0].Step);
                continue;
            }

            if (PlaysOwnMove(fsm)) {
                continue;
            }

            // It has got to the state here that a blow there cut short for the first of them. Or the step out came
            // while it was still on its way to where it waits, and was kept, as another way leads there that it takes
            // by itself: the scene host's skater turned at the end of its skim, which the skater here, still skimming,
            // would get to by itself through a bump at a wall; at the end of its skim it waited for the scene host's
            // step out for a second, in 30 of the 45 times in four minutes that it was set onto the scene host's latest
            // (the partner's log of 11-28, 16:26:40.200). Or another state machine of the creature told it to go there
            // now (see ToldOnTheWay). It takes the step, before those that wait for a move of the creature (review of
            // 510bb37: it went behind them, and was taken after them), as the game has it, and gets to the rest of them
            // by itself as before, where it does
            if (holds || cutShort || toldNoMore) {
                Logger.Info(
                    $"[Own creatures] '{kept[0].Step.ObjectPath}' " + (holds
                        ? $"waits in '{heldIn.In}' of '{fsm.Name}' for the scene host's step, which came already as one " +
                          $"that it was to get to by itself, and goes to '{kept[0].Step.StateName}'"
                        : $"goes to '{kept[0].Step.StateName}' of '{fsm.Name}', a step of the scene host's that it " +
                          "was to get to by itself, as " + (cutShort
                              ? $"a blow cut '{fsm.ActiveStateName}' short there"
                              : $"nothing is on its way to tell it so in '{fsm.ActiveStateName}'"))
                );
                _takingStepsAfterMove = true;
                _playingAsIs++;
                try {
                    TakeKeptSteps(
                        fsm,
                        step => _heldOwnSteps.ContainsKey(fsm) || CutShortThere(fsm, step) ||
                                (holds || toldNoMore) && !ReachesByItself(fsm, step.StateName)
                    );
                } finally {
                    _takingStepsAfterMove = false;
                    _playingAsIs--;
                }

                continue;
            }

            Logger.Info(
                $"[Own creatures] '{kept[0].Step.ObjectPath}' did not get to '{kept[0].Step.StateName}' of " +
                $"'{fsm.Name}' by itself within {MoveThroughWait:F1}s of when it came, and is set onto the scene " +
                "host's latest"
            );
            var after = TakeOutOfLine(fsm.GameObject, fsm, out var since);
            var steps = kept.Select(each => (each.Player, each.Step)).Concat(after).ToList();
            var setAt = FsmTime.RealtimeSinceStartup;
            var speed = OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body)
                ? body.linearVelocity
                : Vector2.zero;
            PlayLastFramesAsIs(steps);
            var taken = _lineTaken;
            if (since is { } began) {
                _lineTaken = (OwnCreatures.Owning(fsm.GameObject)!, began);
            }

            _takingStepsAfterMove = true;
            _settingOntoLatest = true;
            try {
                TakeKeptSteps(fsm);
                foreach (var (player, step) in after) {
                    TakeWord(player, step, true);
                }
            } finally {
                _takingStepsAfterMove = false;
                _settingOntoLatest = false;
                _lineTaken = taken;
                _stepsAsIs.Clear();
                _atStepAsIs.Clear();
            }

            // As far on as it would have got since its latest step came (see RunOnFromLatest)
            RunOnFromLatest(fsm, steps.Select(each => each.Step), setAt, speed);
        }
    }

    /// <summary>
    /// Has those of the words of the scene host's that this game sets a creature through in one go that play as the
    /// game has them play so (see <see cref="_stepsAsIs"/>): the words of each state machine of the creature and of its
    /// parts that that game made in the frame of the last of them, and apart from them those of its picks in the frame
    /// of its last pick, which tells a part of the room and takes the state machine nowhere (review of 4362d0d: the
    /// step into the state that picks, which the creature stayed in, made no sound, as the pick was the last word).
    /// The frames of another game than that of the last count for nothing (review of 986fb1d2: the scene host's before
    /// another's).
    /// </summary>
    private void PlayLastFramesAsIs(List<(ClientPlayerData Player, CoopSaveUpdate Word)> words) {
        var lasts = new Dictionary<(string, string, bool), (ushort Player, uint Frame)>();
        foreach (var (player, word) in words) {
            lasts[KindOf(word)] = (player.Id, word.Frame);
        }

        _stepsAsIs.UnionWith(
            words.Where(each => lasts[KindOf(each.Word)] == (each.Player.Id, each.Word.Frame)).Select(each => each.Word)
        );

        // A word of a part of the creature, of a state machine of it, and whether it is a pick
        static (string, string, bool) KindOf(CoopSaveUpdate word) {
            return (word.ObjectPath, word.FsmName, word.PartCount == OwnPickPart);
        }
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// plays a move here by itself, or goes with one (see <see cref="OwnMoveOf"/>): it goes on from the steps of the
    /// scene host's that came meanwhile once the creature is through (see WaitsForOwnMove, UpdateOwnLeaps), and goes by
    /// no word of where the scene host's is meanwhile (see GoesBy).
    /// </summary>
    private bool PlaysOwnMove(Fsm fsm) {
        return OwnMoveOf(fsm) != null;
    }

    /// <summary>
    /// The state machine that plays a move here by itself, a leap, a strike back, a catch, a talk or the rest of a move
    /// after a hurt (see PlaysOwnLeap), that a state machine of a creature that every game runs by itself plays or goes
    /// with: itself, one of the creature that it is a part of, or one with which the creature holds this game's player
    /// in a catch here (see HoldsAPlayer); null for none, and for one that died in it, which plays it no more.
    /// </summary>
    private Fsm? OwnMoveOf(Fsm fsm) {
        if (_ownLeaps.Count == 0 || OwnCreatures.Owning(fsm.GameObject) is not { } owner || owner == null ||
            !owner.activeInHierarchy) {
            return null;
        }

        if (_ownLeaps.ContainsKey(fsm)) {
            return fsm;
        }

        var isPart = OwnCreatures.IsPart(fsm.GameObject);
        foreach (var (mover, leap) in _ownLeaps) {
            if (!leap.Through && (isPart && mover.GameObject == owner ||
                                  InCatchNow(mover) && OwnCreatures.Owning(mover.GameObject) == owner)) {
                return mover;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a state that a state machine of a creature that every game runs by itself goes to is that of a step of
    /// the scene host's that plays as the game has it as this game sets the creature through steps in one go, a pick
    /// aside (see <see cref="_stepsAsIs"/>).
    /// </summary>
    private bool IsStateOfStepAsIs(Fsm fsm, FsmState state) {
        var place = OwnCreatures.PlaceOf(fsm.GameObject);
        var key = MachineKeys.Of(fsm);
        return _stepsAsIs.Any(
            step => step.PartCount != OwnPickPart && step.ObjectPath == place && step.FsmName == key &&
                    step.StateName == state.Name
        );
    }

    /// <summary>
    /// Takes a word of what a step of the scene host's did there, a catch, a strike back, a hurt of a player or a pick,
    /// which, as one that plays as the game has it as this game sets the creature through steps in one go (see
    /// <see cref="_stepsAsIs"/>), plays so, with what it sets off (see <see cref="EnterQuietOnTheWay"/>).
    /// </summary>
    private void TakeWhatStepDid(CoopSaveUpdate update, Action take) {
        if (!_stepsAsIs.Contains(update)) {
            take();
            return;
        }

        _playingAsIs++;
        try {
            take();
        } finally {
            _playingAsIs--;
        }
    }

    /// <summary>
    /// Lets a state machine go to a state as the game has it, but while this game sets state machines through steps of
    /// the scene host's one after another in a frame, those that they kept to get to by themselves (see
    /// <see cref="TakeKeptSteps"/>) and those up to the latest, half a second behind it (see
    /// <see cref="UpdateKeptSteps"/>): a state on the way, which the next step takes it out of at once, plays no sound
    /// once and shakes no camera (see <see cref="NoisesOnTheWay"/>), as the sounds of all of them would come at once
    /// and their shakes pile up (the user, 11-23), and starts no roar that ends with it (see
    /// <see cref="RoarsInStateAlone"/>). The steps of each state machine that the scene host's game made in the frame
    /// of the last of them, or of the death that they come before, play as the game has them, as they played there at
    /// once (see <see cref="_stepsAsIs"/>), from the way into them on, or from where it gets to their state by itself
    /// (see <see cref="_atStepAsIs"/>), and so do a word of what a step did there among them (see
    /// <see cref="TakeWhatStepDid"/>), a move that this game plays by itself, the steps after which wait for its end
    /// (see <see cref="PlaysOwnMove"/>), a step that a state machine kept and waits for now, or that a blow there cut
    /// its state short for (see <see cref="UpdateKeptSteps"/>), and what such a state sets off in other state machines
    /// as it starts. What a state on the way sets off in a part stays as quiet as it. So does a state that a state
    /// machine goes through in a frame on what is left of a way of its own (see <see cref="PlayOnInAFrame"/>), one that
    /// a creature that had not got up yet goes through as it gets up on its way into a step (see WalkInto), and one on
    /// the way to the state that a member who has just come in finds it in, which it went through before they came.
    /// </summary>
    private void EnterQuietOnTheWay(Action<Fsm, FsmState> orig, Fsm fsm, FsmState toState) {
        if (_playOn?.Fsm == fsm) {
            _playedOn.Add(toState.Name);
        }

        var quiet = _playOn != null || _gettingUpFrom != null ||
                    _wayInStep is { PartCount: OwnToldPart } && OwnCreatures.PlaysSceneHostsStep(fsm);
        if (!_takingKeptSteps && !_settingOntoLatest && !quiet) {
            orig(fsm, toState);
            return;
        }

        if (!quiet && (_playingAsIs > 0 || _atStepAsIs.Contains(fsm) || PlaysOwnMove(fsm))) {
            _playingAsIs++;
            try {
                orig(fsm, toState);
            } finally {
                _playingAsIs--;
            }

            return;
        }

        var muted = new List<FsmStateAction>();
        foreach (var action in toState.Actions) {
            if (action.Enabled && (NoisesOnTheWay.Contains(action.GetType().Name) || RoarsInStateAlone(action))) {
                action.Enabled = false;
                muted.Add(action);
            }
        }

        try {
            orig(fsm, toState);
        } finally {
            foreach (var action in muted) {
                action.Enabled = true;
            }
        }
    }

    /// <summary>
    /// Whether an action starts a roar that ends with its state. In a state on the way (see
    /// <see cref="EnterQuietOnTheWay"/>) it takes hold of the player and lets go of them in one go, and its end gives
    /// them control back whatever else holds them: a boss that got up in the user's game as they woke on the bench of
    /// its room, to where it was in the partner's, let go of them there (see BindCoop.KeepsRoarOffTheBench).
    /// </summary>
    private static bool RoarsInStateAlone(FsmStateAction action) {
        return action is HutongGames.PlayMaker.Actions.StartRoarEmitter { stopOnExit: true } or
            HutongGames.PlayMaker.Actions.StartRoarEmitterV2 { stopOnExit: true };
    }

    /// <summary>
    /// Has the steps of the scene host's in the line of each creature (see <see cref="InLine"/>) be taken, as they
    /// came, a frame after nothing before the first of them is held here any more, outside of the step of a state
    /// machine: the state machine that plays its move through first got by itself to the last of the steps before them
    /// (the user, 11-23), or is no longer on its way to where the scene host's was as it took the first of them (see
    /// <see cref="StillOnItsWay"/>), and no other state machine of the creature, or of a part of it, still holds a step
    /// of that game's from before it (see <see cref="HeldFor"/>), as it got there. A blow of another player at the head
    /// of the line is taken as soon as its thing can take it (see <see cref="TakeStrikesAtHead"/>). One that went on a
    /// way of its own from a blow or a hurt here meanwhile, or that does not get to the first of those by itself any
    /// more, takes them now as well, after those, as before (see <see cref="TakeKeptSteps"/>), and one that does not
    /// get to those in time is set onto them and these (see <see cref="UpdateKeptSteps"/>). Where one of them is a step
    /// that a state machine of the creature gets to by itself again, or one that waits behind a step held here again,
    /// the rest wait once more (see <see cref="TakeLine"/>).
    /// </summary>
    private void UpdateStepsInLine() {
        if (_stepsInLine.Count == 0) {
            return;
        }

        _linesLookedAt.Clear();
        _linesLookedAt.AddRange(_stepsInLine.Keys);
        foreach (var creature in _linesLookedAt) {
            if (!_stepsInLine.TryGetValue(creature, out var line)) {
                continue;
            }

            var steps = line.Steps;
            var onItsWay = false;
            List<(ClientPlayerData Player, CoopSaveUpdate Step, bool ByItself)>? kept = null;

            // Gone with the creature, or with the part of it alone whose move the line waited for: the rest go on
            if (line.MoveThrough is var (gone, _) && gone.FsmComponent == null) {
                if (creature == null) {
                    _stepsInLine.Remove(creature!);
                    continue;
                }

                line.MoveThrough = null;
            }

            if (line.MoveThrough is var (fsm, first)) {
                onItsWay = _keptOwnSteps.TryGetValue(fsm, out kept);
                if (!_ownWays.Contains(fsm) && (onItsWay
                        ? ReachesByItself(fsm, kept![0].Step.StateName)
                        : StillOnItsWay(fsm, first))) {
                    continue;
                }
            }

            // Behind a move that it plays here by itself: gone through in a frame, once it is through (see
            // UpdateOwnLeaps, which has the end of most)
            if (line.OwnMove != null) {
                line.MoveThrough = null;
                GoesOnAfterOwnMove(creature, line, line.OwnMove);
                continue;
            }

            if (HeldFor(steps[0]) is var (_, held) && held != steps[0].Step || !TakeStrikesAtHead(creature, line)) {
                continue;
            }

            var why = line.MoveThrough is not var (moving, _)
                ? $"has every step of {steps[0].Player.Username}'s game before them here, " +
                  $"{Time.unscaledTime - steps[0].Step.CameAt:F2}s after the first of them came"
                : !onItsWay
                    ? $"is through its move in '{moving.Name}' here, {Time.unscaledTime - steps[0].Step.CameAt:F2}s " +
                      "after the first of them came"
                    : _ownWays.Contains(moving)
                        ? $"went on a way of its own in '{moving.Name}' here"
                        : $"does not get to '{kept![0].Step.StateName}' by itself any more";
            Logger.Info(
                $"[Own creatures] '{steps[0].Step.ObjectPath}' {why}, and takes the {steps.Count} step(s) of the " +
                "scene host's that waited in line, as they came: " +
                string.Join(", ", steps.Select(each => $"'{each.Step.StateName}'"))
            );
            _takingStepsAfterMove = true;
            try {
                TakeLine(creature);
            } finally {
                _takingStepsAfterMove = false;
            }
        }
    }

    /// <summary>
    /// Has a creature that is about to die as another game told take the steps of the scene host's that its state
    /// machines kept to get to by themselves, and those that wait in its line, as they came, so that it does before
    /// its death here what it did before it there, and none of them takes it out of its death. Those that that game
    /// made in the frame of the death play as the game has them, as they played there at once with it, and the rest are
    /// on the way (see <see cref="_stepsAsIs"/>): the blast of the pirate that blows itself up as it lands, a step
    /// before the one into its death in the same frame there, plays here with its sound and its shake. Where another
    /// game than the scene host's told the death, with three players or more, its frames count for nothing against
    /// those of the steps, and all of them are on the way. Nothing of its own starts on them, and it comes back from
    /// no death on them (see <see cref="_stepsBeforeDeathOf"/>). A move that it plays here by itself ends with its
    /// death there, and the steps that wait for the end of it are among them (see <see cref="EndOwnMove"/>).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="teller">The player whose game told the death.</param>
    /// <param name="frame">The frame of the death in that game.</param>
    private void TakeStepsBeforeDeath(GameObject creature, ClientPlayerData teller, uint frame) {
        _stepsBeforeDeathOf = creature;
        try {
            foreach (var (fsm, leap) in _ownLeaps.ToList()) {
                if (fsm.FsmComponent != null && OwnCreatures.Owning(fsm.GameObject) == creature) {
                    EndOwnMove(fsm, leap);
                }
            }

            TakeStepsAtHand(
                creature,
                words => _stepsAsIs.UnionWith(
                    words.Where(each => each.Player.Id == teller.Id && each.Word.Frame == frame)
                        .Select(each => each.Word)
                )
            );
        } finally {
            _stepsBeforeDeathOf = null;
        }
    }

    /// <summary>
    /// Has a creature take in one go every step of the scene host's that its state machines kept to get to by
    /// themselves, and those that wait in its line, as they came.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="noteAsIs">Notes which of them play as the game has them (see <see cref="_stepsAsIs"/>); the rest
    /// are on the way.</param>
    private void TakeStepsAtHand(
        GameObject creature,
        Action<List<(ClientPlayerData Player, CoopSaveUpdate Word)>> noteAsIs
    ) {
        var machines = _keptOwnSteps.Keys
            .Where(fsm => fsm.FsmComponent != null && OwnCreatures.Owning(fsm.GameObject) == creature).ToList();
        var words = machines.SelectMany(fsm => _keptOwnSteps[fsm]).Select(each => (each.Player, each.Step)).ToList();

        // The line is that of the creature that a part with health of its own is of (review of 3c95bf49: looked for
        // under the part, it was not taken)
        var owner = OwnCreatures.Owning(creature)!;
        _stepsInLine.Remove(owner, out var line);
        if (line != null) {
            words.AddRange(line.Steps);
        }

        noteAsIs(words);
        var taken = _lineTaken;
        if (line != null) {
            _lineTaken = (owner, line.Since);
        }

        _takingStepsAfterMove = true;
        _settingOntoLatest = true;
        try {
            foreach (var fsm in machines) {
                TakeKeptSteps(fsm);
            }

            foreach (var (player, step) in line?.Steps ?? []) {
                TakeWord(player, step, true);
            }
        } finally {
            _takingStepsAfterMove = false;
            _settingOntoLatest = false;
            _lineTaken = taken;
            _stepsAsIs.Clear();
            _atStepAsIs.Clear();
        }
    }

    /// <summary>
    /// Has a creature that every game runs by itself go after whom it goes after in the scene host's game, which
    /// nothing here chooses for it.
    /// </summary>
    private static void TakeWhomItGoesAfter(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        if (update.Part != ThrownThings.NoPlayer && ThrownThings.FigureOf?.Invoke(update.Part, player.Id) is
                { } target && target != null) {
            GamePatcher.TakeSceneHostsTarget(creature, target);
        }
    }

    /// <summary>
    /// Whether a step of the scene host's, which none that this game took by itself answers (see TakeOwnStep), goes
    /// into a state that the state machine here is past on its way, as the two games went on from the same state by two
    /// of its ways (the user, 12-06): the state that the scene host's left for the step, which its step before went to
    /// there (see NoteStay), leads straight into the state of the step, and into another one, that of the first step
    /// here that no step of that game answered yet, and from the state of the step, its way on by what the states do
    /// themselves leads to the state that it is in here (see <see cref="WayOnLeadsTo"/>). The way on alone let go of
    /// steps that the state machine here was behind on (review of d961962): the next swing of a part, which tells only
    /// the steps that the others wait for, back in the stand that the swing ends in here, and the next stab of the boss
    /// with the shield, still at the end of its stab here after its catch, as the stab leads on there. Not one that a
    /// way out of the state here leads into, which is its next step, as a walk that the scene host's took out of the
    /// stand that the walk ends in (see <see cref="WayInto"/>), nor one for a member who has just come in, whose
    /// creature is put into the step from where the room started it. Nor one out of a state that picks a move at
    /// random, which starts the move picked there, all of it yet to come here: the showman of the stage picked to whirl
    /// there with 352 health, at a blow of this game's player that was yet to be taken off, and roared here with 349,
    /// under the 350 of its second part, so that each game played a move of its own for 2.5 s (two test games, 12-24).
    /// Nor where the first step here is the one that it is in still: it played none of the other way, and all of the
    /// step's is yet to come. A flyer that set off on its spin in the game that ran it, as that one handed it over, had
    /// gone on from its hover here a moment before, and let go of the spin: it flew elsewhere here while it spun there,
    /// and was put 6.6 after that. All ten such steps of an evening were followed by a creature that stood and was
    /// then put elsewhere, or by nothing (both logs of 12-31, 23:07:21.366).
    /// </summary>
    private bool PassedOnItsWay(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount != OwnToldPart && update.LeftThere is { } left && fsm.ActiveState is { } at &&
               at.Name != update.StateName && fsm.GetState(update.StateName) is { } state &&
               fsm.GetState(left) is { } split && !GamePatcher.PicksAMove(split) &&
               KeptOwnSteps(fsm) is [var first, ..] && first.State != at.Name &&
               first.State != update.StateName && LeadsStraightInto(split, update.StateName) &&
               LeadsStraightInto(split, first.State) && WayInto(fsm, update.StateName) == null &&
               WayOnLeadsTo(fsm, state, at.Name, [], false);

        static bool LeadsStraightInto(FsmState from, string to) {
            return Array.Exists(from.Transitions, way => way.ToState == to);
        }
    }

    /// <summary>
    /// Whether a step of the scene host's, which is none that a state machine here took a moment ago, goes into a state
    /// that the state machine here is past: it went through it since it last started, and nothing takes it there any
    /// more from where it is now, which it got to from there.
    /// </summary>
    private bool IsPast(Fsm fsm, CoopSaveUpdate update) {
        var name = update.StateName;
        return fsm.ActiveStateName != name && _statesBehind.TryGetValue(fsm, out var behind) &&
               behind.Contains(name) && !HasOwnStep(fsm, update) && !IsDead(fsm.GameObject) &&
               !GetsTo(fsm, fsm.ActiveState, name) && GetsTo(fsm, fsm.GetState(name), fsm.ActiveStateName);

        static bool IsDead(GameObject creature) {
            return OwnCreatures.IsMarkedDead(creature) ||
                   creature.TryGetComponent<HealthManager>(out var health) && health.isDead;
        }
    }

    /// <summary>
    /// Whether anything takes a state machine from one of its states to another, over as many as it takes.
    /// </summary>
    private static bool GetsTo(Fsm fsm, FsmState? from, string to) {
        if (from == null) {
            return false;
        }

        var ahead = new Stack<FsmTransition>(from.Transitions.Concat(fsm.GlobalTransitions));
        var seen = new HashSet<string>();
        while (ahead.Count > 0) {
            var next = ahead.Pop().ToState;
            if (next == to) {
                return true;
            }

            if (!seen.Add(next) || fsm.GetState(next) is not { } state) {
                continue;
            }

            foreach (var transition in state.Transitions) {
                ahead.Push(transition);
            }
        }

        return false;
    }

    /// <summary>
    /// The first step of a state machine here, of those that no step of the scene host's answered yet, that went to the
    /// state of a step of the scene host's creature after as many rolls, which is that step, or null if it took none.
    /// It is answered, and so are the steps before it, which the scene host's did not take: a later step of the scene
    /// host's that goes to the same state after as many rolls, like the next of two that a state machine with no
    /// rolls goes between, is not taken for it. One that it took on a way of its own from a blow is found by its state
    /// alone (see _ownWays). With none found, the steps stay kept for the scene host's next ones, as long as they are
    /// kept (see <see cref="OwnStepsKeptFor"/>): dropped, the steps that it took before the word of the next came were
    /// taken for steps yet to take, and it was set back onto them (both logs of 12-03).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="update">The step of the scene host's.</param>
    /// <param name="newest">Whether the step is the last that it took, the one it is at.</param>
    private OwnStep? TakeOwnStep(Fsm fsm, CoopSaveUpdate update, out bool newest) {
        newest = false;
        if (KeptOwnSteps(fsm) is not { } steps) {
            return null;
        }

        var index = OwnStepIndex(fsm, steps, update);
        if (index < 0) {
            // What it did here before a member who has just come in is told where it is there is no step of that game's
            if (update.PartCount == OwnToldPart) {
                steps.Clear();
            }

            return null;
        }

        var took = steps[index];
        newest = index == steps.Count - 1;
        steps.RemoveRange(0, index + 1);
        return took;
    }

    /// <summary>
    /// Where among the steps of a state machine here that no step of the scene host's answered yet the one is that a
    /// step of the scene host's is (see <see cref="TakeOwnStep"/>), or -1: of the same state, after as many rolls and
    /// tells of the state machine's own (see SharedDice.SameRollsOf). What a member who has just come in is told is
    /// where it is there now, which is the step that it is at here, if it is that one, after as many rolls of what no
    /// other word sets (see SharedDice.SameRollsAtJoin): the others it took by itself from where the room started it,
    /// which no step of the scene host's is. Taken for the first of them, the word of
    /// the flyer of the bone town that patrols up high, which goes round by two states and no rolls, would leave the
    /// rest to be taken for the scene host's next steps, as those of the user's game were after a join, which held it
    /// 6.0 s for a step that it had not taken, and put it 19.0 to where the scene host's was (the user's log of 12-01,
    /// 20:10:32.898 to 38.949).
    /// </summary>
    private int OwnStepIndex(Fsm fsm, List<OwnStep> steps, CoopSaveUpdate update) {
        if (update.PartCount == OwnToldPart) {
            return steps.Count > 0 && steps[^1].State == update.StateName &&
                   SharedDice.SameRollsAtJoin(fsm, steps[^1].Counts, update.Amounts)
                ? steps.Count - 1
                : -1;
        }

        // While a step of that game's that it is to get to by itself still waits (see KeepOwnStep), it is behind that
        // game, whose later steps are none that it took before that one came. A flyer that goes to and fro by the same
        // states at both ends had turned round here just after it was handed over, as it had before that in the game
        // that ran it from then on, which never told of it: the next turn there was taken for that one, the steps that
        // waited went by, and as it seemed two seconds ahead it went slower, until each game had it at the other end,
        // for 24 minutes (both logs of 12-27, 00:57:50)
        var waitsSince = _keptOwnSteps.TryGetValue(fsm, out var kept) ? kept[0].Step.CameAt : float.NegativeInfinity;
        var index = steps.FindIndex(
            step => step.At > waitsSince && step.State == update.StateName &&
                    SharedDice.SameRollsOf(fsm, step.Counts, update.Amounts)
        );

        // One that it took on a way of its own from a blow came at another moment of its way here, after other rolls
        // than there, and so did those that it took since it went on by itself (see CoopSave.OwnAlone): it is the first
        // of the same state (the user, 11-17)
        return index >= 0
            ? index
            : steps.FindIndex(step => (step.OwnWay || step.Alone) && step.State == update.StateName);
    }

    /// <summary>
    /// Whether a state machine here took the step that a step of the scene host's is, which no step of the scene
    /// host's answered yet (see <see cref="TakeOwnStep"/>), leaving the steps as they are.
    /// </summary>
    private bool HasOwnStep(Fsm fsm, CoopSaveUpdate update) {
        return KeptOwnSteps(fsm) is { } steps && OwnStepIndex(fsm, steps, update) >= 0;
    }

    /// <summary>
    /// The first of the steps that a state machine here took at a blow of this game's player that no step of the scene
    /// host's answered yet (see <see cref="TakeOwnStep"/>), or null for none.
    /// </summary>
    private OwnStep? FirstOwnStepAt(Fsm fsm, uint strike) {
        return KeptOwnSteps(fsm) is { } steps && steps.FindIndex(step => step.Strike == strike) is >= 0 and var index
            ? steps[index]
            : null;
    }

    /// <summary>
    /// The steps that a state machine of a creature that every game runs by itself keeps, the last one last, those
    /// taken longer ago than they are kept let go of but for the step that it is at (see
    /// <see cref="OwnStepsKeptFor"/>), or null for one that took none. In a leap that it plays here by itself, those
    /// that were kept as it began and all since stay, as the steps of the scene host's that come meanwhile are looked
    /// for among them once it is through (see UpdateOwnLeaps). So do those of every state machine of a creature with
    /// steps of the scene host's in line, from when the line began until they are taken (see <see cref="LineSince"/>):
    /// let go of meanwhile, behind a move or a talk of seconds, a step that a state machine had got to by itself and
    /// gone on from was not found for its step there any more, and it was set back into it (review of 3c95bf49). While
    /// nothing comes of the game that runs its creature, none grows older (see ClientPlayerData.TimeHeard): the steps of
    /// a slash that came 1.1 s late found none of those that a flyer had taken here, and it was put back 5.9 and slashed
    /// once more (two test games, 12-21). The last one goes as well once a step of that game's has taken it out of it: a
    /// gull that had begun its round here as the room started, and was then put where it was there, found its next turn
    /// there in that start, 5 s later, seemed as much ahead and went slower for it, up to 7.8 away (two test games, 12-22).
    /// </summary>
    private List<OwnStep>? KeptOwnSteps(Fsm fsm) {
        if (!_ownSteps.TryGetValue(fsm, out var steps)) {
            return null;
        }

        var now = _ownLeaps.TryGetValue(fsm, out var leap)
            ? leap.At
            : LineSince(fsm) ?? RunnerOf(fsm)?.TimeHeard ?? Time.unscaledTime;
        var old = steps.FindLastIndex(step => now - step.At > OwnStepsKeptFor);
        if (old >= 0) {
            var isInLast = steps[^1].State == fsm.ActiveStateName;
            steps.RemoveRange(0, Mathf.Min(old + 1, isInLast ? steps.Count - 1 : steps.Count));
        }

        return steps;
    }

    /// <summary>
    /// When the line of steps of the scene host's of the creature of a state machine began (see
    /// <see cref="InLine.Since"/>), while the steps wait in it or this game takes them (see <see cref="_lineTaken"/>),
    /// or null.
    /// </summary>
    private float? LineSince(Fsm fsm) {
        if (_stepsInLine.Count == 0 && _lineTaken == null || OwnCreatures.Owning(fsm.GameObject) is not { } creature) {
            return null;
        }

        if (_lineTaken is var (taken, since) && taken == creature) {
            return since;
        }

        return _stepsInLine.TryGetValue(creature, out var line) ? line.Since : null;
    }

    /// <summary>
    /// Adds to the counts of rolls of the kept steps of a creature that every game runs by itself that it took on a way
    /// of its own from a blow, or since it went on by itself (see TakeOwnStep), as it was just given as many more, or
    /// less, so that the scene host's game is apart from them by no more.
    /// </summary>
    private void AddToOwnWays(GameObject creature, List<int> more) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (!_ownSteps.TryGetValue(machine.Fsm, out var steps)) {
                continue;
            }

            for (var i = 0; i < steps.Count; i++) {
                if (steps[i].OwnWay || steps[i].Alone) {
                    steps[i] = steps[i] with { Counts = SharedDice.AddCounts(steps[i].Counts, more) };
                }
            }
        }
    }

    /// <summary>
    /// Puts a creature that every game runs by itself, or a part of one, at a place where another game has it. What is
    /// kept of where it was goes with it, whatever put it there: its own steps, one of which a step of the other game's
    /// may be found to be later, and what it had left to make up of its round, of which nothing is left now. After any
    /// other put but that of a step, it was drawn on past where it had just been put by what it had to make up before.
    /// </summary>
    private void PutAt(GameObject creature, Vector2 place) {
        var body = OwnCreatures.BodyOf(creature);
        var by = (Vector3) (place - (Vector2) body.position);
        body.position += by;
        MoveOwnSteps(creature, by);
        NoteStood(creature, 0f, Time.unscaledTime);
        ForgetRounds(creature);
        ForgetPath(creature);
    }

    /// <summary>
    /// Moves where the kept steps of a creature that every game runs by itself say it stood by as much as it was just
    /// moved, so that a step of the scene host's that it took before is not made up for once more.
    /// </summary>
    private void MoveOwnSteps(GameObject creature, Vector3 by) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (!_ownSteps.TryGetValue(machine.Fsm, out var steps)) {
                continue;
            }

            for (var i = 0; i < steps.Count; i++) {
                steps[i] = steps[i] with { Place = steps[i].Place + by };
            }
        }
    }

    /// <summary>
    /// A step of a state machine of a creature that every game runs by itself: the state it went to, how many times
    /// its actions had rolled before (see SharedDice.RollCounts), where the creature was, the way it faced, how far
    /// across from it the player was that it looked at, or what it fights (see FoughtHere), whether it took it on a way
    /// of its own from a blow (see TakeOwnStep), when it took it, for one that it keeps (see
    /// <see cref="OwnStepsKeptFor"/>), whether the step looks at the players (see <see cref="LooksAtPlayersAt"/>), the
    /// state that it left, whether it took it by itself as nothing came of the game that runs the creature (see
    /// CoopSave.OwnAlone), or after such a one that no step of that game answered yet, the number of the blow of this
    /// game's player that it took it at, or 0 for none and for a step that that game never tells of, whose answer would
    /// never come (see <see cref="FirstOwnStepAt"/>), and whether it was what it fights that it looked at.
    /// </summary>
    private readonly record struct OwnStep(
        string State,
        List<int> Counts,
        Vector3 Place,
        float Facing,
        float Side = 0f,
        bool OwnWay = false,
        float At = 0f,
        bool Looks = false,
        string? From = null,
        bool Alone = false,
        uint Strike = 0,
        bool Fights = false
    );

    /// <summary>
    /// The steps of the scene host's of a creature that every game runs by itself, with whose game they came from, that
    /// wait here unlooked at behind earlier ones of it that are not taken here yet, in the order that that game made
    /// them: from one that came for a state machine while it was still on its way to steps of the scene host's that it
    /// gets to by itself (see _keptOwnSteps), or to where that one was (see StillOnItsWay), and that it does not get to
    /// by itself, as it plays its move through first (see KeepsForAfterMove), with what that game told of what its
    /// steps did there; from one that came while another state machine of the creature, or of a part of it, still
    /// held a step of that game's from before it here (see WaitsInLine); from one that came while the creature played
    /// a move here by itself (see WaitsForOwnMove); or from a blow of another player whose thing could not take it yet
    /// (see LinesUp). Every step after it of the creature's state machines and of its
    /// parts waits behind it, and they are taken in that order once nothing before them is held here any more (see
    /// UpdateStepsInLine). A creature has one line at a time.
    /// </summary>
    private sealed class InLine {
        /// <summary>
        /// The state machine that plays its move through first, with its step that it does not get to by itself (see
        /// KeepsForAfterMove), behind which what a step did there and the blows of other players on the creature wait
        /// as well (see WaitsBehind), or null for a line behind steps that other state machines hold, which those
        /// do not wait for, as they did not before.
        /// </summary>
        public (Fsm Fsm, CoopSaveUpdate Step)? MoveThrough;

        /// <summary>
        /// The state machine that plays a move here by itself that steps in the line wait for (see WaitsForOwnMove),
        /// after which the creature goes through them in a frame (see GoesOnAfterOwnMove), or null.
        /// </summary>
        public Fsm? OwnMove;

        /// <summary>
        /// The steps, in the order that the scene host's game made them.
        /// </summary>
        public readonly List<(ClientPlayerData Player, CoopSaveUpdate Step)> Steps = [];

        /// <summary>
        /// When the line began, in seconds of real time, or the one that its steps waited in before: the steps that the
        /// state machines of the creature took by themselves since a second before stay kept until its steps are taken,
        /// to be found for them (see KeptOwnSteps).
        /// </summary>
        public float Since = Time.unscaledTime;
    }
}
