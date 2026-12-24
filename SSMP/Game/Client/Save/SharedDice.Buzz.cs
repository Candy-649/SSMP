using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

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
///
/// One that flies about a place of its own takes no step while nobody comes near it, so nothing put it right again: a
/// member who came into the room had it begin to fly as they came in, by the first of the same dice, while it had flown
/// for a while in the others' games, 2 to 3 apart for as long as they stayed, and a game that stood still for a moment
/// had it as far behind from then on (two test games, 12-23; USER 11-16 "然后轻微矫正的方式", 12-22
/// "不看人的步骤不等房主不代表不用房主发来的信息校准啊"). A member who comes in is told how it flies there now (see
/// CoopSave.OwnHovers), and each game makes up the time that it lost, by one more step at every other (see
/// <see cref="OnHover"/>).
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
    /// What an action that flies something about a place of its own goes by, as the code of the game has it: where the
    /// place is, which way it speeds up now, and for how long yet. What chases something has not all of these.
    /// </summary>
    private static readonly string[] HoverFieldNames = ["startX", "startY", "accelX", "accelY", "waitTime"];

    /// <summary>
    /// The fields of <see cref="HoverFieldNames"/> of each of those actions.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> HoverFields = new();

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

            var fields = HoverFieldNames.Select(field => type.GetField(field, flags)).OfType<FieldInfo>().ToArray();
            var hovers = fields.Length == HoverFieldNames.Length;
            if (hovers) {
                HoverFields[type] = fields;
            }

            Action<Action<FsmStateAction>, FsmStateAction> detour =
                hovers && methodName == "DoBuzz" ? OnHover : OnBuzz;
            yield return (method, detour);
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

    /// <summary>
    /// Hook for a step of an action that flies something about a place of its own, with the dice of the visit of its
    /// state (see <see cref="OnBuzz"/>): where it is behind, as this game stood still, it flies the way of the step and
    /// takes the next at once, which the other games had it take while this one stood still. The way of the step goes as
    /// every creature is moved (see CoopSave.Shift), up to a wall and not onto the local player: moved by its object
    /// alone, it could be put into a wall, or onto the player. Not while a blow pushes it back, whose steps
    /// move its body, which a move of the object in the same step undoes.
    /// </summary>
    private static void OnHover(Action<FsmStateAction> orig, FsmStateAction self) {
        if (RunOf(self) is not { } run) {
            orig(self);
            return;
        }

        using (run.Roll()) {
            orig(self);
            if (self is RigidBody2dActionBase { rb2d: { } body } && body != null &&
                !(body.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) && run.IsToMakeUp()) {
                CoopSave.Shift(body.gameObject, body, body.linearVelocity * Time.fixedDeltaTime);
                orig(self);
            }
        }
    }

    /// <summary>
    /// How something flies about a place of its own in the state that a state machine is in: for each action of the state
    /// that has it do so, how long it is behind, in seconds, with what it goes by (see <see cref="HoverFieldNames"/>),
    /// and its dice. Null where none does.
    /// </summary>
    public static (List<float> Fields, List<int> Dice)? HoversOf(Fsm fsm) {
        List<float> values = [];
        List<int> dice = [];
        foreach (var (action, fields, run) in HoveringIn(fsm)) {
            values.Add(run.Behind);
            values.AddRange(fields.Select(field => (float) field.GetValue(action)));
            dice.AddRange(run.Dice);
        }

        return dice.Count > 0 ? (values, dice) : null;
    }

    /// <summary>
    /// Has something fly about a place of its own as it did in another game some time ago (see <see cref="HoversOf"/>).
    /// </summary>
    /// <param name="fsm">The state machine, in the state that it was in there.</param>
    /// <param name="values">What its actions went by there.</param>
    /// <param name="dice">Their dice there.</param>
    /// <param name="ago">How long ago that was, in seconds.</param>
    public static void PutHovers(Fsm fsm, IReadOnlyList<float> values, IReadOnlyList<int> dice, float ago) {
        var value = 0;
        var die = 0;
        foreach (var (action, fields, run) in HoveringIn(fsm)) {
            run.GoOnFrom(ToState(dice, die), ago + values[value++]);
            die += StateSize;
            foreach (var field in fields) {
                field.SetValue(action, values[value++]);
            }
        }
    }

    /// <summary>
    /// The actions of the state that a state machine is in that fly something about a place of its own, each with what
    /// it goes by and the run of its dice.
    /// </summary>
    private static IEnumerable<(FsmStateAction Action, FieldInfo[] Fields, Run Run)> HoveringIn(Fsm fsm) {
        foreach (var action in fsm.ActiveState?.Actions ?? []) {
            if (action.Enabled && HoverFields.TryGetValue(action.GetType(), out var fields) &&
                RunOf(action) is { } run) {
                yield return (action, fields, run);
            }
        }
    }
}
