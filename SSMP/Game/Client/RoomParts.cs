using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

/// <summary>
/// The parts of a kind that the loaded rooms have, looked for from the top of each room down, in the order that they
/// stand in. The engine's own search (Object.FindObjectsByType) goes through all that is in memory, forty thousand
/// scripts with those of the pools, for each kind that it is asked for: 10 ms, where the few thousand of a room take 1.
/// The game of a player into whose room another came stood still for 0.2 s each time, to tell them how the room stands,
/// and every change of rooms took as much longer (both logs of 12-27).
///
/// What is kept across rooms is in none of them: the character of the local player and all that the pools hold and
/// lend, as thrown things. It has a scene of its own, which is looked through only where it is asked for.
/// </summary>
internal static class RoomParts {
    /// <summary>
    /// The parts of a kind, those of what is switched off too.
    /// </summary>
    /// <param name="room">The scene to look through, as that of a creature, or null for all rooms that are loaded.</param>
    public static List<T> All<T>(Scene? room = null) where T : Component => Find<T>(room, true);

    /// <summary>
    /// The parts of a kind on what is switched on.
    /// </summary>
    /// <param name="room">The scene to look through, as that of a creature, or null for all rooms that are loaded.</param>
    public static List<T> Active<T>(Scene? room = null) where T : Component => Find<T>(room, false);

    private static List<T> Find<T>(Scene? room, bool offToo) where T : Component {
        var found = new List<T>();
        var under = new List<T>();
        IEnumerable<Scene> rooms = room is { } one
            ? [one]
            : Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt);
        foreach (var top in rooms.Where(each => each.isLoaded).SelectMany(each => each.GetRootGameObjects())) {
            // Of one that is itself off, Unity takes what is under it for on
            if (offToo || top.activeSelf) {
                top.GetComponentsInChildren(offToo, under);
                found.AddRange(under);
            }
        }

        return found;
    }
}
