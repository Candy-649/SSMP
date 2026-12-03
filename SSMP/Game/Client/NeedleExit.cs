using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

internal static class NeedleExit {
    internal static bool TryFind(Scene scene, string destination, Vector2 heroPosition, out Vector2 target) {
        target = default;
        if (TransitionPoint.IsTransitionBlocked) return false;

        var closest = float.PositiveInfinity;
        foreach (var exit in TransitionPoint.TransitionPoints) {
            if (exit == null || exit.targetScene != destination || exit.gameObject.scene != scene ||
                !exit.isActiveAndEnabled || exit.isInactive || string.IsNullOrEmpty(exit.entryPoint) ||
                (exit.isADoor && (exit.IsDisabled || exit.IsBlocked)) ||
                !exit.TryGetComponent<Collider2D>(out var collider) || !collider.isActiveAndEnabled) {
                continue;
            }

            Vector2 position = collider.bounds.center;
            var distance = (position - heroPosition).sqrMagnitude;
            if (distance < closest) {
                closest = distance;
                target = position;
            }
        }
        return closest < float.PositiveInfinity;
    }
}
