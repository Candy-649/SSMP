using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Diag = SSMP.Logging.Diag;

namespace SSMP.Game.Client.Save;

using Fsm = HutongGames.PlayMaker.Fsm;

internal partial class CoopSave {
    /// <summary>
    /// The last steps of the state machines of the creatures that every game runs by itself, the last one last.
    /// </summary>
    private readonly Dictionary<Fsm, List<OwnStep>> _ownSteps = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that wait here for a step of the scene host's,
    /// with the state each waits in (see OnOwnCreatureStep).
    /// </summary>
    private readonly Dictionary<Fsm, string> _heldOwnSteps = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that took a step here that a blow set off, of
    /// this game's player or another's as it came, or a hurt of a player (see CoopSave.OwnHits), and go on from there
    /// by themselves until they next wait for a step of the scene host's (see TakeOwnStep).
    /// </summary>
    private readonly HashSet<Fsm> _ownWays = new();
    private readonly Dictionary<Fsm, HashSet<string>> _statesBehind = new();
    private readonly Dictionary<Fsm, int> _cameInFrame = new();
    private readonly Dictionary<Fsm, (FsmState Check, Rigidbody2D Body, Vector2 Speed)> _heldStill = new();

    /// <summary>
    /// The steps of the scene host's, with whose game they came from, that a state machine of a creature that every
    /// game runs by itself gets to here by itself from where it is, or is told to go to once another one of its
    /// creature gets to a step of its own (see <see cref="ToldOnTheWay"/>), the first first, as long as it has not got
    /// to them (see <see cref="KeepOwnStep"/>), with whether it got to each by itself from where it was as it came.
    /// </summary>
    private readonly Dictionary<Fsm, List<(ClientPlayerData Player, CoopSaveUpdate Step, bool ByItself)>>
        _keptOwnSteps = new();

    /// <summary>
    /// Whether this game takes the steps of the scene host's that a state machine kept (see
    /// <see cref="TakeKeptSteps"/>).
    /// </summary>
    private bool _takingKeptSteps;

    /// <summary>
    /// The steps of the scene host's, with whose game they came from, that came for a state machine of a creature that
    /// every game runs by itself while it was still on its way to steps of the scene host's that it gets to by itself
    /// (see <see cref="_keptOwnSteps"/>), or to where that one was (see <see cref="StillOnItsWay"/>), from the first
    /// one that it does not get to by itself on, as they came, with what that game told of what its steps did there,
    /// and every step after them of the creature's other state machines and of its parts: it plays its move through,
    /// and takes them then (see <see cref="KeepsForAfterMove"/>). A creature has them for one of its state machines at
    /// a time.
    /// </summary>
    private readonly Dictionary<Fsm, List<(ClientPlayerData Player, CoopSaveUpdate Step)>> _stepsAfterMove = new();

    /// <summary>
    /// The state of the last step of each state machine of a creature that every game runs by itself that came from
    /// each player's game, as the scene host's, and when it came here (see <see cref="AcceptCreatureStep"/>).
    /// </summary>
    private readonly CreatureStepHistory<ushort> _stepsCame = new();
    private int _nextCreatureStep;

    /// <summary>
    /// How long after a step of the scene host's came here, in seconds of real time, a state machine of a creature
    /// that every game runs by itself that gets to it by itself may still be on its way to it: later than that, the
    /// creature is set onto the scene host's latest (see <see cref="UpdateKeptSteps"/>). A move that the game plays
    /// by itself ends within moments, and one that has not by then waits in a state for what does not come here, like
    /// a place that it never gets to (review of 06e0bad), and a game that stopped for a moment is that much behind
    /// from then on (USER 11-23 "迟了1秒就直接跳到房主传过来最新的状态"). For as long may one be on its way to where the scene
    /// host's was as it took the step (see <see cref="StillOnItsWay"/>).
    /// </summary>
    private const float MoveThroughWait = 1f;

    /// <summary>
    /// Whether this game takes the steps of the scene host's that a state machine kept for after its move (see
    /// <see cref="UpdateStepsAfterMove"/>).
    /// </summary>
    private bool _takingStepsAfterMove;

    /// <summary>
    /// Whether this game sets a creature onto the scene host's latest steps, a second behind them (see
    /// <see cref="UpdateKeptSteps"/>): none of them is kept to be got to by itself, nor waits for a move.
    /// </summary>
    private bool _settingOntoLatest;

    /// <summary>
    /// While this game sets a creature onto the scene host's latest steps: the last of them of each state machine of
    /// the creature and of its parts, and apart from it its last pick, which play as the game has them (see
    /// <see cref="EnterQuietOnTheWay"/>).
    /// </summary>
    private readonly HashSet<CoopSaveUpdate> _lastSteps = new();

    /// <summary>
    /// The state machines that this game set on their way into the last of the scene host's latest steps (see
    /// <see cref="_lastSteps"/>), or that got to its state by themselves, what they go to from there on playing as
    /// the game has it.
    /// </summary>
    private readonly HashSet<Fsm> _atLastStep = new();

    /// <summary>
    /// How many states that play as the game has them, one inside another, this game takes state machines into as it
    /// sets them through steps of the scene host's one after another (see <see cref="EnterQuietOnTheWay"/>): what
    /// such a state sets off in other state machines as it starts plays so too.
    /// </summary>
    private int _playingAsIs;

    /// <summary>
    /// The kinds of actions that play a sound once, which is heard over every other one, or shake the camera, that a
    /// state leaves out where this game sets a state machine through it on its way to a later step of the scene
    /// host's (see <see cref="EnterQuietOnTheWay"/>). Not those that play a sound on a source of the creature's own,
    /// which the next play of it starts over, nor a loop, which goes on after the state.
    /// </summary>
    private static readonly HashSet<string> NoisesOnTheWay = [
        "PlayAudioEvent", "PlayAudioEventV2", "PlayAudioEventRandom", "PlayAudioEventRandomV2",
        "PlayAudioEventRandomBool", "PlayRandomAudioClipTable", "PlayRandomAudioClipTableV2",
        "PlayRandomAudioClipTableV3", "AudioPlayerOneShot", "AudioPlayerOneShotSingle", "AudioPlayerOneShotSingleV2",
        "AudioPlayRandom", "AudioPlayRandomSingle", "AudioPlayRandomVoice", "AudioPlayRandomVoiceFromTable",
        "AudioPlayRandomVoiceFromTableV2", "AudioPlayRandomVoiceFromTableBool", "PlayOneShotOnAudioSource",
        "PlaySound", "PlayRandomSound", "LimitedPlayAudioClipSpawn", "DoCameraShake", "DoCameraShakeV2",
        "DoCameraShakeV3", "DoCameraShakeV4", "DoCameraShakeRepeating", "DoCameraShakeRepeatingV2",
        "CameraRumbleSequence"
    ];

    /// <summary>
    /// The steps of the scene host's that a state machine of a creature that every game runs by itself went on its way
    /// into through a state between, which does its part over a while and has not finished into the step yet (see
    /// OnOwnCreature).
    /// </summary>
    private readonly Dictionary<Fsm, CoopSaveUpdate> _waysThrough = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that a blow of this game's player set off on a
    /// way of their own here, in a game that follows the scene host's, with until when, in unscaled time, the steps of
    /// the scene host's of them are from before the blow there (see <see cref="AwaitsLocalBlow"/>), the number of the
    /// blow (CoopHits.LocalStrikeNumber), which the answer of that game names: an answer to an earlier blow is from
    /// before this one there, and the state that the blow set it off into here, the first of its way, into which a
    /// blow there turns it only from some states (see <see cref="CanTurnInto"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (float Until, uint Strike, string Into)> _awaitedBlows = new();

    /// <summary>
    /// The newest step of the scene host's of each state machine in <see cref="_awaitedBlows"/> that was let go of as
    /// from before the blow there, with whose game it came from: taken as the wait for the answer runs out with no
    /// answer, as the scene host's creature, in which the blow set nothing off there, went on meanwhile, and a state
    /// machine here waited for the step after it (review of 45dad32).
    /// </summary>
    private readonly Dictionary<Fsm, (ClientPlayerData Player, CoopSaveUpdate Step)> _stepsBeforeBlow = new();

    /// <summary>
    /// How long, in seconds, the steps of the scene host's of a state machine that a blow of this game's player set off
    /// on a way of its own are taken for steps from before the blow there, at the most (see
    /// <see cref="AwaitsLocalBlow"/>): the scene host's game has the blow a round trip later, and answers it with a
    /// step of its own, unless the blow sets nothing off there, and then tells that it is through with it (see
    /// TellStrikeDone). This is for a word that never comes, and none can come while the link is held up, which is not
    /// counted: the boss of the stage, killed by the user as the link broke for 11.7 s, was set back by the steps from
    /// before, which came in a lump as it was back, into the whirlwind that it was killed in, 25.1 away, and flew and
    /// died once more (the user's log of 11-29, 21:09:50.822).
    /// </summary>
    private const float LocalBlowAnswerWait = 1f;

    /// <summary>
    /// How long, in seconds, nothing has come of a player in the room (see ClientPlayerData.HeardAt), or what was sent
    /// to the server has not been taken in there, for the link to count as held up for
    /// <see cref="LocalBlowAnswerWait"/>. The link of the player whose server it is, to their own server, never is.
    /// </summary>
    private const double LinkHeldUpAfter = 0.5;

    private ulong _creatureReplayGeneration;

    private void ResetCreatureReplay() {
        _creatureReplayGeneration++;
        foreach (var held in _heldStill.Values) {
            if (held.Body != null && held.Body.linearVelocity == Vector2.zero) {
                held.Body.linearVelocity = held.Speed;
            }
        }

        _heldStill.Clear();
        _cameInFrame.Clear();
        foreach (var leap in _ownLeaps.Values) {
            leap.Steps.Clear();
            leap.Latest = null;
            leap.Host = null;
        }

        _creatureRecovery.Clear();
        _keptOwnSteps.Clear();
        _stepsAfterMove.Clear();
        _stepsHeldInMove.Clear();
        _stepsCame.BeginReplay();
        _stepsForBlows.Clear();
        _waysThrough.Clear();
        _awaitedBlows.Clear();
        _diagAwaitedSince.Clear();
        _stepsBeforeBlow.Clear();
        _deathsOwed.Clear();
        _wordsAsItComesOut.Clear();
        _earlyCatches.Clear();
        _earlyHits.Clear();
        _earlyLedSteps.Clear();
        ForgetOwnFollows();
    }

    private void ResetCreatureScene() {
        RevealRoomCreatureLooks();
        ResetCreatureReplay();
        _ownSteps.Clear();
        _ownWays.Clear();
        _statesBehind.Clear();
        _ownSwitches.Clear();
        _comersBeforeCheck.Clear();
        _blowsAsThere.Clear();
        _diedOfBlows.Clear();
        _tellsTaken.Clear();
        _ledMovesMet.Clear();
        _roomPicksTold.Clear();
        _summonWords.Clear();
        ForgetBeatMachines();
        ForgetPartLooks();
    }

    private void ResetCreatureConnection() {
        ResetCreatureScene();
        _stepsCame.Clear();
        Entity.OwnLosses.Clear();
        _bossPhaseHealth.Clear();
        _ownLeaps.Clear();

        foreach (var tried in _ownTries.Values) {
            tried.Won = false;
            tried.Missed.Clear();
        }
    }

    public void ResumeLocalCreatureMoves() {
        var generation = _creatureReplayGeneration;
        using var pending = CreatureReplaySnapshot.Copy(_ledMoves);
        foreach (var pair in pending.Items) {
            if (generation != _creatureReplayGeneration) {
                return;
            }

            if (!CreatureReplaySnapshot.IsCurrent(_ledMoves, pair)) {
                continue;
            }

            var (fsm, move) = pair;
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

    /// <summary>
    /// The creatures that every game runs by itself which died in another player's game, or were dead there as the
    /// local player came in, while they were not out here, with the word of it (see <see cref="UpdateDeathsOwed"/>).
    /// </summary>
    private readonly Dictionary<GameObject, (ClientPlayerData Player, CoopSaveUpdate Word)> _deathsOwed = new();

    /// <summary>
    /// Has the creatures that died in another player's game while they were not out here die here as they come out,
    /// and those whose cage had the local player as they let go of them, by the word that told of it (see
    /// <see cref="OnOwnCreature"/>).
    /// </summary>
    private void UpdateDeathsOwed() {
        if (_deathsOwed.Count == 0) {
            return;
        }

        using var pending = CreatureReplaySnapshot.Copy(_deathsOwed);
        foreach (var pair in pending.Items) {
            var creature = pair.Key;
            if (creature != null &&
                (!creature.activeInHierarchy || ArenaCoop.WaitsForItsWave(creature) || CagesLocalPlayer(creature))) {
                continue;
            }

            if (!CreatureReplaySnapshot.IsCurrent(_deathsOwed, pair)) {
                continue;
            }

            _deathsOwed.Remove(creature!);
            if (creature != null) {
                OnOwnCreature(pair.Value.Player, pair.Value.Word);
            }
        }
    }

    /// <summary>
    /// Lets the creatures that wait here for a step of the scene host's go on once this game runs the room, as the
    /// scene host left it: each takes its state again, which decides once more where it goes. What it waited at had
    /// told it once, like a roll of its next move, and would not again.
    /// </summary>
    private void UpdateOwnCreatureHolds() {
        if (_heldOwnSteps.Count == 0 ||
            !SceneAuthority.CanResumeHeldCreatures(_netClient.IsConnected, OwnCreatures.SceneRole?.Invoke())) {
            return;
        }

        var generation = _creatureReplayGeneration;
        using var pending = CreatureReplaySnapshot.Copy(_heldOwnSteps);
        foreach (var pair in pending.Items) {
            if (generation != _creatureReplayGeneration) {
                return;
            }

            if (!CreatureReplaySnapshot.IsCurrent(_heldOwnSteps, pair)) {
                continue;
            }

            var fsm = pair.Key;
            _heldOwnSteps.Remove(fsm);
            if (fsm.FsmComponent == null || fsm.ActiveStateName != pair.Value) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] '{fsm.FsmComponent.gameObject.name}' takes '{pair.Value}' of '{fsm.Name}' again by " +
                "itself, as this game runs the room now"
            );
            fsm.SetStateAsItRuns(pair.Value);
        }
    }

    /// <summary>
    /// Whether a step of the scene host's of a state machine comes from before a blow of this game's player that set it
    /// off on a way of its own here (see _awaitedBlows): until the scene host's game answers the blow with a step that
    /// it set off there, or tells that it is through with the blow (see <see cref="TakeStrikeDone"/>), or for
    /// <see cref="LocalBlowAnswerWait"/> where neither comes, after which the newest of them is taken (see
    /// <see cref="UpdateAwaitedBlows"/>), or a later one as it comes. Such a step is let go of where a blow there can
    /// turn the creature from its state into what the blow set off here (see <see cref="CanTurnInto"/>), as that is
    /// this game's to play (USER 11-17 "本地化就是为了让自己的怪是活的"): the boss at the end of the second act, killed
    /// by the user's blow here, rose and roared once more, moved 14 units, and two of its blades set off to strike, by
    /// steps of its fight that Luminary's game took in the 0.36 s before it had the blow (the user's log of 11-21,
    /// 21:52:36.194 to 36.656).
    /// </summary>
    private void DiagAwaitEnded(Fsm fsm, string how) {
        if (!_diagAwaitedSince.Remove(fsm, out var since)) return;
        Diag.Log($"blow await {how}: '{fsm.GameObject?.name}'/'{fsm.Name}' after {Time.unscaledTime - since:F3}s");
    }

    private bool AwaitsLocalBlow(Fsm fsm) {
        if (!_awaitedBlows.TryGetValue(fsm, out var awaited)) {
            return false;
        }

        if (Time.unscaledTime < awaited.Until) {
            return true;
        }

        _awaitedBlows.Remove(fsm);
        DiagAwaitEnded(fsm, "timed out");
        _stepsBeforeBlow.Remove(fsm);
        return false;
    }

    /// <summary>
    /// Whether anything, a blow among them, can turn a state machine from a state into another at once: by a way on
    /// from that state or from any (see <see cref="_awaitedBlows"/>). The map seller goes into 'Stun Damage' only from
    /// 'Stunned', and into 'Defeat Start' from any state.
    /// </summary>
    private static bool CanTurnInto(Fsm fsm, string from, string into) {
        return fsm.GetState(from).Transitions.Concat(fsm.GlobalTransitions).Any(way => way.ToState == into);
    }

    /// <summary>
    /// Lets the state machines of a creature that died in another game wait no longer for the answer of the scene
    /// host's game to a blow of this game's player (see <see cref="_awaitedBlows"/>), nor keep what that game did
    /// before it had the blow, which is from before the death. Where each of two players killed it in their own game,
    /// that game has no answer to the blow, and as it was through with the blow, the creature went from its death here
    /// into what it had done there last before (review of a9a34d8).
    /// </summary>
    private void ForgetAwaitedBlows(GameObject creature) {
        foreach (var fsm in _awaitedBlows.Keys.ToList()) {
            if (fsm.FsmComponent != null && OwnCreatures.Owning(fsm.GameObject) == creature) {
                _awaitedBlows.Remove(fsm);
                _diagAwaitedSince.Remove(fsm);
                _stepsBeforeBlow.Remove(fsm);
            }
        }
    }

    /// <summary>
    /// Has each state machine whose wait for the answer to a blow of this game's player ran out with no answer take the
    /// newest step of the scene host's that was let go of meanwhile (see <see cref="_stepsBeforeBlow"/>).
    /// </summary>
    private void UpdateAwaitedBlows() {
        if (_awaitedBlows.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var heldUp = IsCreatureLinkHeldUp(now);
        using var pending = CreatureReplaySnapshot.Copy(_awaitedBlows);
        foreach (var pair in pending.Items) {
            if (heldUp) {
                _awaitedBlows[pair.Key] = pair.Value with { Until = now + LocalBlowAnswerWait };
                continue;
            }

            if (now < pair.Value.Until || !CreatureReplaySnapshot.IsCurrent(_awaitedBlows, pair)) {
                continue;
            }

            _awaitedBlows.Remove(pair.Key);
            DiagAwaitEnded(pair.Key, "timed out");
            if (!_stepsBeforeBlow.Remove(pair.Key, out var newest)) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] '{newest.Step.ObjectPath}' had no answer of {newest.Player.Username}'s game to the " +
                $"blow of this game's player in {LocalBlowAnswerWait:F0}s, and takes the newest step of " +
                $"'{pair.Key.Name}' that it let go of meanwhile, '{newest.Step.StateName}'"
            );
            OnOwnCreature(newest.Player, newest.Step);
        }
    }

    private bool IsCreatureLinkHeldUp(float now) {
        if (_netClient.UpdateManager.UntakenSeconds > LinkHeldUpAfter) {
            return true;
        }

        foreach (var id in _checkedMembers) {
            if (_playerData.TryGetValue(id, out var member) && member.IsInLocalScene &&
                now - member.HeardAt > LinkHeldUpAfter) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tells the members in the room that this game, the scene host's, is through with a blow or touch of another
    /// player on a creature that every game runs by itself, or on a part of it, after the steps that it set off here,
    /// if any (see <see cref="OwnStrikeDonePart"/>). A blow that came after the creature had left what it set off in
    /// the game of the player who struck, like a stun that a blow of this game's player had ended, set off nothing
    /// here, and that game waited for an answer for a second, its creature held in the stun: the map seller that the
    /// user struck at 16:42:26.849, which Luminary's blow had woken at 26.899 there, rose only at 27.850 in the user's
    /// game and leapt 14 units, and the boss at the end of the second act, struck at 16:32:00.807, lay there until
    /// 01.807, while its hands struck from both sides by Luminary's steps (the user's log of 11-22; USER
    /// "第一次晕的时候针出了从两边射的招式", "那为啥不告诉我醒了啊", "可是为什么怪本身会多晕一秒").
    /// </summary>
    /// <param name="struck">What the blow or touch reached.</param>
    /// <param name="striker">The player who struck.</param>
    /// <param name="strike">The number of the strike in the game of that player.</param>
    private void TellStrikeDone(GameObject struck, ushort striker, uint strike) {
        if (!OwnCreatures.RunsHere(struck) || OwnCreatures.Owning(struck) is not { } creature) {
            return;
        }

        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(creature),
            PartCount = OwnStrikeDonePart,
            Key = striker,
            Sequence = strike
        });
    }

    /// <summary>
    /// The scene host's game is through with a blow of a player on a creature that every game runs by itself (see
    /// <see cref="TellStrikeDone"/>), after the steps that it set off there, which came before. If the blow was this
    /// game's player's, each state machine that still waits for an answer to that blow, by its number, had none, and
    /// takes the newest step of the scene host's that it let go of meanwhile, as when the wait runs out (see
    /// <see cref="UpdateAwaitedBlows"/>). One that waits for a later blow waits on: the word of the first of two blows
    /// let go of the wait for the second, and the step of that game from before the second played over what it set
    /// off here (review of f2a55f9).
    /// </summary>
    private void TakeStrikeDone(ClientPlayerData player, CoopSaveUpdate update) {
        if (_awaitedBlows.Count == 0 || !IsLocalPlayersBlow(player, update)) {
            return;
        }

        foreach (var pair in _awaitedBlows.ToList()) {
            if (pair.Value.Strike != update.Sequence) {
                continue;
            }

            var fsm = pair.Key;
            _awaitedBlows.Remove(fsm);
            DiagAwaitEnded(fsm, "answered");
            if (!_stepsBeforeBlow.Remove(fsm, out var newest)) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] '{newest.Step.ObjectPath}' had all that {player.Username}'s game set off by blow " +
                $"{update.Sequence} of this game's player, and takes the newest step of '{fsm.Name}' that it let go " +
                $"of meanwhile, '{newest.Step.StateName}'"
            );
            OnOwnCreature(newest.Player, newest.Step);
        }
    }

    /// <summary>
    /// Keeps a step of the scene host's that a state machine gets to here by itself from where it is, until it does
    /// (see <see cref="ReachKeptStep"/>), to be taken as it came before a later step that it does not get to by itself
    /// (see <see cref="TakeKeptSteps"/>).
    /// </summary>
    private void KeepOwnStep(Fsm fsm, ClientPlayerData player, CoopSaveUpdate update) {
        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            kept = [];
            _keptOwnSteps[fsm] = kept;
        }

        kept.Add((player, update, Reaches(fsm, update.StateName, [])));
    }

    /// <summary>
    /// A state machine got by itself to the state of a step of the scene host's that it kept, which goes, with those
    /// before it: the step, or null if it kept none.
    /// </summary>
    private CoopSaveUpdate? ReachKeptStep(Fsm fsm, string stateName) {
        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            return null;
        }

        var index = kept.FindIndex(each => each.Step.StateName == stateName);
        if (index < 0) {
            return null;
        }

        var step = kept[index].Step;
        kept.RemoveRange(0, index + 1);
        if (kept.Count == 0) {
            _keptOwnSteps.Remove(fsm);
        }

        return step;
    }

    /// <summary>
    /// Takes the steps of the scene host's that a state machine kept, as it was to get to them by itself and has not
    /// (see <see cref="KeepOwnStep"/>), one after another as they came, before a step that it does not get to by
    /// itself, once it does not get to them by itself any more, or goes on a way of its own from a blow or a hurt
    /// here: while it is on its way to them, it plays its move through, and that step waits (see
    /// <see cref="KeepsForAfterMove"/>). Many come at once after a stall of the network, and the state machine, a
    /// moment behind, was set straight to the later one where it goes round in a part of it with that one (see
    /// WalkInto), past the states that it was to go through by itself: the map seller went past the one where she sets
    /// herself to go home, and waited for good for a step of her fight in a game whose fight was over (the user's log
    /// of 11-21, 21:42:03). The states that it is set through on the way make no noise (see
    /// <see cref="EnterQuietOnTheWay"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="takes">Which of them to take, up to the first that it does not, or null for all of them.</param>
    private void TakeKeptSteps(Fsm fsm, Func<CoopSaveUpdate, bool>? takes = null) {
        if (_takingKeptSteps || !_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            return;
        }

        if (takes == null) {
            Logger.Info(
                $"[Own creatures] '{fsm.GameObject.name}' takes {kept.Count} step(s) of '{fsm.Name}' of the scene " +
                "host's that it was to get to by itself, as they came: " +
                string.Join(", ", kept.Select(each => $"'{each.Step.StateName}'"))
            );
        }

        var generation = _creatureReplayGeneration;
        _takingKeptSteps = true;
        try {
            // One that is taken may take the state machine on by itself into the state of the next, which then goes
            // (see ReachKeptStep; review of a0d1558: it was taken again)
            while (generation == _creatureReplayGeneration && _keptOwnSteps.TryGetValue(fsm, out kept) &&
                   takes?.Invoke(kept[0].Step) != false) {
                var (player, step, _) = kept[0];
                kept.RemoveAt(0);
                if (kept.Count == 0) {
                    _keptOwnSteps.Remove(fsm);
                }

                OnOwnCreature(player, step);
            }
        } finally {
            _takingKeptSteps = false;
        }
    }

    /// <summary>
    /// Whether a step of the scene host's that a blow set off there leads straight out of the state that a state
    /// machine is in here: the blow cut that state short there, and the step is taken at once, also where the state
    /// machine would get to it by itself in its time. A boss that a blow of the scene host's player woke from its rest
    /// rested on here to the end of the rest, 0.3 s behind from there on, and was put into the air of its next jump as
    /// it left the ground; others rested on for up to a second (the user's log of 11-29, 20:58:45.754: 25 of the steps
    /// at blows there were kept so for longer than a tenth of a second).
    /// </summary>
    private static bool CutShortThere(Fsm fsm, CoopSaveUpdate update) {
        return update.PartCount is OwnStruckPart or OwnHostStruckPart && fsm.ActiveState is { } at &&
               Array.Exists(at.Transitions, each => each.ToState == update.StateName);
    }

    /// <summary>
    /// Keeps a step of the scene host's that a state machine does not get to by itself while it is still on its way
    /// to steps of the scene host's before it that it gets to by itself (see <see cref="KeepOwnStep"/>), with every
    /// step after it of the creature's state machines and of its parts, as they came, until it is through its move
    /// here (see <see cref="UpdateStepsAfterMove"/>), or is set onto them a second after the first of the steps
    /// before it came (see <see cref="UpdateKeptSteps"/>), and every blow of another player on its creature too (see
    /// CoopHits.WaitsForAMove). Taken
    /// as it came, after the steps before it, all at once, the map seller, still in the air in her stomp here a moment
    /// behind, was put down where the scene host's had landed, 6.7 away, and set into her next move (Luminary's log of
    /// 11-22, 20:39:03.332; USER 11-23 "都说了多少遍了让客机一招演完，怎么还会有沙克拉被直接拉到地上的道理？"). So does one that
    /// is still on its way to where the scene host's was (see <see cref="StillOnItsWay"/>). Not one on a way of its own
    /// from a blow or a hurt here, nor one that does not get to the first of the steps before it by itself any more,
    /// whose steps are taken as they came at once (see <see cref="TakeKeptSteps"/>). Whether it keeps the step.
    /// </summary>
    private bool KeepsForAfterMove(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update) {
        if (_takingKeptSteps || _settingOntoLatest || update.PartCount == OwnToldPart || _ownWays.Contains(fsm)) {
            return false;
        }

        if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
            if (!StillOnItsWay(fsm, update)) {
                return false;
            }

            _stepsAfterMove[fsm] = [(player, update)];
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, {update.StayedThere:F2}s after it went to '{update.LeftThere}' there, " +
                $"where it has been for {TimeIn(fsm.ActiveState):F2}s here, still on its way: it plays that " +
                "through first"
            );
            return true;
        }

        if (!ReachesByItself(fsm, kept[0].Step.StateName)) {
            return false;
        }

        // Behind one that another state machine of the creature is on its way to tell it (see ToldOnTheWay), only the
        // steps of this one wait, and the creature goes on: the whole brawler of the coral would have waited, and the
        // blows on it, up to 0.3 s, for its breaking of the spikes to be told (review of 410e06d). Not one at a blow,
        // whose replay comes here right after it, and would set this one off as well (see CoopSave.OwnBlowSteps): those
        // before it go with it, as they came
        if (!Reaches(fsm, kept[0].Step.StateName, [])) {
            if (update.PartCount is OwnStruckPart or OwnHostStruckPart) {
                return false;
            }

            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, which waits here until it is told to go to '{kept[0].Step.StateName}', a " +
                "step there before it"
            );
            KeepOwnStep(fsm, player, update);
            return true;
        }

        _stepsAfterMove[fsm] = [(player, update)];
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' went to '{update.StateName}' of '{fsm.Name}' in " +
            $"{player.Username}'s game, which it does not get to by itself, while it is still on its way here to " +
            $"'{kept[0].Step.StateName}', a step there before it: it plays its move through first"
        );
        return true;
    }

    /// <summary>
    /// Notes of a step of the scene host's that came here the step of its state machine that came before it, with how
    /// long after that it came: as long as the scene host's creature was in the state between them (see
    /// <see cref="StillOnItsWay"/>).
    /// </summary>
    private bool AcceptCreatureStep(ClientPlayerData player, CoopSaveUpdate update) {
        int? number = update.FlagValues.Count == 1 ? update.FlagValues[0] : null;
        if (update.PartCount == OwnPickPart) {
            return _stepsCame.TryRecordPick(player.Id, number);
        }

        if (!IsCreatureStateStep(update)) {
            return true;
        }

        if (!_stepsCame.TryRecord(player.Id, update.Scene, update.ObjectPath, update.FsmName, number,
                update.StateName, update.CameAt, out var previous)) {
            return false;
        }

        if (previous is { } last) {
            update.LeftThere = last.State;
            update.StayedThere = update.CameAt - last.At;
        }

        return true;
    }

    private static bool IsCreatureStateStep(CoopSaveUpdate update) =>
        update.Kind == CoopSaveUpdateKind.OwnCreature &&
        update.PartCount is 0 or OwnToldPart or OwnStruckPart or OwnHostStruckPart;

    /// <summary>
    /// Whether a creature that every game runs by itself is still on its way here, in the state that its state machine
    /// is in, to where the scene host's was as it took a step out of that state: far from there, it goes there at
    /// speed, and has not been in the state for as long as that one was. It plays that through before it takes the
    /// step, which cut its way short and put it there: of the 208 times that a creature was put more than 3 away in the
    /// logs of 11-29, 72 were out of a state that it had not been in for as long, as with a boss's jump of 0.4 s, to
    /// the end of which it was put as it began, 7.4 away (the user's log, 20:58:48.355; USER 11-23 "都说了多少遍了让客机一招演完").
    /// Not one that waits for the step, nor one out of sight here, nor one that catches a player with it (see
    /// <see cref="IsOfACatch"/>), nor one that keeps after a player, which goes by where that one is all along (see
    /// CoopSave.OwnFollows).
    /// </summary>
    private bool StillOnItsWay(Fsm fsm, CoopSaveUpdate step) {
        if (step.PartCount != 0 || fsm.ActiveState is not { } state || state.Name != step.LeftThere ||
            TimeIn(state) >= step.StayedThere || Time.unscaledTime - step.CameAt >= MoveThroughWait ||
            _heldOwnSteps.ContainsKey(fsm) || OwnCreatures.IsPart(fsm.GameObject) || KeepsAfterAPlayer(state) ||
            !MovesAt(fsm, step) || StaysWhereItIs(fsm, step) || IsOfACatch(fsm, step) || IsUnseen(fsm.GameObject) ||
            !fsm.GameObject.TryGetComponent<Rigidbody2D>(out var body)) {
            return false;
        }

        var way = new Vector2(step.Values[0], step.Values[1]) - (Vector2) fsm.GameObject.transform.position;
        return body.linearVelocity.magnitude >= RunsPastSpeed && Vector2.Dot(body.linearVelocity, way) > 0f;
    }

    /// <summary>
    /// How long a state machine has been in a state that it is in, in seconds of real time, as the steps of the scene
    /// host's come. The time that the game keeps of a state stands still once its actions are through, and while the
    /// game does.
    /// </summary>
    private static float TimeIn(FsmState state) {
        return FsmTime.RealtimeSinceStartup - state.RealStartTime;
    }

    /// <summary>
    /// Sets each creature that every game runs by itself, one of whose state machines has not got by itself to the
    /// first of the steps of the scene host's that it kept within <see cref="MoveThroughWait"/> of when that step
    /// came, onto the scene host's latest: that state machine onto those steps, and then every step of the creature
    /// that waited for its move (see <see cref="KeepsForAfterMove"/>), as they came, none of them kept to be got to
    /// by itself again nor waiting for a move (USER 11-23 "删掉等人吧，还是最简单的两道，一招演完立刻演下一招，和迟了1秒
    /// 就直接跳到房主传过来最新的状态"), with no noise on the way to the last of them of each state machine (see
    /// <see cref="EnterQuietOnTheWay"/>). The silk boss waited 4.5 s in its lift for a moment of a look that never
    /// came, with the steps there that it was to get to by itself kept, before a step came that it does not get to
    /// by itself, and 4.7 s more as that step and those after it, taken at the second of the move, waited once more
    /// behind the steps kept (the user's log of 11-23, 20:07:35.161 to 20:07:45.367). Not one that plays a move
    /// here by itself (see <see cref="PlaysOwnMove"/>), which goes on from the latest of the steps that come
    /// meanwhile once it is through: taken, the steps that it kept took the place of that one, as they came before
    /// it, and it went on from an older one (review of c0764ad).
    /// </summary>
    private void UpdateKeptSteps() {
        if (_keptOwnSteps.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var generation = _creatureReplayGeneration;
        using var pending = CreatureReplaySnapshot.Copy(_keptOwnSteps.Keys);
        foreach (var fsm in pending.Items) {
            if (generation != _creatureReplayGeneration) {
                break;
            }

            if (fsm.FsmComponent == null) {
                _keptOwnSteps.Remove(fsm);
                continue;
            }

            // Set onto the latest, another state machine of the creature may have got to its own as well
            if (!_keptOwnSteps.TryGetValue(fsm, out var kept)) {
                continue;
            }

            // One that waits here for the scene host's step out of where it is gets to none of them by itself (see
            // ReachesByItself). Nor does one that another one was to tell the first of them, which is past that here
            // and told it where it did not hear it, or was taken elsewhere, nor one whose next step came behind one
            // that it was told (see KeepsForAfterMove)
            var holds = _heldOwnSteps.TryGetValue(fsm, out var heldIn);
            var cutShort = CutShortThere(fsm, kept[0].Step);
            var toldNoMore = !kept[0].ByItself && !holds && !ReachesByItself(fsm, kept[0].Step.StateName);
            var decision = CreatureStepOrder.DecideKeptStep(
                holds, cutShort, toldNoMore, now - kept[0].Step.CameAt, MoveThroughWait
            );
            if (decision == KeptCreatureStep.Wait) {
                CatchUpBehind(fsm, kept[0].Step);
                continue;
            }

            if (PlaysOwnMove(fsm)) {
                continue;
            }

            // It has got to the state here that a blow there cut short for the first of them. Or the step out came
            // while it was still on its way to where it waits, and was kept, as another way leads there that it takes
            // by itself: the scene host's skater turned at the end of its skim, which the skater here, still skimming,
            // would get to by itself through a bump at a wall; at the end of its skim it waited for the scene host's
            // step out for a second, in 30 of the 45 times in four minutes that it was set onto the scene host's latest
            // (Luminary's log of 11-28, 16:26:40.200). Or another state machine of the creature told it to go there now
            // (see ToldOnTheWay). It takes the step, before those that wait for a move of the creature (review of
            // 510bb37: it went behind them, and was taken after them), as the game has it, and gets to the rest of them
            // by itself as before, where it does
            if (decision == KeptCreatureStep.TakeFirst) {
                Logger.Info(
                    $"[Own creatures] '{kept[0].Step.ObjectPath}' " + (holds
                        ? $"waits in '{heldIn}' of '{fsm.Name}' for the scene host's step, which came already as one " +
                          $"that it was to get to by itself, and goes to '{kept[0].Step.StateName}'"
                        : $"goes to '{kept[0].Step.StateName}' of '{fsm.Name}', a step of the scene host's that it " +
                          "was to get to by itself, as " + (cutShort
                              ? $"a blow cut '{fsm.ActiveStateName}' short there"
                              : $"nothing is on its way to tell it so in '{fsm.ActiveStateName}'"))
                );
                _takingStepsAfterMove = true;
                _playingAsIs++;
                try {
                    TakeKeptSteps(
                        fsm,
                        step => _heldOwnSteps.ContainsKey(fsm) || CutShortThere(fsm, step) ||
                                (holds || toldNoMore) && !ReachesByItself(fsm, step.StateName)
                    );
                } finally {
                    _takingStepsAfterMove = false;
                    _playingAsIs--;
                }

                continue;
            }

            Logger.Info(
                $"[Own creatures] '{kept[0].Step.ObjectPath}' did not get to '{kept[0].Step.StateName}' of " +
                $"'{fsm.Name}' by itself within {MoveThroughWait:F0}s of when it came, and is set onto the scene " +
                "host's latest"
            );
            List<(ClientPlayerData Player, CoopSaveUpdate Step)> after =
                PlaysMoveThrough(fsm.GameObject) is { } waiting && _stepsAfterMove.Remove(waiting, out var queued)
                    ? queued
                    : [];
            // The last word of each state machine of the creature and of its parts, and apart from it its last pick,
            // which tells a part of the room and takes the state machine nowhere (review of 4362d0d: the step into
            // the state that picks, which the creature stayed in, made no sound, as the pick was the last word)
            var lastOf = new Dictionary<(string, string, bool), CoopSaveUpdate>();
            foreach (var step in kept.Select(each => each.Step).Concat(after.Select(each => each.Step))) {
                lastOf[(step.ObjectPath, step.FsmName, step.PartCount == OwnPickPart)] = step;
            }

            _lastSteps.UnionWith(lastOf.Values);
            _takingStepsAfterMove = true;
            _settingOntoLatest = true;
            try {
                TakeKeptSteps(fsm);
                foreach (var (player, step) in after) {
                    if (generation != _creatureReplayGeneration) {
                        break;
                    }

                    OnOwnCreature(player, step);
                }
            } finally {
                _takingStepsAfterMove = false;
                _settingOntoLatest = false;
                _lastSteps.Clear();
                _atLastStep.Clear();
            }
        }
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself plays a move here by itself, a leap, a
    /// strike back, a catch, a talk or the rest of a move after a hurt. Parts of such creatures and state machines
    /// belonging to a creature holding a player also defer scene host steps (see TakeStepsHeldInMove).
    /// </summary>
    private bool PlaysOwnMove(Fsm fsm) {
        return _ownLeaps.ContainsKey(fsm) ||
               OwnCreatures.Owning(fsm.GameObject) is { } owner &&
               (OwnCreatures.IsPart(fsm.GameObject) && InOwnLeap(owner) || HoldsAPlayer(owner));
    }

    /// <summary>
    /// Whether a state that a state machine of a creature that every game runs by itself goes to is that of the last
    /// of the scene host's latest words of it that this game sets the creature onto, a pick aside (see
    /// <see cref="_lastSteps"/>).
    /// </summary>
    private bool IsLastStepState(Fsm fsm, FsmState state) {
        var place = OwnCreatures.PlaceOf(fsm.GameObject);
        return _lastSteps.Any(
            last => last.PartCount != OwnPickPart && last.ObjectPath == place && last.FsmName == fsm.Name &&
                    last.StateName == state.Name
        );
    }

    /// <summary>
    /// Takes a word of what a step of the scene host's did there, a catch, a strike back, a hurt of a player or a pick,
    /// which, as the last of the scene host's latest words of its state machine that this game sets the creature onto
    /// (see <see cref="_lastSteps"/>), plays as the game has it, with what it sets off (see
    /// <see cref="EnterQuietOnTheWay"/>).
    /// </summary>
    private void TakeWhatStepDid(CoopSaveUpdate update, Action take) {
        if (!_lastSteps.Contains(update)) {
            take();
            return;
        }

        _playingAsIs++;
        try {
            take();
        } finally {
            _playingAsIs--;
        }
    }

    /// <summary>
    /// Lets a state machine go to a state as the game has it, but while this game sets state machines through steps
    /// of the scene host's one after another in a frame, those that they kept to get to by themselves (see
    /// <see cref="TakeKeptSteps"/>) and those up to the latest, a second behind it (see
    /// <see cref="UpdateKeptSteps"/>): a state on the way, which the next step takes it out of at once, plays no sound
    /// once and shakes no camera (see <see cref="NoisesOnTheWay"/>), as the sounds of all of them would come at once
    /// and their shakes pile up (USER 11-23 "那就把声音和震屏关了"). The last of the latest steps of each state machine
    /// plays as the game has it, from the way into it on, or from where it gets to its state by itself (see
    /// <see cref="_atLastStep"/>), and so do a word of what a step did there that is the last (see
    /// <see cref="TakeWhatStepDid"/>), a move that this game plays by itself, the steps after which wait for its end
    /// (see <see cref="PlaysOwnMove"/>), a step that a state machine kept and waits for now, or that a blow there cut
    /// its state short for (see <see cref="UpdateKeptSteps"/>), and what such a state sets off in other state machines
    /// as it starts. What a state on the way sets off in a part stays as quiet as it.
    /// </summary>
    private void EnterQuietOnTheWay(Action<Fsm, FsmState> orig, Fsm fsm, FsmState toState) {
        if (_playOn?.Fsm == fsm) {
            _playedOn.Add(toState.Name);
        }

        if (!_takingKeptSteps && !_settingOntoLatest && _playOn == null && _gettingUpFrom == null) {
            orig(fsm, toState);
            return;
        }

        if (_playOn == null && _gettingUpFrom == null &&
            (_playingAsIs > 0 || _atLastStep.Contains(fsm) || PlaysOwnMove(fsm))) {
            _playingAsIs++;
            try {
                orig(fsm, toState);
            } finally {
                _playingAsIs--;
            }

            return;
        }

        var muted = new List<FsmStateAction>();
        foreach (var action in toState.Actions) {
            if (action.Enabled && NoisesOnTheWay.Contains(action.GetType().Name)) {
                action.Enabled = false;
                muted.Add(action);
            }
        }

        try {
            orig(fsm, toState);
        } finally {
            foreach (var action in muted) {
                action.Enabled = true;
            }
        }
    }

    /// <summary>
    /// Has each state machine that plays its move through here take the steps of the scene host's that came meanwhile
    /// (see <see cref="KeepsForAfterMove"/>), as they came, a frame after it got by itself to the last of the steps
    /// before them, outside of the step of its state machine (USER 11-23 "一招演完立刻演下一招"), or once it is no longer on
    /// its way to where that one was as it took the first of them (see <see cref="StillOnItsWay"/>). One that went on a
    /// way of its own from a blow or a hurt here meanwhile, or that does not get to the first of those by itself any
    /// more, takes them now as well, after those, as before (see <see cref="TakeKeptSteps"/>), and one that does not
    /// get to those in time is set onto them and these (see <see cref="UpdateKeptSteps"/>). Where one of them is a
    /// step that a state machine of the creature gets to by itself again, the rest wait once more.
    /// </summary>
    private void UpdateStepsAfterMove() {
        if (_stepsAfterMove.Count == 0) {
            return;
        }

        var generation = _creatureReplayGeneration;
        using var pending = CreatureReplaySnapshot.Copy(_stepsAfterMove);
        foreach (var pair in pending.Items) {
            if (generation != _creatureReplayGeneration) {
                break;
            }

            if (!CreatureReplaySnapshot.IsCurrent(_stepsAfterMove, pair)) {
                continue;
            }

            var fsm = pair.Key;
            if (fsm.FsmComponent == null) {
                _stepsAfterMove.Remove(fsm);
                continue;
            }

            var onItsWay = _keptOwnSteps.TryGetValue(fsm, out var kept);
            if (!_ownWays.Contains(fsm) && (onItsWay
                    ? ReachesByItself(fsm, kept![0].Step.StateName)
                    : StillOnItsWay(fsm, pair.Value[0].Step))) {
                continue;
            }

            _stepsAfterMove.Remove(fsm);
            var steps = pair.Value;
            var why = !onItsWay
                ? $"is through its move in '{fsm.Name}' here, {Time.unscaledTime - steps[0].Step.CameAt:F2}s " +
                  "after the first of them came"
                : _ownWays.Contains(fsm) ? $"went on a way of its own in '{fsm.Name}' here"
                : $"does not get to '{kept![0].Step.StateName}' by itself any more";
            Logger.Info(
                $"[Own creatures] '{steps[0].Step.ObjectPath}' {why}, and takes the {steps.Count} step(s) of the " +
                "scene host's that came meanwhile, as they came: " +
                string.Join(", ", steps.Select(each => $"'{each.Step.StateName}'"))
            );
            _takingStepsAfterMove = true;
            try {
                for (var i = 0; i < steps.Count; i++) {
                    OnOwnCreature(steps[i].Player, steps[i].Step);
                    if (generation != _creatureReplayGeneration) {
                        break;
                    }

                    if (PlaysMoveThrough(fsm.GameObject) is { } again) {
                        var next = _stepsAfterMove[again];
                        for (var j = i + 1; j < steps.Count; j++) {
                            next.Add(steps[j]);
                        }

                        break;
                    }
                }
            } finally {
                _takingStepsAfterMove = false;
            }
        }
    }

    /// <summary>
    /// Has a creature that is about to die as another game told, of a death that its state machines play, take the
    /// steps of the scene host's that they kept to get to by themselves, and those that wait for its move, as they
    /// came, so that none of them takes it out of its death.
    /// </summary>
    private void TakeStepsBeforeDeath(GameObject creature) {
        var generation = _creatureReplayGeneration;
        _takingStepsAfterMove = true;
        _settingOntoLatest = true;
        try {
            using var pending = CreatureReplaySnapshot.Copy(_keptOwnSteps.Keys);
            foreach (var fsm in pending.Items) {
                if (generation != _creatureReplayGeneration) {
                    return;
                }

                if (fsm.FsmComponent != null && OwnCreatures.Owning(fsm.GameObject) == creature) {
                    TakeKeptSteps(fsm);
                }
            }

            if (generation == _creatureReplayGeneration && PlaysMoveThrough(creature) is { } waiting &&
                _stepsAfterMove.Remove(waiting, out var after)) {
                foreach (var (player, step) in after) {
                    if (generation != _creatureReplayGeneration) {
                        break;
                    }

                    OnOwnCreature(player, step);
                }
            }
        } finally {
            _takingStepsAfterMove = false;
            _settingOntoLatest = false;
        }
    }

    /// <summary>
    /// The state machine of a creature that every game runs by itself, which an object is or is a part of, that plays
    /// a move through here before steps of the scene host's that came meanwhile, behind which every step of the
    /// creature and every blow of another player on it waits (see <see cref="KeepsForAfterMove"/>;
    /// CoopHits.WaitsForAMove), or null.
    /// </summary>
    private Fsm? PlaysMoveThrough(GameObject of) {
        if (_stepsAfterMove.Count == 0 || OwnCreatures.Owning(of) is not { } creature) {
            return null;
        }

        foreach (var fsm in _stepsAfterMove.Keys) {
            if (fsm.GameObject != null && OwnCreatures.Owning(fsm.GameObject) == creature) {
                return fsm;
            }
        }

        return null;
    }

    /// <summary>
    /// The first step of a state machine here, of those that no step of the scene host's answered yet, that went to the
    /// state of a step of the scene host's creature after as many rolls, which is that step, or null if it took none.
    /// It is answered, and so are the steps before it, which the scene host's did not take: a later step of the scene
    /// host's that goes to the same state after as many rolls, like the next of two that a state machine with no
    /// rolls goes between, is not taken for it. One that it took on a way of its own from a blow is found by its state
    /// alone (see _ownWays). A miss keeps the remaining history for subsequent updates.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="update">The step of the scene host's.</param>
    /// <param name="newest">Whether the step is the last that it took, the one it is at.</param>
    private OwnStep? TakeOwnStep(Fsm fsm, CoopSaveUpdate update, out bool newest) {
        newest = false;
        if (KeptOwnSteps(fsm) is not { } steps) {
            return null;
        }

        var index = OwnStepIndex(fsm, steps, update);
        if (index < 0) {
            return null;
        }

        var took = steps[index];
        newest = index == steps.Count - 1;
        steps.RemoveRange(0, index + 1);
        return took;
    }

    /// <summary>
    /// Where among the steps of a state machine here that no step of the scene host's answered yet the one is that a
    /// step of the scene host's is (see <see cref="TakeOwnStep"/>), or -1: of the same state, after as many rolls of
    /// the actions of the state machine (see SharedDice.SameRollsOf).
    /// </summary>
    private static int OwnStepIndex(Fsm fsm, List<OwnStep> steps, CoopSaveUpdate update) {
        if (update.PartCount == OwnToldPart) {
            return steps.Count > 0 && fsm.ActiveStateName == update.StateName && steps[^1].State == update.StateName &&
                   SharedDice.SameRollsOf(fsm, steps[^1].Counts, update.Amounts)
                ? steps.Count - 1
                : -1;
        }

        return CreatureStepOrder.FindLocalStep(
            steps, update.StateName, static step => step.State,
            step => SharedDice.SameRollsOf(fsm, step.Counts, update.Amounts), static step => step.OwnWay
        );
    }

    /// <summary>
    /// Whether a state machine here took the step that a step of the scene host's is, which no step of the scene
    /// host's answered yet (see <see cref="TakeOwnStep"/>).
    /// </summary>
    private bool HasOwnStep(Fsm fsm, CoopSaveUpdate update) {
        return KeptOwnSteps(fsm) is { } steps && OwnStepIndex(fsm, steps, update) >= 0;
    }

    private List<OwnStep>? KeptOwnSteps(Fsm fsm) {
        if (!_ownSteps.TryGetValue(fsm, out var steps)) {
            return null;
        }

        CreatureStepOrder.PruneLocalSteps(steps, Time.unscaledTime, static step => step.At);
        return steps;
    }

    /// <summary>
    /// Adds to the counts of rolls of the kept steps of a creature that every game runs by itself that it took on a way
    /// of its own from a blow (see TakeOwnStep), as it was just given as many more, so that the scene host's game is
    /// ahead of them by no more.
    /// </summary>
    private void AddToOwnWays(GameObject creature, List<int> more) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (KeptOwnSteps(machine.Fsm) is not { } steps) {
                continue;
            }

            for (var i = 0; i < steps.Count; i++) {
                if (steps[i].OwnWay) {
                    steps[i] = steps[i] with { Counts = SharedDice.AddCounts(steps[i].Counts, more) };
                }
            }
        }
    }

    /// <summary>
    /// Moves where the kept steps of a creature that every game runs by itself say it stood by as much as it was just
    /// moved, so that a step of the scene host's that it took before is not made up for once more.
    /// </summary>
    private void MoveOwnSteps(GameObject creature, Vector3 by) {
        foreach (var machine in creature.GetComponents<PlayMakerFSM>()) {
            if (KeptOwnSteps(machine.Fsm) is not { } steps) {
                continue;
            }

            for (var i = 0; i < steps.Count; i++) {
                steps[i] = steps[i] with { Place = steps[i].Place + by };
            }
        }
    }

    /// <summary>
    /// A step of a state machine of a creature that every game runs by itself: the state it went to, how many times
    /// its actions had rolled before (see SharedDice.RollCounts), where the creature was, the way it faced, how far
    /// across from it the player was that it looked at, and whether it took it on a way of its own from a blow (see
    /// TakeOwnStep).
    /// </summary>
    private readonly record struct OwnStep(
        string State, List<int> Counts, Vector3 Place, float Facing, float Side = 0f, bool OwnWay = false, float At = 0f,
        string? From = null
    );

    private bool PassedOnItsWay(Fsm fsm, CoopSaveUpdate update) {
        if (update.PartCount == OwnToldPart || fsm.ActiveState is not { } at || at.Name == update.StateName ||
            KeptOwnSteps(fsm) is not [var first, ..] || fsm.GetState(update.StateName) is not { } incoming) {
            return false;
        }

        var left = update.PartnerKey.Length > 0 ? update.PartnerKey : update.LeftThere;
        return CreatureStepOrder.HasDifferentBranch(left, update.StateName, first.From, first.State) &&
               fsm.GetState(left!) is { } split &&
               Array.Exists(split.Transitions, way => way.ToState == incoming.Name) &&
               Array.Exists(split.Transitions, way => way.ToState == first.State) &&
               WayInto(fsm, incoming.Name) == null &&
               WayOnLeadsTo(fsm, incoming, at.Name, [], false);
    }

    private static void TakeWhomItGoesAfter(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        if (update.Part != ThrownThings.NoPlayer &&
            ThrownThings.FigureOf?.Invoke(update.Part, player.Id) is { } target && target != null) {
            GamePatcher.TakeSceneHostsTarget(creature, target);
        }
    }

    /// <summary>
    /// Whether a step of the scene host's, which is none that a state machine here took a moment ago, goes into a state
    /// that the state machine here is past: it went through it since it last started, and nothing takes it there any
    /// more from where it is now, which it got to from there.
    /// </summary>
    private bool IsPast(Fsm fsm, CoopSaveUpdate update) {
        var name = update.StateName;
        return fsm.ActiveStateName != name && _statesBehind.TryGetValue(fsm, out var behind) &&
               behind.Contains(name) && !HasOwnStep(fsm, update) && !IsDead(fsm.GameObject) &&
               !GetsTo(fsm, fsm.ActiveState, name) && GetsTo(fsm, fsm.GetState(name), fsm.ActiveStateName);

        static bool IsDead(GameObject creature) {
            return OwnCreatures.IsMarkedDead(creature) ||
                   creature.TryGetComponent<HealthManager>(out var health) && health.isDead;
        }

        static bool GetsTo(Fsm fsm, FsmState? from, string to) {
            if (from == null) {
                return false;
            }

            var ahead = new Stack<FsmTransition>(from.Transitions.Concat(fsm.GlobalTransitions));
            var seen = new HashSet<string>();
            while (ahead.Count > 0) {
                var next = ahead.Pop().ToState;
                if (next == to) {
                    return true;
                }

                if (!seen.Add(next) || fsm.GetState(next) is not { } state) {
                    continue;
                }

                foreach (var transition in state.Transitions) {
                    ahead.Push(transition);
                }
            }

            return false;
        }
    }


    private bool HoldStillAtCheck(Fsm fsm) {
        var check = fsm.ActiveState;
        if (!_cameInFrame.TryGetValue(fsm, out var frame) || frame != Time.frameCount || !MakesMoves(fsm) ||
            check.ActiveActions.Exists(action => !action.Finished) ||
            !fsm.GameObject.TryGetComponent<Rigidbody2D>(out var body) || body.linearVelocity == Vector2.zero) {
            return false;
        }

        _heldStill[fsm] = (check, body, body.linearVelocity);
        body.linearVelocity = Vector2.zero;
        return true;
    }

    private void GoOnFromCheck(Fsm fsm) {
        if (_heldStill.Remove(fsm, out var held) && held.Body != null) {
            held.Body.linearVelocity = held.Speed;
        }
    }

    private void UpdateHeldStill() {
        if (_heldStill.Count == 0) {
            return;
        }

        using var heldStill = CreatureReplaySnapshot.Copy(_heldStill);
        foreach (var pair in heldStill.Items) {
            if (pair.Value.Body == null || pair.Key.ActiveState != pair.Value.Check) {
                _heldStill.Remove(pair.Key);
            } else {
                pair.Value.Body.linearVelocity = Vector2.zero;
            }
        }
    }

}
