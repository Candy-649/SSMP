using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using OpCodes = Mono.Cecil.Cil.OpCodes;

namespace SSMP.Game.Client;

/// <summary>
/// What the third act does to a creature (BlackThreadState), kept in step between the games. The scene host's game
/// decides for every game when a creature turns and strikes: it turns as any player stays near it, strikes whom it goes
/// after by the one rule for every creature (see MoverTarget), and turns at the blows of every player. Every other game
/// sets it up, turns it and has it strike by the game's own steps as it is told to (see Entity.OwnThreads), and never
/// by itself: nobody ever stays near it there, a blow does not turn it, and its attack loop never chooses to strike. It
/// strikes at whom the scene host's goes after, and counts as on screen while it is on the screen of any player in the
/// room, in every game alike. The game goes by the player of its own game alone: a creature turned and struck only for
/// that player, and slept off their screen while it stood before the other.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The hooks on the game's code of the third act's creatures.
    /// </summary>
    private readonly System.Collections.Generic.List<IDisposable> _blackThreadHooks = [];

    /// <summary>
    /// Registers the hooks on the game's code of the third act's creatures.
    /// </summary>
    private void RegisterBlackThreadHooks() {
        var type = typeof(BlackThreadState);
        AddBlackThreadHook(TryCreateHook(type, "SetupThreaded", OnBlackThreadSetupThreaded));
        AddBlackThreadHook(TryCreateHook(type, "BecomeThreaded", OnBlackThreadBecomeThreaded));
        AddBlackThreadHook(TryCreateHook(type, "BecomeThreadedNoSing", OnBlackThreadBecomeThreadedNoSing));
        AddBlackThreadHook(TryCreateHook(type, "OnEnable", OnBlackThreadOnEnable));
        AddBlackThreadHook(TryCreateHook(type, "get_IsInActiveRange", OnBlackThreadIsInActiveRange));
        AddBlackThreadHook(TryCreateILHook(type, "DoAttack", ILBlackThreadDoAttack));
        AddBlackThreadHook(TryCreateILHook(type, "OnReceivedHitEffect", ILBlackThreadHitTurns));
        AddBlackThreadHook(CreateRoutineHook(type, "ThreadAttackTest", (il, routine) => {
            ILBlackThreadRoutine(il, routine, nameof(BlackThreadTarget));
            ILBlackThreadDecides(il, routine);
        }));
        AddBlackThreadHook(CreateRoutineHook(type, "WaitForInRange", (il, routine) => {
            ILBlackThreadRoutine(il, routine, nameof(BlackThreadNearest));
            ILBlackThreadNearness(il, routine);
        }));
    }

    /// <summary>
    /// Disposes the hooks on the game's code of the third act's creatures.
    /// </summary>
    private void DisposeBlackThreadHooks() {
        foreach (var hook in _blackThreadHooks) {
            hook.Dispose();
        }

        _blackThreadHooks.Clear();
    }

    private void AddBlackThreadHook(IDisposable? hook) {
        if (hook != null) {
            _blackThreadHooks.Add(hook);
        }
    }

    /// <summary>
    /// An IL hook on the MoveNext of the coroutine that a method of a type starts, found by the method's name, which the
    /// compiler puts in the name of the coroutine's class. The manipulator is given that class: the method it changes
    /// is a copy that belongs to a class of its own, which has none of the coroutine's fields.
    /// </summary>
    private static ILHook? CreateRoutineHook(Type type, string methodName, Action<ILContext, Type> manipulator) {
        var routine = type.GetNestedTypes(BindingFlags.NonPublic)
            .FirstOrDefault(nested => nested.Name.StartsWith($"<{methodName}>", StringComparison.Ordinal));
        if (routine == null) {
            Logger.Error($"Could not find the coroutine of {type.FullName}#{methodName}; hook was not registered");
            return null;
        }

        if (routine.GetMethod("MoveNext", InstanceNonPublicFlags | InstancePublicFlags) is { } moveNext) {
            BackUpWithAnEnd(moveNext);
        }

        return TryCreateILHook(
            routine, "MoveNext", il => {
                manipulator(il, routine);
                EndAfterBlocks(il);
            }, InstanceNonPublicFlags | InstancePublicFlags
        );
    }

    /// <summary>
    /// Has the code of a coroutine that ends with a finally block end after that, with a return that nothing gets to.
    /// The methods that MonoMod makes of such code go at the end of each try to after its block
    /// (ILGenerator.BeginFinallyBlock), and the game's Mono takes no method that goes to after its own end ("Invalid
    /// instruction target").
    /// </summary>
    private static void EndAfterBlocks(ILContext il) {
        var last = il.Body.ExceptionHandlers.Where(each => each.HandlerEnd == null).ToList();
        if (last.Count == 0) {
            return;
        }

        var c = new ILCursor(il) { Index = il.Instrs.Count };
        c.Emit(OpCodes.Ldc_I4_0);
        var after = c.Previous;
        c.Emit(OpCodes.Ret);
        foreach (var handler in last) {
            handler.HandlerEnd = after;
        }
    }

    /// <summary>
    /// Has MonoMod go by a copy of a coroutine that ends after its blocks (see <see cref="EndAfterBlocks"/>), if the
    /// coroutine itself does not, where it keeps the method as it was before a hook on it: the copy that it makes by
    /// itself, if it has none yet (Detour), is refused as well, and the hook with it. The hook on the timers of the
    /// room, whose coroutine picks in a loop without an end (see GamePatcher.TimedPicks), was so in every game from
    /// the day that it was made (028bb7a5) to 12-21. The copy goes with the last hook on the method.
    /// </summary>
    private static void BackUpWithAnEnd(MethodInfo method) {
        if (method.GetMethodBody() is not { } body || body.GetILAsByteArray() is not { } code ||
            body.ExceptionHandlingClauses.All(each => each.HandlerOffset + each.HandlerLength < code.Length)) {
            return;
        }

        if (typeof(Detour).GetField("_BackupMethods", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
            is not Dictionary<MethodBase, MethodInfo> backups) {
            Logger.Error($"MonoMod keeps no copies of what it hooks any more; {method.DeclaringType} has no hook");
            return;
        }

        var key = method.GetIdentifiable();
        lock (backups) {
            if (backups.ContainsKey(key)) {
                return;
            }

            using var copy = new DynamicMethodDefinition(method);
            using var il = new ILContext(copy.Definition);
            il.Invoke(EndAfterBlocks);
            backups[key] = copy.Generate().Pin();
        }
    }

    /// <summary>
    /// Has a creature that every game runs by itself set up by what the scene host's game says (see
    /// Entity.OwnThreads.SetUp).
    /// </summary>
    private static void OnBlackThreadSetupThreaded(
        Action<BlackThreadState, bool> orig,
        BlackThreadState self,
        bool isFirst
    ) {
        if (!Entity.OwnThreads.SetUp(self, isFirst, orig)) {
            orig(self, isFirst);
        }
    }

    /// <summary>
    /// A creature that every game runs by itself turns in every game, which the scene host's game tells the others of
    /// (see Entity.OwnThreads.OnTurn).
    /// </summary>
    private static void OnBlackThreadBecomeThreaded(Action<BlackThreadState> orig, BlackThreadState self) {
        Entity.OwnThreads.OnTurn(self, sing: true);
        orig(self);
    }

    /// <inheritdoc cref="OnBlackThreadBecomeThreaded"/>
    private static void OnBlackThreadBecomeThreadedNoSing(Action<BlackThreadState> orig, BlackThreadState self) {
        Entity.OwnThreads.OnTurn(self, sing: false);
        orig(self);
    }

    /// <summary>
    /// Has a creature that every game runs by itself, whose setup waited while it was off, set itself up.
    /// </summary>
    private static void OnBlackThreadOnEnable(Action<BlackThreadState> orig, BlackThreadState self) {
        orig(self);
        Entity.OwnThreads.OnSwitchedOn(self);
    }

    /// <summary>
    /// Has a creature that every game runs by itself count as on screen while it is on the screen of another player in
    /// the room, in every game, which each game turns at once on screen when it comes turned.
    /// </summary>
    private static bool OnBlackThreadIsInActiveRange(Func<BlackThreadState, bool> orig, BlackThreadState self) {
        if (orig(self)) {
            return true;
        }

        if (!Entity.OwnCreatures.Has(self.gameObject)) {
            return false;
        }

        var hero = HeroController.instance;
        var position = (Vector2) self.transform.position;
        var buffer = self.activityRangeBuffer;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || hero != null && player == hero.gameObject) {
                continue;
            }

            var screen = EstimateCameraPosition(player.transform.position, 0f);
            if (Mathf.Abs(position.x - screen.x) <= CameraInfoCache.HalfWidth + buffer.x &&
                Mathf.Abs(position.y - screen.y) <= CameraInfoCache.HalfHeight + buffer.y) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Has the attack of a creature face whom the creature goes after rather than the player of this game: the game
    /// turns it towards the hero as it strikes.
    /// </summary>
    private static void ILBlackThreadDoAttack(ILContext il) {
        try {
            var c = new ILCursor(il);
            var found = 0;
            while (c.TryGotoNext(
                       MoveType.After,
                       i => i.MatchCall(typeof(HeroController), "get_instance"),
                       i => i.MatchCallvirt(typeof(Component), "get_transform")
                   )) {
                c.Emit(OpCodes.Ldarg_0);
                c.Emit(OpCodes.Call, typeof(GamePatcher).GetMethod(
                    nameof(BlackThreadTarget), BindingFlags.NonPublic | BindingFlags.Static
                )!);
                found++;
            }

            if (found == 0) {
                Logger.Warn("The third act's attack no longer reads the hero where it was looked for");
            }
        } catch (Exception e) {
            Logger.Error($"Could not apply ILBlackThreadDoAttack hook: {e}");
        }
    }

    /// <summary>
    /// Has a coroutine of a creature that looks for the hero - whether one stays near enough for it to turn, or is within
    /// reach of its attack - look for a player of the room instead: each time it reads where the hero it kept is, it
    /// asks the method named.
    /// </summary>
    /// <param name="il">The coroutine's MoveNext.</param>
    /// <param name="routine">The coroutine's class.</param>
    /// <param name="targetMethod">The method of this class that answers whom it looks at, from the hero and the state.</param>
    private static void ILBlackThreadRoutine(ILContext il, Type routine, string targetMethod) {
        try {
            var self = routine.GetField("<>4__this", InstanceNonPublicFlags | InstancePublicFlags);
            var heroes = routine.GetFields(InstanceNonPublicFlags | InstancePublicFlags)
                .Where(field => field.Name.StartsWith("<hero>", StringComparison.Ordinal) &&
                                field.FieldType == typeof(Transform))
                .Select(field => field.Name)
                .ToHashSet();
            if (self == null || heroes.Count == 0) {
                Logger.Warn($"The third act's {routine.Name} no longer keeps the hero where it was looked for");
                return;
            }

            var c = new ILCursor(il);
            var found = 0;
            while (c.TryGotoNext(
                       MoveType.After,
                       i => i.MatchLdfld(out var field) && field.DeclaringType.Name == routine.Name &&
                            heroes.Contains(field.Name)
                   )) {
                c.Emit(OpCodes.Ldarg_0);
                c.Emit(OpCodes.Ldfld, self);
                c.Emit(OpCodes.Call, typeof(GamePatcher).GetMethod(
                    targetMethod, BindingFlags.NonPublic | BindingFlags.Static
                )!);
                found++;
            }

            if (found == 0) {
                Logger.Warn($"The third act's {routine.Name} no longer reads the hero where it was looked for");
            }
        } catch (Exception e) {
            Logger.Error($"Could not apply ILBlackThreadRoutine hook: {e}");
        }
    }

    /// <summary>
    /// Has a blow on a creature that every game runs by itself turn it in the scene host's game alone (see
    /// Entity.OwnThreads.HitCounts): the game asks first whether the creature turns, and does nothing for one that
    /// doesn't.
    /// </summary>
    private static void ILBlackThreadHitTurns(ILContext il) {
        try {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(MoveType.After, i => i.MatchLdfld(typeof(BlackThreadState), "isThreaded"))) {
                Logger.Warn("A blow on a third-act creature no longer asks whether it turns where it was looked for");
                return;
            }

            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Call, typeof(Entity.OwnThreads).GetMethod(nameof(Entity.OwnThreads.HitCounts))!);
        } catch (Exception e) {
            Logger.Error($"Could not apply ILBlackThreadHitTurns hook: {e}");
        }
    }

    /// <summary>
    /// Has the attack loop of a creature that every game runs by itself strike by itself in the scene host's game
    /// alone (see Entity.OwnThreads.Decides): the last thing it asks, after whom it goes after stands in its reach with
    /// nothing between, is a roll.
    /// </summary>
    private static void ILBlackThreadDecides(ILContext il, Type routine) {
        try {
            var self = routine.GetField("<>4__this", InstanceNonPublicFlags | InstancePublicFlags);
            var c = new ILCursor(il);
            if (self == null || !c.TryGotoNext(
                    MoveType.After,
                    i => i.MatchCall(out var method) && method.Name == "GetRandomItemByProbabilityFair"
                )) {
                Logger.Warn("The third act's attack loop no longer rolls whether to strike where it was looked for");
                return;
            }

            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Ldfld, self);
            c.Emit(OpCodes.Call, typeof(Entity.OwnThreads).GetMethod(nameof(Entity.OwnThreads.Decides))!);
        } catch (Exception e) {
            Logger.Error($"Could not apply ILBlackThreadDecides hook: {e}");
        }
    }

    /// <summary>
    /// Has a creature that every game runs by itself find a player staying near it in the scene host's game alone (see
    /// Entity.OwnThreads.Nearness), as it waits for one before it turns: every half second it measures how far the
    /// player is, squared.
    /// </summary>
    private static void ILBlackThreadNearness(ILContext il, Type routine) {
        try {
            var self = routine.GetField("<>4__this", InstanceNonPublicFlags | InstancePublicFlags);
            var c = new ILCursor(il);
            if (self == null || !c.TryGotoNext(MoveType.After, i => i.MatchCall(typeof(Vector2), "SqrMagnitude"))) {
                Logger.Warn("The third act's wait no longer measures how far a player is where it was looked for");
                return;
            }

            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Ldfld, self);
            c.Emit(OpCodes.Call, typeof(Entity.OwnThreads).GetMethod(nameof(Entity.OwnThreads.Nearness))!);
        } catch (Exception e) {
            Logger.Error($"Could not apply ILBlackThreadNearness hook: {e}");
        }
    }

    /// <summary>
    /// Whom a creature that every game runs by itself measures from in the scene host's game as it waits for a player
    /// to stay near before it turns: the player of the room nearest to it, so that it turns for whoever stays near, as
    /// the game has it turn for its own player. Any other creature keeps the hero, and so does every other game.
    /// </summary>
    /// <param name="hero">The hero that the game looked for.</param>
    /// <param name="state">The state of the creature.</param>
    private static Transform BlackThreadNearest(Transform hero, BlackThreadState state) {
        if (state == null || !Entity.OwnCreatures.RunsHere(state.gameObject)) {
            return hero;
        }

        var nearest = PlayerTargetRegistry.GetNearestPlayer(state.gameObject);
        return nearest != null ? nearest.transform : hero;
    }

    /// <summary>
    /// Whom a creature that every game runs by itself looks at as it looks for the hero, in the scene host's game by
    /// the one rule for every creature (see MoverTarget): the player it goes after, or else the hero it looked for. In
    /// every other game it looks at whom the scene host's goes after, as it strikes when that one does. Any other
    /// creature keeps the hero.
    /// </summary>
    /// <param name="hero">The hero that the game looked for.</param>
    /// <param name="state">The state of the creature.</param>
    private static Transform BlackThreadTarget(Transform hero, BlackThreadState state) {
        if (state != null && Entity.OwnCreatures.FollowsSceneHost(state.gameObject)) {
            var hostsTarget = GetApprovedEnemyTarget(state.gameObject);
            return hostsTarget != null ? hostsTarget.transform : hero;
        }

        if (state == null || !Entity.OwnCreatures.RunsHere(state.gameObject)) {
            return hero;
        }

        var target = MoverTarget(state.gameObject, "as its third-act state looked for a player");
        return target != null ? target.transform : hero;
    }
}
