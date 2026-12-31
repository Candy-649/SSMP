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
/// A creature that goes round by itself, like a gull that flies to and fro over a place: no step of its round looks at
/// a player, so none waits for the game that runs it, and none puts it where that game has it, as the start of a move
/// at a player does (see MovesAt). It is put right by every step of that game's all the same, which tells when that
/// game's took it and where it was then: one that is behind goes half as fast again until it is as far, one that is
/// ahead half as fast, and one that stood elsewhere at the same step makes up the way as it goes on. It never slides
/// while it stands, and never jumps but from one ground to another (see <see cref="PutOnItsGround"/>), and none of this
/// goes for one in a fight that its moves at players put right (see <see cref="IsLevelByItsMoves"/>) (the user, 12-22),
/// but for what blows in the middle of its way put it apart by (see <see cref="CompareStruck"/>). Where it looks at the
/// ground for its way on it goes the way that the one there went, once it may stand elsewhere than that one (see
/// <see cref="PicksFromElsewhere"/>). Nothing did before: a
/// game that came into the room a moment later, or stood still as its player was hurt, had its creatures as much behind
/// from then on, up to the half second after which they are set onto the latest step (see
/// <see cref="MoveThroughWait"/>), which is 3 for a gull: more than ten seconds after a creature was last put right, 56
/// in a hundred of its steps came 0.1 s late and more, and 3 in a hundred in the first second (the user's log of 12-21;
/// the user, 12-22).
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
    /// How much time a creature makes up at most in this frame, in seconds, behind or ahead (see
    /// <see cref="MakeUpShare"/>): its share of the frame, but of no more than a step of the physics, at each of which
    /// the game looks for the end of its ground and for walls (D181, 4fdbf422). In the long frame of a stall, one on its
    /// way along the ground was pushed on past the end of it, and went on through the air. The one limit of every
    /// make-up, of a round (see <see cref="MakeUp"/>) and of a path (see CoopSave.OwnTurns).
    /// </summary>
    private static float MakeUpInThisFrame => MakeUpShare * Mathf.Min(Time.deltaTime, Time.fixedDeltaTime);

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
    /// When each creature last made a move at a player as the scene host's game told it, or was struck by this game's
    /// player (see <see cref="FoughtLately"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _foughtAt = new();

    /// <summary>
    /// What each state machine of a creature that goes round by itself has yet to make up (see <see cref="RoundOff"/>).
    /// </summary>
    private readonly Dictionary<Fsm, RoundOff> _roundsOff = new();

    /// <summary>
    /// Since when each creature that goes its way by itself has stood on another ground here than the scene host's (see
    /// <see cref="PutOnItsGround"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _onOtherGround = new();

    /// <summary>
    /// The state machines of <see cref="_roundsOff"/> as this game looks at them each frame, kept to make no garbage.
    /// </summary>
    private readonly List<Fsm> _roundsLookedAt = [];

    /// <summary>
    /// How early each state machine that goes round by itself, of a creature or of the room, and each creature that
    /// walks outside of them (see CoopSave.OwnTurns), was at the last step of the scene host's, in seconds, if it was
    /// (see <see cref="TimeApart"/>).
    /// </summary>
    private readonly Dictionary<object, float> _earlyBefore = new();

    /// <summary>
    /// How far each creature stood from where the scene host's did at the last step that both took, and when it took it
    /// here (see <see cref="MayStandElsewhere"/>).
    /// </summary>
    private readonly Dictionary<GameObject, (float Off, float At)> _stoodApart = new();

    /// <summary>
    /// Until when a blow last knocked each creature back here (see <see cref="MayStandElsewhere"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _knockedUntil = new();

    /// <summary>
    /// Whether each state goes on by an event by a look at the ground (see <see cref="PicksByGround"/>).
    /// </summary>
    private readonly Dictionary<(FsmState State, string Event), bool> _picksByGround = new();

    /// <summary>
    /// Whether each state machine takes its creature from point to point (see <see cref="GoesFromPointToPoint"/>).
    /// </summary>
    private readonly Dictionary<Fsm, bool> _goesFromPointToPoint = new();

    /// <summary>
    /// Whether each state is one of a round that its state machine goes by itself (see <see cref="GoesRound"/>).
    /// </summary>
    private readonly Dictionary<FsmState, bool> _goesRound = new();

    /// <summary>
    /// Whether each state machine turns its creature round by flipping it over (see <see cref="TurnsInRound"/>).
    /// </summary>
    private readonly Dictionary<Fsm, bool> _flipsCreature = new();

    /// <summary>
    /// What a state machine of a creature that goes round by itself, or that a blow stopped on its way, has yet to make
    /// up.
    /// </summary>
    /// <param name="Time">How long it is behind the scene host's, in seconds, or ahead of it, below 0.</param>
    /// <param name="Way">How far it has yet to go to where the scene host's was at the same step.</param>
    /// <param name="Steps">How much of a step of the physics what speeds it up has yet to run (see
    /// <see cref="SpeedStepsOn"/>).</param>
    /// <param name="Moves">Whether the state machine is one that moves its creature (see <see cref="MovesItsCreature"/>).
    /// </param>
    /// <param name="Struck">Whether a blow put it that far apart (see <see cref="CompareStruck"/>).</param>
    /// <param name="Begun">Whether it moves by itself again since that blow, and makes it up as it does.</param>
    private readonly record struct RoundOff(
        float Time,
        Vector2 Way,
        float Steps,
        bool Moves,
        bool Struck = false,
        bool Begun = false
    );

    /// <summary>
    /// Whether a state is one of a round that a state machine goes by itself: the ways that its states take by what they
    /// do themselves lead from it back to it (see <see cref="WayOnLeadsTo"/>), and so its steps may go on for good with
    /// none that waits for the scene host's. However many states it may go through, as it is found once for each: a fly
    /// that bounces about comes back into its flight by the 17th of them, one more than are looked at on the way to a
    /// step (see <see cref="MaxWayInSteps"/>), so no bounce of it was compared, and it flew on 0.4 s behind, 3 apart,
    /// for as long as it lived (two test games, 12-23).
    /// </summary>
    private bool GoesRound(Fsm fsm, FsmState state) {
        if (!_goesRound.TryGetValue(state, out var goes)) {
            goes = WayOnLeadsTo(fsm, state, state.Name, [], false, most: int.MaxValue);
            _goesRound[state] = goes;
        }

        return goes;
    }

    /// <summary>
    /// Whether a step of a state machine is one of a round that it goes by itself (see <see cref="GoesRound"/>), and it
    /// turns its creature in it by flipping it over, whichever way that faces: the creature faces at the step the way
    /// it did there at the same one, or else it goes the other way from then on, and turns the wrong way at each turn
    /// after that. An automaton that walks to and fro by steps, and turned once more at a wall in one of two games than
    /// in the other, walked away from where it was there for up to 4 s at a time, 13.9 apart (two test games, 12-23).
    /// Not one that the game's own code walks along (Walker, WalkerV2, Crawler, Climber), which keeps the way it goes
    /// itself, but for a crawler that rests, which sets off the way it is turned (see CrawlOnFromPut): of a small crab
    /// that had come down from its ledge turned one way in one game and the other in the other, each walked away from
    /// where the other was at every walk after that (two test games, 12-24).
    /// </summary>
    private bool TurnsInRound(Fsm fsm, string step) {
        if (fsm.GetState(step) is not { } state || !GoesRound(fsm, state)) {
            return false;
        }

        if (fsm.GameObject.TryGetComponent<Crawler>(out var crawler)) {
            return !crawler.IsCrawling && !crawler.IsTurning;
        }

        if (!_flipsCreature.TryGetValue(fsm, out var flips)) {
            var creature = fsm.GameObject;
            flips = !creature.TryGetComponent<Walker>(out _) && !creature.TryGetComponent<WalkerV2>(out _) &&
                    !creature.TryGetComponent<Climber>(out _) &&
                    fsm.States.Any(each => each.Actions.Any(
                        action => action is FlipScale or FlipScaleDelay or FlipScaleOnExit
                    ));
            _flipsCreature[fsm] = flips;
        }

        return flips;
    }

    /// <summary>
    /// A creature makes a move at a player, or this game's player strikes it (see <see cref="FoughtLately"/>).
    /// </summary>
    private void NoteFight(GameObject creature) {
        _foughtAt[OwnCreatures.Owning(creature) ?? creature] = Time.unscaledTime;
    }

    /// <summary>
    /// Whether a creature is in a fight, which is over as the outline of a fight goes out (see
    /// <see cref="FightOutline.QuietTime"/>): in both logs of 12-21, 95 in a hundred of the steps that a creature took as
    /// they came were taken within that of the one before, but for those of the birds that peck the ground. Some ways of a
    /// fight lead back to where they began by what the creature does itself as well, like the fall of a hunter after its
    /// jump at the player, and are no round that goes unseen (review of 6dc49851).
    /// </summary>
    private bool FoughtLately(GameObject creature) {
        return _foughtAt.TryGetValue(creature, out var at) && Time.unscaledTime - at < FightOutline.QuietTime;
    }

    /// <summary>
    /// Whether a creature is in a fight in which its moves at players put it level with the scene host's, so that it is
    /// not compared by its rounds. One that makes no such move (see MakesNoMoves), like a small crab that goes to and
    /// fro whatever strikes it, has nothing but its rounds, in a fight as well: left alone for as long as it was
    /// struck, it was up to 8 away on the same floor (two test games, 12-24).
    /// </summary>
    private bool IsLevelByItsMoves(GameObject creature) {
        return FoughtLately(creature) && !MakesNoMoves(creature);
    }

    /// <summary>
    /// A creature is put where the scene host's is: no state machine of it has anything left to make up from before
    /// (review of 6dc49851: put level by a step taken as it came, it went on past that one by the rest).
    /// </summary>
    private void ForgetRounds(GameObject creature) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            _roundsOff.Remove(machine.Fsm);
        }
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
        if (PutOnItsGround(player, fsm.GameObject, there, update.Values[2]) || IsLevelByItsMoves(fsm.GameObject)) {
            return;
        }

        if (took is { } own) {
            NoteRound(player, fsm, own.At - update.CameAt, there - (Vector2) own.Place);
        } else if (TimeTo(fsm, update, there) is { } late and > 0f) {
            NoteRound(player, fsm, late, Vector2.zero);
        }

        CompareAlong(player, fsm, update, there);
    }

    /// <summary>
    /// How long a state machine still takes to a step of the scene host's that it gets to by itself, in seconds, by what
    /// ends the state that it is in: the rest of a timer or a clip, or the rest of the way to where the scene host's was,
    /// at its speed. Null where neither tells; below 0 it goes another way there, and only the step will tell.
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
    /// it the other: by the actions that set its speed or speed it up that way alone, like the flapping of a bat that
    /// another one flies about. Null for one that moves it otherwise, or not, and for the only state machine of its
    /// creature.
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

            var (across, up) = action switch {
                SetVelocity2d { vector.IsNone: true } set => (!set.x.IsNone, !set.y.IsNone),
                DecelerateXY slow => (!slow.decelerationX.IsNone, !slow.decelerationY.IsNone),
                _ => action.GetType().Name switch {
                    "AccelerateToX" or "AccelerateToXByScale" or "AccelerateToXByLossyScale" or "WalkLeftRight" =>
                        (true, false),
                    "AccelerateToY" => (false, true),
                    _ => (true, true)
                }
            };
            if (!across && !up) {
                continue;
            }

            var moves = across ? Vector2.right : Vector2.up;
            if (across && up || way != null && way != moves) {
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
        if (OwnCreatures.IsPart(fsm.GameObject) || IsLevelByItsMoves(fsm.GameObject) ||
            fsm.GetState(step.StateName) is not { } state || !GoesRound(fsm, state) ||
            RunnerOf(fsm) is not { } player) {
            return;
        }

        NoteRound(
            player, fsm, Time.unscaledTime - step.CameAt, new Vector2(step.Values[0], step.Values[1]) - place
        );
    }

    /// <summary>
    /// How long a state machine that runs by itself is behind the scene host's at a step that both took, in seconds, or
    /// ahead of it, below 0, by when it took the step here against when the word of it came; 0 for one that is level. The
    /// one judge of it for every such machine: a creature that goes round (see <see cref="CompareRound"/>), or walks to
    /// and fro outside its state machines (see <see cref="NoteOff"/>), a machine of the room (see
    /// <see cref="NoteRoundApart"/>) and one that runs to a beat (see <see cref="NoteBeatApart"/>).
    ///
    /// Behind tells at once. Ahead does only past the time that a word is on the way, where nothing held the word up, and,
    /// by less than <see cref="EarlyForSure"/>, by the least of it at two steps in a row: a word that was lost and sent
    /// once more says of a machine that is level that it is ahead. The machines of the room and the dancers took any
    /// tenth of a second either way at once, so a vent stood still before its next round for a word that was lost, and
    /// was behind by as much then (12-22; the same mended for the creatures in 6dc49851 and 2712c650).
    /// </summary>
    /// <param name="player">The player whose game told the step, by their ID.</param>
    /// <param name="machine">The state machine, or what else runs by itself.</param>
    /// <param name="late">How long after the word of the step came it took the step here, in seconds, or before it, below
    /// 0.</param>
    private float TimeApart(ushort player, object machine, float late) {
        var early = late <= -WordOnTheWay - LeastEarly &&
                    !(_playerData.TryGetValue(player, out var teller) && teller.IsBackWithin(WordOnTheWay))
            ? late + WordOnTheWay
            : 0f;
        var apart = late >= LeastLate
            ? late
            : early <= -EarlyForSure
                ? early
                : _earlyBefore.TryGetValue(machine, out var before) ? Mathf.Max(early, before) : 0f;
        if (early < 0f) {
            _earlyBefore[machine] = early;
        } else {
            _earlyBefore.Remove(machine);
        }

        return apart;
    }

    /// <summary>
    /// How long a creature that goes its way by itself is to make up from a step or a turn of the game that runs it, in
    /// seconds, below 0 where it is ahead (see <see cref="TimeApart"/>): never more than half a second either way (see
    /// <see cref="MoveThroughWait"/>), on every path alike, a round of a state machine (see <see cref="NoteRound"/>) or
    /// a walk outside them (see CoopSave.OwnTurns). Past that a state machine is set onto the scene host's latest step
    /// (D149); a walk owed what it was behind with no limit, seconds after a stall, and is now measured again at its
    /// next turn for what is left.
    /// </summary>
    /// <param name="player">The player whose game told the step or the turn, by their ID.</param>
    /// <param name="machine">The state machine, or what else runs by itself.</param>
    /// <param name="late">How long after the word came it took the step or the turn here, in seconds, or before it,
    /// below 0.</param>
    /// <param name="apart">How far it is behind or ahead in all, for the log.</param>
    private float TimeToMakeUp(ushort player, object machine, float late, out float apart) {
        apart = TimeApart(player, machine, late);
        return Mathf.Clamp(apart, -MoveThroughWait, MoveThroughWait);
    }

    /// <summary>
    /// The end of a log line of a creature that is behind or ahead by a time, of which it makes up no more than it
    /// owes (see <see cref="TimeToMakeUp"/>).
    /// </summary>
    private static string MakesUp(float apart, float owed) {
        return apart == owed ? "makes that up as it goes on" : $"makes {Mathf.Abs(owed):F2}s of that up as it goes on";
    }

    /// <summary>
    /// Notes what a state machine of a creature that goes round by itself has to make up from now on, in the place of what
    /// it had left.
    /// </summary>
    /// <param name="player">The player whose game runs it.</param>
    /// <param name="fsm">The state machine.</param>
    /// <param name="late">How long after the word of the step it gets to it, in seconds, or before it, below 0.</param>
    /// <param name="way">How far it is from there to where the scene host's was at the step.</param>
    private void NoteRound(ClientPlayerData player, Fsm fsm, float late, Vector2 way) {
        var time = TimeToMakeUp(player.Id, fsm, late, out var apart);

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
                $"of '{fsm.Name}', {Mathf.Abs(apart):F2}s {(time < 0f ? "ahead of" : "behind")} the scene host's and " +
                $"{way.magnitude:F1} away at the same step, and {MakesUp(apart, time)}"
            );
        }

        _roundsOff[fsm] = new RoundOff(time, way, off.Steps, known ? off.Moves : MovesItsCreature(fsm));
    }

    /// <summary>
    /// Puts a creature that goes its way by itself, in a round of a state machine or outside them (see
    /// CoopSave.OwnTurns), where the scene host's is, once the words of that one have had it on another ground for
    /// longer than any blow takes to come here (see <see cref="LocalBlowAnswerWait"/>): higher or lower than the one
    /// that stands here by more than it is tall. No walk leads from the one to the other, so what it is to make up on
    /// its way it never did, and one that makes no move at a player is put level by nothing else. The same blows threw
    /// a small crab off its ledge in one game and only up to the edge in the other, and it went to and fro on the floor
    /// there and on the ledge here for as long as it lived, for 14 s and up to 15 apart, in two of three fights (two
    /// test games, 12-23; the user, 12-20).
    /// </summary>
    /// <param name="player">The player whose game told where it is there.</param>
    /// <param name="creature">The creature.</param>
    /// <param name="there">Where it is there.</param>
    /// <param name="turned">Which way across it is turned there.</param>
    /// <returns>Whether it was put there.</returns>
    private bool PutOnItsGround(ClientPlayerData player, GameObject creature, Vector2 there, float turned) {
        if (!OwnCreatures.BodyOf(creature).TryGetComponent<Rigidbody2D>(out var body) || !StandsOnGround(body) ||
            FeetOf(body) is not { } feet || Mathf.Abs(there.y - body.position.y) <= feet.bounds.size.y) {
            _onOtherGround.Remove(creature);
            return false;
        }

        if (!_onOtherGround.TryGetValue(creature, out var since)) {
            _onOtherGround[creature] = Time.unscaledTime;
            return false;
        }

        if (Time.unscaledTime - since < LocalBlowAnswerWait || WouldTouchAt(creature, there)) {
            return false;
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' has stood on another ground than in " +
            $"{player.Username}'s game for {Time.unscaledTime - since:F1} s, which is {there.y - body.position.y:F1} " +
            "from it up or down, and is put there"
        );
        _onOtherGround.Remove(creature);
        PutAt(creature, there);

        // A crawler sets off anew from there the way it goes there; what else walks by itself turns by itself
        if (creature.TryGetComponent<Crawler>(out _)) {
            var scale = creature.transform.localScale;
            scale.x = Mathf.Abs(scale.x) * Mathf.Sign(turned);
            creature.transform.localScale = scale;
            CrawlOnFromPut(creature);
        }

        return true;
    }

    /// <summary>
    /// Registers the hooks on a blow knocking a creature back, and on the game putting one back within its bounds.
    /// </summary>
    private void RegisterKnockbackHooks() {
        _hooks.Add(
            typeof(Recoil).GetMethod(
                nameof(Recoil.RecoilByDirection), InstanceFlags, null, [typeof(int), typeof(float)], null
            ),
            new Action<Action<Recoil, int, float>, Recoil, int, float>((orig, self, direction, magnitude) => {
                orig(self, direction, magnitude);
                if (self.IsRecoiling && OwnCreatures.Owning(self.gameObject) is { } creature) {
                    _knockedUntil[creature] = Time.unscaledTime + self.recoilDuration;
                }
            })
        );
        _hooks.Add(typeof(ConstrainPosition), "LateUpdate", OnPutWithinBounds);
    }

    /// <summary>
    /// Callback method for when the game puts a creature back that is beyond its bounds. From some it takes their speed
    /// then, which one that is on its way back inside keeps: a boss at the end of its room, knocked beyond the bound by
    /// a blow in the moment in which it set off at a player, stood there for its whole charge in that game, while it
    /// charged 8.0 away in the other, where the blow came a moment later (two test games, 2027-01-01).
    /// </summary>
    private static void OnPutWithinBounds(Action<ConstrainPosition> orig, ConstrainPosition self) {
        if (!self.cutVelocityOnConstrain || !self.TryGetComponent<Rigidbody2D>(out var body)) {
            orig(self);
            return;
        }

        var at = self.localSpace ? self.transform.localPosition : self.transform.position;
        var speed = body.linearVelocity;
        var offX = self.constrainX ? BeyondBy(at.x, self.xMin, self.xMax) : 0f;
        var offY = self.constrainY ? BeyondBy(at.y, self.yMin, self.yMax) : 0f;
        orig(self);
        if ((offX != 0f || offY != 0f) && (offX == 0f || offX * speed.x < 0f) && (offY == 0f || offY * speed.y < 0f)) {
            body.linearVelocity = speed;
        }

        static float BeyondBy(float value, float min, float max) {
            return value < min ? value - min : value > max ? value - max : 0f;
        }
    }

    /// <summary>
    /// Notes how far a creature stood from where the scene host's did as each took a step.
    /// </summary>
    /// <param name="creature">The creature, or a part of it, which stands where it pleases.</param>
    /// <param name="off">How far, 0 for one that was just put there.</param>
    /// <param name="at">When it took the step here, or was put there, in seconds of real time.</param>
    private void NoteStood(GameObject creature, float off, float at) {
        if (!OwnCreatures.IsPart(creature)) {
            _stoodApart[creature] = (off, at);
        }
    }

    /// <summary>
    /// Whether a creature may stand elsewhere here than the scene host's: it did at the last step that both took, by as
    /// much as is made up (see <see cref="LeastRoundWay"/>), or a blow knocked it back here since, which each game has
    /// a moment earlier or later in its way.
    /// </summary>
    private bool MayStandElsewhere(GameObject creature) {
        var stood = _stoodApart.TryGetValue(creature, out var last);
        return stood && last.Off >= LeastRoundWay ||
               _knockedUntil.TryGetValue(creature, out var until) && (!stood || until > last.At);
    }

    /// <summary>
    /// Whether a state machine goes on by a look at the ground around its creature (see <see cref="PicksByGround"/>)
    /// that may stand elsewhere here than the scene host's (see <see cref="MayStandElsewhere"/>), whose step is the one
    /// then, and puts it where that one stood: of a state machine that makes its moves, as no step of another puts it
    /// anywhere (see MovesAt), and not on a way of its own from a blow here, which plays at once. The stag of the
    /// clover woods looks before each hop whether there is ground ahead: knocked back in its hop here and before it in
    /// the partner's game, it came down 1.8 from where it did there, found ground ahead where that one turned round at
    /// the edge, and hopped off its ledge, to be set back half a second later (the user's log of 12-31, 21:07:38.794 to
    /// 21:07:39.468).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="eventName">The event of the way that it takes here.</param>
    private bool PicksFromElsewhere(Fsm fsm, string eventName) {
        return _cameInFrame.TryGetValue(fsm, out var came) && came == Time.frameCount &&
               fsm.ActiveState is { } state && MakesMoves(fsm) && !_ownWays.Contains(fsm) &&
               MayStandElsewhere(fsm.GameObject) && PicksByGround(state, eventName);
    }

    /// <summary>
    /// Whether a state goes on by an event by a look that it takes once as it starts at the ground or the walls around
    /// its creature: a ray from it that sends the state on as it hits or does not, or a test of what one found, or as
    /// neither did. Found once for each state and event.
    /// </summary>
    private bool PicksByGround(FsmState state, string eventName) {
        if (_picksByGround.TryGetValue((state, eventName), out var picks)) {
            return picks;
        }

        var found = new HashSet<string>();
        var looks = false;
        var taken = eventName == FsmEvent.Finished.Name;
        foreach (var action in state.Actions) {
            if (!action.Enabled || !GamePatcher.LooksOnce(action)) {
                continue;
            }

            var from = action switch {
                RayCast2d ray => ray.fromGameObject,
                RayCast2dV2 ray => ray.fromGameObject,
                _ => null
            };
            if (from != null
                    ? state.Fsm.GetOwnerDefaultTarget(from) is { } thing && thing != null &&
                      thing.transform.IsChildOf(state.Fsm.GameObject.transform)
                    : Entity.Action.FsmReader.ValueVariablesOf(action).Any(found.Contains)) {
                found.UnionWith(Entity.Action.FsmReader.ValueVariablesStoredBy(action));
                looks |= Array.Exists(state.Transitions, way => SendsIn(action, way.EventName) == false);
                taken |= SendsIn(action, eventName) == false;
            }
        }

        picks = looks && taken;
        _picksByGround[(state, eventName)] = picks;
        return picks;
    }

    /// <summary>
    /// Whether a creature moves by itself in a state, like the flight of a bat, the charge of the guard with the big
    /// shield, or the walk of a pilgrim.
    /// </summary>
    private static bool MovesByItself(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && SetsSpeed(action));
    }

    /// <summary>
    /// Compares a creature with the scene host's by where each stood as a blow took it out of a state in which it moves
    /// by itself (see <see cref="MovesByItself"/>). Struck again and again it starts its flight or its walk anew at
    /// each blow and makes no move at a player, which would put it level, and each game has the blows a moment earlier
    /// or later, or waits at one for the word of what comes after it, so it gets another way between two of them in
    /// each. It makes the way up as it next moves by itself, and not in the knockback, which each game plays from where
    /// it has it (the user, 11-18): so it goes by the step that the blow set off, which each took as the blow struck,
    /// and by none after it, which the scene host's took before its knockback, and the one here after it at a blow of
    /// this game's player. Under the blows of two players the guard was 7 from where it was in the other game after 4
    /// s, came to the end of its floor there and stopped, and was 22 away as it charged on in the other game; the bats
    /// were 3 to 5 away at half of the blows, 12 at the most; a pilgrim and a roller on their walk stood still for the
    /// word of what comes next at each blow of the one player, and were 3 behind (two test games, 12-23).
    /// </summary>
    /// <param name="player">The player whose game told the step.</param>
    /// <param name="fsm">The state machine of the step.</param>
    /// <param name="update">The step.</param>
    /// <param name="place">Where the creature was as it took the step here.</param>
    private void CompareStruck(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update, Vector2 place) {
        if (update.PartCount is not (OwnStruckPart or OwnHostStruckPart) || OwnCreatures.IsPart(fsm.GameObject) ||
            update.LeftThere is not { } left || fsm.GetState(left) is not { } way || !MovesByItself(way)) {
            return;
        }

        ForgetRounds(fsm.GameObject);
        var off = new Vector2(update.Values[0], update.Values[1]) - place;
        if (off.magnitude < LeastRoundWay) {
            return;
        }

        _roundsOff[fsm] = new RoundOff(0f, off, 0f, MovesItsCreature(fsm), true);
        if (off.magnitude >= RoundWayTold) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' was struck in '{left}' of '{fsm.Name}' " +
                $"{off.magnitude:F1} from where it was in {player.Username}'s game, and makes that up as it goes on"
            );
        }
    }

    /// <summary>
    /// Has the creatures that go round by themselves make up what they are behind or ahead of the scene host's, a frame's
    /// share: not one that went out of its round, or plays a move here by itself, or that another game leads. One that
    /// a blow put apart (see <see cref="CompareStruck"/>) does so as it next moves by itself, until it does no more.
    /// </summary>
    private void UpdateRounds() {
        if (_roundsOff.Count == 0) {
            return;
        }

        _roundsLookedAt.Clear();
        _roundsLookedAt.AddRange(_roundsOff.Keys);
        foreach (var fsm in _roundsLookedAt) {
            // Put level on the way by a step that another state machine of its creature got to as this one's went on
            if (!_roundsOff.TryGetValue(fsm, out var before)) {
                continue;
            }

            var held = _heldOwnSteps.ContainsKey(fsm);
            if (fsm.FsmComponent == null || fsm.ActiveState is not { } state ||
                (before.Struck
                    ? before.Begun && !MovesByItself(state)
                    : held || !GoesRound(fsm, state) || IsLevelByItsMoves(fsm.GameObject)) ||
                !OwnCreatures.FollowsSceneHost(fsm.GameObject) || OwnCreatures.IsMarkedDead(fsm.GameObject) ||
                PlaysOwnMove(fsm) || _ledMoves.ContainsKey(fsm)) {
                _roundsOff.Remove(fsm);
                continue;
            }

            if (Time.deltaTime <= 0f || !fsm.GameObject.activeInHierarchy ||
                before.Struck && (held || !MovesByItself(state))) {
                continue;
            }

            if (before.Struck) {
                _roundsOff[fsm] = before = before with { Begun = true };
            }

            // A step that the clip of the state ended in on the way noted anew what is left
            var off = MakeUp(fsm, state, before);
            if (!_roundsOff.TryGetValue(fsm, out var noted) || noted != before) {
                continue;
            }

            if (off.Time == 0f && off.Way == Vector2.zero) {
                _roundsOff.Remove(fsm);
            } else {
                _roundsOff[fsm] = off;
            }
        }
    }

    /// <summary>
    /// Has a state machine of a creature that goes round by itself make up a frame's share of what it is behind or ahead,
    /// and gives what is left of it: what its state counts by its own clock and its tweens run on by it (see
    /// <see cref="RunTimersOn"/>), and so do its clips, last (see <see cref="RunClipsOn"/>), what speeds the creature up
    /// runs as many steps of the physics more or fewer, it falls as much faster or slower, so that a jump goes the same
    /// way, and it moves on by as much more or less at its speed, and that much of the way to where it should be. A clip
    /// never runs back: a state with one that ends it or sets something off at a frame takes its time.
    /// </summary>
    private RoundOff MakeUp(Fsm fsm, FsmState state, RoundOff off) {
        var most = MakeUpInThisFrame;
        var by = Mathf.Clamp(off.Time, -most, most);
        if (by < 0f && HasClipsThatTell(state)) {
            by = 0f;
        }

        if (by != 0f) {
            RunTimersOn(state, by, true, null);

            // The steps that it took and that no step of the scene host's answered yet it would have taken as much sooner
            if (_ownSteps.TryGetValue(fsm, out var steps)) {
                for (var i = 0; i < steps.Count; i++) {
                    steps[i] = steps[i] with { At = steps[i].At - by };
                }
            }
        }

        var left = MakeUpWay(fsm, state, off with { Time = off.Time - by }, by, most);

        // The clips last, as one that ends takes the state machine out of the state
        RunClipsOn(fsm, state, by, null);
        return left;
    }

    /// <summary>
    /// Moves the creature of a state machine by its part of what that makes up in a frame (see <see cref="MakeUp"/>), and
    /// gives what is left.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="state">The state that it is in.</param>
    /// <param name="left">What is left but for the way of this frame.</param>
    /// <param name="by">How much time it makes up in this frame, in seconds, below 0 where it was ahead.</param>
    /// <param name="most">How much it would make up at the most.</param>
    private RoundOff MakeUpWay(Fsm fsm, FsmState state, RoundOff left, float by, float most) {
        var creature = fsm.GameObject;
        if (!left.Moves || !OwnCreatures.BodyOf(creature).TryGetComponent<Rigidbody2D>(out var body) ||
            by == 0f && body.linearVelocity == Vector2.zero ||
            body.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) {
            return left;
        }

        // As many steps more of what speeds it up, or as many taken back: one that turned round only went slower on its
        // way back, and got to its next turn sooner for it (12-22, two test games)
        var stepsOn = left.Steps + by;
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
        var along = WayOf(fsm, state);
        if (along != Vector2.right && !StandsOnGround(body)) {
            body.linearVelocity += by * FallOf(body);
        }

        // Of what a blow put it apart by it makes up both ways, whichever of its state machines moves it either way
        var speed = body.linearVelocity;
        if (along is { } alone && !left.Struck) {
            speed = Vector2.Scale(speed, alone);
        }

        // No way of it is made up where it stands, or where nothing lets it on, and less of it up to a wall
        var way = Vector2.ClampMagnitude(left.Way, most * speed.magnitude);
        var on = by * speed + way;
        if (on == Vector2.zero || Shift(creature, body, on) is not { } shift) {
            return left;
        }

        way *= Mathf.Min(1f, shift.magnitude / on.magnitude);
        if (way != Vector2.zero) {
            MoveOwnSteps(creature, way);
        }

        return left with { Way = left.Way - way };
    }

    /// <summary>
    /// Whether an action sets or changes the speed of its creature.
    /// </summary>
    private static bool SetsSpeed(FsmStateAction action) {
        var name = action.GetType().Name;
        return SpeedStepTypes.Contains(name) || name.StartsWith("SetVelocity", StringComparison.Ordinal) ||
               name.StartsWith("StartWalker", StringComparison.Ordinal) || name == "WalkLeftRight";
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
