using SSMP.Ui;

namespace ProtocolCheck;

internal static class SpeedrunTimeCheck {
    public static void Run() {
        Check(0, 0, 18000, 86400);
        Check(17099.5f, 17099, 901, 69301);
        Check(17100, 17100, SpeedrunTime.FiveHourWarningSeconds, 69300);
        Check(17999.75f, 17999, 1, 68401);
        Check(18000, 18000, 0, 68400);
        Check(18000.25f, 18000, -1, 68400);
        Check(86399.75f, 86399, -68400, 1);
        Check(86400, 86400, -68400, 0);
        Check(86400.25f, 86400, -68401, -1);
        foreach (var invalid in new[] { -1f, float.NaN, float.PositiveInfinity, float.MaxValue }) {
            if (SpeedrunTime.TryRead(invalid, out _)) throw new InvalidOperationException($"Accepted time {invalid}.");
        }
        if (SpeedrunTime.Format(86400) != "24:00:00" || SpeedrunTime.Format(-1) != "+00:00:01" ||
            SpeedrunTime.Format(18001) != "05:00:01") {
            throw new InvalidOperationException("Unexpected speedrun time format.");
        }
        Console.WriteLine("Speedrun time and countdown boundaries passed.");
    }

    private static void Check(float seconds, long elapsed, long fiveHourRemaining, long dayRemaining) {
        var expected = new SpeedrunTime(elapsed, fiveHourRemaining, dayRemaining);
        if (!SpeedrunTime.TryRead(seconds, out var time) || time != expected) {
            throw new InvalidOperationException($"For {seconds}s expected {expected}, got {time}.");
        }
    }
}
