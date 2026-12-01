using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Skin;
using SSMP.Util;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The end of a boss that takes the player's character over to play itself out, as one does with a parry and a last
/// blow. Each game's boss plays its end on that game's own player's character, so each player plays it with their own
/// (USER 11-26 "各演各的，把本机外的别的人藏起来"): while such an end has the local player's character, the other players'
/// characters and their attacks are hidden here, those of a player who comes in meanwhile too, and nothing is drawn in
/// their look (see <see cref="HeldLook.LocalEnding"/>); they show again once the local player has control again, or the
/// room changes. Nobody is told: each game hides the others by itself.
///
/// An end is an action of a creature's FSM that takes the character's control once the creature has no health left, or
/// a machine of the room that plays the creature's end as the character goes into it (see <see cref="RoomEndings"/>).
/// The game gives control back at the end, and a hit gives it back too, as when the player did not parry in time.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The machines of rooms that play the end of the room's boss, which every game runs by itself, as the local
    /// player's character goes into it: by the scene, the object, its state machine and the first state of the end
    /// (see <see cref="NoteRoomEnding"/>).
    /// </summary>
    private static readonly HashSet<(string Scene, string Object, string Fsm, string State)> RoomEndings = [
        ("Abyss_Cocoon", "Superjump Sequence", "Control", "Lift 1")
    ];

    /// <summary>
    /// Whether the end of a creature has the local player's character, so that the other players are hidden here.
    /// </summary>
    private bool _endingHasLocalPlayer;

    /// <summary>
    /// The characters of the other players and their attacks, hidden while the end of a creature has the local player's
    /// character.
    /// </summary>
    private readonly KeptFromDrawing _othersHidden = new();

    /// <summary>
    /// The handler that hides the other players every frame while such an end lasts, made once.
    /// </summary>
    private Action? _hideOthers;

    /// <summary>
    /// The hooks on taking control from the character, by both ways of taking it. Giving it back is noticed by the hook
    /// of the rooms that wait (see OnRegainControl).
    /// </summary>
    private Hook? _relinquishControlHook;

    private Hook? _relinquishControlNotVelocityHook;

    /// <summary>
    /// Registers the hooks that notice a creature's end taking the local player's character.
    /// </summary>
    private void RegisterEndingHooks() {
        _relinquishControlHook = CreateHook(
            typeof(HeroController).GetMethod("RelinquishControl", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroController>, HeroController>(OnRelinquishControl)
        );
        _relinquishControlNotVelocityHook = CreateHook(
            typeof(HeroController).GetMethod("RelinquishControlNotVelocity", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroController>, HeroController>(OnRelinquishControl)
        );
    }

    /// <summary>
    /// Disposes the hooks of <see cref="RegisterEndingHooks"/>.
    /// </summary>
    private void DeregisterEndingHooks() {
        _relinquishControlHook?.Dispose();
        _relinquishControlHook = null;

        _relinquishControlNotVelocityHook?.Dispose();
        _relinquishControlNotVelocityHook = null;
    }

    /// <summary>
    /// Takes control from the local player's character, and hides the other players here when a creature's end takes
    /// it: an action of the FSM of a creature that has no health left.
    /// </summary>
    private void OnRelinquishControl(Action<HeroController> orig, HeroController self) {
        orig(self);

        if (!_endingHasLocalPlayer && FsmExecutionStack.ExecutingAction != null &&
            FsmExecutionStack.ExecutingFsm is { GameObject: { } owner } fsm &&
            owner.GetComponentInParent<HealthManager>() is { hp: <= 0 } creature &&
            OwnCreatures.Owning(creature.gameObject) != null) {
            HideOthersForEnding(
                $"'{creature.name}', with no health left, took this player's character in '{fsm.ActiveStateName}' of " +
                $"'{fsm.Name}' to play its end"
            );
        }
    }

    /// <summary>
    /// Has the other players hide here while the end of a creature has the local player's character (see
    /// <see cref="HideOthers"/>).
    /// </summary>
    private void HideOthersForEnding(string what) {
        _endingHasLocalPlayer = true;
        HeldLook.StopAll();
        HeldLook.LocalEnding = true;
        _hideOthers ??= HideOthers;
        MonoBehaviourUtil.Instance.OnUpdateEvent += _hideOthers;
        HideOthers();
        Logger.Info($"[Ending] {what}, so the other players hide here until it is over");
    }

    /// <summary>
    /// Has the other players hide here as a machine of the room that plays the end of a creature takes the local
    /// player's character into it (see <see cref="RoomEndings"/>), which no action of the creature's own does: the lost
    /// one of the cocoon, once dead, leaves its end to the sequence of the room, which the player sets off themselves
    /// as they come up to it, and which the game takes the character for as they do.
    /// </summary>
    private void NoteRoomEnding(Fsm fsm, FsmState toState) {
        if (_endingHasLocalPlayer || fsm.GameObject == null ||
            !RoomEndings.Contains((SceneManager.GetActiveScene().name, fsm.GameObject.name, fsm.Name, toState.Name))) {
            return;
        }

        HideOthersForEnding(
            $"'{fsm.GameObject.name}' took this player's character into '{toState.Name}' of '{fsm.Name}' to play " +
            "the end of the boss of the room"
        );
    }

    /// <summary>
    /// Hides the characters of the other players in the room and their attacks this frame, those of a player who came
    /// in meanwhile too, while the end of a creature has the local player's character.
    /// </summary>
    private void HideOthers() {
        _othersHidden.Gather();
        foreach (var player in _playerData.Values) {
            if (player.IsInLocalScene && player.PlayerContainer is { } container) {
                _othersHidden.KeepOff(container, true);
            }
        }

        foreach (var attack in RemoteAttackComponent.Active) {
            _othersHidden.KeepOff(attack.gameObject, true);
        }

        _othersHidden.Apply();
    }

    /// <summary>
    /// Shows the other players again once the end of a creature no longer has the local player's character.
    /// </summary>
    private void StopHidingOthers(string why) {
        if (!_endingHasLocalPlayer) {
            return;
        }

        _endingHasLocalPlayer = false;
        HeldLook.LocalEnding = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= _hideOthers;
        _othersHidden.ShowEverything();
        Logger.Info($"[Ending] The other players show again here: {why}");
    }
}
