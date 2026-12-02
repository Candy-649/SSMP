using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;

namespace SSMP.Game.Client.Save;

internal static class RoomPickPath {
    internal static FsmOwnerDefault[] FindSources(
        FsmState first, Func<FsmStateAction, string?> target, Predicate<FsmState> rests
    ) {
        var found = new HashSet<FsmOwnerDefault>();
        var pending = new Dictionary<string, FsmOwnerDefault>();
        var seen = new HashSet<FsmState>();
        for (var state = first; state != null && seen.Add(state);) {
            foreach (var action in state.Actions) {
                if (!action.Enabled) {
                    continue;
                }

                if (action is GetRandomChild { storeResult: { UseVariable: true, Name.Length: > 0 } kept } pick) {
                    pending[kept.Name] = pick.gameObject;
                    continue;
                }

                if (pending.Count == 0) {
                    continue;
                }

                if (target(action) is { } name && pending.TryGetValue(name, out var source)) {
                    found.Add(source);
                }

                if (action is SetGameObject { variable: { UseVariable: true } destination } copy) {
                    if (copy.gameObject is { UseVariable: true } from && pending.TryGetValue(from.Name, out var copied)) {
                        pending[destination.Name] = copied;
                    } else {
                        pending.Remove(destination.Name);
                    }
                } else {
                    foreach (var written in ToldValues.ObjectsStoredBy(action)) {
                        pending.Remove(written);
                    }
                }
            }

            if (state.Transitions.Length != 1 || rests(state)) {
                break;
            }

            state = state.Transitions[0].ToFsmState;
        }

        return [.. found];
    }
}
