using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

/// <summary>
/// Paths of objects in the loaded scenes, which find the same object in the games of all players. An object with the
/// same name as earlier siblings gets their number, like "Battle Gate [1]", so that paths stay unique.
/// </summary>
internal static class ScenePath {
    /// <summary>
    /// Gets the path of an object in its scene, or from one that it is under, which is left out.
    /// </summary>
    public static string Get(Transform transform, Transform? above = null) {
        var names = new List<string>();
        for (var current = transform; current != null && current != above; current = current.parent) {
            names.Add(GetIndexedName(current));
        }

        names.Reverse();
        return string.Join("/", names);
    }

    /// <summary>
    /// Gets the path of an object from one that it is under, as <see cref="Transform.Find(string)"/> takes it, with no
    /// numbers of siblings: empty for that object itself.
    /// </summary>
    public static string GetUnder(Transform root, Transform part) {
        var names = new List<string>();
        for (var current = part; current != null && current != root; current = current.parent) {
            names.Add(current.name);
        }

        names.Reverse();
        return string.Join("/", names);
    }

    /// <summary>
    /// Finds the object with the given path in the loaded scenes, including inactive objects.
    /// </summary>
    /// <param name="path">The path of the object in its scene.</param>
    /// <param name="sceneName">The name of the scene to look in, or null to look in all loaded scenes.</param>
    /// <returns>The object, or null if no loaded scene has it.</returns>
    public static GameObject? Find(string path, string? sceneName = null) {
        var segments = path.Split('/');

        for (var sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++) {
            var scene = SceneManager.GetSceneAt(sceneIndex);
            if (!scene.isLoaded || sceneName != null && scene.name != sceneName) {
                continue;
            }

            ParseSegment(segments[0], out var rootName, out var rootIndex);
            Transform? current = null;
            foreach (var root in scene.GetRootGameObjects()) {
                if (root.name == rootName && rootIndex-- == 0) {
                    current = root.transform;
                    break;
                }
            }

            for (var i = 1; current != null && i < segments.Length; i++) {
                ParseSegment(segments[i], out var childName, out var childIndex);

                Transform? next = null;
                for (var j = 0; j < current.childCount; j++) {
                    var child = current.GetChild(j);
                    if (child.name == childName && childIndex-- == 0) {
                        next = child;
                        break;
                    }
                }

                current = next;
            }

            if (current != null) {
                return current.gameObject;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds an object by the name that its path ends in, wherever it is in the loaded scenes now, including inactive
    /// objects: one that went under another object since its path was taken, which the path no longer finds. The first
    /// one so named is taken.
    /// </summary>
    /// <param name="path">The path that the object had in its scene.</param>
    /// <param name="sceneName">The name of the scene to look in, or null to look in all loaded scenes.</param>
    /// <returns>The object, or null if no loaded scene has one so named.</returns>
    public static GameObject? FindByName(string path, string? sceneName = null) {
        ParseSegment(path.Substring(path.LastIndexOf('/') + 1), out var name, out _);
        for (var sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++) {
            var scene = SceneManager.GetSceneAt(sceneIndex);
            if (!scene.isLoaded || sceneName != null && scene.name != sceneName) {
                continue;
            }

            foreach (var root in scene.GetRootGameObjects()) {
                foreach (var each in root.GetComponentsInChildren<Transform>(true)) {
                    if (each.name == name) {
                        return each.gameObject;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the name of an object, followed by the number of earlier siblings with the same name if there are any.
    /// </summary>
    internal static string GetIndexedName(Transform transform) {
        var index = 0;
        var parent = transform.parent;
        if (parent != null) {
            for (var i = 0; i < transform.GetSiblingIndex(); i++) {
                if (parent.GetChild(i).name == transform.name) {
                    index++;
                }
            }
        } else {
            foreach (var root in transform.gameObject.scene.GetRootGameObjects()) {
                if (root.transform == transform) {
                    break;
                }

                if (root.name == transform.name) {
                    index++;
                }
            }
        }

        return index == 0 ? transform.name : $"{transform.name} [{index}]";
    }

    /// <summary>
    /// Splits a path segment into the object name and the number of earlier siblings with that name.
    /// </summary>
    private static void ParseSegment(string segment, out string name, out int index) {
        name = segment;
        index = 0;

        if (!segment.EndsWith("]", StringComparison.Ordinal)) {
            return;
        }

        var open = segment.LastIndexOf(" [", StringComparison.Ordinal);
        if (open < 0 || !int.TryParse(segment.Substring(open + 2, segment.Length - open - 3), out var parsed)) {
            return;
        }

        name = segment.Substring(0, open);
        index = parsed;
    }
}
