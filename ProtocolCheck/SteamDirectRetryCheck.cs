using SSMP.Networking.Transport.SteamRelay;

namespace ProtocolCheck;

internal static class SteamDirectRetryCheck {
    public static void Run() {
        CheckBackoff();
        CheckStableLinkResets();
        CheckDropLimit();
        CheckRelayDeferral();
        CheckRejection();
        CheckRelayComparison();

        Console.WriteLine("Steam direct retry passed: backoff and its cap, attempt and drop limits, stable-link reset, relay deferral, rejection and the relay RTT comparison.");
    }

    private static void CheckBackoff() {
        var retry = new SteamDirectRetry();
        Check(!retry.Due(0) && retry.WaitFrom(0) == null, "An attempt was due before direct play was allowed.");
        retry.Begin(1000);
        retry.Begin(5000);
        Check(retry.Due(1000) && retry.WaitFrom(1000) == 0, "The first attempt did not start at once.");

        var expected = new[] { 30000, 60000, 120000, 240000, 240000 };
        long now = 1000;
        foreach (var delay in expected) {
            retry.Started();
            Check(!retry.Due(now + 1000000) && retry.WaitFrom(now) == null, "A second attempt was due while one ran.");
            now += 8000;
            retry.Ended(now);
            Check(retry.WaitFrom(now) == delay && !retry.Due(now + delay - 1) && retry.Due(now + delay),
                $"Expected the next attempt after {delay} ms.");
            now += delay;
        }

        retry.Started();
        retry.Ended(now);
        Check(retry.Stopped && retry.Attempts == SteamDirectRetry.MaxFailures && !retry.Due(long.MaxValue) &&
              retry.WaitFrom(now) == null, "Did not give up after the attempt limit.");
        retry.Started();
        retry.Begin(now);
        Check(retry.Attempts == SteamDirectRetry.MaxFailures && !retry.Due(long.MaxValue), "Restarted after giving up.");

        Check(SteamDirectRetry.DelayAfter(0) == SteamDirectRetry.FirstDelay &&
              SteamDirectRetry.DelayAfter(1) == SteamDirectRetry.FirstDelay &&
              SteamDirectRetry.DelayAfter(1000) == SteamDirectRetry.MaxDelay, "The delay is not bounded on both sides.");
    }

    private static void CheckStableLinkResets() {
        var retry = Running();
        retry.Ended(100);
        retry.Started();
        retry.Ended(200);
        Check(retry.WaitFrom(200) == 60000, "Two failures did not double the delay.");

        retry.Started();
        retry.Activated(1000);
        retry.Activated(50000);
        retry.Ended(1000 + SteamDirectRetry.StableAfter);
        Check(retry.WaitFrom(1000 + SteamDirectRetry.StableAfter) == SteamDirectRetry.FirstDelay,
            "A link that held did not earn a fresh schedule.");
        retry.Started();
        retry.Ended(500000);
        Check(retry.WaitFrom(500000) == SteamDirectRetry.FirstDelay, "The failure count survived a stable link.");

        var brief = Running();
        brief.Ended(0);
        brief.Started();
        brief.Activated(40000);
        brief.Ended(40000 + SteamDirectRetry.StableAfter - 1);
        Check(brief.WaitFrom(0) > SteamDirectRetry.FirstDelay + 40000,
            "A link that dropped early was treated as stable.");
    }

    private static void CheckDropLimit() {
        var retry = Running();
        long now = 0;
        for (var drop = 1; drop <= SteamDirectRetry.MaxDrops; drop++) {
            retry.Activated(now);
            now += SteamDirectRetry.StableAfter * 2;
            retry.Ended(now);
            Check(retry.Stopped == (drop == SteamDirectRetry.MaxDrops), $"Wrong state after drop {drop}.");
            now += SteamDirectRetry.FirstDelay;
            retry.Started();
        }
        Check(!retry.Due(long.MaxValue), "A link that keeps dropping was tried again.");
    }

    private static void CheckRelayDeferral() {
        var waiting = new SteamDirectRetry();
        waiting.Defer(0);
        Check(waiting.WaitFrom(0) == null, "Deferral started the schedule.");
        waiting.Begin(0);
        waiting.Defer(100);
        Check(!waiting.Due(100 + SteamDirectRetry.RelayUnsettledDelay - 1) &&
              waiting.Due(100 + SteamDirectRetry.RelayUnsettledDelay), "An unsettled relay did not hold the attempt back.");

        var running = Running();
        running.Ended(0);
        running.Defer(1000);
        Check(running.WaitFrom(1000) == SteamDirectRetry.FirstDelay - 1000, "Deferral shortened a longer wait.");
        running.Started();
        running.Defer(40000);
        Check(running.WaitFrom(40000) == SteamDirectRetry.RelayUnsettledDelay,
            "An attempt cut short by the relay was not rescheduled.");
        running.Started();
        running.Ended(60000);
        Check(running.WaitFrom(60000) == 60000, "An attempt cut short by the relay counted as a failure.");

        var active = Running();
        active.Activated(0);
        active.Defer(10);
        Check(active.WaitFrom(10) == null && !active.Due(long.MaxValue), "Deferral abandoned an active link.");
    }

    private static void CheckRejection() {
        var retry = Running();
        retry.Activated(0);
        retry.Reject();
        retry.Ended(SteamDirectRetry.StableAfter * 2);
        retry.Begin(0);
        retry.Defer(0);
        Check(retry.Stopped && !retry.Due(long.MaxValue) && retry.WaitFrom(0) == null,
            "A path the game rejected was scheduled again.");
    }

    private static void CheckRelayComparison() {
        Check(!SteamDirectHealth.SlowerThanRelay(500, null) && !SteamDirectHealth.SlowerThanRelay(500, -1),
            "Rejected the direct path without a relay measurement.");
        Check(!SteamDirectHealth.SlowerThanRelay(40, 80) && !SteamDirectHealth.SlowerThanRelay(80, 80) &&
              !SteamDirectHealth.SlowerThanRelay(110, 80), "Rejected a direct path that is not clearly slower.");
        Check(SteamDirectHealth.SlowerThanRelay(111, 80) && SteamDirectHealth.SlowerThanRelay(31, 0),
            "Kept a direct path that is clearly slower.");
        Check(!SteamDirectHealth.SlowerThanRelay(250, 200) && SteamDirectHealth.SlowerThanRelay(251, 200),
            "The margin did not scale with a slow relay.");

        var health = new SteamDirectHealth();
        Check(health.BestPing == null, "Reported a best round trip before any reply.");
        health.ReceivePong(health.Tick(0) ?? 0, 90);
        health.ReceivePong(health.Tick(400) ?? 0, 430);
        health.ReceivePong(health.Tick(800) ?? 0, 860);
        Check(health is { Active: true, Ping: 60, BestPing: 30 }, "The best round trip is not the smallest one.");
        health.Expire();
        Check(health.BestPing == null, "An expired route kept its measurement.");
    }

    private static SteamDirectRetry Running() {
        var retry = new SteamDirectRetry();
        retry.Begin(0);
        retry.Started();
        return retry;
    }

    private static void Check(bool passes, string message) {
        if (!passes) throw new InvalidOperationException(message);
    }
}
