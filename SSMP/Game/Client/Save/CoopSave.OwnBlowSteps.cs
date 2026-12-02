using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The steps of the scene host's at a blow of another player on a thing of a creature that every game runs by itself
/// that takes blows in its own state machine rather than by health, like the crust walls of the coral creature that
/// hides in its crust and the burning parts of the effigy (see HitMachines.CountsHits): the blow comes here as well,
/// as a replay (see CoopHits), which takes the thing where the blow took it there, with what the blow dealt, and the
/// step waits for it, to be taken where the replay leaves the thing waiting for the scene host's way on. Taken as it
/// came, before the replay, the step ran the thing through the states that count the blow, and the replay, made once
/// the thing waited for blows again, counted it once more; a crust wall, which the replay took into the state that
/// looks at where the players are, then waited there for a step that never came, and took no blow of this game's
/// player until the scene host's next (found 11-26). Every later step of the state machine waits behind it, as they
/// came, and they are taken as the replay is made here, but for the next one at a blow, which waits for its own; one
/// whose replay does not come within <see cref="MoveThroughWait"/> is taken then, as the blow here.
///
/// A creature itself takes such a step as it comes, and what the replay of the blow would set off in the same state
/// machine after that, it does not (see <see cref="TookBlowAsThere"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The steps of the scene host's of each state machine that wait for the replay of a blow here, the first at that
    /// blow, as they came (see <see cref="WaitsForReplayedBlow"/>).
    /// </summary>
    private readonly Dictionary<Fsm, CreatureBlowQueue<(ClientPlayerData Player, CoopSaveUpdate Step)>> _stepsForBlows =
        new();

    /// <summary>
    /// The state machine whose steps that waited for the replay of a blow this game takes now, which wait no more.
    /// </summary>
    private Fsm? _takingStepsForBlow;

    /// <summary>
    /// The newest blow of each player at which each state machine took a step of the scene host's as it came.
    /// </summary>
    private readonly AppliedCreatureBlows<Fsm> _blowsAsThere = new();

    /// <summary>
    /// Whether a state machine took the steps of the scene host's at the blow of another player that is played here
    /// now, or at a later one of theirs, as they came, which come before the replay of the blow in the same packet. The
    /// blow set them off there, and sets that state machine off here no more: the count of a boss's stun went by its
    /// two blows for each of the scene host's player's, in the game that follows theirs (207 times in the user's log of
    /// 11-29), and the knight's guard stayed in its block for 8.6 s for a step that the first of the two had taken (the
    /// same, 21:12:01.621).
    /// </summary>
    private bool TookBlowAsThere(Fsm fsm) {
        return CoopHits.IsReplayingPartnersStrike &&
               _blowsAsThere.HasAppliedThrough(
                   fsm, new CreatureBlow(CoopHits.ReplayedStriker, CoopHits.ReplayedStrikeNumber)
               );
    }

    /// <summary>
    /// Whether a step of the scene host's of a state machine waits for the replay of a blow here (see
    /// CoopSave.OwnBlowSteps): one at a blow of another player than this game's, on a thing that takes blows by itself
    /// where it waits for them now or comes back to that by itself, and every one after it. Not one that the thing
    /// took here already, as the replay came first, nor one that the replay left it waiting for.
    /// </summary>
    private bool WaitsForReplayedBlow(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update) {
        if (_takingStepsForBlow == fsm) {
            return false;
        }

        if (_stepsForBlows.TryGetValue(fsm, out var waiting)) {
            waiting.Add((player, update), update.CameAt);
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, which waits behind {waiting.Count - 1} step(s) of that game from a blow " +
                "whose replay has not come here yet"
            );
            return true;
        }

        if (!IsAtOthersBlow(player, update) || _heldOwnSteps.ContainsKey(fsm) || HasOwnStep(fsm, update) ||
            !TakesBlowsItself(fsm)) {
            return false;
        }

        _stepsForBlows[fsm] = new CreatureBlowQueue<(ClientPlayerData Player, CoopSaveUpdate Step)>(
            (player, update), BlowOf(player, update), update.CameAt,
            static entry => IsAtOthersBlow(entry.Player, entry.Step) ? BlowOf(entry.Player, entry.Step) : null
        );
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
            $"{player.Username}'s game at a blow there, and waits in '{fsm.ActiveStateName}' for the replay of the " +
            "blow here, which takes it there"
        );
        return true;
    }

    /// <summary>
    /// Whether a step of the scene host's is at a blow of another player than this game's: of the scene host's player,
    /// or of a third one, whose blow comes here too.
    /// </summary>
    private static bool IsAtOthersBlow(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return update.PartCount == OwnHostStruckPart ||
               update.PartCount == OwnStruckPart && !IsLocalPlayersBlow(sceneHost, update);
    }

    /// <summary>
    /// The blow that a step of the scene host's at a blow was at: the player who struck, and the number of the blow in
    /// their game. A blow sets off more than one step, like the core of the effigy that counts the blow and then turns
    /// from the player, which the scene host's game tells as it takes the blow.
    /// </summary>
    private static CreatureBlow BlowOf(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return update.PartCount == OwnStruckPart
            ? new CreatureBlow((ushort) update.Key, update.Sequence)
            : new CreatureBlow(sceneHost.Id, update.Key);
    }

    /// <summary>
    /// Whether a state machine of a thing with no health of its own takes blows by itself and counts them (see
    /// HitMachines.CountsHits), and waits for one where it is or comes back to waiting for one by itself. Only one
    /// that has started, whose actions are loaded.
    /// </summary>
    private static bool TakesBlowsItself(Fsm fsm) {
        return fsm is { Started: true, ActiveState: { } at, FsmComponent: { } machine } &&
               !machine.TryGetComponent<HealthManager>(out _) && HitMachines.CountsHits(machine) &&
               (HitMachines.ListensForHits(at) ||
                HitMachines.FindOnWay(machine, at, HitMachines.ListensForHits) != null);
    }

    /// <summary>
    /// Takes the steps of the scene host's of each state machine of a thing that waited for the replay of a blow on it,
    /// as it is made here (see <see cref="TookOthersBlow"/>). A replay can be remembered for a later queued blow,
    /// but only the replay of the head blow releases steps before its timeout.
    /// </summary>
    private void TakeStepsForBlow(GameObject struck, ushort striker, uint strike) {
        if (_stepsForBlows.Count == 0) {
            return;
        }

        var replayed = new CreatureBlow(striker, strike);
        using var pending = CreatureReplaySnapshot.Copy(_stepsForBlows);
        foreach (var pair in pending.Items) {
            var fsm = pair.Key;
            if (CreatureReplaySnapshot.IsCurrent(_stepsForBlows, pair) && fsm.FsmComponent != null &&
                fsm.GameObject == struck && pair.Value.OnReplay(replayed)) {
                TakeStepsForBlow(fsm, $"as the replay of blow {strike} of the player {striker} is made here");
            }
        }
    }

    /// <summary>
    /// Takes the steps of the scene host's of a state machine that waited for the replay of a blow, up to the first
    /// later blow whose replay is still missing.
    /// </summary>
    private void TakeStepsForBlow(Fsm fsm, string why) {
        var waiting = _stepsForBlows[fsm];
        if (waiting.IsDraining) {
            return;
        }

        var before = _takingStepsForBlow;
        var generation = _creatureReplayGeneration;
        _takingStepsForBlow = fsm;
        waiting.IsDraining = true;
        try {
            do {
                var steps = waiting.TakeReadySteps();
                if (waiting.Count == 0) {
                    _stepsForBlows.Remove(fsm);
                }

                Logger.Info(
                    $"[Own creatures] '{steps[0].Step.ObjectPath}' takes {steps.Count} step(s) of '{fsm.Name}' of " +
                    $"the scene host's from a blow there, {why}: " +
                    string.Join(", ", steps.Select(each => $"'{each.Step.StateName}'"))
                );
                foreach (var (player, step) in steps) {
                    if (generation != _creatureReplayGeneration) {
                        return;
                    }

                    OnOwnCreature(player, step);
                }
            } while (generation == _creatureReplayGeneration && waiting.HeadReplayed);
        } finally {
            waiting.IsDraining = false;
            _takingStepsForBlow = before;
        }
    }

    /// <summary>
    /// Takes the steps of the scene host's of each state machine whose replay of a blow did not come here within
    /// <see cref="MoveThroughWait"/> of the step at it, the step as the blow here.
    /// </summary>
    private void UpdateStepsForBlows() {
        if (_stepsForBlows.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        using var pending = CreatureReplaySnapshot.Copy(_stepsForBlows);
        foreach (var pair in pending.Items) {
            var fsm = pair.Key;
            if (!CreatureReplaySnapshot.IsCurrent(_stepsForBlows, pair)) {
                continue;
            }

            if (fsm.FsmComponent == null) {
                _stepsForBlows.Remove(fsm);
                continue;
            }

            if (pair.Value.HasTimedOut(now, MoveThroughWait)) {
                TakeStepsForBlow(fsm, $"as no replay of the blow came here within {MoveThroughWait:F0}s");
            }
        }
    }
}
