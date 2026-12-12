using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The actions that throw or spawn things on a clock for as long as their state lasts: the spit a boss sprays at the
/// floor and the roof, the bubbles a brute breathes out, the shots a creature fires from three points, the explosions a
/// beetle leaves along its roll, a trail of tar. Each run of such an action, from the beginning of its state to its
/// end, rolls from a seed that every game makes alike, with no word between them: of a machine of the room that rolls
/// under a name, from the name (see SharedDice.NextSeedByName), and of a creature that every game runs by itself, from
/// its roll counts (see SharedDice.NextOwnRunSeed), which its things are named after, too, in the order they are
/// thrown. So the games throw the same things the same way, named alike (see <see cref="ThrownThings"/>). What a
/// machine of the room throws in a round of the scene host's is named after the round.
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
    private static readonly List<IDisposable> Hooks = [];

    /// <summary>
    /// The runs of those actions that roll from a seed, by action.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, Run> Runs = new();

    /// <summary>
    /// The action whose update runs now, whose rolls and spawns belong to its run.
    /// </summary>
    private static FsmStateAction? _action;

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

            try {
                Hooks.Add(new ILHook(update, ShareRolls));
                Hooks.Add(new Hook(update, new Action<Action<FsmStateAction>, FsmStateAction>(OnUpdate)));
            } catch (Exception e) {
                Logger.Error($"Could not hook {kind.Name}#OnUpdate:\n{e}");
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
        GiveRun(self);
        var last = _action;
        _action = self;
        try {
            orig(self);
        } finally {
            _action = last;
        }
    }

    /// <summary>
    /// Gives an action of something that rolls the same in every game a run of its own for each visit of its state, as
    /// it first updates in it, which rolls from a seed that every game makes alike (see SharedDice.NextSeedByName and
    /// SharedDice.NextOwnRunSeed). Each game threw the rocks that the fields of the boss at the end of the second act
    /// let fall with its own dice, and they came down up to 30 units apart in the two games (the user's log of 11-21,
    /// 21:51:23 to 21:51:34).
    /// </summary>
    private static void GiveRun(FsmStateAction action) {
        var visit = action.State.RealStartTime;
        if (Runs.TryGetValue(action, out var run) && run.Visit.Equals(visit)) {
            return;
        }

        if (SharedDice.NextSeedByName(action) is { } seed) {
            Runs.Remove(action);
            Runs.Add(action, new Run(seed, null, visit));
            return;
        }

        // A creature that every game runs by itself, or a part of it, names what it throws after the run, each game
        // its own
        if (SharedDice.NextOwnRunSeed(action) is { } ownSeed) {
            var creature = Entity.OwnCreatures.Owning(action.Fsm.GameObject);
            var names = new ThrownThings.Series(
                "o." + ownSeed.ToString("x8", CultureInfo.InvariantCulture),
                creature != null ? GamePatcher.TargetOf(creature) : null
            );
            Runs.Remove(action);
            Runs.Add(action, new Run(ownSeed, names, visit));
        }
    }

    /// <summary>
    /// A roll of the action whose update runs now, with the dice of its run, or with the game's own dice if it has
    /// none.
    /// </summary>
    private static float Roll(float min, float max) {
        if (_action == null || !Runs.TryGetValue(_action, out var run)) {
            return Random.Range(min, max);
        }

        var own = Random.state;
        Random.state = run.Dice;
        try {
            return Random.Range(min, max);
        } finally {
            run.Dice = Random.state;
            Random.state = own;
        }
    }

    /// <summary>
    /// A roll of a whole number of the action whose update runs now, with the dice of its run, or with the game's own
    /// dice if it has none.
    /// </summary>
    private static int Roll(int min, int max) {
        if (_action == null || !Runs.TryGetValue(_action, out var run)) {
            return Random.Range(min, max);
        }

        var own = Random.state;
        Random.state = run.Dice;
        try {
            return Random.Range(min, max);
        } finally {
            run.Dice = Random.state;
            Random.state = own;
        }
    }

    /// <summary>
    /// Takes what the action whose update runs now throws out of the pool, under the next name of its run if it has
    /// one.
    /// </summary>
    private static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation) {
        if (_action != null && Runs.TryGetValue(_action, out var run) && run.Names is { } names) {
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

    /// <summary>
    /// A run of an action that throws on a clock, from its state's beginning to its end: the dice it rolls with, the
    /// names of what it throws, or null if it throws nothing that is named, and when the visit of the state began.
    /// </summary>
    private sealed class Run(int seed, ThrownThings.Series? names, float visit) {
        /// <summary>
        /// The dice of the run, as they are after its rolls so far.
        /// </summary>
        public Random.State Dice = DiceOf(seed);

        public readonly ThrownThings.Series? Names = names;
        public readonly float Visit = visit;

        /// <summary>
        /// The dice that a seed gives, without touching the game's own.
        /// </summary>
        private static Random.State DiceOf(int seed) {
            var own = Random.state;
            Random.InitState(seed);
            var dice = Random.state;
            Random.state = own;
            return dice;
        }
    }
}
