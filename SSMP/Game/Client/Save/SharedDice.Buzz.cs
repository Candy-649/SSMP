using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The dice of the flight of a creature that every game runs by itself that buzzes about in the air, or chases
/// something with a buzz: its action rolls where it flies to next, and for how long, as it goes, at every step of the
/// game's physics, which comes as often in every game, rather than as it starts. Each game's creature flew its own way
/// with the game's own dice, up to its whole range apart. Now each visit of its state rolls from a seed that every game
/// makes alike (see <see cref="RunOf"/>), so that it flies the same way from where the scene host's step put it (USER
/// 11-16 "总之不看人的优先采用两边同种子掷骰子然后轻微矫正的方式").
///
/// So does a thing that a creature threw that buzzes, as the bubbles that a brute breathes out drift until they burst:
/// from its name, as everything it rolls (see ThrownThings), so that each drifts the same way from where it came out in
/// every game. Its other rolls went by its name already, the buzz by each game's own dice (USER 12-17 "泡泡按照通用的做呗").
/// What was thrown is put nowhere by another game's word (USER 12-01, see ThrownThings), and its states look at no
/// player, at which alone a creature is put (see CoopSave.TakeOwnStep).
/// </summary>
internal static partial class SharedDice {
    /// <summary>
    /// The actions that buzz about with dice as they go, each with the methods that roll: the one that each step of
    /// the game's physics and its start call, and for one, its start, which rolls before it.
    /// </summary>
    private static readonly (string Action, string Method)[] BuzzMethods = [
        ("IdleBuzz", "DoBuzz"), ("IdleBuzzV2", "DoBuzz"), ("IdleBuzzV3", "DoBuzz"), ("IdleBuzzV4", "DoBuzz"),
        ("ChaseObject", "DoBuzz"), ("ChaseObjectSpread", "DoBuzz"), ("SilkBossIdleBuzz", "DoBuzz"),
        ("WispBuzz", "OnEnter"), ("WispBuzz", "DoBuzz")
    ];

    /// <summary>
    /// The hooks on the buzzing actions (see <see cref="BuzzMethods"/>).
    /// </summary>
    private static IEnumerable<(MethodInfo Method, Delegate Detour)> GetBuzzHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var (name, methodName) in BuzzMethods) {
            var type = GamePatcher.GetFsmActionTypeByName(name);
            var method = type?.GetMethod(methodName, flags, null, Type.EmptyTypes, null);
            if (type == null || method == null || method.DeclaringType != type) {
                Logger.Debug($"No {name}.{methodName} that buzzes with dice, so its dice are not shared");
                continue;
            }

            yield return (method, new Action<Action<FsmStateAction>, FsmStateAction>(OnBuzz));
        }
    }

    /// <summary>
    /// Hook for a roll of a buzzing action, which it makes with the dice of the visit of its state, if that has any
    /// (see <see cref="RunOf"/>).
    /// </summary>
    private static void OnBuzz(Action<FsmStateAction> orig, FsmStateAction self) {
        if (RunOf(self) is not { } run) {
            orig(self);
            return;
        }

        using (run.Roll()) {
            orig(self);
        }
    }
}
