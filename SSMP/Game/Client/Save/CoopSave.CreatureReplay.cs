using System;
using System.Linq;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private void ResetCreatureReplay() {
        _creatureRecovery.Clear();
        _ownSteps.Clear();
        _ownWays.Clear();
        _blowsAsThere.Clear();
        _keptOwnSteps.Clear();
        _stepsAfterMove.Clear();
        _stepsCame.Clear();
        _stepsForBlows.Clear();
        _waysThrough.Clear();
        _awaitedBlows.Clear();
        _stepsBeforeBlow.Clear();
        _diedOfBlows.Clear();
        _deathsOwed.Clear();
        _wordsAsItComesOut.Clear();
        _partStepsInLeap.Clear();
        _earlyCatches.Clear();
        _earlyHits.Clear();
        _tellsTaken.Clear();
        _ledMovesMet.Clear();
        _earlyLedSteps.Clear();
        _roomPicksTold.Clear();
        _summonWords.Clear();
        ForgetBeatMachines();
        ForgetOwnFollows();
    }

    private void ResetCreatureConnection() {
        ResetCreatureReplay();
        Entity.OwnLosses.Clear();
        _bossPhaseHealth.Clear();
        _ownLeaps.Clear();

        foreach (var tried in _ownTries.Values) {
            tried.Won = false;
            tried.Missed.Clear();
        }
    }

    public void ResumeLocalCreatureMoves() {
        foreach (var fsm in _ledMoves.Keys.ToList()) {
            if (!_ledMoves.TryGetValue(fsm, out var move)) {
                continue;
            }

            if (fsm.FsmComponent == null) {
                _ledMoves.Remove(fsm);
            } else {
                try {
                    EndLedMove(fsm, move, "as this game left the server");
                } catch (Exception e) {
                    LogInteractionError(e);
                }
            }
        }

        try {
            UpdateOwnCreatureHolds();
        } catch (Exception e) {
            LogInteractionError(e);
        }
    }
}
