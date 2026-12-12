using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The things that creatures threw that take the player they touch into themselves, as the spit of the gulls of game
/// 1.1 does: it shows the player inside it, flies on with them and bursts on them about a second later. Such a catch
/// goes the way of every catch (D126): the spit takes whoever it touches, in their own game, which tells the others
/// the state in which it took them, and the one in which it lets them go or bursts (see
/// <see cref="TellThrownHold"/>), and the spit there goes into the same, at their figure, with what it does to the
/// player it carries kept off this game's own (see <see cref="ShowThrownHold"/>). Before, it flew on empty there, and
/// the player in it, whose own game takes their character off the screen as long, was seen nowhere (USER 12-12
/// "我朋友被痰困住我看不到她").
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The thrown thing that carries this game's player now, with the state machine of it that does, or null. What
    /// others strike it with goes on here as the game has it, though it lets go of this game's player or hurts them,
    /// as they are the one in it (see OnThrownTransition).
    /// </summary>
    private (ThrownMark Thing, Fsm Fsm)? _carriedBy;

    /// <summary>
    /// Follows a thrown thing that takes this game's player into itself as its state machine goes on (see
    /// OnThrownTransition): once it is through the state that does, which goes out of it by another way if the player
    /// could not be taken, and as it goes into the one that lets them go, or anywhere by a word from outside its
    /// states, as by the next spit that takes them.
    /// </summary>
    /// <param name="fsm">The state machine that goes on.</param>
    /// <param name="transition">The way it goes on by.</param>
    /// <param name="isGlobal">Whether the way is one out of any state.</param>
    private void WatchThrownHolds(Fsm fsm, FsmTransition transition, bool isGlobal) {
        if (fsm.FsmComponent is not { } machine || machine == null || _thrownCatchesShown.ContainsKey(fsm) ||
            !ThrownThings.TryGetMark(machine.gameObject, out var mark)) {
            return;
        }

        if (transition.EventName == FsmEvent.Finished.Name && SetsCaptured(fsm.ActiveState, true)) {
            _carriedBy = (mark, fsm);
            TellThrownHold(fsm, mark, fsm.ActiveStateName);
        } else if (_carriedBy?.Fsm == fsm && (isGlobal || SetsCaptured(transition.ToFsmState, false))) {
            _carriedBy = null;
            TellThrownHold(fsm, mark, transition.ToState);
        }
    }

    /// <summary>
    /// Whether a state marks the player as carried, or as no longer carried, as a thing that takes them into itself
    /// does.
    /// </summary>
    private static bool SetsCaptured(FsmState? state, bool captured) {
        return state != null && Array.Exists(
            state.Actions,
            action => action is SetHeroCState { VariableName.Value: nameof(HeroControllerStates.isCaptured) } set &&
                      set.Value.Value == captured
        );
    }

    /// <summary>
    /// Tells the others that a thrown thing took this game's player into itself or lets go of them, by the state that
    /// its state machine does it in, with where the thing is from the player (see <see cref="ShowThrownHold"/>).
    /// </summary>
    private void TellThrownHold(Fsm fsm, ThrownMark mark, string stateName) {
        if (mark.Key is not { } key || !_netClient.IsConnected || !HasMembers) {
            return;
        }

        var beside = mark.transform.position - HeroController.instance.transform.position;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            writer.Write(beside.x);
            writer.Write(beside.y);
        }

        var update = new CoopHitUpdate {
            Kind = CoopHitKind.ThrownHold,
            Scene = SceneManager.GetActiveScene().name,
            Path = ThrownThings.PathOf(key, mark, fsm.GameObject, ThrownThings.PlaceOf(mark)),
            Responder = MachineKeys.Of(fsm),
            Tag = stateName,
            Hit = stream.ToArray()
        };
        if (SendToRoomMembers(update)) {
            var what = _carriedBy != null ? "took the local player into itself" : "lets the local player go";
            Logger.Info($"[Thrown] '{key}' {what}, in '{stateName}' of '{fsm.Name}', as the others are told");
        }
    }

    /// <summary>
    /// Has a thrown thing take another player into itself here, or let go of them, as it did in their game (see
    /// <see cref="TellThrownHold"/>): it is put where it was from that player there, at their figure, and goes into
    /// the same state, with whatever any of its states does to the player it carries, asks of them or tells the room
    /// of them, kept off this game's player until it is back in its pool, as it goes on through its own states with
    /// them. Left out too is what the state that takes them tests first, as it took them there, and would go by what
    /// it asked of this game's player last, who may have been swimming then; and what it tells the other state machine
    /// of the thing itself, by which the thing bursts as the player it carries is hurt, which is this game's player
    /// here. Where the state that the thing is in here has a way to one that goes on into that state, it goes by that
    /// one: it takes a thing that lies on the ground or a wall off it again, which would hang in the air with them.
    /// Not where it carries this game's player, who was taken by it first, nor where it is past that state already, as
    /// one that burst here before the word came (USER 11-16 "如果延迟大，房主那边已经没扑到了，那就不演扑到了").
    /// </summary>
    private void ShowThrownHold(CoopHitUpdate update) {
        if (FindPlace(update) is not { } part || !ThrownThings.TryGetMark(part, out var mark) ||
            MachineKeys.FindOn(part, update.Responder) is not { } machine ||
            machine.Fsm.GetState(update.Tag) is not { } into || FigureOf(update.PlayerId) is not { } figure) {
            NotReplayed(update, "hold", "the thing is not here");
            return;
        }

        var fsm = machine.Fsm;
        var takes = SetsCaptured(into, true);
        var told = $"[Thrown] '{mark.Key}' {(takes ? "took" : "let go of")} '{figure.name}' in '{into.Name}' there";
        if (_carriedBy?.Fsm == fsm || _thrownCatchesShown.ContainsKey(fsm) == takes ||
            !CanComeTo(fsm.ActiveState, into)) {
            Logger.Info($"{told}, which it does not here, in '{fsm.ActiveStateName}'");
            return;
        }

        if (takes) {
            var states = new HashSet<FsmState>(fsm.States);
            var actions = CoopSave.PlayersOwnIn(fsm, states).Union(
                states.SelectMany(state => state.Actions).Where(action => action.Enabled && WorksOnThePlayer(action))
            ).Union(
                into.Actions.Where(action => action is BoolTest { Enabled: true } ||
                                             action is SendEventByName { Enabled: true } tell &&
                                             fsm.GetOwnerDefaultTarget(tell.eventTarget.gameObject) == part)
            ).ToList();
            var kept = new List<(FsmStateAction Action, FieldInfo? Field, object? Before)>();
            foreach (var action in actions) {
                if (EntityFsmActions.PointAtFigure(action, figure) is { } pointed) {
                    kept.Add((action, pointed.Field, pointed.Before));
                } else {
                    action.Enabled = false;
                    kept.Add((action, null, null));
                }
            }

            _thrownCatchesShown[fsm] = new ShownCatch(mark, states, kept);
            told += $", with {kept.Count} of what it does to them kept off the local player";
        }

        using (var reader = new BinaryReader(new MemoryStream(update.Hit))) {
            var position = mark.transform.position;
            position.x = figure.transform.position.x + reader.ReadSingle();
            position.y = figure.transform.position.y + reader.ReadSingle();
            mark.transform.position = position;
        }

        Logger.Info($"{told}, and so it does here, from '{fsm.ActiveStateName}'");
        var by = Array.Find(
            fsm.ActiveState!.Transitions,
            way => way.ToFsmState is { } first && Array.Exists(
                first.Transitions, next => next.EventName == FsmEvent.Finished.Name && next.ToFsmState == into
            )
        );
        _showingThrownCatch = true;
        try {
            fsm.SetStateAsItRuns((by?.ToFsmState ?? into).Name);
        } finally {
            _showingThrownCatch = false;
        }
    }

    /// <summary>
    /// Whether a state machine comes from a state to another by the ways of its states.
    /// </summary>
    private static bool CanComeTo(FsmState? from, FsmState to) {
        var seen = new HashSet<FsmState>();
        var next = new Stack<FsmState>();
        for (var state = from; state != null; state = next.Count > 0 ? next.Pop() : null) {
            foreach (var way in state.Transitions) {
                if (way.ToFsmState == to) {
                    return true;
                }

                if (way.ToFsmState is { } on && seen.Add(on)) {
                    next.Push(on);
                }
            }
        }

        return false;
    }
}
