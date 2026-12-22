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
    private readonly Dictionary<Fsm, List<(ClientPlayerData Player, CoopSaveUpdate Step)>> _stepsForBlows = new();

    /// <summary>
    /// The state machine whose steps that waited for the replay of a blow this game takes now, which wait no more.
    /// </summary>
    private Fsm? _takingStepsForBlow;

    /// <summary>
    /// The newest blow of another player at which each state machine took a step of the scene host's as it came: the
    /// player who struck, and the number of the blow in their game (see <see cref="TookBlowAsThere"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (ushort Striker, ulong Strike)> _blowsAsThere = new();

    /// <summary>
    /// Whether a state machine took the steps of the scene host's at the blow of another player that is played here
    /// now, or at a later one of theirs, as they came, which come before the replay of the blow in the same packet. The
    /// blow set them off there, and sets that state machine off here no more: the count of a boss's stun went by its
    /// two blows for each of the scene host's player's, in the game that follows theirs (207 times in the user's log of
    /// 11-29), and the knight's guard stayed in its block for 8.6 s for a step that the first of the two had taken (the
    /// same, 21:12:01.621).
    /// </summary>
    private bool TookBlowAsThere(Fsm fsm) {
        return Blow.Now is { Told: not null, Number: > 0 } blow && _blowsAsThere.TryGetValue(fsm, out var taken) &&
               taken.Striker == blow.Player && blow.Number <= taken.Strike;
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
            waiting.Add((player, update));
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

        _stepsForBlows[fsm] = [(player, update)];
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
            $"{player.Username}'s game at a blow there, and waits in '{fsm.ActiveStateName}' for the replay of the " +
            "blow here, which takes it there"
        );
        return true;
    }

    /// <summary>
    /// Whether a step of the scene host's is at a blow of another player than this game's: of the scene host's player,
    /// or of a third one, whose blow comes here too. Not one that the scene host's game took at the word of another
    /// game, which has no number (see CoopHits.TakesAnothersBlow): no replay of a blow comes for that.
    /// </summary>
    private static bool IsAtOthersBlow(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return update.PartCount == OwnHostStruckPart && update.Key > 0 ||
               update.PartCount == OwnStruckPart && !IsLocalPlayersBlow(sceneHost, update);
    }

    /// <summary>
    /// The blow that a step of the scene host's at a blow was at: the player who struck, and the number of the blow in
    /// their game. A blow sets off more than one step, like the core of the effigy that counts the blow and then turns
    /// from the player, which the scene host's game tells as it takes the blow.
    /// </summary>
    private static (ushort Striker, ulong Strike) BlowOf(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return update.PartCount == OwnStruckPart ? ((ushort) update.Key, update.Sequence) : (sceneHost.Id, update.Key);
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
                Entity.Action.FsmReader.StatesAfter(at).Any(HitMachines.ListensForHits));
    }

    /// <summary>
    /// Takes the steps of the scene host's of each state machine of a thing that waited for the replay of a blow on it,
    /// as it is made here (see <see cref="TookOthersBlow"/>): only that blow's, by the player who struck and its
    /// number, which a step at another blow waits for no more. Freed by another player's blow whose replay came first,
    /// the step went into the state that that replay left the thing waiting in, the scene host's step at that blow
    /// then found it past there, and the replay of the blow of the step, which came later, left it waiting there for
    /// a step that never came (review of 638a2ec).
    /// </summary>
    private void TakeStepsForBlow(GameObject struck, ushort striker, uint strike) {
        if (_stepsForBlows.Count == 0) {
            return;
        }

        foreach (var fsm in _stepsForBlows.Keys.ToList()) {
            var (player, step) = _stepsForBlows[fsm][0];
            if (fsm.GameObject == struck && BlowOf(player, step) == (striker, strike)) {
                TakeStepsForBlow(fsm, $"as the replay of blow {strike} of the player {striker} is made here");
            }
        }
    }

    /// <summary>
    /// Takes the steps of the scene host's of a state machine that waited for the replay of a blow, as they came, up to
    /// the first one at another blow, which waits for its own.
    /// </summary>
    private void TakeStepsForBlow(Fsm fsm, string why) {
        var steps = _stepsForBlows[fsm];
        _stepsForBlows.Remove(fsm);
        var blow = BlowOf(steps[0].Player, steps[0].Step);
        var count = 1;
        while (count < steps.Count && (!IsAtOthersBlow(steps[count].Player, steps[count].Step) ||
                                       BlowOf(steps[count].Player, steps[count].Step) == blow)) {
            count++;
        }

        Logger.Info(
            $"[Own creatures] '{steps[0].Step.ObjectPath}' takes {count} step(s) of '{fsm.Name}' of the scene host's " +
            $"from a blow there, {why}: " + string.Join(", ", steps.Take(count).Select(
                each => $"'{each.Step.StateName}'"
            ))
        );
        var before = _takingStepsForBlow;
        _takingStepsForBlow = fsm;
        try {
            for (var i = 0; i < count; i++) {
                OnOwnCreature(steps[i].Player, steps[i].Step);
            }
        } finally {
            _takingStepsForBlow = before;
        }

        // The next one at a blow waits for its own replay, with those after it
        if (count < steps.Count) {
            _stepsForBlows[fsm] = steps.GetRange(count, steps.Count - count);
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
        foreach (var fsm in _stepsForBlows.Keys.ToList()) {
            if (!_stepsForBlows.TryGetValue(fsm, out var steps)) {
                continue;
            }

            if (fsm.FsmComponent == null) {
                _stepsForBlows.Remove(fsm);
                continue;
            }

            if (now - steps[0].Step.CameAt >= MoveThroughWait) {
                TakeStepsForBlow(fsm, $"as no replay of the blow came here within {MoveThroughWait:F1}s");
            }
        }
    }
}
