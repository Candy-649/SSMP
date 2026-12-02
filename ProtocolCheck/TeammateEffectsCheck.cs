using SSMP.Animation.Effects;
using SSMP.Game.Settings;
using UnityEngine;

namespace ProtocolCheck;

internal static class TeammateEffectsCheck {
    public static void Run() {
        var settings = new ModSettings();
        TeammateEffects.Start(settings);
        var burst = new GameObject();
        var skill = new GameObject();
        TeammateEffects.Faint(burst, true);
        TeammateEffects.FaintEachTime(skill, "needle");

        try {
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.8f);
            settings.TeammateEffects = "faint";
            CheckAlpha(burst, 0.32f);
            CheckAlpha(skill, 0.32f);
            if (burst.Effect.ProtectedAtDraw != (true, null) || skill.Effect.ProtectedAtDraw != (false, "needle")) {
                throw new InvalidOperationException("Lost the projectile body or named skill exclusion on a live redraw");
            }
            TeammateEffects.Faint(burst, true);
            CheckAlpha(burst, 0.32f);
            settings.TeammateEffects = "fainter";
            CheckAlpha(burst, 0.12f);
            CheckAlpha(skill, 0.12f);
            settings.TeammateEffects = "normal";
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.8f);

            settings.TeammateEffects = "fainter";
            burst.Effect.DisableForCheck();
            skill.Effect.DisableForCheck();
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.8f);
            settings.TeammateEffects = "FAINT";
            burst.Effect.EnableForCheck();
            skill.Effect.EnableForCheck();
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.32f);
            settings.TeammateEffects = "fainter";
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.12f);
            TeammateEffects.Faint(burst, false);
            CheckAlpha(burst, 0.12f);
            if (burst.Effect.ProtectedAtDraw != (false, null)) {
                throw new InvalidOperationException("The new burst inherited its previous projectile body exclusion");
            }

            settings.TeammateEffects = "unrecognised";
            CheckAlpha(burst, 0.8f);
            CheckAlpha(skill, 0.8f);
        } finally {
            burst.Effect.DisableForCheck();
            skill.Effect.DisableForCheck();
        }

        Console.WriteLine("Teammate effects passed: live strength, pooled remote and local uses, reset and reuse.");
    }

    private static void CheckAlpha(GameObject effect, float expected) {
        if (Math.Abs(effect.Effect.Alpha - expected) > 0.0001f) {
            throw new InvalidOperationException($"Expected effect alpha {expected}, got {effect.Effect.Alpha}");
        }
    }
}
