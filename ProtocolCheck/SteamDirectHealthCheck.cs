using SSMP.Networking.Transport.SteamRelay;

namespace ProtocolCheck;

internal static class SteamDirectHealthCheck {
    public static void Run() {
        CheckActivationAndFallback();
        CheckProbeLifetime();
        CheckInitialTimeout();
        CheckManualExpiry();

        Console.WriteLine("Steam direct health passed: probe cadence, valid replies, stale replies, timeout and fallback.");
    }

    private static void CheckActivationAndFallback() {
        var health = new SteamDirectHealth();
        var first = Probe(health, 0);
        Check(health.Tick(399) == null, "Sent a probe before the interval elapsed.");
        var second = Probe(health, 400);
        Check(first != second, "Reused an outstanding probe ID.");

        health.ReceivePong(0, 405);
        health.ReceivePong(second + 1, 410);
        Check(!health.Active && health.Ping == null, "Accepted an unsolicited pong.");

        health.ReceivePong(first, 420);
        health.ReceivePong(first, 430);
        Check(!health.Active && health.Ping == 420, "Counted a duplicate pong toward activation.");
        health.ReceivePong(second, 450);
        Check(health.Active && health.Ping == 50, "Did not activate after two distinct round trips.");

        Probe(health, 3449);
        Check(health.Active, "Expired before the established silence limit.");
        health.ReceivePong(second, 3449);
        var late = health.Tick(3450);
        Check(late == null && health.Expired && !health.Active && health.Ping == null,
            "Did not fall back after the established silence limit.");
        health.ReceivePong(second, 3451);
        Check(!health.Active && health.Tick(4000) == null, "Reactivated an expired route.");
    }

    private static void CheckProbeLifetime() {
        var health = new SteamDirectHealth();
        var first = Probe(health, 0);
        health.ReceivePong(first, 1200);
        Check(!health.Active && health.Ping == null, "Accepted a stale pong.");

        var second = Probe(health, 1200);
        var third = Probe(health, 1600);
        var fourth = Probe(health, 2000);
        var fifth = Probe(health, 2400);
        health.ReceivePong(second, 2410);
        Check(!health.Active && health.Ping == null, "Accepted a pong after its probe slot had been reused.");
        health.ReceivePong(fourth, 2440);
        health.ReceivePong(third, 2450);
        Check(health.Active && health.Ping == 850, "Rejected distinct valid out-of-order pongs.");
        health.ReceivePong(fifth, 2460);
        Check(health.Ping == 60, "Did not refresh the round-trip measurement.");
    }

    private static void CheckInitialTimeout() {
        var health = new SteamDirectHealth();
        health.ReceivePong(Probe(health, 7500), 7550);
        var probe = Probe(health, 7900);
        health.ReceivePong(probe, 8000);
        Check(health.Expired && !health.Active && health.Tick(8000) == null,
            "Let a pong activate the route after the initial deadline.");
    }

    private static void CheckManualExpiry() {
        var health = new SteamDirectHealth();
        health.ReceivePong(Probe(health, 0), 50);
        var probe = Probe(health, 400);
        health.Expire();
        health.Expire();
        health.ReceivePong(probe, 450);
        Check(health.Expired && !health.Active && health.Ping == null && health.Tick(800) == null,
            "Explicit fallback did not permanently disable the route.");
    }

    private static uint Probe(SteamDirectHealth health, long now) =>
        health.Tick(now) ?? throw new InvalidOperationException($"Expected a new probe at {now} ms.");

    private static void Check(bool passes, string message) {
        if (!passes) throw new InvalidOperationException(message);
    }
}
