using System;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil;
using MonoMod.Cil;
using SSMP.Hooks;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The actions that throw or spawn things on a clock for as long as their state lasts: the spit a boss sprays at the
/// floor and the roof, the bubbles a brute breathes out, the shots a creature fires from three points, the explosions a
/// beetle leaves along its roll, a trail of tar. Each run of such an action, from the beginning of its state to its
/// end, rolls from a seed that every game makes alike, with no word between them (see SharedDice.RunOf): each game
/// threw the rocks that the fields of the boss at the end of the second act let fall with its own dice, and they came
/// down up to 30 units apart in the two games (the user's log of 11-21, 21:51:23 to 21:51:34). What a creature that
/// every game runs by itself throws is named after the run, in the order that it is thrown, so that the games throw the
/// same things the same way, named alike (see <see cref="ThrownThings"/>). What a machine of the room throws in a round
/// of the scene host's is named after the round.
/// </summary>
internal static class TimedThrows {
    /// <summary>
    /// The kinds of actions that throw or spawn things on a clock while their state lasts.
    /// </summary>
    private static readonly Type[] Kinds = [
        typeof(FlingObjectsFromGlobalPoolTime),
        typeof(FlingObjectsFromGlobalPoolTimeActive),
        typeof(FlingObjectsFromGlobalPoolVelTime),
        typeof(SpawnObjectFromGlobalPoolOverTime),
        typeof(SpawnObjectFromGlobalPoolOverTimeV2)
    ];

    /// <summary>
    /// The hooks on the updates of those actions, kept for as long as the game runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// The action whose update runs now, or null.
    /// </summary>
    private static FsmStateAction? _action;

    /// <summary>
    /// The run of that action, which its rolls and spawns belong to, or null where it rolls the game's own dice.
    /// </summary>
    private static SharedDice.Run? _run;

    /// <summary>
    /// Hooks the updates of the actions that throw on a clock: what they roll comes from the seed of their run, and
    /// what they throw is named as it comes out of the pool.
    /// </summary>
    public static void RegisterHooks() {
        foreach (var kind in Kinds) {
            var update = kind.GetMethod(
                nameof(FsmStateAction.OnUpdate),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );
            if (update == null || update.DeclaringType != kind) {
                Logger.Error($"Could not find {kind.Name}#OnUpdate, so what it throws is not the same in both games");
                continue;
            }

            if (Hooks.Change(update, ShareRolls)) {
                Hooks.Add(update, new Action<Action<FsmStateAction>, FsmStateAction>(OnUpdate));
            }
        }
    }

    /// <summary>
    /// IL hook for the update of an action that throws on a clock: its rolls come from the dice of its run (see
    /// <see cref="Roll(float, float)"/>), and what it throws comes out of the pool through <see cref="Spawn"/>.
    /// </summary>
    private static void ShareRolls(ILContext il) {
        try {
            var c = new ILCursor(il);
            while (c.TryGotoNext(MoveType.Before, i => i.MatchCall(typeof(Random), nameof(Random.Range)))) {
                var range = (MethodReference) c.Next!.Operand;
                var ofWholeNumbers = range.Parameters.Count == 2 &&
                                     range.Parameters[0].ParameterType.MetadataType == MetadataType.Int32;
                c.Remove();
                if (ofWholeNumbers) {
                    c.EmitDelegate<Func<int, int, int>>(Roll);
                } else {
                    c.EmitDelegate<Func<float, float, float>>(Roll);
                }
            }

            c.Index = 0;
            var spawns = 0;
            while (c.TryGotoNext(
                       MoveType.Before,
                       i => i.MatchCall(typeof(ObjectPoolExtensions), nameof(ObjectPoolExtensions.Spawn))
                   )) {
                var spawn = (MethodReference) c.Next!.Operand;
                if (spawn.Parameters.Count != 3) {
                    continue;
                }

                c.Remove();
                c.EmitDelegate<Func<GameObject, Vector3, Quaternion, GameObject>>(Spawn);
                spawns++;
            }

            if (spawns == 0) {
                Logger.Error(
                    $"Could not find where {il.Method.DeclaringType.Name} spawns what it throws, so it is not named"
                );
            }
        } catch (Exception e) {
            Logger.Error($"Could not change {il.Method.DeclaringType.Name}#{il.Method.Name} IL:\n{e}");
        }
    }

    /// <summary>
    /// Hook for the update of an action that throws on a clock, which has its rolls and spawns go to its run.
    /// </summary>
    private static void OnUpdate(Action<FsmStateAction> orig, FsmStateAction self) {
        var last = (_action, _run);
        (_action, _run) = (self, SharedDice.RunOf(self));
        try {
            orig(self);
        } finally {
            (_action, _run) = last;
        }
    }

    /// <summary>
    /// A roll of the action whose update runs now, with the dice of its run, or with the game's own dice if it has
    /// none. Each roll by itself takes the dice of the run, rather than the whole update: what a thing rolls as it
    /// comes out of the pool, more in the game that has to make a new one, is not of the run.
    /// </summary>
    private static float Roll(float min, float max) {
        if (_run == null) {
            return Random.Range(min, max);
        }

        var rolled = 0f;
        _run.Roll(() => rolled = Random.Range(min, max));
        return rolled;
    }

    /// <summary>
    /// A roll of a whole number of the action whose update runs now, as <see cref="Roll(float, float)"/>.
    /// </summary>
    private static int Roll(int min, int max) {
        if (_run == null) {
            return Random.Range(min, max);
        }

        var rolled = 0;
        _run.Roll(() => rolled = Random.Range(min, max));
        return rolled;
    }

    /// <summary>
    /// Takes what the action whose update runs now throws out of the pool, under the next name of its run if it has
    /// one.
    /// </summary>
    private static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation) {
        if (_run?.Names is { } names) {
            using (ThrownThings.ExpectSeries(names, prefab)) {
                return prefab.Spawn(position, rotation);
            }
        }

        // What a machine of the room throws in a round of the scene host's is named after the round in every game
        // alike, on a clock as at once (CoopHits.ExpectThrown), and rolls by its name
        if (_action != null && ThrownThings.RoundOf?.Invoke(_action.Fsm) is { } round &&
            ThrownThings.CanBeThrown(prefab)) {
            using (ThrownThings.ExpectRoundThrow(round, prefab)) {
                return prefab.Spawn(position, rotation);
            }
        }

        return prefab.Spawn(position, rotation);
    }
}
