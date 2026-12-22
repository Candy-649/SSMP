using System;
using System.Collections.Generic;
using System.Linq;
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
/// A creature that goes round by itself, like a gull that flies to and fro over a place: no step of its round looks at a
/// player, so none waits for the game that runs it, and none puts it where that game has it, as the start of a move at a
/// player does (see MovesAt). It is put right by every step of that game's all the same, which tells when that game's
/// took it and where it was then: one that is behind goes half as fast again until it is as far, one that is ahead half
/// as fast, and one that stood elsewhere at the same step makes up the way as it goes on. It never jumps and never slides
/// while it stands (USER 12-22 "不看人的步骤不等房主不代表不用房主发来的信息校准啊"). Nothing did before: a game that came into
/// the room a moment later, or stood still as its player was hurt, had its creatures as much behind from then on, up to the
/// half second after which they are set onto the latest step (see <see cref="MoveThroughWait"/>), which is 3 for a gull:
/// more than ten seconds after a creature was last put right, 56 in a hundred of its steps came 0.1 s late and more, and
/// 3 in a hundred in the first second (the user's log of 12-21; USER 12-22 "半秒这海鸥都不知道飞到哪去了").
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How late a creature gets to a step of its round at least for it to make that up, in seconds: nine in ten steps
    /// that a creature got to within a second of being put where the scene host's was were 0.03 s late at most (the
    /// user's log of 12-21).
    /// </summary>
    private const float LeastLate = 0.05f;

    /// <summary>
    /// How long the word of a step takes at most as a rule, in seconds, from the frame in which that game took it to the
    /// one in which it is looked at here: 0.04 s on the way (the ping was 82 ms in the user's log of 12-21) and up to a
    /// frame and a packet's turn at each end. A creature that takes its step as much sooner than the word comes is level.
    /// </summary>
    private const float WordOnTheWay = 0.1f;

    /// <summary>
    /// How much sooner than <see cref="WordOnTheWay"/> a creature gets to a step at least for it to wait for that game's.
    /// </summary>
    private const float LeastEarly = 0.05f;

    /// <summary>
    /// How early a creature may seem at least, in seconds, for one step to tell: a word that was lost and sent once more
    /// comes about two round trips later than it would have, 0.2 s at the ping of the user's log of 12-21.
    /// </summary>
    private const float EarlyForSure = 0.3f;

    /// <summary>
    /// How far off a creature is at least for the log to tell of it, in seconds and in units.
    /// </summary>
    private const float RoundTimeTold = 0.2f, RoundWayTold = 1f;

    /// <summary>
    /// How much of its speed a creature goes faster or slower by while it makes something up.
    /// </summary>
    private const float MakeUpShare = 0.5f;

    /// <summary>
    /// How far a creature stood from where the scene host's did at the same step at least for it to make up the way: about
    /// a frame's flight of a gull.
    /// </summary>
    private const float LeastRoundWay = 0.1f;

    /// <summary>
    /// How fast a creature goes at least for how far it has yet to go to tell how long it takes, half of what the gulls
    /// go up and down at.
    /// </summary>
    private const float LeastRoundSpeed = 0.5f;

    /// <summary>
    /// How much the speeds of a creature in the two games may differ for how far apart they are to tell how long one is
    /// behind the other, as a share of the speed: one that turns round is as fast as the other nowhere.
    /// </summary>
    private const float SameSpeed = 0.1f;

    /// <summary>
    /// What each state machine of a creature that goes round by itself has yet to make up (see <see cref="RoundOff"/>).
    /// </summary>
    private readonly Dictionary<Fsm, RoundOff> _roundsOff = new();

    /// <summary>
    /// The state machines of <see cref="_roundsOff"/> as this game looks at them each frame, kept to make no garbage.
    /// </summary>
    private readonly List<Fsm> _roundsLookedAt = [];

    /// <summary>
    /// How early each state machine that goes round by itself was at the last step of the scene host's, in seconds, if it
    /// was: less than <see cref="EarlyForSure"/> is made up only as it is so at two steps in a row, as one that was held up
    /// on the way alone, sent once more as it was lost, says the same of a creature that is level.
    /// </summary>
    private readonly Dictionary<Fsm, float> _earlyBefore = new();

    /// <summary>
    /// Whether each state is one of a round that its state machine goes by itself (see <see cref="GoesRound"/>).
    /// </summary>
    private readonly Dictionary<FsmState, bool> _goesRound = new();

    /// <summary>
    /// What a state machine of a creature that goes round by itself has yet to make up.
    /// </summary>
    /// <param name="Time">How long it is behind the scene host's, in seconds, or ahead of it, below 0.</param>
    /// <param name="Way">How far it has yet to go to where the scene host's was at the same step.</param>
    /// <param name="Steps">How much of a step of the physics what speeds it up has yet to run (see
    /// <see cref="SpeedStepsOn"/>).</param>
    /// <param name="Moves">Whether the state machine is one that moves its creature (see <see cref="MovesItsCreature"/>).
    /// </param>
    private readonly record struct RoundOff(float Time, Vector2 Way, float Steps, bool Moves);

    /// <summary>
    /// Whether a state is one of a round that a state machine goes by itself: the ways that its states take by what they
    /// do themselves lead from it back to it (see <see cref="WayOnLeadsTo"/>), and so no step ever waits for the scene
    /// host's.
    /// </summary>
    private bool GoesRound(Fsm fsm, FsmState state) {
        if (!_goesRound.TryGetValue(state, out var goes)) {
            goes = WayOnLeadsTo(fsm, state, state.Name, [], false);
            _goesRound[state] = goes;
        }

        return goes;
    }

    /// <summary>
    /// Compares a creature with a step of the scene host's as it comes, if it is one of a round that it goes by itself:
    /// the state machine of the step by when it took that step here, or how long it still takes to it, and each other one
    /// that moves the creature another way by how far that has it along that way (see <see cref="CompareAlong"/>).
    /// </summary>
    /// <param name="player">The player whose game told it.</param>
    /// <param name="fsm">The state machine of the step.</param>
    /// <param name="update">The step.</param>
    /// <param name="took">The step as it took it here already, or null while it is on its way to it.</param>
    private void CompareRound(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update, OwnStep? took) {
        if (OwnCreatures.IsPart(fsm.GameObject) || fsm.GetState(update.StateName) is not { } state ||
            !GoesRound(fsm, state)) {
            return;
        }

        var there = new Vector2(update.Values[0], update.Values[1]);
        if (took is { } own) {
            NoteRound(player, fsm, own.At - update.CameAt, there - (Vector2) own.Place);
        } else if (TimeTo(fsm, update, there) is { } late) {
            NoteRound(player, fsm, late, Vector2.zero);
        }

        CompareAlong(player, fsm, update, there);
    }

    /// <summary>
    /// How long a state machine still takes to a step of the scene host's that it gets to by itself, in seconds, by what
    /// ends the state that it is in: the rest of a timer or a clip, or the rest of the way to where the scene host's was,
    /// at its speed. Null where neither tells.
    /// </summary>
    private float? TimeTo(Fsm fsm, CoopSaveUpdate update, Vector2 there) {
        if (fsm.ActiveState is not { } state) {
            return null;
        }

        if (OwnWayOut(state, update.StateName) is { } way) {
            return Progress(way) is var (played, length) ? length - played : null;
        }

        return OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body)
            ? TimeAlong(there - body.position, body.linearVelocity, WayOf(fsm, state))
            : null;
    }

    /// <summary>
    /// Compares the other state machines of a creature that goes round by itself with where the scene host's was as it
    /// took a step, each of which moves it one way alone, across or up and down, while the state machine of the step has
    /// nothing to do with that: the gulls fly to and fro by one and up and down by another, which takes a step every 1.4
    /// s, while the one across takes one only as it turns round. Only while both games have it as fast that way: as it
    /// turns round, how far apart they are tells nothing of how long.
    /// </summary>
    private void CompareAlong(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update, Vector2 there) {
        if (!OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body)) {
            return;
        }

        var speed = body.linearVelocity;
        var speedThere = new Vector2(update.Values[5], update.Values[6]);
        foreach (var other in fsm.GameObject.GetComponents<PlayMakerFSM>()) {
            if (other.Fsm == fsm || !other.isActiveAndEnabled || other.Fsm.ActiveState is not { } state ||
                WayOf(other.Fsm, state) is not { } way || !GoesRound(other.Fsm, state) ||
                Mathf.Abs(Vector2.Dot(speedThere - speed, way)) > SameSpeed * Mathf.Abs(Vector2.Dot(speed, way)) ||
                TimeAlong(there - body.position, speed, way) is not { } late) {
                continue;
            }

            NoteRound(player, other.Fsm, late, Vector2.zero);
        }
    }

    /// <summary>
    /// How long a creature takes for a way at its speed, in seconds, below 0 for one that lies behind it: along one way
    /// alone, or along its speed. Null for one that hardly moves.
    /// </summary>
    private static float? TimeAlong(Vector2 rest, Vector2 speed, Vector2? way) {
        if (way is { } along) {
            rest = Vector2.Scale(rest, along);
            speed = Vector2.Scale(speed, along);
        }

        return speed.magnitude >= LeastRoundSpeed ? Vector2.Dot(rest, speed) / speed.sqrMagnitude : null;
    }

    /// <summary>
    /// The one way that a state of a state machine moves its creature, across or up and down, while another one may move
    /// it the other: by the actions that speed it up that way alone. Null for one that moves it otherwise, or not, and
    /// for the only state machine of its creature.
    /// </summary>
    private static Vector2? WayOf(Fsm fsm, FsmState state) {
        if (fsm.GameObject.GetComponents<PlayMakerFSM>().Length == 1) {
            return null;
        }

        Vector2? way = null;
        foreach (var action in state.Actions) {
            if (!action.Enabled || !SetsSpeed(action)) {
                continue;
            }

            Vector2? moves = action.GetType().Name switch {
                "AccelerateToX" or "AccelerateToXByScale" or "AccelerateToXByLossyScale" => Vector2.right,
                "AccelerateToY" => Vector2.up,
                _ => null
            };
            if (moves == null || way != null && way != moves) {
                return null;
            }

            way = moves;
        }

        return way;
    }

    /// <summary>
    /// A state machine of a creature that goes round by itself gets by itself to a step of the scene host's that came
    /// before: that much late, and as far from where that one was at it.
    /// </summary>
    /// <param name="fsm">The state machine, in the state that it leaves.</param>
    /// <param name="step">The step of the scene host's.</param>
    /// <param name="place">Where the creature is.</param>
    private void ReachRound(Fsm fsm, CoopSaveUpdate step, Vector2 place) {
        if (OwnCreatures.IsPart(fsm.GameObject) || fsm.GetState(step.StateName) is not { } state ||
            !GoesRound(fsm, state) || RunnerOf(fsm) is not { } player) {
            return;
        }

        NoteRound(
            player, fsm, Time.unscaledTime - step.CameAt, new Vector2(step.Values[0], step.Values[1]) - place
        );
    }

    /// <summary>
    /// Notes what a state machine of a creature that goes round by itself has to make up from now on, in the place of what
    /// it had left. How early it is counts only where nothing held the word up on the way, by the least of it at two steps
    /// in a row (see <see cref="_earlyBefore"/>).
    /// </summary>
    /// <param name="player">The player whose game runs it.</param>
    /// <param name="fsm">The state machine.</param>
    /// <param name="late">How long after the word of the step it gets to it, in seconds, or before it, below 0.</param>
    /// <param name="way">How far it is from there to where the scene host's was at the step.</param>
    private void NoteRound(ClientPlayerData player, Fsm fsm, float late, Vector2 way) {
        var early = late <= -WordOnTheWay - LeastEarly && !player.IsBackWithin(WordOnTheWay)
            ? late + WordOnTheWay
            : 0f;
        var time = late >= LeastLate
            ? Mathf.Min(late, MoveThroughWait)
            : early <= -EarlyForSure
                ? early
                : _earlyBefore.TryGetValue(fsm, out var before) ? Mathf.Max(early, before) : 0f;
        if (early < 0f) {
            _earlyBefore[fsm] = early;
        } else {
            _earlyBefore.Remove(fsm);
        }

        // Of one that is moved one way alone by it, the way that it does not move it is another's business
        if (fsm.ActiveState is { } state && WayOf(fsm, state) is { } along) {
            way = Vector2.Scale(way, along);
        }

        if (way.magnitude < LeastRoundWay) {
            way = Vector2.zero;
        }

        if (time == 0f && way == Vector2.zero) {
            _roundsOff.Remove(fsm);
            return;
        }

        var known = _roundsOff.TryGetValue(fsm, out var off);
        if (!known && (Mathf.Abs(time) >= RoundTimeTold || way.magnitude >= RoundWayTold)) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes round by itself in '{fsm.ActiveStateName}' " +
                $"of '{fsm.Name}', {Mathf.Abs(time):F2}s {(time < 0f ? "ahead of" : "behind")} the scene host's and " +
                $"{way.magnitude:F1} away at the same step, and makes that up as it goes on"
            );
        }

        _roundsOff[fsm] = new RoundOff(time, way, off.Steps, known ? off.Moves : MovesItsCreature(fsm));
    }

    /// <summary>
    /// Has the creatures that go round by themselves make up what they are behind or ahead of the scene host's, a frame's
    /// share: not one that went out of its round, or plays a move here by itself, or that another game leads.
    /// </summary>
    private void UpdateRounds() {
        if (_roundsOff.Count == 0) {
            return;
        }

        _roundsLookedAt.Clear();
        _roundsLookedAt.AddRange(_roundsOff.Keys);
        foreach (var fsm in _roundsLookedAt) {
            if (fsm.FsmComponent == null || fsm.ActiveState is not { } state || !GoesRound(fsm, state) ||
                !OwnCreatures.FollowsSceneHost(fsm.GameObject) || OwnCreatures.IsMarkedDead(fsm.GameObject) ||
                PlaysOwnMove(fsm) || _ledMoves.ContainsKey(fsm)) {
                _roundsOff.Remove(fsm);
                continue;
            }

            if (Time.deltaTime <= 0f || !fsm.GameObject.activeInHierarchy) {
                continue;
            }

            var off = MakeUp(fsm, state, _roundsOff[fsm]);
            if (off.Time == 0f && off.Way == Vector2.zero) {
                _roundsOff.Remove(fsm);
            } else if (_roundsOff.ContainsKey(fsm)) {
                _roundsOff[fsm] = off;
            }
        }
    }

    /// <summary>
    /// Has a state machine of a creature that goes round by itself make up a frame's share of what it is behind or ahead,
    /// and gives what is left of it: what its state counts by its own clock runs on by it (see <see cref="RunOnBy"/>), what
    /// speeds the creature up runs as many steps of the physics more or fewer, and the creature moves on by as much more
    /// or less at its speed, and that much of the way to where it should be.
    /// </summary>
    private RoundOff MakeUp(Fsm fsm, FsmState state, RoundOff off) {
        var most = MakeUpShare * Time.deltaTime;
        var by = Mathf.Clamp(off.Time, -most, most);
        foreach (var action in state.Actions) {
            if (by != 0f && action.Enabled && !action.Finished) {
                RunOnBy(action, by);
            }
        }

        var left = off with { Time = off.Time - by };
        if (_ownSteps.TryGetValue(fsm, out var steps)) {
            // The steps that it took and that no step of the scene host's answered yet it would have taken as much sooner
            for (var i = 0; i < steps.Count; i++) {
                steps[i] = steps[i] with { At = steps[i].At - by };
            }
        }

        var creature = fsm.GameObject;
        if (!off.Moves || !OwnCreatures.BodyOf(creature).TryGetComponent<Rigidbody2D>(out var body) ||
            by == 0f && body.linearVelocity == Vector2.zero ||
            body.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) {
            return left;
        }

        // As many steps more of what speeds it up, or as many taken back: one that turned round only went slower on its
        // way back, and got to its next turn sooner for it (12-22, two test games)
        var stepsOn = off.Steps + by;
        while (Mathf.Abs(stepsOn) >= Time.fixedDeltaTime) {
            var back = stepsOn < 0f;
            stepsOn += back ? Time.fixedDeltaTime : -Time.fixedDeltaTime;
            foreach (var action in SpeedStepsOn(body, [state])) {
                var before = body.linearVelocity;
                action.OnFixedUpdate();
                if (back) {
                    body.linearVelocity = 2f * before - body.linearVelocity;
                }
            }
        }

        left = left with { Steps = stepsOn };
        var speed = body.linearVelocity;
        if (WayOf(fsm, state) is { } along) {
            speed = Vector2.Scale(speed, along);
        }

        // No way of it is made up where it stands, or where nothing lets it on
        var way = Vector2.ClampMagnitude(off.Way, most * speed.magnitude);
        var on = by * speed + way;
        if (on == Vector2.zero || Shift(creature, body, on) == null) {
            return left;
        }

        if (way != Vector2.zero) {
            MoveOwnSteps(creature, way);
        }

        return left with { Way = off.Way - way };
    }

    /// <summary>
    /// Whether an action sets or changes the speed of its creature.
    /// </summary>
    private static bool SetsSpeed(FsmStateAction action) {
        var name = action.GetType().Name;
        return SpeedStepTypes.Contains(name) || name.StartsWith("SetVelocity", StringComparison.Ordinal) ||
               name.StartsWith("StartWalker", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a state machine is one that moves its creature: the only one of it, or one with a state that sets or
    /// changes its speed.
    /// </summary>
    private static bool MovesItsCreature(Fsm fsm) {
        return fsm.GameObject.GetComponents<PlayMakerFSM>().Length == 1 ||
               fsm.States.Any(state => state.Actions.Any(SetsSpeed));
    }
}
