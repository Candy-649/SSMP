using SSMP.Game.Settings;
using SSMP.Ui;

namespace ProtocolCheck;

internal static class SpeedrunTimeCheck {
    public static void Run() {
        var fiveHours = SpeedrunGoal.ResolveMinutes(default, 130);
        var day = SpeedrunGoal.ResolveMinutes(SpeedrunTarget.TwentyFourHours, 130);
        var custom = SpeedrunGoal.ResolveMinutes(SpeedrunTarget.Custom, 130);
        if (fiveHours != 300 || day != 1440 || custom != 130 ||
            SpeedrunGoal.ResolveMinutes(SpeedrunTarget.Custom, int.MinValue) != 1 ||
            SpeedrunGoal.ResolveMinutes(SpeedrunTarget.Custom, int.MaxValue) != SpeedrunGoal.MaxCustomMinutes ||
            SpeedrunGoal.ResolveMinutes((SpeedrunTarget) 999, 130) != fiveHours) {
            throw new InvalidOperationException("Unexpected default, preset or custom speedrun limit.");
        }

        Check(0, fiveHours, 0, 18000);
        Check(17099.5f, fiveHours, 17099, 901);
        Check(17100, fiveHours, 17100, SpeedrunTime.WarningSeconds);
        Check(17999.75f, fiveHours, 17999, 1);
        Check(18000, fiveHours, 18000, 0);
        Check(18000.25f, fiveHours, 18000, -1);
        Check(86399.75f, day, 86399, 1);
        Check(86400, day, 86400, 0);
        Check(86400.25f, day, 86400, -1);
        Check(7799.75f, custom, 7799, 1);
        Check(7800, custom, 7800, 0);
        Check(7800.25f, custom, 7800, -1);
        foreach (var invalid in new[] { -1f, float.NaN, float.PositiveInfinity, float.MaxValue }) {
            if (SpeedrunTime.TryRead(invalid, fiveHours, out _)) {
                throw new InvalidOperationException($"Accepted time {invalid}.");
            }
        }
        if (SpeedrunTime.Format(86400) != "24:00:00" || SpeedrunTime.Format(-1) != "+00:00:01" ||
            SpeedrunTime.Format(18001) != "05:00:01" || SpeedrunTime.FormatTarget(day) != "24H" ||
            SpeedrunTime.FormatTarget(custom) != "2H10M") {
            throw new InvalidOperationException("Unexpected speedrun time format.");
        }
        Console.WriteLine("Default, preset and custom speedrun time boundaries passed.");
    }

    private static void Check(float seconds, int targetMinutes, long elapsed, long remaining) {
        var expected = new SpeedrunTime(elapsed, remaining);
        if (!SpeedrunTime.TryRead(seconds, targetMinutes, out var time) || time != expected) {
            throw new InvalidOperationException($"For {seconds}s expected {expected}, got {time}.");
        }
    }
}
