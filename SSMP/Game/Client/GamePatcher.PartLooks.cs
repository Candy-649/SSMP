using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using UnityEngine;

namespace SSMP.Game.Client;

internal partial class GamePatcher {
    private static readonly Dictionary<FsmState, bool> PartLookStates = new();

    internal static GameObject? CreatureThatSetOffPart(GameObject part) {
        if (SetOffByEnemy.Count == 0 || GetEnemyTargetOwner(part) is not { } owner ||
            GetFsmActionTarget(part) != null) {
            return null;
        }

        var id = owner.GetInstanceID();
        if (SetOffForPlayer.TryGetValue(id, out var player) && PlayerTargetRegistry.CanRetargetTo(player)) {
            return null;
        }

        return SetOffByEnemy.TryGetValue(id, out var enemy) && enemy != null ? OwnCreatures.Owning(enemy) : null;
    }

    internal static bool StartsWithPlayerLook(FsmState state) {
        if (PartLookStates.TryGetValue(state, out var looks)) {
            return looks;
        }

        foreach (var action in state.Actions) {
            if (action is { Enabled: true } and not (SetGameObject or GetScale) &&
                ActionRegistry.TargetedFsmActionTypes.Contains(action.GetType().Name) && LooksOnce(action) &&
                LooksAtAPlayerByMake(action)) {
                looks = true;
                break;
            }
        }

        PartLookStates[state] = looks;
        return looks;
    }
}
