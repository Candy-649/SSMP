using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Entity.Action;

internal static partial class FsmReader {
    internal static Dictionary<string, HashSet<string>> ExternalVariableWrites(
        Scene room,
        Func<PlayMakerFSM, bool>? includeWriter = null
    ) {
        var writesByFsm = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var root in room.GetRootGameObjects()) {
            foreach (var machine in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (includeWriter != null && !includeWriter(machine)) {
                    continue;
                }

                foreach (var state in StatesOf(machine)) {
                    foreach (var action in state.Actions) {
                        if (VariableSetOnAnother(action) is not { } written) {
                            continue;
                        }

                        if (!writesByFsm.TryGetValue(written.Fsm, out var variables)) {
                            variables = new HashSet<string>(StringComparer.Ordinal);
                            writesByFsm[written.Fsm] = variables;
                        }

                        variables.Add(written.Variable);
                    }
                }
            }
        }

        return writesByFsm;
    }

    /// <summary>
    /// The states of a state machine of a room, those of its template where it has one: it is built from that only as
    /// it is first switched on (PlayMakerFSM.Init), and holds a stand-in without them until then (review of 26d9231).
    /// </summary>
    private static FsmState[] StatesOf(PlayMakerFSM machine) {
        return machine.FsmTemplate != null ? machine.FsmTemplate.fsm.States : machine.FsmStates;
    }

    /// <summary>
    /// The state machine and the variable of it that an action sets a switch or a number of, or adds to a number of,
    /// on another state machine than its own, or null for an action that sets none.
    /// </summary>
    private static (string Fsm, string Variable)? VariableSetOnAnother(FsmStateAction action) {
        var (fsmName, variableName) = action switch {
            HutongGames.PlayMaker.Actions.SetFsmBool set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.SetFsmInt set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.SetFsmFloat set => (set.fsmName, set.variableName),
            HutongGames.PlayMaker.Actions.FsmIntAdd add => (add.fsmName, add.variableName),
            _ => (null, null)
        };
        return fsmName?.Value is { Length: > 0 } fsm && variableName?.Value is { Length: > 0 } variable
            ? (fsm, variable)
            : null;
    }
}
