namespace SSMP.Ui;

internal readonly record struct SpeedrunTime(long Elapsed, long FiveHourRemaining, long DayRemaining) {
    internal const int FiveHourWarningSeconds = 15 * 60;

    internal static bool TryRead(float seconds, out SpeedrunTime time) {
        time = default;
        if (!(seconds >= 0f && seconds < long.MaxValue)) return false;

        time = new SpeedrunTime(
            (long) seconds,
            Remaining(5 * 3600, seconds),
            Remaining(24 * 3600, seconds)
        );
        return true;
    }

    private static long Remaining(int limit, double seconds) {
        var remaining = limit - seconds;
        return (long) (System.Math.Sign(remaining) * System.Math.Ceiling(System.Math.Abs(remaining)));
    }

    internal static string Format(long seconds) {
        var duration = System.Math.Abs(seconds);
        return $"{(seconds < 0 ? "+" : "")}{duration / 3600:00}:{duration / 60 % 60:00}:{duration % 60:00}";
    }
}
