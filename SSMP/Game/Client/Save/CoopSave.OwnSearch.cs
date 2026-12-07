using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

using Fsm = HutongGames.PlayMaker.Fsm;

internal partial class CoopSave {
    private readonly Dictionary<Fsm, CreatureSearchRound<FsmState>> _silentSearches = new();

    private bool TrySkipSearchStep(Fsm fsm, FsmState to, StepKind kind, Fsm? teller, bool struck) {
        var frame = Time.frameCount;
        var updates = _netClient.UpdateManager;
        if (_silentSearches.TryGetValue(fsm, out var search)) {
            if (!search.Ended) {
                if (search.CanContinue(frame, updates.CoopEventOrder, fsm.ActiveState, to) &&
                    IsSearchStep(fsm, to, kind, teller, struck)) {
                    search.Visit(fsm.ActiveState, to, WorkedWith);
                    return true;
                }

                search.Collect(fsm.ActiveState, WorkedWith);
                search.Ended = true;
                Logger.Info(
                    $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' skipped {search.Rounds} " +
                    $"search rounds of '{fsm.Name}' before '{to.Name}'"
                );
            }

            return false;
        }

        if (_toldInARowOf != (fsm, frame, updates.CoopEventOrder) ||
            !IsSearchStep(fsm, to, kind, teller, struck) || RoundsBefore(fsm, to) is not { Count: > 0 } rounds ||
            rounds.Any(step => CanWaitDuringSearch(step.State)) ||
            !updates.TryTakeBackCoopSaveUpdates(updates.CoopSaveUpdatesSet - rounds[0].WordsBefore, _toldInARowOf.Order)) {
            return false;
        }

        _toldInARow.RemoveRange(_toldInARow.Count - rounds.Count, rounds.Count);
        search = new CreatureSearchRound<FsmState>(to, frame, updates.CoopEventOrder);
        foreach (var before in rounds) {
            search.RecordLoopStep(before.Left, before.State);
            search.Worked.UnionWith(before.SetOnIt);
            search.Collect(before.Left, WorkedWith);
        }

        search.RecordLoopStep(fsm.ActiveState, to);
        search.Collect(fsm.ActiveState, WorkedWith);
        _silentSearches.Add(fsm, search);
        return true;
    }

    private bool IsSearchStep(Fsm fsm, FsmState to, StepKind kind, Fsm? teller, bool struck) {
        return IsSceneHost?.Invoke() == true && !struck && !CoopHits.TakesAnothersBlow && !kind.Hit &&
               !kind.Picks && !kind.Places && !kind.SetOffHere && !kind.ByLocalThing &&
               _dyingOfBlow == null && _toldOnWord == null && (teller == null || teller == fsm) &&
               fsm.ActiveState is { } at && fsm.LastTransition is { } transition && transition.ToState == to.Name &&
               Array.IndexOf(at.Transitions, transition) >= 0 && Searches(at) && Searches(to) &&
               !CanWaitDuringSearch(to) &&
               !OwnCreatures.IsPart(fsm.GameObject) && DancesTo(fsm.GameObject) == null &&
               DyingOf(fsm.GameObject) == null && !LooksAtSilk(to);
    }

    private static bool CanWaitDuringSearch(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && (action is SendEvent send
            ? CreatureSearchAction.CanWait(nameof(SendEvent), send.everyFrame, send.delay?.UseVariable == true,
                send.delay?.Value ?? 0f)
            : CreatureSearchAction.CanWait(action.GetType().Name)));
    }
}
