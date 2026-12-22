using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The names by which every game knows each state machine of an object: its own name, and for each one after the first
/// of a name on the object, its number among those of that name in their order on the object, which is the same in
/// every game that loaded the object, after a '#' ("Control#2"). The game finds a state machine by its name among those
/// that are switched on, in the order in which they were switched on, so that one of two of a name was found for the
/// other: a child of the hunters has two called 'Control', and the step of one, taken by its name for the other's,
/// threw (the user's log of 11-29, 20:28:44.516), and what the two rolled and told was counted as one machine's (USER
/// 12-09 "那别的共用名字怎么办（，万一12/11丝之歌dlc出了还有别的类似的咋办", "做吧"). What names a state machine of the
/// room that the code knows by its name alone, like the controller of a kind of fight, names the first of that name.
/// </summary>
internal static class MachineKeys {
    /// <summary>
    /// What stands between the name of a state machine and its number among those of its name on its object.
    /// </summary>
    private const char NumberMark = '#';

    /// <summary>
    /// The state machines of the object looked at now, found without a new list each time.
    /// </summary>
    private static readonly List<PlayMakerFSM> Machines = [];

    /// <summary>
    /// The name by which every game knows a state machine of an object.
    /// </summary>
    public static string Of(PlayMakerFSM machine) {
        machine.GetComponents(Machines);
        try {
            return KeyAt(Machines.IndexOf(machine));
        } finally {
            Machines.Clear();
        }
    }

    /// <summary>
    /// The name by which every game knows the state machine of an object that a state machine is the main one of, or
    /// the name of one that a state of another runs (RunFSM), which is known by its own name.
    /// </summary>
    public static string Of(HutongGames.PlayMaker.Fsm fsm) {
        return fsm.FsmComponent is { } machine && machine != null && machine.Fsm == fsm ? Of(machine) : fsm.Name;
    }

    /// <summary>
    /// What names an action of a state machine of the room in every game: the path of its object, the state machine,
    /// the state, and which of the actions of the state it is.
    /// </summary>
    public static string OfAction(PlayMakerFSM machine, HutongGames.PlayMaker.FsmStateAction action) {
        return $"{ScenePath.Get(machine.transform)}|{Of(machine)}|{action.State.Name}|{PlaceOf(action)}";
    }

    /// <summary>
    /// Which of the actions of its state an action is.
    /// </summary>
    public static int PlaceOf(HutongGames.PlayMaker.FsmStateAction action) {
        return Array.IndexOf(action.State.Actions, action);
    }

    /// <summary>
    /// The state machine of an object that every game knows by a name, of all of them on it, or null.
    /// </summary>
    public static PlayMakerFSM? Find(GameObject gameObject, string key) {
        gameObject.GetComponents(Machines);
        try {
            for (var i = 0; i < Machines.Count; i++) {
                if (KeyAt(i) == key) {
                    return Machines[i];
                }
            }

            return null;
        } finally {
            Machines.Clear();
        }
    }

    /// <summary>
    /// The state machine of an object that every game knows by a name, if it is switched on, as the game finds one by
    /// its name among those (PlayMakerFSM.FindFsmOnGameObject), or null.
    /// </summary>
    public static PlayMakerFSM? FindOn(GameObject gameObject, string key) {
        return Find(gameObject, key) is { isActiveAndEnabled: true } machine ? machine : null;
    }

    /// <summary>
    /// The name by which every game knows the state machine at a place among those of the object looked at now (see
    /// <see cref="Machines"/>).
    /// </summary>
    private static string KeyAt(int index) {
        var name = Machines[index].FsmName;
        var number = 1;
        for (var i = 0; i < index; i++) {
            if (Machines[i].FsmName == name) {
                number++;
            }
        }

        return number == 1 ? name : name + NumberMark + number.ToString(CultureInfo.InvariantCulture);
    }
}
