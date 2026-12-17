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
/// there. Each game now has a wall come down only once every player of the room has been in its range: its own player
/// by the wall's own check (Trigger2dEvent), the others by their body; the place to come back to is kept as it comes
/// down (USER 12-17 "其实可以改成两个人一起过了才塌，这样体验感会更好", then "做" of each game looking by itself whether
/// every player has been in the range, the place kept as it comes down).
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

                EscapeWalls[machine.Fsm] = new EscapeWall(range.GetComponents<Collider2D>());
                Logger.Info($"[Escape walls] '{machine.name}' comes down once every player of the room got past it");
            }
        }
    }

    /// <summary>
    /// Hook for the check of a state machine that hears a player get into a range: the check of a wall that hears the
    /// player of this game get past it has the wall come down only if every other player of the room has as well, and
    /// notes it otherwise. A wall's check hears its range, another object, which calls this one directly; the state
    /// machine's own touches go through DoTriggerEnter2D, which calls it only for a check of its own object.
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

        if (OthersBehind(wall) is { } behind) {
            Logger.Info($"[Escape walls] '{self.Fsm.GameObjectName}' waits for {DescribePlayer(behind)} to get past it");
            return;
        }

        orig(self, other);
    }

    /// <summary>
    /// Notes the other players of the room who got past a wall that waits, and has it come down as the last of them
    /// does after the player of this game.
    /// </summary>
    private static void OnEscapeWallsUpdate() {
        if (EscapeWalls.Count == 0) {
            return;
        }

        foreach (var (fsm, wall) in EscapeWalls) {
            if (fsm.ActiveStateName != EscapeWallWaits) {
                continue;
            }

            foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
                if (player != null && !IsLocalHero(player) && !wall.Passed.Contains(player) &&
                    IsInZone(wall.Range, player)) {
                    wall.Passed.Add(player);
                    Logger.Info($"[Escape walls] '{fsm.GameObjectName}': {DescribePlayer(player)} got past it");
                }
            }

            if (wall.LocalPassed && OthersBehind(wall) == null) {
                Logger.Info($"[Escape walls] '{fsm.GameObjectName}' comes down: every player of the room got past it");
                fsm.Event(EscapeWallFall);
            }
        }
    }

    /// <summary>
    /// A player of the room other than the player of this game who has not got past a wall yet, or null.
    /// </summary>
    private static GameObject? OthersBehind(EscapeWall wall) {
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player != null && !IsLocalHero(player) && !wall.Passed.Contains(player)) {
                return player;
            }
        }

        return null;
    }

    /// <summary>
    /// A wall of an escape: its range, and who got past it.
    /// </summary>
    /// <param name="range">The colliders of its range.</param>
    private sealed class EscapeWall(Collider2D[] range) {
        /// <summary>
        /// The colliders of its range.
        /// </summary>
        public Collider2D[] Range { get; } = range;

        /// <summary>
        /// Whether the player of this game got past it.
        /// </summary>
        public bool LocalPassed { get; set; }

        /// <summary>
        /// The other players who got past it.
        /// </summary>
        public HashSet<GameObject> Passed { get; } = [];
    }
}
