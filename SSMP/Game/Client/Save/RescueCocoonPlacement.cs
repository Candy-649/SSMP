using System;
using UnityEngine;

namespace SSMP.Game.Client.Save;

internal static class RescueCocoonPlacement {
    internal static Vector2 Select(Vector2 downed, Vector2 standUp, Vector2? candidate, float halfWidth,
        float halfHeight, Func<Vector2, Vector2, bool> isShutOffByArena) {
        if (candidate is not { } marker || halfWidth is not (> 0f and < float.PositiveInfinity) ||
            halfHeight is not (> 0f and < float.PositiveInfinity)) {
            return standUp;
        }

        var onScreen = MathF.Abs(marker.x - downed.x) <= halfWidth && MathF.Abs(marker.y - downed.y) <= halfHeight;
        return onScreen && !isShutOffByArena(standUp, marker) ? marker : standUp;
    }
}
