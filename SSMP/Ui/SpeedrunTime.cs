namespace SSMP.Ui;

internal readonly record struct SpeedrunTime(long Elapsed, long Remaining) {
    internal const int WarningSeconds = 15 * 60;

    internal static bool TryRead(float seconds, int targetMinutes, out SpeedrunTime time) {
        time = default;
        if (!(seconds >= 0f && seconds < long.MaxValue)) return false;

        var remaining = targetMinutes * 60d - seconds;
        var rounded = (long) (System.Math.Sign(remaining) * System.Math.Ceiling(System.Math.Abs(remaining)));
        time = new SpeedrunTime((long) seconds, rounded);
        return true;
    }

    internal static string Format(long seconds) {
        var duration = System.Math.Abs(seconds);
        return $"{(seconds < 0 ? "+" : "")}{duration / 3600:00}:{duration / 60 % 60:00}:{duration % 60:00}";
    }

    internal static string FormatTarget(int minutes) =>
        minutes % 60 == 0 ? $"{minutes / 60}H" : $"{minutes / 60}H{minutes % 60:00}M";
}
