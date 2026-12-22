using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Hooks;

/// <summary>
/// The hooks that one part of the mod sets on methods of the game, and takes off together. One whose method the game
/// does not have, or that does not go on it, is told in the log, and the others are set all the same (as with
/// <see cref="Util.PartSteps"/>). Of two hooks on one method, the one that was set later runs first.
/// </summary>
internal sealed class HookSet {
    /// <summary>
    /// The binding flags for the methods of the game, whoever may call them.
    /// </summary>
    private const BindingFlags AnyFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                          BindingFlags.NonPublic;

    /// <summary>
    /// The hooks that are set, in the order they were.
    /// </summary>
    private readonly List<IDisposable> _hooks = [];

    /// <summary>
    /// Runs a handler in the place of a method of the game.
    /// </summary>
    /// <param name="method">The method, or null if the game has none like it.</param>
    /// <param name="handler">The handler, which takes the method to go on with first.</param>
    /// <param name="without">What does not work without the hook, for the log.</param>
    /// <returns>Whether the hook is set.</returns>
    public bool Add(MethodBase? method, Delegate handler, string? without = null) {
        if (method == null) {
            return Tell(method, handler.Method, without);
        }

        try {
            _hooks.Add(new Hook(method, handler));
            return true;
        } catch (Exception e) {
            return Tell(method, handler.Method, without, e);
        }
    }

    /// <inheritdoc cref="Add(MethodBase?, Delegate, string?)"/>
    /// <param name="type">The type that has the method, or null if the game has none like it.</param>
    /// <param name="name">The name of the method.</param>
    /// <param name="handler">The handler, which takes the method to go on with first.</param>
    /// <param name="takes">What the method takes, where the type has more than one of the name.</param>
    public bool Add(Type? type, string name, Delegate handler, params Type[] takes) {
        return Add(Find(type, name, takes), handler);
    }

    /// <summary>
    /// Changes the code of a method of the game.
    /// </summary>
    /// <param name="method">The method, or null if the game has none like it.</param>
    /// <param name="change">What changes its code.</param>
    /// <param name="without">What does not work without the change, for the log.</param>
    /// <returns>Whether the code is changed.</returns>
    public bool Change(MethodBase? method, ILContext.Manipulator change, string? without = null) {
        if (method == null) {
            return Tell(method, change.Method, without);
        }

        try {
            _hooks.Add(new ILHook(method, change));
            return true;
        } catch (Exception e) {
            return Tell(method, change.Method, without, e);
        }
    }

    /// <inheritdoc cref="Change(MethodBase?, ILContext.Manipulator, string?)"/>
    /// <param name="type">The type that has the method, or null if the game has none like it.</param>
    /// <param name="name">The name of the method.</param>
    /// <param name="change">What changes its code.</param>
    /// <param name="takes">What the method takes, where the type has more than one of the name.</param>
    public bool Change(Type? type, string name, ILContext.Manipulator change, params Type[] takes) {
        return Change(Find(type, name, takes), change);
    }

    /// <summary>
    /// Changes the code of a coroutine of the game, which is not in the method that starts it.
    /// </summary>
    /// <param name="type">The type that has the method that starts the coroutine.</param>
    /// <param name="name">The name of that method.</param>
    /// <param name="change">What changes the code of the coroutine.</param>
    /// <returns>Whether the code is changed.</returns>
    public bool ChangeRoutine(Type type, string name, ILContext.Manipulator change) {
        return Change(Find(type, name, [])?.GetStateMachineTarget(), change);
    }

    /// <summary>
    /// Takes all of the hooks off again.
    /// </summary>
    public void TakeOff() {
        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
    }

    /// <summary>
    /// Finds a method of the game by its name, and tells in the log where the type has none of it, or more than one.
    /// </summary>
    private static MethodInfo? Find(Type? type, string name, Type[] takes) {
        try {
            var method = takes.Length == 0
                ? type?.GetMethod(name, AnyFlags)
                : type?.GetMethod(name, AnyFlags, null, takes, null);
            if (method == null) {
                Logger.Error($"Could not find {type?.FullName ?? "the type"}#{name}");
            }

            return method;
        } catch (AmbiguousMatchException) {
            Logger.Error($"There is more than one {type?.FullName}#{name}");
            return null;
        }
    }

    /// <summary>
    /// Tells in the log that a hook is not set.
    /// </summary>
    /// <returns>False, as the hook is not set.</returns>
    private static bool Tell(MethodBase? method, MethodInfo by, string? without, Exception? e = null) {
        var loss = without ?? "it was not hooked";
        Logger.Error(
            method == null
                ? $"Could not find the method for {by.Name}; {loss}"
                : $"Could not hook {method.DeclaringType?.FullName}#{method.Name} for {by.Name}; {loss}:\n{e}"
        );
        return false;
    }
}
