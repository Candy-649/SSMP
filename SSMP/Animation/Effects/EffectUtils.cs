using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

internal static class EffectUtils {
    /// <summary>
    /// Removes the AutoRecycleSelf component from a specified GameObject, ensuring that any active timers and
    /// subscriptions are stopped before removal.
    /// </summary>
    /// <param name="obj">The GameObject from which to remove the AutoRecycleSelf from.</param>
    public static void SafelyRemoveAutoRecycle(GameObject obj) {
        var recycler = obj.GetComponent<AutoRecycleSelf>();
        if (recycler != null) {
            // Stop listeners before destroying
            AutoRecycleSelf.activeRecyclers.Remove(recycler);
            recycler.recycleTimerRunning = false;
            recycler.subbed = false;

            Object.Destroy(recycler);
        }
    }

    /// <summary>
    /// Makes a copy of a thing from the pool for the character of another player, at a place and dressed as them, quiet
    /// before anything on it starts: without what shakes the camera or the local player's controller - which a
    /// component switched off still does when a state machine calls it, so it is taken out - without what turns it the
    /// way the local hero faces, and without the parts named, such as what a thing draws over the whole screen of the
    /// player whose it is. It goes after a while.
    /// </summary>
    /// <param name="prefab">The thing from the pool.</param>
    /// <param name="position">Where it goes.</param>
    /// <param name="character">The character of the player whose it is.</param>
    /// <param name="keptFor">How long it is kept, in seconds.</param>
    /// <param name="leftOut">The names of the parts of it left out.</param>
    /// <returns>The copy, switched on.</returns>
    public static GameObject SpawnQuietCopy(
        GameObject prefab,
        Vector3 position,
        GameObject character,
        float keptFor,
        params string[] leftOut
    ) {
        var holder = new GameObject("Quiet Copy Holder");
        holder.SetActive(false);
        var copy = HeroCopies.Make(prefab, holder.transform, character);

        foreach (var vibration in copy.GetComponentsInChildren<VibrationPlayer>(true)) {
            Object.DestroyImmediate(vibration);
        }

        foreach (var facing in copy.GetComponentsInChildren<MatchHeroFacing>(true)) {
            Object.DestroyImmediate(facing);
        }

        foreach (var shaker in copy.GetComponentsInChildren<CameraControlAnimationEvents>(true)) {
            shaker.enabled = false;
        }

        foreach (var shaker in copy.GetComponentsInChildren<CameraShakeOnEnable>(true)) {
            shaker.enabled = false;
        }

        foreach (var part in copy.GetComponentsInChildren<Transform>(true)) {
            if (part != null && System.Array.IndexOf(leftOut, part.name) >= 0) {
                Object.DestroyImmediate(part.gameObject);
            }
        }

        copy.transform.SetParent(null, false);
        copy.transform.position = position;
        Object.Destroy(holder);
        copy.SetActive(true);
        SafelyRemoveAutoRecycle(copy);
        copy.DestroyAfterTime(keptFor);
        return copy;
    }

    /// <summary>
    /// Instantiates an object from the global pool at the specified location
    /// </summary>
    /// <param name="spawner">The spawner responsible for providing the global pool object.</param>
    /// <param name="spawnLocation">The location where the object will be spawned.</param>
    /// <param name="destroyAfterDelay">The duration, in seconds, after which the spawned object will be destroyed.</param>
    /// <param name="keepParent">Whether to keep the parent or unparent the new object</param>
    /// <returns>A newly spawned GameObject from the global pool.</returns>
    public static GameObject? SpawnGlobalPoolObject(SpawnObjectFromGlobalPool? spawner, Transform spawnLocation, float destroyAfterDelay, bool keepParent = false) {
        if (spawner == null) {
            Logger.Warn("Unable to find global pool object");
            return null;
        }

        return SpawnGlobalPoolObject(spawner.gameObject.Value, spawnLocation, destroyAfterDelay, keepParent);
    }

    /// <inheritdoc cref="SpawnGlobalPoolObject(SpawnObjectFromGlobalPool?, Transform, float, bool)" path="/summary" />
    /// <param name="globalObj">The GameObject to spawn</param>
    /// <param name="spawnLocation">The location where the object will be spawned.</param>
    /// <param name="destroyAfterDelay">The duration, in seconds, after which the spawned object will be destroyed.</param>
    /// <param name="keepParent">Whether to keep the parent or unparent the new object</param>
    /// <param name="character">The character of the player whose it is, for one spawned at a part of the room; else
    /// it is the one that the spawn location belongs to (see <see cref="HeroCopies"/>).</param>
    /// <returns>A newly spawned GameObject from the global pool.</returns>
    public static GameObject? SpawnGlobalPoolObject(
        GameObject? globalObj,
        Transform spawnLocation,
        float destroyAfterDelay,
        bool keepParent = false,
        GameObject? character = null
    ) {
        if (globalObj == null) {
            Logger.Warn("Unable to find global pool object");
            return null;
        }

        // Regardless of if the parent is kept, the object needs to be moved outside
        // of the HideAndDontSave flag, which can be done by moving to the other object's scene.
        var newObj = HeroCopies.Make(globalObj, spawnLocation, character);
        if (newObj == null) {
            Logger.Warn($"Unable to spawn global pool object {globalObj.name}");
            return null;
        }

        // Now it can be orphaned if needed.
        if (!keepParent) {
            newObj.transform.SetParent(null);
            newObj.transform.position = spawnLocation.position;
        } else {
            newObj.transform.localPosition = Vector3.zero;
        }

        newObj.SetActive(true);

        SafelyRemoveAutoRecycle(newObj);

        if (destroyAfterDelay > 0) {
            newObj.DestroyAfterTime(destroyAfterDelay);
        }

        return newObj;
    }
}
