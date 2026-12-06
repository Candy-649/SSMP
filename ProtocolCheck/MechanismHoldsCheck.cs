using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class MechanismHoldsCheck {
    public static void Run() {
        var holds = new MemberHolds<string>();
        Expect(!holds.Release("plate", 1), "A release without a hold must be ignored");
        Expect(holds.Hold("plate", 1) && !holds.Hold("plate", 1), "Repeated snapshots must count once");
        Expect(holds.Hold("plate", 2) && holds.CountOf("plate") == 2, "Different members hold the same plate");
        Expect(holds.Release("plate", 1) && holds.IsHeld("plate"), "One release must preserve another hold");
        Expect(!holds.Release("plate", 1), "Repeated releases must be ignored");

        holds.Hold("ring", 2);
        holds.Hold("cog", 2);
        holds.Hold("cog", 3);
        Expect(holds.Forget(2).ToHashSet().SetEquals(["plate", "ring"]), "Departure frees every sole hold");
        Expect(holds.IsHeld("cog") && holds.CountOf("cog") == 1, "Departure must preserve another member's hold");
        Expect(holds.Forget(2).Count == 0, "Repeated departure is a no-op");
        Expect(holds.Release("cog", 3) && holds.Things.Count == 0, "The last release removes the mechanism");

        holds.Hold("plate", 1);
        holds.Drop("plate");
        holds.Hold("plate", 2);
        Expect(holds.Forget(1).Count == 0 && holds.CountOf("plate") == 1, "A reset plate starts with fresh holders");
        holds.Clear();
        Expect(!holds.Members.Any() && holds.Things.Count == 0, "A room reset removes all hold bookkeeping");

        Console.WriteLine("Mechanism holds passed: duplicate updates, shared holds, departures, and reset.");
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
