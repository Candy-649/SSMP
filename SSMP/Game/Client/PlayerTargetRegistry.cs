using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Tracks remote player objects that can be targeted by host-side enemy FSMs.
/// </summary>
internal static class PlayerTargetRegistry {
    private static readonly HashSet<GameObject> RemotePlayerObjects = [];

    /// <summary>
    /// The players who are lying in a cocoon rather than standing.
    ///
    /// Kept by object, because a death this mod holds never reloads the room and the hero object goes on existing
    /// the whole time a player lies there - which is why nothing used to take them off the list below, and why the
    /// enemies in the room went on attacking the spot where they fell.
    /// </summary>
    private static readonly HashSet<GameObject> DownedPlayers = [];

    /// <summary>
    /// What <see cref="GetTrackedPlayers"/> gives, filled anew by each call.
    /// </summary>
    private static readonly List<GameObject> TrackedPlayersCache = [];

    /// <summary>
    /// What <see cref="GetOtherPlayers"/> gives, filled anew by each call.
    /// </summary>
    private static readonly List<GameObject> OtherPlayersCache = [];

    /// <summary>
    /// The colliders of each player's body, kept per player object to avoid dynamic allocations (see
    /// <see cref="GetPlayerColliders"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, Collider2D[]> PlayerCollidersCache = new();

    /// <summary>
    /// Registers a spawned remote player root object for targeting.
    /// </summary>
    /// <param name="playerObject">The remote player root object.</param>
    public static void RegisterRemotePlayer(GameObject playerObject) {
        RemotePlayerObjects.Add(playerObject);
    }

    /// <summary>
    /// Removes a remote player root object from targeting.
    /// </summary>
    /// <param name="playerObject">The remote player root object to remove.</param>
    public static void UnregisterRemotePlayer(GameObject? playerObject) {
        if (playerObject == null) {
            return;
        }

        RemotePlayerObjects.Remove(playerObject);
        PlayerCollidersCache.Remove(playerObject);
    }

    /// <summary>
    /// Clears all tracked remote players.
    /// </summary>
    public static void ClearRemotePlayers() {
        RemotePlayerObjects.Clear();
        PlayerCollidersCache.Clear();
    }

    /// <summary>
    /// Whether another player is in the room, on their feet or lying down.
    /// </summary>
    public static bool IsAnyoneElseHere {
        get {
            foreach (var player in RemotePlayerObjects) {
                if (player != null) {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The colliders of a player's body, by which they stand in a range: those of the hero object itself for this
    /// game's player, and the box of the body of another, where they were last heard to be (see
    /// <see cref="FigureBody"/>). The game's ranges see the player by the player's layer, which only the body of the
    /// hero is on; its attacks, its hurt box and its pusher are on layers that the ranges do not see. With every
    /// collider under the hero counted, the tip of a slash counted as the player standing there: a vine that is cut
    /// from one side only called off the strikes of a player who stood against it on the side it is cut from, as the
    /// slash reached into the room behind it, where a strike counts as one from behind (USER 10-30,
    /// "我朋友打了那个门两三下，那个门都是不可打的状态"), and a creature took a player who swung near it for one standing in its
    /// reach.
    /// </summary>
    public static Collider2D[] GetPlayerColliders(GameObject player) {
        if (!PlayerCollidersCache.TryGetValue(player, out var colliders)) {
            colliders = FigureBody.Of(player) is { } body ? [body.Box] : player.GetComponents<Collider2D>();
            PlayerCollidersCache[player] = colliders;
        }

        return colliders;
    }

    /// <summary>
    /// Where a player stands, for whatever asks who is in a place: this game's player where their hero is, and another
    /// where they were last heard to be, not where their figure is guessed to have gone on to while nothing is heard
    /// (USER 12-06 "很简单猜测的位置不能触发机关就可以", 12-22 "改吧").
    /// </summary>
    /// <param name="player">The hero or the figure of a player, or what holds the figure.</param>
    public static Vector2 GetPlayerPlace(GameObject player) {
        return FigureBody.Of(player) is { } body ? body.HeardAt : player.transform.position;
    }

    /// <summary>
    /// Walks up the transform hierarchy to find the tracked player root object.
    /// </summary>
    /// <param name="gameObject">The object to inspect.</param>
    /// <returns>The tracked player root if found; otherwise null.</returns>
    public static GameObject? GetTrackedPlayerRoot(GameObject? gameObject) {
        var heroObject = HeroController.instance == null ? null : HeroController.instance.gameObject;

        while (gameObject != null) {
            if (gameObject == heroObject || RemotePlayerObjects.Contains(gameObject)) {
                return gameObject;
            }

            var parent = gameObject.transform.parent;
            gameObject = parent == null ? null : parent.gameObject;
        }

        return null;
    }

    /// <summary>
    /// Gets the nearest tracked player to the given requester object.
    /// </summary>
    /// <param name="requester">The object requesting a target.</param>
    /// <returns>The nearest tracked player if one exists; otherwise null.</returns>
    public static GameObject? GetNearestPlayer(GameObject? requester) {
        var requesterPosition = requester == null
            ? Vector3.zero
            : requester.transform.position;

        return GetNearestPlayer(requesterPosition, GetTrackedPlayers());
    }

    /// <summary>
    /// Gets the nearest player of a set of candidate objects, by how far they are across and up.
    /// </summary>
    /// <param name="requesterPosition">The position to measure from.</param>
    /// <param name="candidates">The candidate objects to evaluate.</param>
    /// <returns>The nearest tracked player if one exists; otherwise null.</returns>
    public static GameObject? GetNearestPlayer(Vector2 requesterPosition, List<GameObject> candidates) {
        GameObject? nearestPlayer = null;
        var nearestDistanceSqr = float.MaxValue;

        foreach (var playerObject in candidates) {
            if (playerObject == null || !playerObject.activeInHierarchy) {
                continue;
            }

            var distanceSqr = ((Vector2) playerObject.transform.position - requesterPosition).sqrMagnitude;
            if (distanceSqr < nearestDistanceSqr) {
                nearestPlayer = playerObject;
                nearestDistanceSqr = distanceSqr;
            }
        }

        return nearestPlayer;
    }

    /// <summary>
    /// The players of the room, standing or lying in a cocoon: the local hero and the figure of every other player in
    /// the room. What closes behind the players once they got past it waits for one who lies behind it as well, whom
    /// the others can still go back for (see GamePatcher.EscapeWalls).
    /// </summary>
    public static IEnumerable<GameObject> GetPlayersInRoom() {
        if (HeroController.SilentInstance is { } hero) {
            yield return hero.gameObject;
        }

        foreach (var playerObject in RemotePlayerObjects) {
            if (playerObject != null && playerObject.activeInHierarchy) {
                yield return playerObject;
            }
        }
    }

    /// <summary>
    /// Gets a list of all currently tracked active player root objects.
    /// </summary>
    /// <returns>A pre-allocated list containing the local hero root and active registered remote player roots.</returns>
    public static List<GameObject> GetTrackedPlayers() {
        TrackedPlayersCache.Clear();

        // Nobody stands anywhere while the local player is between two rooms. Until they are put at the door of the
        // room they walk into, their own figure is still where they left the last room, and so is the partner's
        // figure, which only goes once the room has changed: both stand in the coordinates of the room next door. The
        // room being walked into already runs by then, and what in it asked who stood where was answered from the
        // other room. A boss that lies in wait under the roof of its room heard that a player stood right beside it,
        // from the door of the room next door, and woke while both players were still at the far end of its room.
        // It heard it in the very step that hides it under the roof, and the game does nothing more of a step once
        // something in it has sent the creature on (FsmState.ActivateActions), so the boss never took off what it
        // wears while it sleeps, and fought in it in the games of both players.
        if (IsLocalPlayerBetweenRooms()) {
            return TrackedPlayersCache;
        }

        if (HeroController.instance != null && !IsPlayerDown(HeroController.instance.gameObject)) {
            TrackedPlayersCache.Add(HeroController.instance.gameObject);
        }

        TrackedPlayersCache.AddRange(GetOtherPlayers());
        return TrackedPlayersCache;
    }

    /// <summary>
    /// The players of <see cref="GetTrackedPlayers"/> but this game's.
    /// </summary>
    /// <returns>The players, in a list that is filled again next time.</returns>
    public static List<GameObject> GetOtherPlayers() {
        OtherPlayersCache.Clear();
        if (IsLocalPlayerBetweenRooms()) {
            return OtherPlayersCache;
        }

        foreach (var playerObject in RemotePlayerObjects) {
            if (playerObject != null && playerObject.activeInHierarchy && !IsPlayerDown(playerObject)) {
                OtherPlayersCache.Add(playerObject);
            }
        }

        return OtherPlayersCache;
    }

    /// <summary>
    /// Whether the local player has gone out of one room and not yet been put at the door of the next. The game says so
    /// from the moment the player walks out through a door (HeroController.LeaveScene) until the next room is ready,
    /// and it puts the player at the door they come in by in the same frame as it says the next thing
    /// (HeroController.EnterScene), so nothing in between ever sees the player at the door with this still said.
    /// </summary>
    private static bool IsLocalPlayerBetweenRooms() {
        var hero = HeroController.instance;
        return hero != null && hero.transitionState == GlobalEnums.HeroTransitionState.EXITING_SCENE;
    }

    /// <summary>
    /// Says whether a player is lying in a cocoon, so that nothing goes after them while they are down.
    /// </summary>
    /// <param name="player">The player object.</param>
    /// <param name="down">Whether they are down.</param>
    public static void SetPlayerDown(GameObject? player, bool down) {
        if (player == null) {
            return;
        }

        if (down) {
            DownedPlayers.Add(player);
        } else {
            DownedPlayers.Remove(player);
        }
    }

    /// <summary>
    /// Whether a player is lying in a cocoon rather than standing.
    /// </summary>
    /// <param name="player">The player object.</param>
    /// <returns><see langword="true"/> when they are down; otherwise <see langword="false"/>.</returns>
    public static bool IsPlayerDown(GameObject player) {
        return DownedPlayers.Count > 0 && DownedPlayers.Contains(player);
    }

    /// <summary>
    /// Whether nothing is to go after a player now: this game's player while they lie down (see
    /// <see cref="SetPlayerDown"/>), another while their body is off the list, which it is taken off as they lie down,
    /// in a cocoon or knocked out, or are in a film of the game (CoopSave.LetGoOfLyingBody,
    /// BossRoomCoop.KeepOffTargets).
    /// </summary>
    /// <param name="player">The player object.</param>
    public static bool IsKeptOff(GameObject player) {
        var hero = HeroController.SilentInstance;
        return hero != null && player == hero.gameObject
            ? IsPlayerDown(player)
            : !RemotePlayerObjects.Contains(player);
    }

    /// <summary>
    /// Determines whether the supplied object represents a vanilla hero, local player, remote tracked player,
    /// or another player-like target that should be eligible for retargeting.
    /// </summary>
    public static bool IsHeroLikeObject(GameObject? obj) {
        if (obj == null) {
            return false;
        }

        return obj.name == "Hero_Hornet(Clone)" ||
               obj.name == "Hero_Hornet" ||
               obj.name == "Player Prefab" ||
               obj.CompareTag("Player") ||
               obj.GetComponent<HeroController>() != null ||
               GetTrackedPlayerRoot(obj) != null;
    }
}
