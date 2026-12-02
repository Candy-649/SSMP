using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client;

internal partial class GamePatcher {
    private static GameObject? LooksWhereStood(FsmStateAction action) {
        if (Entity.OwnCreatures.TargetStood is not { } stood || Entity.OwnCreatures.TargetThere is not { } seen ||
            action.Fsm?.GameObject is not { } looker || looker == null || action is SetGameObject or GetScale ||
            !LooksOnce(action) || GetFsmActionTarget(looker) != null || GetEnemyTargetOwner(looker) is not { } owner) {
            return null;
        }

        var id = owner.GetInstanceID();
        if (SetOffForPlayer.TryGetValue(id, out var player) && PlayerTargetRegistry.CanRetargetTo(player)) {
            return null;
        }

        return SetOffByEnemy.TryGetValue(id, out var enemy) && enemy != null &&
               Entity.OwnCreatures.Owning(seen.Creature) == enemy ? stood : null;
    }
}
