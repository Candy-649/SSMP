using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Parts of a room that a creature tells to go, under the same name in every game. A boss tells the spikes of its room
/// to come up, a spear to fall, a barb that it threw to fly; the part then rolls by itself where it comes up, how long
/// it waits and how it turns. Rolled with each game's own dice, the spikes came up in other places for the two players
/// (FsmScan --hazards, USER 10-13: 先清查，再做对比).
///
/// What something that rolls under a name tells - a creature that every game runs by itself (see OwnCreatures), a
/// machine of the room - rolls under a name made from its own, the same in every game with no word between them (see
/// SharedDice.NextTellName), and so on: a holder that tells its spikes to come up passes the name on. Whom a part looks
/// at is the player that the creature which set it off goes after (GamePatcher.NoteWhatAnEnemySetsOff). A machine that
/// goes by the scene host's rounds is not named: its rounds roll under names of their own (see CoopSave.PacedMachines).
///
/// Which part a creature tells that it picks by where a player is, the scene host's game says (see
/// <see cref="OwnPick"/>).
/// </summary>
internal static class ToldParts {
    /// <summary>
    /// What stands between a name and the path of a part under what was told.
    /// </summary>
    private const char PartStart = '|';

    /// <summary>
    /// The hooks on the actions that tell or broadcast.
    /// </summary>
    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// Whether something went wrong here already and was said in the log, which is said once in each room.
    /// </summary>
    private static bool _failed;

    /// <summary>
    /// Whether a state machine of the room is a controller of a fight that the other game follows in every state, with
    /// the dice of each (see CoopSave.DirectedFights), which is left out: named, it would roll by the name and leave
    /// nothing to follow (set by CoopSave).
    /// </summary>
    public static Func<PlayMakerFSM, bool>? IsFollowedInEveryState { get; set; }

    /// <summary>
    /// Whether a state machine of the room rolls under a name of its own that nothing that tells it replaces, like a
    /// machine that every game runs to a beat of its own (see CoopSave.BeatMachines): named by the tell of a dancer
    /// that its stun sends it, the controller of their fight would roll from the first again (set by CoopSave).
    /// </summary>
    public static Func<PlayMakerFSM, bool>? KeepsOwnName { get; set; }

    /// <summary>
    /// Whether a state machine of the room goes by the rounds of the scene host's (see CoopSave.PacedMachines): each of
    /// its rounds rolls under a name of its own and waits for the host's word, which also brings one that is behind
    /// through the rest of its round, so it is not named here (set by CoopSave).
    /// </summary>
    public static Func<PlayMakerFSM, bool>? IsPaced { get; set; }

    /// <summary>
    /// For an action of a creature that every game runs by itself that tells a part of the room which it picked by
    /// where a player is: true in a game that does not follow the scene host's, which tells it, false in one that does,
    /// which tells the part that the scene host's game picked instead; null for any other action (see
    /// CoopSave.OwnPicks).
    /// </summary>
    public static Func<FsmStateAction, bool?>? OwnPick { get; set; }

    /// <summary>
    /// Tells the others which part of the room an action told just now, which its creature picked by where a player is
    /// (see <see cref="OwnPick"/>).
    /// </summary>
    public static Action<FsmStateAction>? ToldOwnPick { get; set; }

    /// <summary>
    /// Registers the hooks on the actions with which a creature tells something (see <see cref="OwnPick"/>).
    /// </summary>
    public static void RegisterHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        AddHook(typeof(SendEventByName).GetMethod("OnEnter", flags, null, Type.EmptyTypes, null));
        AddHook(typeof(SendEventByNameV2).GetMethod("OnEnter", flags, null, Type.EmptyTypes, null));
        AddHook(typeof(SendEventByNameOnExit).GetMethod("OnExit", flags, null, Type.EmptyTypes, null));
        AddHook(typeof(SendEventToRegister).GetMethod("OnEnter", flags, null, Type.EmptyTypes, null));
        AddHook(typeof(SendEventToRegisterV2).GetMethod("OnEnter", flags, null, Type.EmptyTypes, null));
    }

    /// <summary>
    /// Hooks a method of an action that tells something.
    /// </summary>
    private static void AddHook(MethodInfo? method) {
        if (method == null) {
            Logger.Error("Could not find a method of an action that tells something; what it picks is not shared");
            return;
        }

        try {
            Hooks.Add(new Hook(method, new Action<Action<FsmStateAction>, FsmStateAction>(OnTell)));
        } catch (Exception e) {
            Logger.Error($"Could not hook {method.DeclaringType?.Name}.{method.Name}:\n{e}");
        }
    }

    /// <summary>
    /// Hook on an action that tells something. A part of the room that a creature that every game runs by itself picked
    /// by where a player is, a game that follows the scene host's does not tell, and the scene host's game tells the
    /// others which part it told (see <see cref="OwnPick"/>).
    /// </summary>
    private static void OnTell(Action<FsmStateAction> orig, FsmStateAction self) {
        bool? ownPick = null;
        try {
            ownPick = OwnPick?.Invoke(self);
        } catch (Exception e) {
            SayFailed(e);
        }

        // Told once and at once, it is through as it would have been
        if (ownPick == false) {
            self.Finish();
            return;
        }

        orig(self);
        if (ownPick != true) {
            return;
        }

        try {
            ToldOwnPick?.Invoke(self);
        } catch (Exception e) {
            SayFailed(e);
        }
    }

    /// <summary>
    /// Forgets that something went wrong here, as the room is left.
    /// </summary>
    public static void Forget() {
        _failed = false;
    }

    /// <summary>
    /// Names what an object of the room that rolls under a name tells, after it, in every game alike (see
    /// SharedDice.NextTellName): called as any state machine sends an event to others.
    /// </summary>
    /// <param name="sender">The state machine that sends the event.</param>
    /// <param name="eventTarget">Where it goes.</param>
    public static void PassOn(Fsm sender, FsmEventTarget? eventTarget) {
        if (eventTarget == null || sender.GameObject is not { } senderObject || senderObject == null ||
            !SharedDice.RollsByName(senderObject)) {
            return;
        }

        try {
            if (FindTold(sender, eventTarget) is not { } told) {
                return;
            }

            // What the sender tells itself rolls under its own name already
            told.Machines.RemoveAll(machine => machine.gameObject == senderObject);
            if (!NamesAny(told.Machines) || SharedDice.NextTellName(senderObject) is not { } name) {
                return;
            }

            NameMachines(told, name);
        } catch (Exception e) {
            SayFailed(e);
        }
    }

    /// <summary>
    /// The parts of the room that an event goes to: the object it goes to, and the state machines there, or there and
    /// under it, that take events from it. Those of creatures, and of anything that isn't a part of the room itself,
    /// are left out (see CoopHits.IsRoomObject), and so are a creature that every game runs by itself and its parts,
    /// which roll under names of their own and go after whom the creature goes after (see OwnCreatures): a name that
    /// what tells one of them gave it would take the place of its own, and with it the counts of its rolls and of what
    /// it told. Null if it goes to no object of the room.
    /// </summary>
    private static ToldMachines? FindTold(Fsm sender, FsmEventTarget eventTarget) {
        GameObject? target;
        var children = false;
        string? fsmName = null;
        switch (eventTarget.target) {
            case FsmEventTarget.EventTarget.GameObject:
                target = sender.GetOwnerDefaultTarget(eventTarget.gameObject);
                children = eventTarget.sendToChildren?.Value == true;
                break;
            case FsmEventTarget.EventTarget.GameObjectFSM:
                target = sender.GetOwnerDefaultTarget(eventTarget.gameObject);
                fsmName = eventTarget.fsmName?.Value;
                break;
            case FsmEventTarget.EventTarget.FSMComponent when eventTarget.fsmComponent != null:
                target = eventTarget.fsmComponent.gameObject;
                fsmName = eventTarget.fsmComponent.FsmName;
                break;
            default:
                return null;
        }

        if (target == null || ThrownThings.IsThrown(target)) {
            return null;
        }

        var machines = new List<PlayMakerFSM>();
        foreach (var machine in children
                     ? target.GetComponentsInChildren<PlayMakerFSM>()
                     : target.GetComponents<PlayMakerFSM>()) {
            if (machine == null || fsmName != null && machine.FsmName != fsmName) {
                continue;
            }

            if (CoopHits.IsRoomObject(machine) && IsFollowedInEveryState?.Invoke(machine) != true &&
                KeepsOwnName?.Invoke(machine) != true && !OwnCreatures.RollsUnderPlace(machine.gameObject)) {
                machines.Add(machine);
            }
        }

        return machines.Count == 0 ? null : new ToldMachines(target.transform, machines);
    }

    /// <summary>
    /// Whether any of the state machines rolls by a name it is given here or looks at a player, so that a name goes
    /// with telling them.
    /// </summary>
    private static bool NamesAny(List<PlayMakerFSM> machines) {
        foreach (var machine in machines) {
            if (SharedDice.Rolls(machine) && !IsPacedMachine(machine) || SharedDice.Aims(machine)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state machine of the room goes by the rounds of the scene host's (see <see cref="IsPaced"/>).
    /// </summary>
    private static bool IsPacedMachine(PlayMakerFSM machine) => IsPaced?.Invoke(machine) == true;

    /// <summary>
    /// Has the objects of the state machines that were told something roll under names made from a name and where each
    /// is under what was told, but for those that go by the scene host's rounds. Each name is logged, so that the logs
    /// of two games show whether a part picked under the same name in both (USER 12-05 "你这个日志怎么总是有东西记不下
    /// 来": the pins that a boss had its machine cast came out otherwise in 5 of 27 casts on 12-03, with no name logged).
    /// </summary>
    /// <param name="told">What was told.</param>
    /// <param name="name">The name.</param>
    private static void NameMachines(ToldMachines told, string name) {
        GameObject? last = null;
        foreach (var machine in told.Machines) {
            var gameObject = machine.gameObject;
            if (gameObject == last || !SharedDice.Rolls(machine) || IsPacedMachine(machine)) {
                continue;
            }

            last = gameObject;
            var partName = name + PartStart + PathUnder(machine.transform, told.Target);
            SharedDice.RollByName(gameObject, partName);
            Logger.Info($"[Told parts] '{ScenePath.Get(machine.transform)}' rolls under '{partName}' from now on");
        }
    }

    /// <summary>
    /// The path of a part under what was told, by the names of the objects between them, each numbered after the
    /// earlier siblings of its name (see ScenePath); empty for that itself. Parts of one name told at once each roll
    /// under a name of their own.
    /// </summary>
    private static string PathUnder(Transform part, Transform target) {
        if (part == target) {
            return "";
        }

        var names = new List<string>();
        for (var current = part; current != null && current != target; current = current.parent) {
            names.Add(ScenePath.GetIndexedName(current));
        }

        names.Reverse();
        return string.Join("/", names);
    }

    /// <summary>
    /// Says in the log, once in each room, that naming what a creature told went wrong.
    /// </summary>
    private static void SayFailed(Exception e) {
        if (_failed) {
            return;
        }

        _failed = true;
        Logger.Error($"Could not name what a creature told:\n{e}");
    }

    /// <summary>
    /// The object an event went to, and the state machines of the room there that take events from it.
    /// </summary>
    private sealed class ToldMachines(Transform target, List<PlayMakerFSM> machines) {
        public Transform Target { get; } = target;
        public List<PlayMakerFSM> Machines { get; } = machines;
    }
}
