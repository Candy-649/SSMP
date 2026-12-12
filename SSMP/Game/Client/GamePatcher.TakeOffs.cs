using System;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// A take-off whose landing a plain ray judges: a creature that every game runs by itself (see Entity.OwnCreatures)
/// goes on "next frame" (NextFrameEvent) into a state whose ray looks down for the floor, as the rolling ball of the
/// cog rooms does before it launches ('Roll Start 3' -> 'Roll Start 4', a hop of ~0.55 s) and a creature that bounces
/// as a ball does before it falls again ('Bounce' -> 'Fall 2'). The game's other landing checks (CheckCollisionSide,
/// CheckIsCharacterGrounded) pass over the floor while the body moves up; the ray does not, so when no physics step
/// came between the two frames the body has not left the floor yet, the ray finds it at once and the hop is skipped -
/// more often in the game that draws more frames (the fight of 12-03: her ball skipped 5 hops of 11, the user's 1 of
/// 11), and the two balls ran apart. That next frame now waits, while the body moves up, until the physics has moved
/// it once.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The physics time (Time.fixedTime) at which each such next frame of a creature that every game runs by itself
    /// was last entered.
    /// </summary>
    private static readonly ConditionalWeakTable<NextFrameEvent, StrongBox<float>> TakeOffs = new();

    /// <summary>
    /// The hook on a next frame being entered.
    /// </summary>
    private Hook? _nextFrameEnterHook;

    /// <summary>
    /// The hook on a next frame looking whether its frame has come.
    /// </summary>
    private Hook? _nextFrameUpdateHook;

    /// <summary>
    /// Has a take-off whose landing a plain ray judges wait until the physics has moved the body.
    /// </summary>
    private void RegisterTakeOffHooks() {
        _nextFrameEnterHook = TryCreateHook(
            typeof(NextFrameEvent), nameof(NextFrameEvent.OnEnter), OnNextFrameEventEnter
        );
        _nextFrameUpdateHook = TryCreateHook(
            typeof(NextFrameEvent), nameof(NextFrameEvent.OnUpdate), OnNextFrameEventUpdate
        );
    }

    /// <summary>
    /// Disposes the hooks on a next frame.
    /// </summary>
    private void DisposeTakeOffHooks() {
        _nextFrameEnterHook?.Dispose();
        _nextFrameEnterHook = null;
        _nextFrameUpdateHook?.Dispose();
        _nextFrameUpdateHook = null;
    }

    /// <summary>
    /// Hook on a next frame being entered: notes the physics time if it is a take-off whose landing a plain ray
    /// judges, of a creature that every game runs by itself. An earlier note left behind waits for nothing: the
    /// physics time only grows.
    /// </summary>
    private static void OnNextFrameEventEnter(Action<NextFrameEvent> orig, NextFrameEvent self) {
        orig(self);
        if (Entity.OwnCreatures.Owning(self.Fsm.GameObject) != null && LeadsToFloorRay(self)) {
            TakeOffs.GetOrCreateValue(self).Value = Time.fixedTime;
        }
    }

    /// <summary>
    /// Hook on a next frame looking whether its frame has come: a take-off noted as it was entered waits while no
    /// physics step came since and the body moves up (the speed above which CheckCollisionSide passes over the floor).
    /// </summary>
    private static void OnNextFrameEventUpdate(Action<NextFrameEvent> orig, NextFrameEvent self) {
        if (TakeOffs.TryGetValue(self, out var enteredAt) && Time.fixedTime <= enteredAt.Value &&
            self.Fsm.GameObject.GetComponent<Rigidbody2D>() is { } body && body.linearVelocity.y > 0.001f) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Whether the state a next frame leads to has a plain ray that looks down for something to send its event.
    /// </summary>
    private static bool LeadsToFloorRay(NextFrameEvent action) {
        var to = Array.Find(action.State.Transitions, way => way.EventName == action.sendEvent?.Name)?.ToState;
        return to != null && action.Fsm.GetState(to) is { } next && Array.Exists(
            next.Actions,
            step => step is RayCast2dV2 { Enabled: true } ray && IsEventSet(ray.hitEvent) && ray.direction.Value.y < 0
        );
    }
}
