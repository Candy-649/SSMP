using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What a creature that every game runs by itself switches on of the room for a catch of a player is that player's. The
/// slashes that one boss plays on the player its strands caught hurt "the player" as they start, with no touch: in the
/// game that only follows the catch, where the boss switches them on too, that is the player there, who was not caught
/// (USER 11-08 "每次我被抓她都被抓了", "…然后扣三血", 11-09 "我们两个都有一次被丝母抓人打掉2血", "总之本机自己认吧，没被丝线碰
/// 就不扣血"). Switched on for a catch of another player, what the state machines of the object do to this game's player is
/// kept off them until the object is switched on again or off, and goes by the figure of the player caught where it can
/// (see <see cref="KeptOff"/>): the stand-in of the player whom those slashes cut turns the way that player faces. Not
/// a part of the creature itself, whose own catch keeps itself (see <see cref="KeepOut"/>), nor another creature.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The objects of the room that a creature switched on for a catch of another player, with what of their state
    /// machines is kept off this game's player.
    /// </summary>
    private readonly Dictionary<GameObject, KeptOff> _keptOffForTheCaught = new();

    /// <summary>
    /// Registers the hook on an action switching an object on or off.
    /// </summary>
    private void RegisterCatchThingHook() {
        _hooks.Add(
            typeof(ActivateGameObject).GetMethod(nameof(ActivateGameObject.OnEnter), InstanceFlags),
            new Action<Action<ActivateGameObject>, ActivateGameObject>(OnActivateGameObject)
        );
    }

    /// <summary>
    /// Hook for an action switching an object on or off: what was kept off this game's player in it for an earlier
    /// catch is let back in, and what a catch of another player switches on is kept off them.
    /// </summary>
    private void OnActivateGameObject(Action<ActivateGameObject> orig, ActivateGameObject self) {
        if (_keptOut.Count == 0 && _keptOffForTheCaught.Count == 0 ||
            self.Fsm.GetOwnerDefaultTarget(self.gameObject) is not { } target || target == null) {
            orig(self);
            return;
        }

        if (_keptOffForTheCaught.Remove(target, out var earlier)) {
            earlier.LetBackIn();
        }

        if (!self.activate.Value || !KeepsLocalPlayerOut(self.Fsm, self.State) ||
            target.transform.IsChildOf(self.Fsm.GameObject.transform) || OwnCreatures.Has(target)) {
            orig(self);
            return;
        }

        // Those that ran before start over the moment the object is switched on (Fsm.OnEnable); those that never ran
        // wake as it is switched on, and start after (PlayMakerFSM.Start)
        var caught = FigureCaughtBy(self.Fsm);
        var kept = new KeptOff();
        KeepOffMachines(target, true, kept, caught);
        orig(self);
        KeepOffMachines(target, false, kept, caught);
        if (kept.Count == 0) {
            return;
        }

        _keptOffForTheCaught[target] = kept;
        Logger.Info(
            $"[Own creatures] '{target.name}' is switched on by '{self.State.Name}' of '{self.Fsm.Name}' for a catch " +
            $"of another player, so {kept.Count} action(s) of its state machines keep off the local player until it " +
            "is switched again"
        );
    }

    /// <summary>
    /// Keeps off this game's player what the state machines of an object and under it do to them (see
    /// FsmReader.PlayersOwnActionsOf).
    /// </summary>
    /// <param name="target">The object.</param>
    /// <param name="started">Whether to go through the state machines that ran before, or through those that did not
    /// and are on now.</param>
    /// <param name="kept">What is kept off, which is added to.</param>
    /// <param name="caught">The figure of the player caught.</param>
    private static void KeepOffMachines(GameObject target, bool started, KeptOff kept, GameObject? caught) {
        foreach (var machine in target.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (machine.Fsm.Started != started || !started && !machine.gameObject.activeInHierarchy) {
                continue;
            }

            kept.Keep(FsmReader.PlayersOwnActionsOf(machine.Fsm), caught);
        }
    }
}
