using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Arenas that count as bosses (<see cref="ArenaCoop.BossArenaScenes"/>). Such an arena is a boss room in how it waits:
/// its fight only starts once every player stands in it, and until then it keeps a player who is in it, behind its
/// gates if it has any, and nothing of it can be hurt (USER 10-02 "按首领算", 12-22 "改吧", to its waiting like a boss room; it
/// had a wait of its own until then, which the player in it could walk out of). What starts the fight differs from
/// arena to arena: a boss that wakes when a player comes near or hits it, a trigger of the room, or something the player
/// strikes, which are events (see <see cref="ArenaStarts"/>) and are kept like those of a boss room
/// (<see cref="TryHoldEventStart"/>); or the arena's own trigger, which is code of the game's and no state machine, so
/// its battle is started again once every player is there (<see cref="HoldsBattle"/>). Where a talk comes before the
/// fight, what the talk leads into waits until every player got there (see SharedSteps).
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The events in boss arenas that start the fight. Arenas that only start from their own trigger have no row.
    /// </summary>
    private static readonly ArenaStart[] ArenaStarts = [
        // A boss that wakes when a player comes near it or hits it the first time it is met. When it is met again, the
        // arena's own trigger starts the fight
        new("tut_03", "Mossbone Mother", "Control", "Dormant", ["WAKE", "BLOCKED HIT", "COCOON KILL", "NOISE"]),
        // The trigger of the room that starts the show before the fight
        new("room_crowcourt_02", "Battle Start", "Battle Start", "Idle", ["ENTER"]),
        // The trigger of the room that wakes the boss
        new("song_04", "Wake Scene", "Control", "Idle", ["ENTER"]),
        // What the player strikes to call the boss
        new("dust_chef", "Kitchen Pipe Gong", "Gong Hit Reaction", "Wait For Hit", ["GONG HIT"]),
        // The trigger of the room that starts the talk before the fight
        new("bone_steel_servant", "Steel Servant Scene", "Control", "Idle", ["ENTER"]),
        // What lies in the middle of the arena, which a player reaches for, and its trigger once the fight was met
        new("bay_cave_11", "Inspect Region", "Control", "Unencountered", ["INTERACT"]),
        new("bay_cave_11", "Inspect Region", "Control", "Encountered", ["REFIGHT"])
    ];

    /// <summary>
    /// How far, in units, a player may be outside the camera locks of a boss arena and still count as in it, since a
    /// player who stands on the floor can be a little lower than where a camera lock begins.
    /// </summary>
    private const float ArenaLockMargin = 1.5f;

    /// <summary>
    /// How far, in units, a gate of a boss arena may lie to the side of the arena's middle and still bound the arena.
    /// Gates further along belong to other ways through the room and would cut off part of the arena.
    /// </summary>
    private const float ArenaGateReach = 3f;

    /// <summary>
    /// The boss arenas of the current scene that were asked about, as rooms that wait for every player.
    /// </summary>
    private readonly Dictionary<BattleScene, BossRoom> _arenaRooms = new();

    /// <summary>
    /// The arenas, which know how far each battle is in this game.
    /// </summary>
    private readonly ArenaCoop _arenaCoop;

    /// <summary>
    /// The boss arena, as a room, whose fight an event in a state of an FSM starts, or null if it starts none, or one
    /// that started or was won already.
    /// </summary>
    private BossRoom? FindArenaStartedBy(Fsm fsm, string stateName, string eventName) {
        foreach (var start in ArenaStarts) {
            // Every event of every FSM comes here. The names of the FSM, the state and the event are looked at first,
            // as they cost nothing, while those of the object and its scene are a new string each time
            if (!start.MayBe(fsm.Name, stateName, eventName) || fsm.GameObject is not { } owner ||
                !start.Is(owner.scene.name, owner.name) || FindBossArena(owner) is not { } arena ||
                _arenaCoop.HasStarted(arena) || ArenaCoop.IsCompleted(arena)) {
                continue;
            }

            var room = GetArenaRoom(arena);
            return room.Started ? null : room;
        }

        return null;
    }

    /// <summary>
    /// Holds back the battle of a boss arena that the local player's way into its own trigger starts, while not every
    /// player is in the arena. It is started again once they are (see <see cref="ReleaseHeldBattle"/>).
    /// </summary>
    /// <param name="arena">The arena, whose battle has not started yet and was not won.</param>
    /// <returns>Whether the battle is held back.</returns>
    public bool HoldsBattle(BattleScene arena) {
        var room = GetArenaRoom(arena);
        if (room.Started || AreAllInRoom(room.ArenaShape!)) {
            return false;
        }

        if (!room.BattleHeld) {
            room.BattleHeld = true;
            Logger.Info($"Holding back the start of boss arena '{GetRoomPath(room)}' until every player is in the arena");
            BeginRoomWait(room, room.ArenaShape, null, null, false);
        }

        return true;
    }

    /// <summary>
    /// Starts the battle of a boss arena that was held back at its own trigger, once every player is in the arena. One
    /// that started meanwhile, as another player's game told, waits no more.
    /// </summary>
    private void ReleaseHeldBattle(BossRoom room) {
        if (!room.BattleHeld) {
            return;
        }

        var arena = room.Arena!;
        var isOver = _arenaCoop.HasStarted(arena) || ArenaCoop.IsCompleted(arena) || IsOverForSceneHost(room);
        if (!isOver && !AreAllInRoom(room.ArenaShape!)) {
            return;
        }

        room.BattleHeld = false;
        room.Started = true;
        EndRoomWait(room, true);
        if (!isOver) {
            Logger.Info($"Every player is in boss arena '{GetRoomPath(room)}', starting it");
            arena.StartBattle();
        }
    }

    /// <summary>
    /// Whether a room is a boss arena that is not fought here, as the scene host's game, which this one follows, won it
    /// already or has no battle in it: what would start it goes unheard, as its own trigger does (see
    /// ArenaCoop.OnStartBattle). Kept until every player is there, it shut the one who had not won it in to wait for a
    /// fight that never came, and heard then, the way into one of them shut its gates, which only the end of the fight
    /// opens (review of dcaf9297).
    /// </summary>
    private bool IsOverForSceneHost(BossRoom? room) {
        return room?.Arena is { } arena && _arenaCoop.IsOverForSceneHost(arena);
    }

    /// <summary>
    /// Whether a point lies in a boss arena.
    /// </summary>
    public bool IsInArena(BattleScene arena, Vector2 point) {
        return GetArenaRoom(arena).ArenaShape!.Contains(point);
    }

    /// <summary>
    /// Finds the boss arena of the scene that an object is in: the one that isn't won, preferring the one the object is
    /// part of.
    /// </summary>
    private static BattleScene? FindBossArena(GameObject gameObject) {
        var parentArena = gameObject.GetComponentInParent<BattleScene>(true);
        if (parentArena != null) {
            return parentArena;
        }

        // The starts above all lie inside their arena where a scene has more than one
        return Object.FindObjectsByType<BattleScene>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(arena => arena.gameObject.scene == gameObject.scene && !ArenaCoop.IsCompleted(arena));
    }

    /// <summary>
    /// Gets a boss arena as a room that waits for every player, with its gates and the part of the scene that it takes.
    /// </summary>
    private BossRoom GetArenaRoom(BattleScene arena) {
        if (_arenaRooms.TryGetValue(arena, out var room)) {
            return room;
        }

        room = new BossRoom(arena.transform) {
            Arena = arena,
            ArenaShape = GetArenaShape(arena)
        };
        if (arena.gates != null) {
            foreach (Transform gate in arena.gates.transform) {
                if (gate.TryGetComponent<PlayMakerFSM>(out var fsm)) {
                    room.Gates.Add(fsm.Fsm);
                }
            }
        }

        // One of them has gates that its battle does not know of, which only the show before the fight shuts
        room.Gates.AddRange(
            arena.GetComponentsInChildren<PlayMakerFSM>(true).Select(machine => machine.Fsm)
                .Where(fsm => ShutsAndOpens(fsm) && !room.Gates.Contains(fsm))
        );

        _arenaRooms[arena] = room;
        var shape = room.ArenaShape;
        Logger.Info(
            $"Boss arena '{GetRoomPath(room)}' is around ({shape.Anchor.x:0.0}, {shape.Anchor.y:0.0}): " +
            $"{shape.LockAreas.Count} camera locks, gates at " +
            (shape.Limits.Count == 0
                ? "none"
                : string.Join(", ", shape.Limits.Select(limit =>
                    $"{(limit.IsVertical ? "x" : "y")} {(limit.IsBelow ? "<" : ">")} {limit.Value:0.0}"
                )))
        );
        return room;
    }

    /// <summary>
    /// Gets the part of the scene that a boss arena takes: within the arena's camera locks around its middle, on the
    /// inner side of each of its gates. The arena's own trigger always counts. Triggers of what starts the fight don't:
    /// some of them reach far past the arena's door, and some cover only a small part of the arena.
    /// </summary>
    private static RoomShape GetArenaShape(BattleScene arena) {
        var middle = GetArenaMiddle(arena);
        var shape = RoomShape.Around(
            middle,
            arena.camLocks != null ? arena.camLocks.GetComponentsInChildren<Collider2D>(true) : [],
            arena.gates != null
                ? arena.gates.GetComponentsInChildren<Collider2D>(true).Where(gate => !gate.isTrigger && IsBeside(gate))
                : [],
            ArenaLockMargin
        );
        shape.OwnAreas.AddRange(arena.GetComponents<Collider2D>());
        return shape;

        // A gate blocks along its thin side. One that lies too far to the side of the middle closes another way
        bool IsBeside(Collider2D gate) {
            if (GetWorldBounds(gate) is not { } bounds) {
                return false;
            }

            var isVertical = bounds.height >= bounds.width;
            var along = isVertical ? middle.y : middle.x;
            return along >= (isVertical ? bounds.yMin : bounds.xMin) - ArenaGateReach &&
                   along <= (isVertical ? bounds.yMax : bounds.xMax) + ArenaGateReach;
        }
    }

    /// <summary>
    /// Gets the middle of a boss arena: the middle of its own trigger, switched on or not, or else of the trigger under it
    /// that starts its fight, or else where the arena is.
    /// </summary>
    private static Vector2 GetArenaMiddle(BattleScene arena) {
        if (GetMiddle(arena.GetComponents<Collider2D>()) is { } middle) {
            return middle;
        }

        var sceneName = arena.gameObject.scene.name;
        foreach (var child in arena.GetComponentsInChildren<Transform>(true)) {
            if (ArenaStarts.Any(start => start.Is(sceneName, child.name)) &&
                GetMiddle(child.GetComponents<Collider2D>()) is { } startMiddle) {
                return startMiddle;
            }
        }

        return arena.transform.position;
    }

    /// <summary>
    /// Gets the middle of the area that some colliders cover together, or null without colliders.
    /// </summary>
    private static Vector2? GetMiddle(Collider2D[] colliders) {
        Rect? area = null;
        foreach (var collider in colliders) {
            if (GetWorldBounds(collider) is not { } bounds) {
                continue;
            }

            area = area is { } known
                ? Rect.MinMaxRect(
                    Mathf.Min(known.xMin, bounds.xMin), Mathf.Min(known.yMin, bounds.yMin),
                    Mathf.Max(known.xMax, bounds.xMax), Mathf.Max(known.yMax, bounds.yMax)
                )
                : bounds;
        }

        return area?.center;
    }

    /// <summary>
    /// The events that start the fight of a boss arena from a state of an FSM.
    /// </summary>
    private sealed class ArenaStart(
        string sceneName,
        string objectName,
        string fsmName,
        string stateName,
        string[] eventNames
    ) {
        /// <summary>
        /// Whether an FSM, its state and an event could be this start, by their names alone.
        /// </summary>
        public bool MayBe(string fsm, string state, string eventName) {
            return stateName == state && fsmName == fsm && eventNames.Contains(eventName);
        }

        /// <summary>
        /// Whether this start is one of an object in a scene.
        /// </summary>
        public bool Is(string scene, string gameObject) {
            return objectName == gameObject && string.Equals(sceneName, scene, StringComparison.OrdinalIgnoreCase);
        }
    }
}
