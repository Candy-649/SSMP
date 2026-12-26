using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What the local player's own state machines tell the rest of the game, rather than through a hit. The signs of a
/// player go to everything in the game that listens for them - the harpoon thrown, a taunt, a bind - and some creatures
/// listen for them: one leaps out of the harpoon's way, and a taunt wakes a resting boss. A creature answers the local
/// player's at once here, and every other game is told of it (see <see cref="PlayerSigns"/> and CoopSave.OwnTells), but
/// the boss of a room not before every player is in its room. What a sign moves of the room's own objects goes the same
/// way in every game (see <see cref="WalkOwnSign"/>). And a part of the room that catches a player, as the strands of
/// one boss do, is set off only by the local player's own body (see <see cref="OnRoomPartTouched"/>).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Registers the hooks on what the local player's state machines tell the rest of the game.
    /// </summary>
    private void RegisterSignalHooks() {
        _hooks.Add(
            typeof(SendEventByNameUpwards).GetMethod(
                nameof(SendEventByNameUpwards.OnEnter), InstanceFlags, null, Type.EmptyTypes, null
            ),
            new Action<Action<SendEventByNameUpwards>, SendEventByNameUpwards>(OnSendEventByNameUpwards)
        );
        _hooks.Add(
            typeof(SendEventToRegister).GetMethod(
                nameof(SendEventToRegister.OnEnter), InstanceFlags, null, Type.EmptyTypes, null
            ),
            new Action<Action<SendEventToRegister>, SendEventToRegister>(OnSendEventToRegister)
        );
        _hooks.Add(
            typeof(Fsm).GetMethod("ProcessEvent", InstanceFlags, null, [typeof(FsmEvent), typeof(FsmEventData)], null),
            new Action<Action<Fsm, FsmEvent, FsmEventData>, Fsm, FsmEvent, FsmEventData>(OnProcessEventInSignWalk)
        );
        foreach (var touch in new[] { "TriggerEnter2D", "TriggerStay2D" }) {
            _hooks.Add(
                typeof(Trigger2dEvent).GetMethod(touch, InstanceFlags, null, [typeof(Collider2D)], null),
                new Action<Action<Trigger2dEvent, Collider2D>, Trigger2dEvent, Collider2D>(OnRoomPartTouched)
            );
        }
    }

    /// <summary>
    /// Something came into what an FSM watches with a trigger: a part of the room that catches the player is set off
    /// only by the local player's own body (see <see cref="Catches.SetsOffRoomPart"/>).
    /// </summary>
    private static void OnRoomPartTouched(
        Action<Trigger2dEvent, Collider2D> orig,
        Trigger2dEvent self,
        Collider2D other
    ) {
        if (Catches.SetsOffRoomPart(self, other)) {
            orig(self, other);
        }
    }

    /// <summary>
    /// An event told to everything in the game that listens for it (SendEventToRegister): one of the signs of a player
    /// that a state machine of the local player tells is heard of them (see <see cref="PlayerSigns.Give"/>), and what
    /// it moves of the room goes the same way in the others' games (see <see cref="WalkOwnSign"/>).
    /// </summary>
    private void OnSendEventToRegister(Action<SendEventToRegister> orig, SendEventToRegister self) {
        if (self.eventName.Value is { } eventName && PlayerSigns.Contains(eventName) && IsLocalPlayers(self.Fsm)) {
            PlayerSigns.Give(() => WalkOwnSign(eventName, () => orig(self)));
        } else {
            orig(self);
        }
    }

    /// <summary>
    /// An event told to an object and everything above it (SendEventByNameUpwards): a bump of the local player moves
    /// the room in the others' games as it does here (see <see cref="BumpSigns"/>).
    /// </summary>
    private void OnSendEventByNameUpwards(Action<SendEventByNameUpwards> orig, SendEventByNameUpwards self) {
        if (self.EventName.Value is { } bump && BumpSigns.Contains(bump) && IsLocalPlayers(self.Fsm)) {
            WalkOwnSign(bump, () => orig(self));
        } else {
            orig(self);
        }
    }

    /// <summary>
    /// Whether a state machine is one of the local player's own, on their character, on a thing that their Knight let
    /// out, or on a part of either.
    /// </summary>
    internal static bool IsLocalPlayers(Fsm? fsm) {
        return fsm?.GameObject is { } owner && owner != null &&
               (LocalKnight.IsPlayerPart(owner.transform) || KnightLook.IsOfHim(owner.transform));
    }
}
