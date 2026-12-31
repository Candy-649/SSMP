using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// A creature that every game runs by itself, behind the scene host's, catches up where it only stands or winds up for
/// a move (the user, 12-04). A game that stood still for a moment, or took a step of the scene host's late, was that
/// much behind from then on: every later step of the scene host's that it gets to by itself came before it got there
/// (see KeepOwnStep), each move started late, and it was put where the scene host's was as the next began. In the logs
/// of 12-03 the boss of the tower was 0.2 to 1 s behind for up to 6 s, mostly after hurts of the user, and crawlers of
/// the coral 0.75 to 1 s behind for two minutes, as nothing set them right; of the stretches of a second or more
/// behind, the stands in them would have caught up 13 of 120 alone, and with half of each wind-up 37. Where the state
/// that it is in now ends by itself into such a step, it ends sooner, the way the game ends it: in a stand, one named
/// so (see <see cref="StandWords"/>) whose timer ends it and where the creature stands, at once; in a wind-up, named so
/// (see <see cref="WindUpWord"/>), once half of it played. One whose clip sets something off at a frame plays as it is.
/// Nothing else of what the creature does is cut: it goes on by itself, and gets to the step as to any other.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The words, in the names that the game gives the states of its creatures, of a state in which a creature stands
    /// between its moves and waits. Of the states so named that their own timer ended, in the logs of 12-03, the
    /// creature stood in 1889 and moved in 331, flyers hovering and the slides that end a stomp (see
    /// <see cref="StandsStill"/>). A bat that hangs from the roof waits in 'Roost' for a while that it rolls, and then
    /// wobbles: kept in it as it came into the room, it waited from when this game's room loaded, and wobbled a second
    /// after the scene host's for good (12-05 log, the user, 12-06).
    /// </summary>
    private static readonly HashSet<string> StandWords = [
        "idle", "pause", "wait", "recover", "lurking", "under", "underground", "roost"
    ];

    /// <summary>
    /// The start of the word, in the names that the game gives the states of its creatures, of a state in which a
    /// creature winds up for a move: "Antic", "Anticipate".
    /// </summary>
    private const string WindUpWord = "antic";

    /// <summary>
    /// How much of a wind-up a creature behind the scene host's plays at least before it ends it (the user, 12-04): the
    /// player in a game behind still sees the move coming.
    /// </summary>
    private const float WindUpPlayed = 0.5f;

    /// <summary>
    /// How far into a frame of a clip a sprite is that is put at it, in frames, as the game has it (see
    /// tk2dSpriteAnimator.PlayFromFrame).
    /// </summary>
    private const float ClipFrameMargin = 0.001f;

    /// <summary>
    /// Whether the name of each state that a creature behind the scene host's was in names a stand or a wind-up (see
    /// <see cref="NamedAs"/>), by the name.
    /// </summary>
    private static readonly Dictionary<string, (bool Stand, bool WindUp)> StateNames = new();

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, which kept a step of the scene host's that it
    /// gets to by itself (see <see cref="KeepOwnStep"/>), end the state that it is in now sooner where that state ends
    /// by itself into the step: a stand at once, while the creature stands, a wind-up once half of it played here.
    /// What the state waits for runs out: a timer at once, as for a machine of the room behind the scene host's (see
    /// <see cref="EndWait"/>), and the clip that it waits for to end tells its state that it did. Not one that plays
    /// a move of its own here (see <see cref="PlaysOwnMove"/>).
    /// </summary>
    private void CatchUpBehind(Fsm fsm, CoopSaveUpdate step) {
        if (fsm.ActiveState is not { } state || PlaysOwnMove(fsm) || OwnWayOut(state, step.StateName) is not { } way) {
            return;
        }

        var (stand, windUp) = NamedAs(state);
        if (!windUp && (!stand || ClipDoneEvent(way) != null || !StandsStill(fsm)) ||
            Progress(way) is not var (played, length) || played >= length ||
            windUp && played < length * WindUpPlayed) {
            return;
        }

        Logger.Info(
            $"[Own creatures] '{step.ObjectPath}' is behind the scene host's, and its '{fsm.Name}' ends " +
            (windUp
                ? $"the wind-up '{state.Name}' at {played / length:P0} of it"
                : $"the stand '{state.Name}'") +
            $", {length - played:F2}s before its time, for the step of the scene host's out of it to " +
            $"'{step.StateName}', which came {Time.unscaledTime - step.CameAt:F2}s ago"
        );
        if (!EndWait(way) && ClipDoneEvent(way) is { } done) {
            fsm.Event(done);

            // The move that it comes to starts here now, however long the frame before took (see HoldForTheFrame)
            HoldForTheFrame(fsm);
        }
    }

    /// <summary>
    /// Has a creature that every game runs by itself, just set onto the scene host's latest steps as a state machine of
    /// it did not get to its own by itself in time (see UpdateKeptSteps), go on from them: each of the state machines
    /// from its own latest (see <see cref="RunOnFrom"/>), and the creature itself once, from the last of them that put
    /// it where the scene host's was as it made a move, or else from that of the one that was late.
    /// </summary>
    /// <param name="fsm">The state machine that was late.</param>
    /// <param name="steps">The steps that the creature was set onto, as they came.</param>
    /// <param name="setAt">When this game began to set it onto them, by the clock of the state machines.</param>
    /// <param name="speed">How fast the creature was going as this game began to.</param>
    private void RunOnFromLatest(Fsm fsm, IEnumerable<CoopSaveUpdate> steps, float setAt, Vector2 speed) {
        // Of the one that was late as well it may be a step that waited in line (review of 188c2fb: the last that it
        // kept stood for it, and was older)
        var latest = new Dictionary<Fsm, CoopSaveUpdate>();
        foreach (var step in steps) {
            if (step.PartCount != OwnPickPart && OwnCreatures.Find(step.Scene, step.ObjectPath) is { } holder &&
                MachineOfStep(holder, step) is { } machine) {
                latest[machine.Fsm] = step;
            }
        }

        var mover = latest
            .Where(each => GoesOnAsThere(each.Key, each.Value) && CameInto(each.Key, each.Value, setAt))
            .OrderBy(each => each.Value.CameAt)
            .Select(each => each.Key)
            .LastOrDefault() ?? fsm;
        foreach (var (machine, step) in latest) {
            RunOnFrom(machine, step, setAt, machine == mover ? speed : null);
        }
    }

    /// <summary>
    /// Whether a creature goes on from a step as the scene host's did (see <see cref="MovesAt"/>), and so has the way of
    /// the time since then still before it: not a crawler that the step left crawling on here by itself, turned
    /// otherwise than that one (see <see cref="TurnsByItself"/>), which went its own way all along.
    /// </summary>
    private bool GoesOnAsThere(Fsm fsm, CoopSaveUpdate step) {
        return MovesAt(fsm, step) && !TurnsByItself(fsm.GameObject, step);
    }

    /// <summary>
    /// Whether a state machine is in the state of a step, and came into it anew since a time.
    /// </summary>
    private static bool CameInto(Fsm fsm, CoopSaveUpdate step, float since) {
        return fsm.ActiveState is { } state && state.Name == step.StateName && state.RealStartTime >= since;
    }

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, just set onto the scene host's latest step
    /// (see <see cref="RunOnFromLatest"/>), go on in the state of that step as far as it would have got since the step
    /// came here: what the state counts by its own clock runs on by that long, its timers, the countdowns that it keeps
    /// by the second and what it moves by a tween or an ease, the creature moves on by its own speed (see
    /// <see cref="MoveOn"/>), and the clips of the state play on, last (see <see cref="RunClipsOn"/>): one that sets
    /// something off at a frame sets it off once on the way, as for a member who has just come in (see
    /// <see cref="GoOnInStateAsThere"/>) and in a round's make-up (see MakeUp). Set onto the start of the step that
    /// long after the step came, it stayed that much behind the scene host's, and was set onto the next one as late
    /// again, over and over: the dragonflies of a fight in the user's game, ten times in 40 s after a stall of the
    /// partner's game (the user's log of 12-06, 21:46:53.793 to 21:47:31.540). Not by the time on the way here, which
    /// every step takes alike (the user, 12-07), nor where the scene host's game moves it all along (see
    /// KeepsAfterAPlayer, CoopSave.OwnFollows), nor in one that it did not enter anew as it was set onto the latest, as
    /// it was there already, maybe for a while (review of 188c2fb); and nothing else of the creature or of the room
    /// (the user, 12-07). Moved on by its speed and its fall without the ease that ends its jump, a gull that jumped
    /// down from its hammock fell on through the floor for as long again, and was put back 6.4 (12-21, a test of two
    /// games).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="latest">The latest step of the scene host's of the state machine.</param>
    /// <param name="setAt">When this game began to set it onto the latest, by the clock of the state machines.</param>
    /// <param name="speed">How fast the creature was going as this game began to, or null where it goes on from the
    /// step of another of its state machines.</param>
    private void RunOnFrom(Fsm fsm, CoopSaveUpdate latest, float setAt, Vector2? speed) {
        var since = AgeOf(latest);
        var creature = OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject;
        if (since <= 0f || !CameInto(fsm, latest, setAt) || fsm.ActiveState is not { } state ||
            KeepsAfterAPlayer(state) || _followingHost.ContainsKey(creature)) {
            return;
        }

        var moves = GoingOn(state).Any(MovesFromStart);
        var ran = new List<string>();
        RunTimersOn(state, since, false, ran);

        // What no tween or ease moves moves on by its own speed (the user, 12-07), the ways that the steps gave it one:
        // both where it goes on as the scene host's did then (see GoesOnAsThere), as every state machine of it moved
        // that one since, otherwise those that they changed its speed in, as this one does
        if (speed is { } before && !moves &&
            OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body)) {
            var asThere = GoesOnAsThere(fsm, latest);
            var across = asThere || !Mathf.Approximately(body.linearVelocity.x, before.x);
            var up = asThere || !Mathf.Approximately(body.linearVelocity.y, before.y);
            IEnumerable<FsmState?> states = asThere
                ? body.GetComponents<PlayMakerFSM>().Where(each => each.isActiveAndEnabled)
                    .Select(each => each.Fsm.ActiveState).Append(state).Distinct()
                : [state];
            if (MoveOn(fsm.GameObject, body, SpeedStepsOn(body, states), since, across, up) is { } moved) {
                ran.Add(moved);
            }
        }

        // What a round had left to make up is made up by that (see CoopSave.OwnRounds): made up once more, a gull that the
        // user came in on was as much ahead at its next turn (two test games, 12-22)
        if (ran.Count > 0 || HasClipsThatTell(state)) {
            _roundsOff.Remove(fsm);
        }

        RunClipsOn(fsm, state, since, ran);
        if (ran.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{latest.ObjectPath}' goes on in '{state.Name}' of '{fsm.Name}' as far as it would " +
                $"have in the {since:F2}s since the step came here: {string.Join(", ", ran)}"
            );
        }
    }

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, in the game of a member who has just come into
    /// the room, be as far on in its state as in the game that told of it (see <see cref="TellOwnState"/>), which has
    /// been in it for a while: its timers run on by how much longer that one was in it, or back where this one was,
    /// and so does the clip that ends it, but never back. What it keeps of numbers stands as there after that, as the
    /// state worked some of it out once more as it started here. Begun anew there, the step of an automaton that was
    /// about to put down its foot took it a whole step on, on the other foot, whose steps are longer: 2.4 apart by
    /// then, and 8.9 after 14 s; and a flyer that was about to turn round slowed down for all of 1.25 s once more, 4.1
    /// apart (two test games, 12-23). An ease or a tween that moves the creature itself starts from where it stood as
    /// the state started there, which is told (see <see cref="TellOwnState"/>), and is run on as well: the great
    /// dragonflies of the clover woods, which fly from point to point, fast first and slower and slower, had 1.6 s left
    /// of the last 0.1 of their way as the user came in, took it anew here in 0.03 s, and were 7 to 20 from where they
    /// were in the partner's game for over a minute (the user's log of 12-31, 21:21:31.361 to 21:22:39). Not where one
    /// moves anything else from where it stood, which is not told: that takes all of its time from where the thing is
    /// now, unless it is over there by then, like the last bit of a fly's way to where it works for the next 5 s.
    /// </summary>
    private void GoOnInStateAsThere(Fsm fsm, CoopSaveUpdate update) {
        if (fsm.ActiveState is not { } state || state.Name != update.StateName) {
            return;
        }

        var there = update.Values[OwnStateTimeValue] + AgeOf(update);
        var longer = there - state.StateTime;
        var runs = update.Values[OwnFromStartValue] > 0f ||
                   !GoingOn(state).Any(action => MovesFromStart(action) && !IsOverBy(action, there));
        var ran = new List<string>();
        if (runs) {
            RunTimersOn(state, longer, false, ran);
        }

        using (var reader = new BinaryReader(new MemoryStream(update.Bytes))) {
            ToldValues.Read(reader).ApplyAtJoin(fsm);
        }

        if (runs) {
            RunClipsOn(fsm, state, longer, ran);
        }

        if (ran.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' has been in '{state.Name}' of '{fsm.Name}' for " +
                $"{Mathf.Abs(longer):F2}s {(longer < 0f ? "less" : "more")} there than here, and is as far on in it " +
                $"as there: {string.Join(", ", ran)}"
            );
        }
    }

    /// <summary>
    /// The actions of a state that go on in it.
    /// </summary>
    private static IEnumerable<FsmStateAction> GoingOn(FsmState state) {
        return state.Actions.Where(action => action.Enabled && !action.Finished);
    }

    /// <summary>
    /// Whether an action moves something over a while from where that stood as its state started, by an ease or a
    /// tween.
    /// </summary>
    private static bool MovesFromStart(FsmStateAction action) {
        return action is iTweenFsmAction or AnimatePositionBy or AnimatePositionTo or AnimatePositionToV2 or
            AnimateRigidBody2DPositionTo or AnimateRigidBody2DPositionToV2 or AnimateRigidBodyYPositionTo or
            AnimateXPositionTo or AnimateYPositionTo or EasePosX;
    }

    /// <summary>
    /// Whether an action moves the creature of its state machine that way, and no other object, nor turns or scales it,
    /// nor moves it only up and down or across, while something else may take it the other way.
    /// </summary>
    private static bool MovesItFromStart(FsmStateAction action) {
        return !IsGivenAnotherObject(action) &&
               action is iTweenMoveTo or iTweenMoveBy or iTweenMoveAdd or AnimatePositionBy or AnimatePositionTo or
                   AnimatePositionToV2 or AnimateRigidBody2DPositionTo or AnimateRigidBody2DPositionToV2;
    }

    /// <summary>
    /// Whether all that a state moves over a while from where it stood as the state started, and that still goes on, is
    /// the creature itself.
    /// </summary>
    private static bool MovesItselfFromStart(FsmState state) {
        var movers = GoingOn(state).Where(MovesFromStart).ToList();
        return movers.Count > 0 && movers.TrueForAll(MovesItFromStart);
    }

    /// <summary>
    /// Whether a state machine takes its creature from point to point (see <see cref="MovesItFromStart"/>): what does
    /// so has it where it has it in every frame, so nothing of a way that it is apart by is made up on it (see MakeUp),
    /// and one that starts from elsewhere gets to the next point at another moment.
    /// </summary>
    private bool GoesFromPointToPoint(Fsm fsm) {
        if (!_goesFromPointToPoint.TryGetValue(fsm, out var goes)) {
            goes = fsm.States.Any(state => state.Actions.Any(action => action.Enabled && MovesItFromStart(action)));
            _goesFromPointToPoint[fsm] = goes;
        }

        return goes;
    }

    /// <summary>
    /// Whether an ease is over once its state has been on for a while.
    /// </summary>
    private static bool IsOverBy(FsmStateAction action, float time) {
        return action is EaseFsmAction ease &&
               time >= ease.delay.Value + ease.time.Value / (ease.speed.IsNone ? 1f : ease.speed.Value);
    }

    /// <summary>
    /// The tweens of a thing that a state moves, kept to make no garbage (see <see cref="RunTimersOn"/>).
    /// </summary>
    private static readonly List<iTween> TweensOn = [];

    /// <summary>
    /// Has what a state counts by its own clock run on by a while, or back, below 0 (see <see cref="RunOnBy"/>), and
    /// the tweens that its actions set off on what they move, once for each thing that they move, however many of its
    /// actions do: run on as often as there were actions, a creature with two of them on one thing made up its tween
    /// twice as fast. A tween that has not started yet starts as far on, and is never set back before its start. One
    /// that runs already is run on or back only in the middle of the state, as in a round's make-up (see MakeUp), as it
    /// is of the state then: as the state has just started, it is one of another state machine there, which would end
    /// before its time (review of 188c2fb: the tweens of the creature were run on, which the action may not move). The
    /// one way to run a state on, for one set onto the scene host's latest step (see <see cref="RunOnFrom"/>), for a
    /// member who has just come in (see <see cref="GoOnInStateAsThere"/>) and in a round's make-up, with its clips last
    /// (see <see cref="RunClipsOn"/>).
    /// </summary>
    /// <param name="state">The state.</param>
    /// <param name="by">How long, in seconds, below 0 back.</param>
    /// <param name="midState">Whether the state has gone on here for a while already.</param>
    /// <param name="ran">Where to note what ran, for the log, or null.</param>
    private static void RunTimersOn(FsmState state, float by, bool midState, List<string>? ran) {
        var actions = state.Actions;
        for (var i = 0; i < actions.Length; i++) {
            var action = actions[i];
            if (!action.Enabled || action.Finished) {
                continue;
            }

            if (RunOnBy(action, by)) {
                ran?.Add(NoteOf(action));
                continue;
            }

            if (TweenTime == null || TweenedBy(action) is not { } moved || TweenedEarlier(actions, i, moved)) {
                continue;
            }

            moved.GetComponents(TweensOn);
            foreach (var tween in TweensOn) {
                if (tween.isRunning ? midState : by > 0f) {
                    TweenTime.SetValue(tween, (float) TweenTime.GetValue(tween) + by);
                    ran?.Add($"its tween of '{moved.name}'");
                }
            }
        }
    }

    /// <summary>
    /// What an action that sets off tweens moves, or null for another action.
    /// </summary>
    private static GameObject? TweenedBy(FsmStateAction action) {
        return action is iTweenFsmAction { itweenEvents: { } events } ? events.gameObject : null;
    }

    /// <summary>
    /// Whether an action of a state before a given one that goes on sets off tweens on the same thing.
    /// </summary>
    private static bool TweenedEarlier(FsmStateAction[] actions, int before, GameObject moved) {
        for (var i = 0; i < before; i++) {
            if (actions[i].Enabled && !actions[i].Finished && TweenedBy(actions[i]) == moved) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The sprite whose clip an action of a state plays on with it (see <see cref="RunClipsOn"/>): one that goes on and
    /// plays or watches a clip that plays once, whose end, or a frame of which, sets something off; or null.
    /// </summary>
    private static tk2dSpriteAnimator? ClipThatTells(FsmStateAction action) {
        return action.Enabled && !action.Finished && (ClipDoneEvent(action) ?? ClipFrameEvent(action)) != null &&
               ClipOf(action) is { } animator && ClipProgress(animator) != null
            ? animator
            : null;
    }

    /// <summary>
    /// Whether a state has a clip that plays on with it (see <see cref="ClipThatTells"/>).
    /// </summary>
    private static bool HasClipsThatTell(FsmState state) {
        foreach (var action in state.Actions) {
            if (ClipThatTells(action) != null) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Has the clips of a state play on by a while, each once, after all else of it, and never back: one that ends takes
    /// the state machine out of the state, and what was not run on by then would be of the next (review of 188c2fb).
    /// One that sets something off at a frame sets it off once on the way, in each of the ways a state is run on (see
    /// <see cref="RunTimersOn"/>): it had a creature set onto the scene host's latest step and a round's make-up leave
    /// the state alone, while a member who had just come in ran it on.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="state">The state that it is in.</param>
    /// <param name="by">How long, in seconds: nothing below 0.</param>
    /// <param name="ran">Where to note what ran, for the log, or null.</param>
    private static void RunClipsOn(Fsm fsm, FsmState state, float by, List<string>? ran) {
        if (by <= 0f) {
            return;
        }

        var actions = state.Actions;
        for (var i = 0; i < actions.Length; i++) {
            if (fsm.ActiveState != state) {
                return;
            }

            if (ClipThatTells(actions[i]) is not { } animator || ClipEarlier(actions, i, animator)) {
                continue;
            }

            ran?.Add($"its clip '{animator.CurrentClip?.name}'");
            PlayClipOn(animator, by);
        }
    }

    /// <summary>
    /// Whether an action of a state before a given one plays on the clip of the same sprite with it (see
    /// <see cref="ClipThatTells"/>).
    /// </summary>
    private static bool ClipEarlier(FsmStateAction[] actions, int before, tk2dSpriteAnimator animator) {
        for (var i = 0; i < before; i++) {
            if (ClipThatTells(actions[i]) == animator) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Has what an action counts by its own clock run on by a while, or back: a timer, a countdown that it keeps by the
    /// second, or an ease, after its delay. One that eases its creature's place across or up takes that along with it, in
    /// the place of its speed. Whether the action is one of those.
    /// </summary>
    private static bool RunOnBy(FsmStateAction action, float by) {
        switch (action) {
            case Wait wait:
                wait.timer += by;
                wait.startTime -= by;
                return true;
            case WaitRandom wait:
                wait.timer += by;
                wait.startTime -= by;
                return true;
            case RandomWait wait:
                wait.timer += by;
                wait.startTime -= by;
                return true;
            case FloatAdd { everyFrame: true, perSecond: true } count:
                count.floatVariable.Value += count.add.Value * by;
                return true;
            case EaseFsmAction ease when EaseTime != null && EaseDelay != null:
                // It runs from when its delay is below 0
                var delay = (float) EaseDelay.GetValue(ease);
                if (delay >= 0f) {
                    EaseDelay.SetValue(ease, delay - by);
                    by = Mathf.Max(0f, by - delay);
                }

                // Back to its start at the most
                by *= ease.speed.IsNone ? 1f : ease.speed.Value;
                EaseTime.SetValue(ease, Mathf.Max(0f, (float) EaseTime.GetValue(ease) + by));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// What an action of <see cref="RunOnBy"/> counts, for the log.
    /// </summary>
    private static string NoteOf(FsmStateAction action) {
        return action switch {
            Wait wait => $"its wait of {wait.time.Value:F2}s",
            WaitRandom wait => $"its wait of {wait.time:F2}s",
            RandomWait wait => $"its wait of {wait.time:F2}s",
            FloatAdd count => $"'{count.floatVariable.Name}' to {count.floatVariable.Value:F2}",
            EaseFsmAction ease => $"its ease of {ease.time.Value:F2}s",
            _ => action.GetType().Name
        };
    }

    /// <summary>
    /// How far below a creature the ground may be for it to stand on it.
    /// </summary>
    private const float GroundGap = 0.1f;

    /// <summary>
    /// How far a creature moves on by its own speed at least for it to be moved (see <see cref="MoveOn"/>).
    /// </summary>
    private const float LeastMoveOn = 0.01f;

    /// <summary>
    /// The kinds of action that speed a body up or slow it down at each step of the physics and do nothing else.
    /// </summary>
    private static readonly HashSet<string> SpeedStepTypes = [
        "AccelerateTo", "AccelerateToX", "AccelerateToXByLossyScale", "AccelerateToXByScale", "AccelerateToY",
        "AccelerateVelocity", "Decelerate", "DecelerateV2", "DecelerateXY", "DecelerateXYConditional"
    ];

    /// <summary>
    /// The actions of states that change the speed of a body at each step of the physics.
    /// </summary>
    private static List<FsmStateAction> SpeedStepsOn(Rigidbody2D body, IEnumerable<FsmState?> states) {
        return states.SelectMany(state => state?.Actions ?? []).Where(
            action => action.Enabled && !action.Finished && action switch {
                RigidBody2dActionBase moves => SpeedStepTypes.Contains(moves.GetType().Name) && moves.rb2d == body,
                ClampVelocity2D clamp => clamp.Fsm.GetOwnerDefaultTarget(clamp.gameObject) == body.gameObject,
                _ => false
            }
        ).ToList();
    }

    /// <summary>
    /// Moves a creature on by its own speed as far as it would have got in a while, by the steps of the physics: in the
    /// air by its speed and its fall, on the ground by its speed along it, up to what it runs into, and no further than
    /// the ground under it goes, as a walker turns at the edge (the user, 12-07: where it runs into a wall or lands it
    /// is not exact, and is put right as its next move starts). What speeds it up or slows it down does so at each of
    /// the steps: moved on as fast as it was, one that turned round at the end of its round went on past the end for as
    /// long, and turned as late as before. Only the ways given: the gulls that go to and fro over the mansion have a
    /// state machine for that and another that moves them up and down, half a second late; set onto the scene host's
    /// latest, that one moved them on by 3 along their round as well, every 1.4 s, until they were up to 23.5 from
    /// where they were in the scene host's game (the user's log of 12-21, 20:36:04 to 20:43:57; the user). Nothing
    /// where it hardly moves, nor where it would touch the local player then, as for a put (see
    /// <see cref="StaysAtPut"/>). A note of how far it moved, or null.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="body">Its body.</param>
    /// <param name="speedSteps">What changes its speed at each step of the physics.</param>
    /// <param name="since">How long, in seconds.</param>
    /// <param name="across">Whether it moves on across.</param>
    /// <param name="up">Whether it moves on up and down.</param>
    private static string? MoveOn(
        GameObject creature,
        Rigidbody2D body,
        List<FsmStateAction> speedSteps,
        float since,
        bool across,
        bool up
    ) {
        var fall = FallOf(body);
        var grounded = StandsOnGround(body);
        var speed = body.linearVelocity;
        var way = Vector2.zero;
        for (var left = since; left >= 0.5f * Time.fixedDeltaTime; left -= Time.fixedDeltaTime) {
            foreach (var action in speedSteps) {
                action.OnFixedUpdate();
            }

            if (!grounded) {
                body.linearVelocity += fall * Time.fixedDeltaTime;
            }

            way += body.linearVelocity * Time.fixedDeltaTime;
        }

        way = new Vector2(across ? way.x : 0f, up && !grounded ? way.y : 0f);
        body.linearVelocity = new Vector2(
            across ? body.linearVelocity.x : speed.x, up ? body.linearVelocity.y : speed.y
        );
        return way.magnitude >= LeastMoveOn && Shift(creature, body, way) is { } shift
            ? $"on by {shift.x:F2}, {shift.y:F2} at its speed"
            : null;
    }

    /// <summary>
    /// What a creature's body runs into, without the triggers.
    /// </summary>
    private static ContactFilter2D SolidFor(Rigidbody2D body) {
        var filter = new ContactFilter2D { useTriggers = false };
        filter.SetLayerMask(Physics2D.GetLayerCollisionMask(body.gameObject.layer));
        return filter;
    }

    /// <summary>
    /// The first thing that a creature's body runs into (see <see cref="Rigidbody2D.Cast"/>), kept to make no garbage.
    /// </summary>
    private static readonly RaycastHit2D[] FirstHit = new RaycastHit2D[1];

    /// <summary>
    /// How much faster a creature's body falls in a second.
    /// </summary>
    internal static Vector2 FallOf(Rigidbody2D body) {
        return body.bodyType == RigidbodyType2D.Dynamic ? Physics2D.gravity * body.gravityScale : Vector2.zero;
    }

    /// <summary>
    /// Whether a creature that falls stands on the ground.
    /// </summary>
    private static bool StandsOnGround(Rigidbody2D body) {
        return body.bodyType == RigidbodyType2D.Dynamic && body.gravityScale != 0f &&
               body.Cast(Vector2.down, SolidFor(body), FirstHit, GroundGap) > 0;
    }

    /// <summary>
    /// Moves a creature by a way, up to what it runs into: one on the ground along it alone, and no further than the
    /// ground under it goes. The way that it was moved, or null for one that stays where it is, as it would leave the
    /// ground or touch the local player there (see <see cref="WouldTouchAt"/>). The one way to move a creature by a way,
    /// also for the extra step of one that flies about a place of its own (see SharedDice.EndStep).
    /// </summary>
    internal static Vector2? Shift(GameObject creature, Rigidbody2D body, Vector2 way) {
        var grounded = StandsOnGround(body);
        if (grounded) {
            way.y = 0f;
        }

        var solid = SolidFor(body);
        var far = body.Cast(way.normalized, solid, FirstHit, way.magnitude) > 0 ? FirstHit[0].distance : way.magnitude;
        var shift = way.normalized * far;
        if (grounded && !GroundAhead(body, shift, solid.layerMask) ||
            Catches.WouldTouchTheLocalPlayer(creature, shift)) {
            return null;
        }

        // The object along with its body: what moves the object before the next step of the physics, like the jitter of
        // a fly at work, puts the body back where the object still is. The fly stayed 3.0 behind for it, and flew to
        // another place to work at (two test games, 12-23)
        body.position += shift;
        body.transform.position += (Vector3) shift;
        return shift;
    }

    /// <summary>
    /// Whether there is ground under the front of a creature on the ground where it would be moved to.
    /// </summary>
    private static bool GroundAhead(Rigidbody2D body, Vector2 shift, int solid) {
        if (FeetOf(body) is not { } feet) {
            return false;
        }

        var bounds = feet.bounds;
        var front = new Vector2(shift.x > 0f ? bounds.max.x : bounds.min.x, bounds.min.y) + shift;
        return Physics2D.Raycast(front + Vector2.up * GroundGap, Vector2.down, 2f * GroundGap, solid);
    }

    /// <summary>
    /// What a body stands on the ground with, the first solid collider of it, or null.
    /// </summary>
    private static Collider2D? FeetOf(Rigidbody2D body) {
        var colliders = new List<Collider2D>();
        body.GetAttachedColliders(colliders);
        return colliders.Find(each => each.enabled && !each.isTrigger);
    }

    /// <summary>
    /// How long a tween has run, which it adds each frame's time to (iTween.UpdatePercentage) and nothing sets back but
    /// its loop, from its start on: run on before it starts, it starts as far on.
    /// </summary>
    private static readonly FieldInfo? TweenTime = typeof(iTween).GetField(
        "runningTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    /// <summary>
    /// How long an ease has run, and how long it still waits before it starts, both set as its state starts.
    /// </summary>
    private static readonly FieldInfo?
        EaseTime = typeof(EaseFsmAction).GetField("runningTime", BindingFlags.Instance | BindingFlags.NonPublic),
        EaseDelay = typeof(EaseFsmAction).GetField("delayTime", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The sprite whose clip an action that plays or watches one plays or watches, or null for another action.
    /// </summary>
    private static tk2dSpriteAnimator? ClipOf(FsmStateAction action) {
        return action switch {
            Tk2dPlayAnimationWithEvents play => play._sprite,
            Tk2dPlayAnimationWithEventsV2 play => play._sprite,
            Tk2dWatchAnimationEvents watch => watch._sprite,
            Tk2dWatchAnimationEventsV2 watch => watch._sprite,
            _ => null
        };
    }

    /// <summary>
    /// The action of a state of a creature that ends it by itself into a given state, as its timer runs out or the
    /// clip that it plays or watches ends, which has not yet: a timer before a clip, as the stands that recover from an
    /// attack play a clip and wait both into the same state (review of 959647e: 14 'Attack Recover' and 14 others in
    /// the game's files), and so are stands still. Null where none does, and where a clip of the state sets something
    /// off at a frame of it.
    /// </summary>
    private static FsmStateAction? OwnWayOut(FsmState state, string toState) {
        FsmStateAction? byTimer = null;
        FsmStateAction? byClip = null;
        foreach (var action in state.Actions) {
            if (!action.Enabled) {
                continue;
            }

            if (ClipFrameEvent(action) != null) {
                return null;
            }

            if (action.Finished) {
                continue;
            }

            if (TimerEvent(state, action) is { } ends) {
                if (LeadsTo(state, ends, toState)) {
                    byTimer ??= action;
                }
            } else if (ClipDoneEvent(action) is { } done && LeadsTo(state, done, toState)) {
                byClip ??= action;
            }
        }

        return byTimer ?? byClip;
    }

    /// <summary>
    /// The event by which a timer ends its state as it runs out, or null for an action that is no timer, or for one
    /// that would not end it: its own event, or with none the end of its state, which comes only once every other
    /// action of the state is through as well.
    /// </summary>
    private static FsmEvent? TimerEvent(FsmState state, FsmStateAction action) {
        var own = action switch {
            Wait wait => wait.finishEvent,
            WaitRandom wait => wait.finishEvent,
            RandomWait wait => wait.finishEvent,
            _ => null
        };
        if (own is { Name.Length: > 0 }) {
            return own;
        }

        return action is Wait or WaitRandom or RandomWait &&
               Array.TrueForAll(state.Actions, each => each == action || !each.Enabled || each.Finished)
            ? FsmEvent.Finished
            : null;
    }

    /// <summary>
    /// Whether an event takes a state straight into a given state.
    /// </summary>
    private static bool LeadsTo(FsmState state, FsmEvent way, string toState) {
        return Array.Exists(state.Transitions, each => each.EventName == way.Name && each.ToState == toState);
    }

    /// <summary>
    /// The event that an action that plays or watches a clip sends as the clip ends, or null for one that sends none
    /// or another action.
    /// </summary>
    private static FsmEvent? ClipDoneEvent(FsmStateAction action) {
        var done = action switch {
            Tk2dPlayAnimationWithEvents play => play.animationCompleteEvent,
            Tk2dPlayAnimationWithEventsV2 play => play.animationCompleteEvent,
            Tk2dWatchAnimationEvents watch => watch.animationCompleteEvent,
            Tk2dWatchAnimationEventsV2 watch => watch.animationCompleteEvent,
            _ => null
        };
        return done is { Name.Length: > 0 } ? done : null;
    }

    /// <summary>
    /// The event that an action that plays or watches a clip sends at a frame of it, or null for one that sends none or
    /// another action.
    /// </summary>
    private static FsmEvent? ClipFrameEvent(FsmStateAction action) {
        var atFrame = action switch {
            Tk2dPlayAnimationWithEvents play => play.animationTriggerEvent,
            Tk2dPlayAnimationWithEventsV2 play => play.animationTriggerEvent,
            Tk2dWatchAnimationEvents watch => watch.animationTriggerEvent,
            Tk2dWatchAnimationEventsV2 watch => watch.animationTriggerEvent,
            _ => null
        };
        return atFrame is { Name.Length: > 0 } ? atFrame : null;
    }

    /// <summary>
    /// How far an action that ends its state is through what it waits for, and how long that is, in seconds: a timer,
    /// or a clip that plays once; or null for a clip that does not end by itself.
    /// </summary>
    private static (float Played, float Length)? Progress(FsmStateAction way) {
        return way switch {
            Wait wait => (wait.timer, wait.time.Value),
            WaitRandom wait => (wait.timer, wait.time),
            RandomWait wait => (wait.timer, wait.time),
            Tk2dPlayAnimationWithEvents play => ClipProgress(play._sprite),
            Tk2dPlayAnimationWithEventsV2 play => ClipProgress(play._sprite),
            Tk2dWatchAnimationEvents watch => ClipProgress(watch._sprite),
            Tk2dWatchAnimationEventsV2 watch => ClipProgress(watch._sprite),
            _ => null
        };
    }

    /// <summary>
    /// How far a sprite is through the clip that it plays once, and how long that is at its speed, in seconds; or null
    /// for one that plays none, or one that goes round.
    /// </summary>
    private static (float Played, float Length)? ClipProgress(tk2dSpriteAnimator? animator) {
        return animator != null &&
               animator.CurrentClip is { wrapMode: tk2dSpriteAnimationClip.WrapMode.Once, frames.Length: > 0 } clip &&
               animator.ClipFps > 0f
            ? (animator.ClipTimeSeconds, clip.frames.Length / animator.ClipFps)
            : null;
    }

    /// <summary>
    /// How long, in seconds, a clip plays on at once now (see <see cref="PlayClipOn"/>), or null as the clips go on
    /// frame by frame.
    /// </summary>
    private static float? _clipPlaysOnBy;

    /// <summary>
    /// A frame of a clip that a sprite plays once.
    /// </summary>
    private readonly record struct ClipAt(tk2dSpriteAnimator Animator, tk2dSpriteAnimationClip Clip, int Frame) {
        /// <summary>
        /// Whether the sprite has the clip still.
        /// </summary>
        public bool IsThere => Animator != null && Animator.CurrentClip == Clip;
    }

    /// <summary>
    /// The clip of a state, at the frame that takes the state machine out of the state by a way as the clip gets there
    /// now, or null where none does. A long frame of the game, or a clip that plays on at once, may take the clip past
    /// it in one go, to its end too.
    /// </summary>
    private static ClipAt? ClipAtItsFrame(FsmState state, string? way) {
        foreach (var action in state.Actions) {
            if (!action.Enabled || ClipFrameEvent(action) is not { } atFrame || atFrame.Name != way ||
                ClipPlayedOnce(action) is not { } animator) {
                continue;
            }

            var before = Mathf.FloorToInt(
                animator.clipTime - (_clipPlaysOnBy ?? Time.deltaTime) * animator.ClipFps
            );
            var frame = FrameEventAfter(action, animator.CurrentClip, Mathf.Max(before, 0));
            if (frame >= 0 && frame <= animator.previousFrame) {
                return new ClipAt(animator, animator.CurrentClip, frame);
            }
        }

        return null;
    }

    /// <summary>
    /// Has the clip of a state that a frame of it takes the state machine out of go on from that frame, with what the
    /// frame sets off done, as a step of the scene host's takes the state machine out that way: the states after it may
    /// go by the frames of the same clip that come after. The step comes a moment before the clip here gets to the
    /// frame, or after it did, where the clip waits at the frame for the step (see <see cref="OwnHold.Clip"/>).
    ///
    /// The boss who sleeps in the snow on the peak winds up for her dash in the air, draws back and flies off by one
    /// clip, a frame of which ends the first and another the second. The step out of the first came a moment before its
    /// frame here in 8 of the 12 dashes that a game played behind the other: that frame ended her drawing back as it
    /// began, and she flew off for 0.25 s instead of 0.08, up to 11.8 far, still drawn back, through whoever stood in
    /// her way. After she was handed to the other game, her clip here was through as she waited for the step: no frame
    /// was left to end her drawing back, and she hung in the air for 0.65 s and was then put onto the ground at the end
    /// of her dash (both logs of 12-27, 21:29:57.394 and 21:30:07.89).
    /// </summary>
    private void PutClipAsThere(Fsm fsm, FsmState toState) {
        if (fsm.ActiveState is not { } state) {
            return;
        }

        var held = _heldOwnSteps.TryGetValue(fsm, out var waits) && waits.In == state.Name ? waits.Clip : null;
        foreach (var action in state.Actions) {
            if (!action.Enabled || ClipFrameEvent(action) is not { } atFrame ||
                !LeadsTo(state, atFrame, toState.Name) || ClipPlayedOnce(action) is not { } animator) {
                continue;
            }

            var was = animator.previousFrame;
            var frame = held is { IsThere: true } at && at.Animator == animator ? at.Frame
                : animator.Playing ? FrameEventAfter(action, animator.CurrentClip, was)
                : -1;
            if (frame < 0) {
                continue;
            }

            PlayClipFrom(animator, frame);
            if (frame != was) {
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' is at frame {was} of " +
                    $"'{animator.CurrentClip.name}' in '{state.Name}' of '{fsm.Name}' here, whose frame {frame} took " +
                    $"it on to '{toState.Name}' there, and goes on from that frame"
                );
            }

            return;
        }
    }

    /// <summary>
    /// The sprite that an action plays or watches a clip of that plays once, or null.
    /// </summary>
    private static tk2dSpriteAnimator? ClipPlayedOnce(FsmStateAction action) {
        return ClipOf(action) is { CurrentClip.wrapMode: tk2dSpriteAnimationClip.WrapMode.Once } animator
            ? animator
            : null;
    }

    /// <summary>
    /// The first frame of a clip after a given one that sets off the event that an action sends at a frame of it (see
    /// <see cref="ClipFrameEvent"/>), or -1 for none.
    /// </summary>
    private static int FrameEventAfter(FsmStateAction action, tk2dSpriteAnimationClip clip, int after) {
        var named = action is Tk2dWatchAnimationEventsV2 watch ? watch.eventInfo.Value : null;
        return Array.FindIndex(
            clip.frames, after + 1,
            frame => frame.triggerEvent && (string.IsNullOrEmpty(named) || frame.eventInfo == named)
        );
    }

    /// <summary>
    /// Has the clip of a sprite go on from a frame of it, with what the frame sets off done, from the end of this frame
    /// of the game on (see <see cref="HoldForTheFrame"/>), one that was through already too.
    /// </summary>
    private static void PlayClipFrom(tk2dSpriteAnimator animator, int frame) {
        animator.SetFrame(frame, false);
        animator.state |= tk2dSpriteAnimator.State.Playing;
        animator.clipTime = frame + ClipFrameMargin - Time.deltaTime * animator.ClipFps;
    }

    /// <summary>
    /// Has the clip of a sprite play on by a while. One of a state that a step put its creature into in this frame is
    /// set back by the whole frame until the end of it (see <see cref="HoldForTheFrame"/>), and so is one put at a
    /// frame (see <see cref="PlayClipFrom"/>): as long as it is before the picture that it shows it has no other to
    /// show. After a long frame, as a member came into a room, one before its start threw, and none of the creatures
    /// there made up anything in that frame (two test games, 12-23).
    /// </summary>
    private static void PlayClipOn(tk2dSpriteAnimator animator, float by) {
        var on = by * animator.ClipFps;
        if (animator.clipTime + on < animator.previousFrame) {
            animator.clipTime += on;
        } else {
            _clipPlaysOnBy = by;
            try {
                animator.UpdateAnimation(by);
            } finally {
                _clipPlaysOnBy = null;
            }
        }
    }

    /// <summary>
    /// Ends what a timer waits for at once, as though its time ran out, so that it finishes as the game has it as its
    /// state next goes on. Whether the action is a timer.
    /// </summary>
    private static bool EndWait(FsmStateAction action) {
        return action is Wait or WaitRandom or RandomWait && Progress(action) is var (timer, time) &&
               RunOnBy(action, time - timer);
    }

    /// <summary>
    /// Whether the name of a state names a stand (see <see cref="StandWords"/>) or a wind-up (see
    /// <see cref="WindUpWord"/>), which goes first: "Idle Antic" winds up. A word may start in the middle of another
    /// with a capital, as in "Scrabble HopAntic" (review of 959647e: 88 states of 15 names in the game's files).
    /// </summary>
    private static (bool Stand, bool WindUp) NamedAs(FsmState state) {
        if (!StateNames.TryGetValue(state.Name, out var named)) {
            var words = Array.ConvertAll(
                Regex.Split(state.Name, "[^A-Za-z]+|(?<=[a-z])(?=[A-Z])"), word => word.ToLowerInvariant()
            );
            var windUp = Array.Exists(words, word => word.StartsWith(WindUpWord, StringComparison.Ordinal));
            named = (!windUp && Array.Exists(words, StandWords.Contains), windUp);
            StateNames[state.Name] = named;
        }

        return named;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself, of whose state machine a stand may end sooner, stands: slower
    /// than it runs (see <see cref="RunsPastSpeed"/>), or with no body. One still sliding out of a stomp plays the
    /// slide out: ended in it, the creature would stop short of where the scene host's got to, and be put there as its
    /// next move starts.
    /// </summary>
    private static bool StandsStill(Fsm fsm) {
        var creature = OwnCreatures.BodyOf(OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject);
        return !creature.TryGetComponent<Rigidbody2D>(out var body) || body.linearVelocity.magnitude < RunsPastSpeed;
    }
}
