using System;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The cannons that a player climbs into and is shot out of, through the creatures on the way. Every game runs them for
/// its own player alone, so what a shot strikes is struck by that player, as by a tool of theirs (see
/// <see cref="LocalToolComponent"/>). The game doesn't count it as a blow of the hero's, and a blow of the room takes
/// health off a creature only in the scene host's game (see <see cref="TakeLoss"/>), which knows nothing of another
/// player's shot: theirs went through creatures and took nothing off them.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The state machine of a cannon, which switches on what the shot strikes with as it fires.
    /// </summary>
    private const string CannonFsmName = "cannon_control";

    /// <summary>
    /// Registers the hook on what a cannon switches on.
    /// </summary>
    private void RegisterCannonHooks() {
        _hooks.Add(
            typeof(ActivateGameObject).GetMethod(nameof(ActivateGameObject.OnEnter), InstanceFlags),
            new Action<Action<ActivateGameObject>, ActivateGameObject>(OnCannonSwitches)
        );
    }

    /// <summary>
    /// Hook for an action switching an object on or off, which marks what the shot of a cannon strikes with as the
    /// local player's.
    /// </summary>
    private static void OnCannonSwitches(Action<ActivateGameObject> orig, ActivateGameObject self) {
        if (self.Fsm.Name == CannonFsmName && self.Fsm.GetOwnerDefaultTarget(self.gameObject) is { } target &&
            target != null && target.TryGetComponent<DamageEnemies>(out _)) {
            target.AddComponentIfNotPresent<LocalToolComponent>();
        }

        orig(self);
    }
}
