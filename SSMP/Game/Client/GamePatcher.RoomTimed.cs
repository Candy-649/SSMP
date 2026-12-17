using System;
using System.Collections;
using System.Collections.Generic;
using MonoMod.Cil;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The machines of a room that go round by a clock of their own and by no state machine, which go by the time of the
/// room (see <see cref="RoomTime"/>) with another player in it: one that is behind goes up to twice as fast, and one
/// ahead stands still, until it is there, as the cogs on their rails do (see CoopSave.RoomClocks).
/// - The flying ships that the players cross a room by, which go up and down and carry creatures. The game moves each
///   by a clock that starts as the ship does, and stands while the ship is off its player's screen or the player climbs
///   onto it (AirshipControl.MoveRoutine), so each game had a ship up to 6 higher or lower than another: a partner on
///   it stood in the air or in its hull, and a creature on it, which every game puts where the scene host's started a
///   move, was put under the deck. They move on screen or not now, and still stand still for their own player to climb
///   onto them.
/// - The flame vents of a corridor that burst one after another, set off every 1.8 or 2.6 seconds from when each game
///   loaded the room (TimedTicker): a partner stood unhurt in the flames of this game, and was hurt where none were.
/// - The plants on the water of the kelp caves that let a bubble out every 5 seconds, counted from when each game
///   loaded the room, which rises to the ceiling and which a player bounces off and hooks on to (BounceBubbleSpawner,
///   BounceBubble): a bubble was up to 5 higher or lower in one game than in another, and a partner bounced off
///   nothing. They go by the time of the room all along in a session, also while the player is alone in the room, so
///   that no bubble under them stands still or hurries as another comes in. One that a player bursts is burst in their
///   game alone, like every thing to bounce off (see CoopHits.PersonalTypes), and where a swimmer pushes a plant to is
///   told (see CoopHits.Pushes).
/// - The spiked pendulums that swing from side to side in a row, a swing at each tick of a clock of their room, which
///   ticks every second from when each game loaded the room (TickedPendulum; a TimedTicker in one room, a state machine
///   that waits 1 s between ticks in five; census of 12-17: 44 pendulums, each swing 1 s): a pendulum swung at another
///   moment in each game, and as each swing goes the other way from the last, could swing the other way. They swing by
///   the time of the room all along in a session, the way and the beat alike (USER 12-17 "可以同步一下拍子呢，虽然就算同
///   步了也有半个ping的延迟"). The game's own way to have the pendulums that swung in a row of the same kind follow the
///   scene host's rounds (see CoopSave.PacedMachines) never reached these: they put away their state machine as they wake.
/// - The platforms and things that float up and down (FloatingPlatform, FloatingObject), each by the time that its game
///   has been running and a place along its sway that the platform rolled for itself as it started: the same platform
///   was up to 0.6 higher or lower in one game than in another, and a partner on it stood in the air or in it. They sway
///   by the time of the room in a session, from a place that the dice of the room give (see GamePatcher.RoomDice;
///   USER 12-17 "同步一下呢").
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// How far from the time of the room a machine is let be, in seconds.
    /// </summary>
    private const float RoomTimedTolerance = 0.05f;

    /// <summary>
    /// What the name of what sets off the flame vents of a corridor starts with. The one other thing that ticks so
    /// keeps the score of a game of the festival, from when its own player started it.
    /// </summary>
    private const string FlameVentsName = "flame vent sequence";

    /// <summary>
    /// The machines here that go by the time of the room with another player in it.
    /// </summary>
    private static readonly HashSet<Component> RoomTimed = [];

    /// <summary>
    /// Whether a machine here goes by the time of the room, for which the scene host's game tells it.
    /// </summary>
    public static bool HasRoomTimed {
        get {
            RoomTimed.RemoveWhere(machine => machine == null);
            return RoomTimed.Count > 0;
        }
    }

    /// <summary>
    /// The time of the room (see <see cref="RoomTime"/>).
    /// </summary>
    private static float RoomTimeNow => RoomTime?.Invoke() ?? Time.unscaledTime;

    /// <summary>
    /// Registers the hooks on the machines that go by the time of the room.
    /// </summary>
    private void RegisterRoomTimedHooks() {
        AddHook(typeof(AirshipControl), "MoveRoutine", OnShipMoves);
        AddHook(typeof(TickedPendulum), "TickRoutine", OnPendulumTicks);
        foreach (var (type, method) in new[] {
                     (typeof(FloatingPlatform), "DoUpdate"),
                     (typeof(FloatingObject), "Update")
                 }) {
            if (TryCreateILHook(type, method, il => ILSwayByRoomTime(il, type, method)) is { } hook) {
                _swayHooks.Add(hook);
            }
        }

        AddHook(typeof(TimedTicker), "UpdateTickTimed", OnTickerUpdate);
        AddHook(typeof(BounceBubbleSpawner), "OnEnable", OnBubblePlantEnable);
        AddHook(typeof(BounceBubbleSpawner), "Start", OnBubblePlantStart);
        AddHook(typeof(BounceBubble), "MoveRoutine", OnBubbleMoves);
    }

    /// <summary>
    /// How much further than by itself a machine goes on in a step for it to be where the time of the room has it: as
    /// far again as by itself at most, or back by as much, at which it stands still.
    /// </summary>
    /// <param name="along">How far along its round it is, in seconds.</param>
    /// <param name="round">How long its round takes, in seconds.</param>
    /// <param name="step">How far it goes on by itself in the step, in seconds.</param>
    private static float TowardsRoomTime(float along, float round, float step) {
        var behind = Mathf.Repeat(RoomTimeNow - along + round / 2f, round) - round / 2f;
        return Mathf.Abs(behind) > RoomTimedTolerance ? Mathf.Clamp(behind, -step, step) : 0f;
    }

    /// <summary>
    /// Has a ship go up and down by <see cref="MoveShip"/>, which the game starts and stops as it does its own.
    /// </summary>
    private static IEnumerator OnShipMoves(Func<AirshipControl, IEnumerator> orig, AirshipControl self) {
        RoomTimed.Add(self);
        return MoveShip(self);
    }

    /// <summary>
    /// Moves a ship up and down as the game does (AirshipControl.MoveRoutine), by the time of the room while another
    /// player is in it.
    /// </summary>
    private static IEnumerator MoveShip(AirshipControl ship) {
        Vector2 from = ship.transform.position;
        var to = from + ship.movementTarget;
        var round = ship.moveDuration;
        var step = new WaitForFixedUpdate();
        var along = PlayerTargetRegistry.IsAnyoneElseHere ? Mathf.Repeat(RoomTimeNow, round) : 0f;
        while (true) {
            // The first is set while the player climbs onto something, the second while the ship is off their screen
            if (ship.isMovementPaused || ship.isForcedPaused && !PlayerTargetRegistry.IsAnyoneElseHere) {
                yield return step;
                continue;
            }

            ship.transform.SetPosition2D(Vector2.Lerp(from, to, ship.moveCurve.Evaluate(along / round)));
            yield return step;
            along += Time.fixedDeltaTime;
            if (PlayerTargetRegistry.IsAnyoneElseHere) {
                along += TowardsRoomTime(along, round, Time.fixedDeltaTime);
            }
        }
    }

    /// <summary>
    /// Hook for a frame of a thing that ticks by itself, which sets off the flame vents of a corridor by the time of
    /// the room while another player is in it.
    /// </summary>
    private static void OnTickerUpdate(Action<TimedTicker> orig, TimedTicker self) {
        orig(self);
        if (!self.name.StartsWith(FlameVentsName, StringComparison.Ordinal)) {
            return;
        }

        RoomTimed.Add(self);
        if (PlayerTargetRegistry.IsAnyoneElseHere) {
            self.timeElapsed += TowardsRoomTime(self.timeElapsed, self.tickDelay, Time.deltaTime);
        }
    }

    /// <summary>
    /// Has a plant let its bubbles out by <see cref="LetBubblesOut"/>, which the game stops as it does its own. The
    /// hook is on where the game starts its own and not on what makes it (BounceBubbleSpawner.SpawnRoutine), which is
    /// short enough to be inlined there: in a game whose player had seen a plant before they joined the session it
    /// would not be called.
    /// </summary>
    private void OnBubblePlantEnable(Action<BounceBubbleSpawner> orig, BounceBubbleSpawner self) {
        RoomTimed.Add(self);
        self.spawnRoutine = self.StartCoroutine(LetBubblesOut(self));
    }

    /// <summary>
    /// Has a plant let a bubble out every so often as the game does (BounceBubbleSpawner.SpawnRoutine), in a session by
    /// the time of the room.
    /// </summary>
    private IEnumerator LetBubblesOut(BounceBubbleSpawner plant) {
        var along = AlongInRound(plant);
        while (true) {
            yield return null;
            along += StepByRoomTime(along - plant.spawnDelayOffset, plant.spawnDelay);
            if (along >= plant.spawnDelay) {
                along -= plant.spawnDelay;
                plant.plantAnimator.Play(plant.plantSpawnAnim);
            }
        }
    }

    /// <summary>
    /// Hook for the start of a plant that lets out bubbles, which puts those in the air that it let out before, each a
    /// round above the next: as far up as the time of the room has them.
    /// </summary>
    private void OnBubblePlantStart(Action<BounceBubbleSpawner> orig, BounceBubbleSpawner self) {
        var offset = self.spawnDelayOffset;
        self.spawnDelayOffset = AlongInRound(self);
        orig(self);
        self.spawnDelayOffset = offset;
    }

    /// <summary>
    /// How long ago, in seconds, a plant that starts now let its last bubble out: in a session as the time of the room
    /// has it, else as the game has it start.
    /// </summary>
    private float AlongInRound(BounceBubbleSpawner plant) {
        return _netClient.IsConnected
            ? Mathf.Repeat(RoomTimeNow + plant.spawnDelayOffset, plant.spawnDelay)
            : plant.spawnDelayOffset;
    }

    /// <summary>
    /// Has a bubble rise by <see cref="MoveBubble"/>, which the game starts and stops as it does its own.
    /// </summary>
    private IEnumerator OnBubbleMoves(
        Func<BounceBubble, float, IEnumerator> orig,
        BounceBubble self,
        float startTime
    ) {
        return MoveBubble(self, startTime);
    }

    /// <summary>
    /// Moves a bubble up and from side to side as the game does (BounceBubble.MoveRoutine), in a session by the time of
    /// the room, like the plant that let it out: it sways once in as long as a round of the plant takes.
    /// </summary>
    /// <param name="bubble">The bubble.</param>
    /// <param name="rising">How long it has been rising, in seconds.</param>
    private IEnumerator MoveBubble(BounceBubble bubble, float rising) {
        var from = bubble.transform.localPosition;
        var along = Mathf.Repeat(RoomTimeNow, bubble.curveDurationX);
        while (true) {
            bubble.transform.localPosition = new Vector3(
                from.x + bubble.moveCurveX.Evaluate(rising / bubble.curveDurationX),
                from.y + bubble.moveSpeedY * rising,
                from.z
            );
            yield return null;
            var step = StepByRoomTime(along, bubble.curveDurationX);
            along += step;
            rising += step;
        }
    }

    /// <summary>
    /// The hooks on the things that float up and down.
    /// </summary>
    private readonly List<IDisposable> _swayHooks = [];

    /// <summary>
    /// Disposes the hooks on the things that float up and down.
    /// </summary>
    private void DisposeSwayHooks() {
        foreach (var hook in _swayHooks) {
            hook.Dispose();
        }

        _swayHooks.Clear();
    }

    /// <summary>
    /// Has a pendulum of the room swing by <see cref="SwingPendulum"/>, which the game starts and stops as it does its
    /// own.
    /// </summary>
    private IEnumerator OnPendulumTicks(Func<TickedPendulum, IEnumerator> orig, TickedPendulum self) {
        if (!IsOfTheRoom(self)) {
            return orig(self);
        }

        RoomTimed.Add(self);
        return SwingPendulum(self);
    }

    /// <summary>
    /// Swings a pendulum from side to side as the game does (TickedPendulum.TickRoutine), one way and back in a round of
    /// two swings, by the time of the room in a session: at each whole second of it a swing begins, the far way at the
    /// odd ones. The game swings it at each tick of the clock of its room, which ticks every second as each swing takes
    /// a second, so it never stood still.
    /// </summary>
    private IEnumerator SwingPendulum(TickedPendulum pendulum) {
        var swing = pendulum.swingTime;
        var round = swing * 2f;
        var along = _netClient.IsConnected ? Mathf.Repeat(RoomTimeNow, round) : 0f;
        var swingNow = -1;
        while (true) {
            var inRound = Mathf.Repeat(along, round);
            var away = inRound < swing;
            if ((away ? 0 : 1) != swingNow) {
                swingNow = away ? 0 : 1;
                pendulum.PlaySound(pendulum.outSound);
            }

            pendulum.transform.SetRotation2D(
                away
                    ? HutongGames.EasingFunction.EaseInOutQuad(pendulum.angleStart, pendulum.angleEnd, inRound / swing)
                    : HutongGames.EasingFunction.EaseInOutQuad(pendulum.angleEnd, pendulum.angleStart, (inRound - swing) / swing)
            );
            pendulum.UpdateSpikeRotation();
            yield return null;
            along += StepByRoomTime(along, round);
        }
    }

    /// <summary>
    /// IL hook for the frame of a thing that floats up and down: in a session it sways by the time of the room rather
    /// than by the time its game has been running (Time.time).
    /// </summary>
    private void ILSwayByRoomTime(ILContext il, Type type, string method) {
        var c = new ILCursor(il);
        var found = 0;
        while (c.TryGotoNext(MoveType.After, i => i.MatchCall(typeof(Time), "get_time"))) {
            c.EmitDelegate<Func<float, float>>(gameTime => _netClient.IsConnected ? RoomTimeNow : gameTime);
            found++;
        }

        if (found == 0) {
            Logger.Warn($"{type.Name}#{method} no longer sways by the time the game has been running");
        }
    }

    /// <summary>
    /// How far a machine goes on in this frame, in seconds: by itself, or in a session further or less far, towards
    /// where the time of the room has it (see <see cref="TowardsRoomTime"/>).
    /// </summary>
    /// <param name="along">How far along its round it is, in seconds.</param>
    /// <param name="round">How long its round takes, in seconds.</param>
    private float StepByRoomTime(float along, float round) {
        return Time.deltaTime + (_netClient.IsConnected ? TowardsRoomTime(along, round, Time.deltaTime) : 0f);
    }
}
