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
/// makes alike (see <see cref="RunOf"/>), so that it flies the same way from where the scene host's step put it (the
/// user, 11-16).
///
/// So does a thing that a creature threw that buzzes, as the bubbles that a brute breathes out drift until they burst:
/// from its name, as everything it rolls (see ThrownThings), so that each drifts the same way from where it came out in
/// every game. Its other rolls went by its name already, the buzz by each game's own dice (the user, 12-17). What was
/// thrown is put nowhere by another game's word (the user, 12-01, see ThrownThings), and its states look at no player,
/// at which alone a creature is put (see CoopSave.TakeOwnStep).
///
/// One that flies about a place of its own takes no step while nobody comes near it, so nothing put it right again: a
/// member who came into the room had it begin to fly as they came in, by the first of the same dice, while it had flown
/// for a while in the others' games, 2 to 3 apart for as long as they stayed, and a game that stood still for a moment
/// had it as far behind from then on (two test games, 12-23; the user, 11-16, 12-22). A member who comes in is told how
/// it flies there now (see CoopSave.OwnHovers), and each game makes up the time that it lost, by one more step at every
/// other (see <see cref="OnHover"/>). Its way is the same to the last digit so, for minutes: where a wall within its
/// reach pushes it off or not hangs on a hair, and a push that one game leaves out has it fly another way from there on.
/// Three such flyers were 1.3 to 3.3 apart as they set on a player after 5 to 131 s (both logs of 12-27).
///
/// What flies after something, as far beside it as it rolled, and rolls that anew after a while, like the flying
/// pilgrims from one end of their patrol to the other, went on with what was left of that while from its last visit of
/// the state: a member who had come in had none of that visit, and so had it go up and down at other times than the
/// others for as long as they stayed, up to 3.1 apart (two test games, 2027-01-01). It rolls as each visit starts, in
/// every game, and a member who comes in is told how it flies there now too.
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
    /// What an action that flies something about goes by, as the code of the game has it. About a place of its own:
    /// where the place is, which way it speeds up now, and for how long yet. After something: how far beside it, for
    /// how long already, and for how long.
    /// </summary>
    private static readonly string[][] HoverFieldNames = [
        ["startX", "startY", "accelX", "accelY", "waitTime"], ["spreadX", "spreadY", "timer", "spreadResetTime"]
    ];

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

            var fields = Array.Find(HoverFieldNames, names => type.GetField(names[^1], flags) != null)?
                .Select(field => type.GetField(field, flags)).OfType<FieldInfo>().ToArray();
            if (fields != null) {
                HoverFields[type] = fields;
            }

            Action<Action<FsmStateAction>, FsmStateAction> detour =
                fields != null && methodName == "DoBuzz" ? OnHover : OnBuzz;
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
    /// Hook for a step of an action that flies something about, with the dice of the visit of its state (see
    /// <see cref="OnBuzz"/>): where one that flies about a place of its own is behind, as this game stood still, the
    /// rest of the step goes by at once (see <see cref="EndStep"/>) and it takes the next, which the other games had it
    /// take while this one stood still. Not while a blow pushes it back, whose steps move its body, which a move of the
    /// object in the same step undoes. Nor one that flies after something, which its creature's rounds put level (see
    /// CoopSave.OwnRounds).
    ///
    /// It starts to fly as its state does in a frame, which its first wait counts for as long as the frame is, in each
    /// game another while: it counts for a step of the physics. And it left its last visit of the state in the middle
    /// of a wait, which it would go on with, where a game that was not there for that visit rolls: it rolls in every
    /// game.
    /// </summary>
    private static void OnHover(Action<FsmStateAction> orig, FsmStateAction self) {
        if (RunOf(self) is not { } run) {
            orig(self);
            return;
        }

        var waits = HoverFields[self.GetType()][^1];
        var starts = run.StartsToHover();
        if (starts) {
            waits.SetValue(self, 0f);
        }

        using (run.Roll()) {
            orig(self);
        }

        if (self is ChaseObject or ChaseObjectSpread) {
            return;
        }

        if (starts) {
            waits.SetValue(self, (float) waits.GetValue(self) + Time.deltaTime - Time.fixedDeltaTime);
        } else if (self is RigidBody2dActionBase { rb2d: { } body } && body != null &&
                   !(body.TryGetComponent<Recoil>(out var recoil) && recoil.IsRecoiling) && run.IsToMakeUp()) {
            EndStep(self, body);
            using (run.Roll()) {
                orig(self);
            }
        }
    }

    /// <summary>
    /// Has the rest of a step of the physics go by at once for what an action flies about, from after the action's turn
    /// in it to before its turn in the next: what else of its state pushes it, as a wall that it is near, then the way
    /// of its speed as the physics have it, and where it is by then, what pushes it in the next step before the action
    /// does. The way goes as every creature is moved (see CoopSave.Shift), up to a wall and not onto the local player:
    /// moved by its object alone, it could be put into a wall, or onto the player.
    /// </summary>
    private static void EndStep(FsmStateAction flies, Rigidbody2D body) {
        var acting = flies.State.ActiveActions;
        var turn = acting.IndexOf(flies);
        Push(acting.Skip(turn + 1));

        var step = Time.fixedDeltaTime;
        if (body.bodyType == RigidbodyType2D.Dynamic) {
            var gain = body.totalForce / body.mass + CoopSave.FallOf(body);
            body.linearVelocity = (body.linearVelocity + gain * step) / (1f + body.linearDamping * step);
            body.totalForce = Vector2.zero;
        }

        CoopSave.Shift(body.gameObject, body, body.linearVelocity * step);
        Push(acting.Take(turn));
        return;

        void Push(IEnumerable<FsmStateAction> others) {
            foreach (var other in others.ToList()) {
                if (other is RigidBody2dActionBase pushes && pushes.rb2d == body &&
                    !HoverFields.ContainsKey(other.GetType())) {
                    other.OnFixedUpdate();
                }
            }
        }
    }

    /// <summary>
    /// How something flies about in the state that a state machine is in: for each action of the state that has it do
    /// so, how long it is behind, in seconds, with what it goes by (see <see cref="HoverFieldNames"/>), and its dice.
    /// Null where none does.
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
    /// Has something fly about as it did in another game some time ago (see <see cref="HoversOf"/>).
    /// </summary>
    /// <param name="fsm">The state machine, in the state that it was in there.</param>
    /// <param name="values">What its actions went by there.</param>
    /// <param name="dice">Their dice there.</param>
    /// <param name="ago">How long ago that was, in seconds.</param>
    public static void PutHovers(Fsm fsm, IReadOnlyList<float> values, IReadOnlyList<int> dice, float ago) {
        var value = 0;
        var die = 0;
        foreach (var (action, fields, run) in dice.Count > 0 ? HoveringIn(fsm) : []) {
            run.GoOnFrom(ToState(dice, die), ago + values[value++]);
            die += StateSize;
            foreach (var field in fields) {
                field.SetValue(action, values[value++]);
            }
        }
    }

    /// <summary>
    /// The actions of the state that a state machine is in that fly something about, each with what it goes by and the
    /// run of its dice.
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
