namespace SSMP.Game.Settings;

internal enum SpeedrunTarget {
    FiveHours,
    TwentyFourHours,
    Custom
}

internal static class SpeedrunGoal {
    internal const int FiveHours = 5 * 60;
    internal const int TwentyFourHours = 24 * 60;
    internal const int MaxCustomMinutes = 999 * 60 + 59;

    internal static int ClampCustomMinutes(int minutes) => System.Math.Clamp(minutes, 1, MaxCustomMinutes);

    internal static int ResolveMinutes(SpeedrunTarget target, int customMinutes) => target switch {
        SpeedrunTarget.TwentyFourHours => TwentyFourHours,
        SpeedrunTarget.Custom => ClampCustomMinutes(customMinutes),
        _ => FiveHours
    };
}
