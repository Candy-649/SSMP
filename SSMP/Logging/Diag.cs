using System.Diagnostics;
using UnityEngine;

namespace SSMP.Logging;

internal static class Diag {
    internal const double SlowHookMs = 3;

    private static readonly double TickMs = 1000.0 / Stopwatch.Frequency;

    internal static void Log(string message) {
        Logger.Info($"[Diag] f{Time.frameCount} t{Time.unscaledTime:F3} ts{Time.timeScale:F2} {message}");
    }

    internal static long Start() => Stopwatch.GetTimestamp();

    internal static double Ms(long start) => (Stopwatch.GetTimestamp() - start) * TickMs;

    internal static string HeroClip() {
        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.TryGetComponent<tk2dSpriteAnimator>(out var animator)) return "-";
        return animator.CurrentClip?.name ?? "-";
    }
}
