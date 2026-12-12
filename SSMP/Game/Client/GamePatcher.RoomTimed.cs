using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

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
    /// The time of the room in seconds, the same in every game in it but for how near a game's guess of it is; set by
    /// the CoopSave.
    /// </summary>
    public static Func<float>? RoomTime { get; set; }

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
        AddHook(typeof(TimedTicker), "UpdateTickTimed", OnTickerUpdate);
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
}
