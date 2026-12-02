using System;
using UnityEngine;

namespace SSMP.Game.Client;

internal partial class GamePatcher {
    internal static void AnswerWound(GameObject creature, GameObject striker, Action play) {
        var owner = GetEnemyTargetOwner(creature);
        if (owner == null || striker == null || _woundedNow != null) {
            play();
            return;
        }

        if (!PlayerTargetRegistry.CanRetargetTo(striker)) {
            LogRejectedWoundTarget(owner, striker);
            play();
            return;
        }

        AnswerAtStriker(owner, striker, play);
    }
}
