using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class CreatureRecoveryCheck {
    public static void Run() {
        var protection = new CreatureRecoveryProtection();
        protection.Begin(10f);
        Check(protection.Sample(11f, false), "A first heartbeat still starts the minimum protection");
        Check(!protection.Sample(11.5f, false), "With no backlog, the original deadline applies");
        Check(!protection.Sample(12f, true), "Later ordinary combat cannot reactivate protection");

        protection.Begin(20f);
        Check(protection.Sample(21.75f, true), "Received actions waiting past the minimum extend protection");
        Check(protection.Sample(21.875f, false), "The room needs a short pause after its pending actions clear");
        Check(!protection.Sample(22f, false), "Protection ends after the queued updates are applied");

        protection.Begin(30f);
        Check(protection.Sample(33.75f, true), "An unresolved backlog remains protected below the cap");
        Check(!protection.Sample(34f, true), "A backlog cannot protect the player indefinitely");
        protection.Begin(40f);
        protection.Clear();
        Check(!protection.Sample(40.25f, true), "Clearing on scene or connection change ends protection");
        Console.WriteLine("Creature recovery passed: minimum, delayed actions, quiet period, hard cap and reset.");
    }

    private static void Check(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
