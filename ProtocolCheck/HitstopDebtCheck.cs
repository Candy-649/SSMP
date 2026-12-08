using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class HitstopDebtCheck {
    private const float Frame = 1f / 60f;
    private const float HalvedClash = 0.18f;

    public static void Run() {
        var debt = new HitstopDebt();
        Expect(debt.Idle, "nothing is owed before any clash");
        Expect(!debt.Advance(0f, Frame, 0f), "a freeze that is not the player's own asks for no catching up");
        Expect(debt.Owed == 0f, "a freeze that is not the player's own leaves no debt");

        var now = Freeze(debt, 1f, HalvedClash);
        Expect(Near(debt.Owed, HalvedClash, Frame), "a clash owes the time that the game stood still for");

        var repaid = Repay(debt, ref now);
        Expect(debt.Idle, "the debt of one clash is repaid in full");
        Expect(Near(repaid, HalvedClash / (HitstopDebt.RepayScale - 1f), 0.15f),
            "one halved clash is repaid in about a second and a fifth");

        now = Freeze(debt, now, HalvedClash);
        var owedOnce = debt.Owed;
        for (var i = 0; i < 20; i++) {
            now += Frame;
            Expect(debt.Advance(now, Frame, Frame * HitstopDebt.RepayScale), "the game catches up between clashes");
        }

        var owedBetween = debt.Owed;
        Expect(owedBetween < owedOnce, "catching up lowers the debt");
        now = Freeze(debt, now, HalvedClash);
        Expect(Near(debt.Owed, owedBetween + HalvedClash, Frame), "a second clash adds to what is still owed");

        debt.Hold(now, 0.1f);
        Expect(!debt.Advance(now + Frame, Frame, Frame), "the game does not speed up while a clash still holds it");
        Expect(Near(debt.Owed, owedBetween + HalvedClash, Frame), "a frame at full speed changes nothing owed");
        now += 0.2f;

        for (var i = 0; i < 10; i++) {
            now = Freeze(debt, now, HalvedClash);
        }

        Expect(debt.Owed == HitstopDebt.MaxOwed, "clashes in a row owe no more than the cap");
        Expect(debt.Advance(now + Frame, Frame, 0f), "a pause of the room keeps the debt waiting to be repaid");
        Expect(debt.Owed == HitstopDebt.MaxOwed, "a pause of the room adds nothing to the debt");

        debt.Clear();
        Expect(debt.Idle && debt.Owed == 0f, "leaving the room drops the debt");
        Expect(!debt.Advance(now, Frame, Frame), "a dropped debt asks for no catching up");

        Console.WriteLine("Hitstop debt checks passed.");
    }

    private static float Freeze(HitstopDebt debt, float now, float duration) {
        debt.Hold(now, duration);
        var end = now + duration;
        while (now + Frame < end) {
            now += Frame;
            debt.Advance(now, Frame, 0f);
        }

        return end;
    }

    private static float Repay(HitstopDebt debt, ref float now) {
        var start = now;
        for (var i = 0; i < 600; i++) {
            now += Frame;
            if (!debt.Advance(now, Frame, Frame * HitstopDebt.RepayScale)) {
                break;
            }
        }

        return now - start;
    }

    private static bool Near(float value, float expected, float tolerance) => Math.Abs(value - expected) <= tolerance;

    private static void Expect(bool condition, string scenario) {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
