using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The walls of a room that is run through as something chases the player, which come down behind a player as they get
/// into the range of each (CollapseWall, the state machine "Control": 8 in one room), so that they cannot go back, and
/// keep the place they come back to should they fall as one comes down. Each game had them come down behind its own
/// player, so a player who was ahead had the way back closed in their game, and the other player stood behind a wall
/// there. Each game now has a wall come down, once its own player has got into its range by the wall's own check
/// (Trigger2dEvent), only while every player of the room is past it: in its range or beyond it, on the way the run
/// goes. One who went back behind it, to wait or to help, or who lies behind it in a cocoon, holds it up, and one who
/// came into the room ahead of it already is past it. The place to come back to is kept as it comes down (USER 12-17
/// "其实可以改成两个人一起过了才塌，这样体验感会更好", then "做" of each game looking by itself whether every player has got
/// past, the place kept as it comes down).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// What the name of such a wall starts with.
    /// </summary>
    private const string EscapeWallName = "CollapseWall";

    /// <summary>
    /// The name of the range of a wall, which a player gets into as they get past it.
    /// </summary>
    private const string FallRangeName = "Fall Range";

    /// <summary>
    /// The event that has a wall come down, which its own check sends as the player of its game gets into its range.
    /// </summary>
    private const string EscapeWallFall = "FALL";

    /// <summary>
    /// The state in which a wall waits for a player to get into its range.
    /// </summary>
    private const string EscapeWallWaits = "Idle";

    /// <summary>
    /// The walls of the room, by their state machine.
    /// </summary>
    private static readonly Dictionary<Fsm, EscapeWall> EscapeWalls = new();

    /// <summary>
    /// Registers what has the walls of an escape wait for every player.
    /// </summary>
    private void RegisterEscapeWallHooks() {
        AddHook(typeof(Trigger2dEvent), "TriggerEnter2D", OnEscapeWallTrigger);
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnEscapeWallsUpdate;
        SceneManager.activeSceneChanged += OnEscapeWallsSceneChanged;
    }

    /// <summary>
    /// Takes back what has the walls of an escape wait for every player.
    /// </summary>
    private void DisposeEscapeWallHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnEscapeWallsUpdate;
        SceneManager.activeSceneChanged -= OnEscapeWallsSceneChanged;
        EscapeWalls.Clear();
    }

    /// <summary>
    /// Finds the walls of the room that is entered.
    /// </summary>
    private static void OnEscapeWallsSceneChanged(Scene oldScene, Scene newScene) {
        EscapeWalls.Clear();
        foreach (var root in newScene.GetRootGameObjects()) {
            foreach (var machine in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (machine.FsmName != "Control" || !machine.name.StartsWith(EscapeWallName, StringComparison.Ordinal) ||
                    machine.transform.Find(FallRangeName) is not { } range) {
                    continue;
                }

                EscapeWalls[machine.Fsm] = new EscapeWall(machine.transform, range.GetComponents<Collider2D>());
                Logger.Info($"[Escape walls] '{machine.name}' comes down once every player of the room is past it");
            }
        }
    }

    /// <summary>
    /// Hook for the check of a state machine that hears a player get into a range: the check of a wall that hears the
    /// player of this game get past it has the wall come down only if every other player of the room is past it as
    /// well, and notes it otherwise. A wall's check hears its range, another object, which calls this one directly;
    /// the state machine's own touches go through DoTriggerEnter2D, which calls it only for a check of its own object.
    /// </summary>
    private static void OnEscapeWallTrigger(Action<Trigger2dEvent, Collider2D> orig, Trigger2dEvent self, Collider2D other) {
        if (EscapeWalls.Count == 0 || !EscapeWalls.TryGetValue(self.Fsm, out var wall) ||
            self.sendEvent?.Name != EscapeWallFall) {
            orig(self, other);
            return;
        }

        if (!wall.LocalPassed) {
            wall.LocalPassed = true;
            Logger.Info($"[Escape walls] '{self.Fsm.GameObjectName}': this game's player got past it");
        }

        if (PlayerBehind(wall) is { } behind) {
            SayWaiting(self.Fsm, wall, behind);
            return;
        }

        orig(self, other);
    }

    /// <summary>
    /// Has a wall that waits come down as soon as every player of the room is past it, once the player of this game
    /// got into its range.
    /// </summary>
    private static void OnEscapeWallsUpdate() {
        if (EscapeWalls.Count == 0) {
            return;
        }

        foreach (var (fsm, wall) in EscapeWalls) {
            if (!wall.LocalPassed || fsm.ActiveStateName != EscapeWallWaits) {
                continue;
            }

            if (PlayerBehind(wall) is { } behind) {
                SayWaiting(fsm, wall, behind);
                continue;
            }

            Logger.Info($"[Escape walls] '{fsm.GameObjectName}' comes down: every player of the room is past it");
            fsm.Event(EscapeWallFall);
        }
    }

    /// <summary>
    /// A player of the room who is not past a wall, standing or lying, or null if every one is.
    /// </summary>
    private static GameObject? PlayerBehind(EscapeWall wall) {
        foreach (var player in PlayerTargetRegistry.GetPlayersInRoom()) {
            if (!IsPastEscapeWall(wall, player)) {
                return player;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a player is past a wall: in its range, or beyond the near side of its range on the way the run goes,
    /// which is the way from the wall to its range, along the one of the two axes that it mostly goes.
    /// </summary>
    private static bool IsPastEscapeWall(EscapeWall wall, GameObject player) {
        if (IsInZone(wall.Range, player)) {
            return true;
        }

        var range = wall.Range[0].bounds;
        for (var i = 1; i < wall.Range.Length; i++) {
            range.Encapsulate(wall.Range[i].bounds);
        }

        var way = range.center - wall.Wall.position;
        var at = player.transform.position;
        if (Mathf.Abs(way.x) >= Mathf.Abs(way.y)) {
            return way.x < 0f ? at.x <= range.max.x : at.x >= range.min.x;
        }

        return way.y < 0f ? at.y <= range.max.y : at.y >= range.min.y;
    }

    /// <summary>
    /// Says in the log whom a wall waits for, when that is another player than before.
    /// </summary>
    private static void SayWaiting(Fsm fsm, EscapeWall wall, GameObject behind) {
        if (wall.Waiting == behind) {
            return;
        }

        wall.Waiting = behind;
        Logger.Info($"[Escape walls] '{fsm.GameObjectName}' waits for {DescribePlayer(behind)} to get past it");
    }

    /// <summary>
    /// A wall of an escape: the wall, its range, whether the player of this game got into the range, and whom it
    /// waits for.
    /// </summary>
    /// <param name="wall">The wall.</param>
    /// <param name="range">The colliders of its range.</param>
    private sealed class EscapeWall(Transform wall, Collider2D[] range) {
        /// <summary>
        /// The wall.
        /// </summary>
        public Transform Wall { get; } = wall;

        /// <summary>
        /// The colliders of its range.
        /// </summary>
        public Collider2D[] Range { get; } = range;

        /// <summary>
        /// Whether the player of this game got into its range.
        /// </summary>
        public bool LocalPassed { get; set; }

        /// <summary>
        /// The player it waits for, as last said in the log.
        /// </summary>
        public GameObject? Waiting { get; set; }
    }
}
