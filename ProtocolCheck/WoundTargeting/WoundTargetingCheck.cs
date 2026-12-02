using SSMP.Game.Client;
using UnityEngine;

namespace ProtocolCheck;

internal static class WoundTargetingCheck {
    public static void Run() {
        CheckDelayedHit(localStriker: true);
        CheckDelayedHit(localStriker: false);
        Console.WriteLine("Wound targeting passed: delayed hits, revival and standing targets on both peers.");
    }

    private static void CheckDelayedHit(bool localStriker) {
        var boss = new GameObject();
        var a = new GameObject();
        var b = new GameObject();
        HeroController.instance = new HeroController(localStriker ? a : b);
        PlayerTargetRegistry.RegisterRemotePlayer(localStriker ? b : a);
        GamePatcher.Target = b;
        var hp = 100;

        void Hit(GameObject striker, GameObject expectedTarget, int expectedHp) {
            GamePatcher.AnswerWound(boss, striker, () => {
                hp -= 10;
                Expect(GamePatcher.Target == expectedTarget, "The wound played against the wrong target");
            });
            Expect(hp == expectedHp, "The wound must apply damage exactly once");
            Expect(GamePatcher.Target == expectedTarget, "The wrong target remained after playing the wound");
        }

        void SetADown(bool down) {
            if (localStriker) {
                PlayerTargetRegistry.SetPlayerDown(a, down);
            } else if (down) {
                PlayerTargetRegistry.UnregisterRemotePlayer(a);
            } else {
                PlayerTargetRegistry.RegisterRemotePlayer(a);
            }
        }

        SetADown(true);
        Hit(a, b, 90);
        var callbackError = new InvalidOperationException("wound callback failed");
        var attempts = 0;
        try {
            GamePatcher.AnswerWound(boss, a, () => {
                attempts++;
                throw callbackError;
            });
            throw new InvalidOperationException("The original wound failure was swallowed");
        } catch (InvalidOperationException error) when (error == callbackError) {
            Expect(attempts == 1 && GamePatcher.Target == b, "A failed callback changed the target or was retried");
        }

        SetADown(false);
        Hit(a, a, 80);
        SetADown(true);
        Hit(b, b, 70);
        SetADown(false);
        PlayerTargetRegistry.ClearRemotePlayers();
        HeroController.instance = null;
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
