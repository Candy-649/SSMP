using System;
using HutongGames.PlayMaker;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// MonoBehaviour that offers static utilities methods.
/// </summary>
internal class MonoBehaviourUtil : MonoBehaviour {
    /// <summary>
    /// The instance of this class.
    /// </summary>
    public static MonoBehaviourUtil Instance = null!;

    /// <summary>
    /// The handlers of the events below, which keep the time they take for <see cref="FrameWatch"/>.
    /// </summary>
    private readonly TimedEvent _update = new();

    /// <inheritdoc cref="_update"/>
    private readonly TimedEvent _lateUpdate = new();

    /// <inheritdoc cref="_update"/>
    private readonly TimedEvent _fixedUpdate = new();

    /// <summary>
    /// Event that is execute each Unity update tick.
    /// </summary>
    public event Action? OnUpdateEvent {
        add => _update.Add(value);
        remove => _update.Remove(value);
    }

    /// <summary>
    /// Event that is executed each Unity late update tick, which is the last thing that happens before the frame is
    /// drawn.
    ///
    /// For the things that must not be seen even once. Anything undone in the ordinary update is undone before the
    /// rest of the frame runs, so whatever ran after it has the rest of the frame to do it again and be drawn doing
    /// it. Nothing runs after this.
    /// </summary>
    public event Action? OnLateUpdateEvent {
        add => _lateUpdate.Add(value);
        remove => _lateUpdate.Remove(value);
    }

    /// <summary>
    /// Event that is executed each step of physics, before the step moves anything - where the FSMs of the game run
    /// the actions that work in steps of physics, like speeding a body up.
    /// </summary>
    public event Action? OnFixedUpdateEvent {
        add => _fixedUpdate.Add(value);
        remove => _fixedUpdate.Remove(value);
    }

    public void Awake() {
        if (Instance != null) {
            Destroy(this);
            return;
        }

        Instance = this;
    }

    /// <summary>
    /// How many steps of physics the game has taken. What it is for is telling whether something set in motion has
    /// had a chance to move yet: a great deal of the game only moves in a step of physics, so the frame that starts
    /// a movement still has everything standing exactly where it was.
    /// </summary>
    public static uint FixedStep { get; private set; }

    public void Update() {
        FrameWatch.OnFrame(_update, _lateUpdate, _fixedUpdate);
        ClearLeftFsmStack();
        _update.Invoke();
    }

    /// <summary>
    /// Clears what a throw inside a state machine left on PlayMaker's stack of the state machines that run. None runs
    /// between the updates of a frame, so one still on it here was cut off in its run, and every event sent from
    /// outside a state machine named it as its sender for the rest of the session, in every room: the corpse of 0.5.24
    /// that threw as it let its gnat out left its 'Custom Corpse' there in both games (both logs of 11-29 from
    /// 14:23:50), and almost every step of a creature looked told from outside. The games that follow the scene host's
    /// stopped waiting for its steps, and the scene host's dropped what they told it as told twice.
    /// </summary>
    private static void ClearLeftFsmStack() {
        if (FsmExecutionStack.StackCount == 0) {
            return;
        }

        var left = FsmExecutionStack.ExecutingFsm;
        Logger.Warn(
            $"[Fsm] {FsmExecutionStack.StackCount} state machine(s) left on PlayMaker's stack by a throw, " +
            $"'{left?.Name}' of '{(left?.GameObject != null ? left.GameObject.name : "?")}' on top: cleared"
        );
        FsmExecutionStack.Reset();
    }

    public void LateUpdate() {
        _lateUpdate.Invoke();
    }

    public void FixedUpdate() {
        FixedStep++;
        _fixedUpdate.Invoke();
    }
}
