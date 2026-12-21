using System;
using System.Collections.Generic;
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
/// a move (USER 12-04 "做吧", to "停顿按原方案，对面下一步一到就接上；蓄力最多截一半；会在某一帧触发事件的那些先不截"). A game
/// that stood still for a moment, or took a step of the scene host's late, was that much behind from then on: every
/// later step of the scene host's that it gets to by itself came before it got there (see KeepOwnStep), each move
/// started late, and it was put where the scene host's was as the next began. In the logs of 12-03 the boss of the
/// tower was 0.2 to 1 s behind for up to 6 s, mostly after hurts of the user, and crawlers of the coral 0.75 to 1 s
/// behind for two minutes, as nothing set them right; of the stretches of a second or more behind, the stands in them
/// would have caught up 13 of 120 alone, and with half of each wind-up 37. Where the state that it is in now ends by itself
/// into such a step, it ends sooner, the way the game ends it: in a stand, one named so (see <see cref="StandWords"/>)
/// whose timer ends it and where the creature stands, at once; in a wind-up, named so (see <see cref="WindUpWord"/>),
/// once half of it played. One whose clip sets something off at a frame plays as it is. Nothing else of what the
/// creature does is cut: it goes on by itself, and gets to the step as to any other.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The words, in the names that the game gives the states of its creatures, of a state in which a creature stands
    /// between its moves and waits. Of the states so named that their own timer ended, in the logs of 12-03, the
    /// creature stood in 1889 and moved in 331, flyers hovering and the slides that end a stomp (see
    /// <see cref="StandsStill"/>). A bat that hangs from the roof waits in 'Roost' for a while that it rolls, and then
    /// wobbles: kept in it as it came into the room, it waited from when this game's room loaded, and wobbled a second
    /// after the scene host's for good (12-05 log, USER 12-06 "蝙蝠为什么晚一秒", then "都按你推荐的改").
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
    /// How much of a wind-up a creature behind the scene host's plays at least before it ends it (USER 12-04
    /// "蓄力最多截一半"): the player in a game behind still sees the move coming.
    /// </summary>
    private const float WindUpPlayed = 0.5f;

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
        }
    }

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, just set onto the scene host's latest step as
    /// it did not get to it by itself in time (see UpdateKeptSteps), go on in the state of that step as far as it would
    /// have got since the step came here: what the state counts by its own clock runs on by that long, its timers, the
    /// countdowns that it keeps by the second and what it moves by a tween or an ease, it moves on by its own speed (see
    /// <see cref="MoveOn"/>), and the clip that ends the state plays on. Set onto the start of the step that long after
    /// the step came, it stayed that much behind the scene host's, and was set onto the next one as late again, over
    /// and over: the dragonflies of a fight in the user's game, ten times in 40 s after a stall of Luminary's game (the
    /// user's log of 12-06, 21:46:53.793 to 21:47:31.540). Not by the time on the way here, which every step takes
    /// alike (USER 12-07 "我觉得不需要加在路上的时间，因为延迟本来就是存在的，加上容易跑多吧"), nor where the scene host's game
    /// moves it all along (see KeepsAfterAPlayer, CoopSave.OwnFollows), nor in a state whose clip sets something off at
    /// a frame of it, which plays as it is, as in a catch-up, nor in one that it did not enter anew as it was set onto
    /// the latest, as it was there already, maybe for a while (review of 188c2fb); and nothing else of the creature or
    /// of the room (USER 12-07 "哪只怪晚了就动哪只怪，不需要快进所有东西"). Moved on by its speed and its fall without the
    /// ease that ends its jump, a gull that jumped down from its hammock fell on through the floor for as long again,
    /// and was put back 6.4 (12-21, a test of two games).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="latest">The latest step of the scene host's of the state machine.</param>
    /// <param name="setAt">When this game began to set it onto the latest, by the clock of the state machines.</param>
    private void RunOnFromLatest(Fsm fsm, CoopSaveUpdate latest, float setAt) {
        var since = Time.unscaledTime - latest.CameAt;
        var creature = OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject;
        if (since <= 0f || fsm.ActiveState is not { } state || state.Name != latest.StateName ||
            state.RealStartTime < setAt || KeepsAfterAPlayer(state) || _followingHost.ContainsKey(creature) ||
            Array.Exists(state.Actions, action => action.Enabled && ClipFrameEvent(action) != null)) {
            return;
        }

        var ran = new List<string>();
        var tweened = new HashSet<GameObject>();
        var eased = false;
        var clips = new HashSet<tk2dSpriteAnimator>();
        foreach (var action in state.Actions) {
            if (!action.Enabled || action.Finished) {
                continue;
            }

            switch (action) {
                case Wait wait:
                    wait.timer += since;
                    wait.startTime -= since;
                    ran.Add($"its wait of {wait.time.Value:F2}s");
                    break;
                case WaitRandom wait:
                    wait.timer += since;
                    wait.startTime -= since;
                    ran.Add($"its wait of {wait.time:F2}s");
                    break;
                case RandomWait wait:
                    wait.timer += since;
                    wait.startTime -= since;
                    ran.Add($"its wait of {wait.time:F2}s");
                    break;
                case FloatAdd { everyFrame: true, perSecond: true } count:
                    count.floatVariable.Value += count.add.Value * since;
                    ran.Add($"'{count.floatVariable.Name}' to {count.floatVariable.Value:F2}");
                    break;
                // One of its place across or up takes that along with it, in the place of its speed
                case EaseFsmAction ease when EaseTime != null && EaseDelay != null:
                    var delay = (float) EaseDelay.GetValue(ease);
                    var easesOn = Mathf.Max(0f, since - Mathf.Max(0f, delay));
                    EaseDelay.SetValue(ease, delay - since);
                    EaseTime.SetValue(
                        ease,
                        (float) EaseTime.GetValue(ease) + (ease.speed.IsNone ? easesOn : easesOn * ease.speed.Value)
                    );
                    eased |= ease is AnimatePositionTo or AnimatePositionToV2 or AnimateRigidBody2DPositionTo or
                        AnimateRigidBody2DPositionToV2 or AnimateRigidBodyYPositionTo or AnimateXPositionTo or
                        AnimateYPositionTo or EasePosX;
                    ran.Add($"its ease of {ease.time.Value:F2}s");
                    break;
                // The tween that it set off on what it moves, which has not started yet: not one of another state
                // machine there, which would end before its time (review of 188c2fb: the tweens of the creature were
                // run on, which the action may not move)
                case iTweenFsmAction { itweenEvents: { } events } when tweened.Add(events.gameObject):
                    foreach (var tween in events.GetComponents<iTween>()) {
                        if (!tween.isRunning) {
                            TweenTime?.SetValue(tween, (float) TweenTime.GetValue(tween) + since);
                            ran.Add($"its tween of '{events.gameObject.name}'");
                        }
                    }

                    break;
                default:
                    if (ClipDoneEvent(action) != null && ClipOf(action) is { } animator &&
                        ClipProgress(animator) != null) {
                        clips.Add(animator);
                    }

                    break;
            }
        }

        // What no tween or ease moves moves on by its own speed (USER 12-07 "做吧", to "只靠速度移动的：按速度往前推一段")
        if (tweened.Count == 0 && !eased && OwnCreatures.BodyOf(fsm.GameObject).TryGetComponent<Rigidbody2D>(out var body) &&
            MoveOn(body, since) is { } moved) {
            ran.Add(moved);
        }

        // The clips last, each once: one that ends takes the state machine out of the state, and what was not run on
        // by then would be of the next (review of 188c2fb)
        foreach (var animator in clips) {
            if (fsm.ActiveState != state) {
                break;
            }

            ran.Add($"its clip '{animator.CurrentClip?.name}'");
            animator.UpdateAnimation(since);
        }

        if (ran.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{latest.ObjectPath}' goes on in '{state.Name}' of '{fsm.Name}' as far as it would " +
                $"have in the {since:F2}s since the step came here: {string.Join(", ", ran)}"
            );
        }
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
    /// Moves a creature on by its own speed as far as it would have got in a while: in the air by its speed and its
    /// fall, on the ground by its speed along it, up to what it runs into, and no further than the ground under it
    /// goes, as a walker turns at the edge (USER 12-07: where it runs into a wall or lands it is not exact, and is put
    /// right as its next move starts). Nothing where it hardly moves. A note of how far it moved, or null.
    /// </summary>
    private static string? MoveOn(Rigidbody2D body, float since) {
        var fall = body.bodyType == RigidbodyType2D.Dynamic ? Physics2D.gravity * body.gravityScale : Vector2.zero;
        var solid = Physics2D.GetLayerCollisionMask(body.gameObject.layer);
        var filter = new ContactFilter2D { useTriggers = false };
        filter.SetLayerMask(solid);
        var hits = new RaycastHit2D[1];
        var grounded = fall != Vector2.zero && body.Cast(Vector2.down, filter, hits, GroundGap) > 0;
        var way = grounded
            ? new Vector2(body.linearVelocity.x * since, 0f)
            : body.linearVelocity * since + 0.5f * since * since * fall;
        if (way.magnitude < LeastMoveOn) {
            return null;
        }

        var far = body.Cast(way.normalized, filter, hits, way.magnitude) > 0 ? hits[0].distance : way.magnitude;
        var shift = way.normalized * far;
        if (grounded && !GroundAhead(body, shift, solid)) {
            return null;
        }

        body.position += shift;
        if (!grounded) {
            body.linearVelocity += fall * since;
        }

        return $"on by {far:F2} at its speed";
    }

    /// <summary>
    /// Whether there is ground under the front of a creature on the ground where it would be moved to.
    /// </summary>
    private static bool GroundAhead(Rigidbody2D body, Vector2 shift, int solid) {
        var colliders = new List<Collider2D>();
        body.GetAttachedColliders(colliders);
        if (colliders.Find(each => each.enabled && !each.isTrigger) is not { } feet) {
            return false;
        }

        var bounds = feet.bounds;
        var front = new Vector2(shift.x > 0f ? bounds.max.x : bounds.min.x, bounds.min.y) + shift;
        return Physics2D.Raycast(front + Vector2.up * GroundGap, Vector2.down, 2f * GroundGap, solid);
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
    /// Ends what a timer waits for at once, as though its time ran out, so that it finishes as the game has it as its
    /// state next goes on. Whether the action is a timer.
    /// </summary>
    private static bool EndWait(FsmStateAction action) {
        switch (action) {
            case Wait wait:
                wait.timer = wait.time.Value;
                wait.startTime = FsmTime.RealtimeSinceStartup - wait.time.Value;
                return true;
            case WaitRandom wait:
                wait.timer = wait.time;
                wait.startTime = FsmTime.RealtimeSinceStartup - wait.time;
                return true;
            case RandomWait wait:
                wait.timer = wait.time;
                wait.startTime = FsmTime.RealtimeSinceStartup - wait.time;
                return true;
            default:
                return false;
        }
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
