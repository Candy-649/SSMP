using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The catches of the things that creatures threw, as the drilling shell catches the player that it touches for a
/// combo of blows, which go the way of every catch (D126; USER 12-06 "类似的其他东西排查一下", "总之写成通用规则，用蕾丝那
/// 套"): it catches whoever it touches, in their own game, which plays the catch to its end and keeps the thing on them
/// whoever touches or strikes it elsewhere (see ThrownThings.TurnTo). That game tells the others (see
/// <see cref="TellThrownCatch"/>), which play the catch on the figure of that player, the thing on the figure, with
/// what it does to the player it caught kept off their own, unless their own player was caught by it first (see
/// <see cref="ShowThrownCatch"/>). Before, the others played none of it: the shell that drilled the user flew on in
/// the friend's game, kept out of its catch on the replay of the user's touch, as the catch works on the player there
/// (her log of 12-05, 20:47:41.903).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The state machines of thrown things that play the catch of another player here, with the thing, the states of
    /// the catch and what of them is kept off this game's player meanwhile: each action switched off, or pointed at the
    /// figure of the player caught, with the field that named this game's player and what it held (see
    /// <see cref="ShowThrownCatch"/>).
    /// </summary>
    private readonly Dictionary<Fsm, ShownCatch> _thrownCatchesShown = new();

    /// <summary>
    /// Whether this game plays the catch of another player on a thrown thing now, which is no catch of its own player
    /// (see <see cref="WatchThrownCatches"/>).
    /// </summary>
    private bool _showingThrownCatch;

    /// <summary>
    /// Follows the catches of thrown things as their state machines go on (see OnThrownTransition): one that goes on by
    /// the event of a catch (see Catches.CatchEvents) as its part named itself what wounds this game's player (see
    /// CoopSave.WounderOf), which it does just before it tells the thing, caught them, and the others are told (see
    /// <see cref="TellThrownCatch"/>); one that plays the catch of another player here lets this game's player back in
    /// as it goes out of the states of that catch, or catches this game's player itself, whose own catch then goes on
    /// at them as the game has it.
    /// </summary>
    /// <param name="fsm">The state machine that goes on.</param>
    /// <param name="transition">The way it goes on by.</param>
    private void WatchThrownCatches(Fsm fsm, FsmTransition transition) {
        if (_showingThrownCatch) {
            return;
        }

        var catches = Catches.CatchEvents.Contains(transition.EventName);
        if (_thrownCatchesShown.Count > 0 && _thrownCatchesShown.TryGetValue(fsm, out var shown) &&
            (catches || !shown.States.Contains(transition.ToFsmState))) {
            LetThrownCatchGo(fsm, catches ? "catches the local player" : $"goes to '{transition.ToState}'");
        }

        if (catches && !_isReplaying && !_replayingDirection && fsm.FsmComponent is { } machine && machine != null &&
            ThrownThings.TryGetMark(machine.gameObject, out var mark) && HeroController.SilentInstance is { } hero &&
            hero != null && CoopSave.WounderOf(hero) is { } wounder && wounder.transform.IsChildOf(mark.transform)) {
            TellThrownCatch(fsm, mark, transition, hero, wounder);
        }
    }

    /// <summary>
    /// Tells the others that a thrown thing caught this game's player, by the way that its state machine goes on by,
    /// with where the thing is from the player, at which the others put it from the figure of the player, the part of
    /// it that caught them and the state that it caught them from (see <see cref="ShowThrownCatch"/>).
    /// </summary>
    private void TellThrownCatch(
        Fsm fsm,
        ThrownMark mark,
        FsmTransition transition,
        HeroController hero,
        GameObject catcher
    ) {
        if (mark.Key is not { } key || !_netClient.IsConnected || !HasMembers) {
            return;
        }

        var beside = mark.transform.position - hero.transform.position;
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            writer.Write(beside.x);
            writer.Write(beside.y);
            writer.Write(ThrownThings.PathOf(key, mark, catcher));
            writer.Write(fsm.ActiveStateName);
        }

        var update = new CoopHitUpdate {
            Kind = CoopHitKind.ThrownCatch,
            Scene = SceneManager.GetActiveScene().name,
            Path = ThrownThings.PathOf(key, mark, fsm.GameObject),
            Responder = MachineKeys.Of(fsm),
            Tag = transition.EventName,
            Hit = stream.ToArray()
        };
        if (SendToRoomMembers(update)) {
            Logger.Info(
                $"[Thrown] '{key}' caught the local player into '{transition.ToState}' of '{fsm.Name}' by " +
                $"'{transition.EventName}', which it plays here to its end, as the others are told"
            );
        }
    }

    /// <summary>
    /// Plays the catch of another player by a thrown thing, as their game told (see <see cref="TellThrownCatch"/>), on
    /// their figure here: the twin goes after the figure, is put where the thing was from that player there and goes on
    /// by the way of the catch, with what the states of the catch do to the player caught kept off this game's player
    /// until it is through them (see CoopSave.PlayersOwnIn), pointed at the figure where it takes where the player is
    /// or puts something at them, and switched off otherwise. Not where it holds this game's player, who was caught by
    /// it first (USER 12-04 "如果本地玩家被抓早于消息到达就不管这条"), nor where it plays that catch already, nor where it
    /// is through already: it is not in the state that theirs caught the player from, and the part that caught them
    /// there catches no one here (see <see cref="CanCatch"/>), as the thing burst here already or flew off: its catch
    /// would bring it back unseen, and it would burst a second time
    /// (USER 11-16 "如果延迟大，房主那边已经没扑到了，那就不演扑到了"). One that is a moment behind there, on its way to that
    /// state, is not through: the catch waits for it (see <see cref="CatchWaits"/>). Before, whether it was through
    /// went by that part alone, which catches no one either in a thing not out yet: a sickle that caught Luminary was
    /// still being summoned in the user's game, and flew on there (the user's log of 12-06, 21:22:11.766); a tornado
    /// that came out a moment late there was in the state of hers, but its part did not touch yet (21:53:09.227; USER
    /// 12-07 "那还没开始和已经结束怎么分开（", "改吧").
    /// </summary>
    private void ShowThrownCatch(CoopHitUpdate update, float? waited = null) {
        if (FindPlace(update) is not { } part || !ThrownThings.TryGetMark(part, out var mark) ||
            MachineKeys.FindOn(part, update.Responder) is not { } machine) {
            NotReplayed(update, "catch", "the thing is not here");
            return;
        }

        var fsm = machine.Fsm;
        var who = _playerData.TryGetValue(update.PlayerId, out var member) ? member.Username : $"{update.PlayerId}";
        var told = $"[Thrown] '{mark.Key}' caught {who} in their game by '{update.Tag}'";
        if (HeroController.SilentInstance is { } hero && hero != null && CoopSave.CatcherOf(hero) is { } holder &&
            holder.transform.IsChildOf(mark.transform)) {
            Logger.Info($"{told}, and holds the local player here, who was caught by it first, which goes on");
            return;
        }

        var (beside, catcherPath, fromThere) = ReadCatch(update);
        told += $" from '{fromThere}'";
        if (waited == null && (IsHeld(part) || CatchWaits(machine, update.Tag, catcherPath, fromThere))) {
            _heldReplays.Add((update, part, Time.unscaledTime));
            return;
        }

        var after = waited is { } time ? $", after it waited {time:F2} s" : "";
        var way = CatchWay(fsm, fsm.ActiveState, update.Tag);
        if (way == null || fsm.GetState(way.ToState) is not { } into || FigureOf(update.PlayerId) is not { } figure) {
            Logger.Info($"{told}, which takes '{fsm.Name}' nowhere from '{fsm.ActiveStateName}' here{after}");
            return;
        }

        var states = FsmReader.MoveFrom(fsm, into);
        if (_thrownCatchesShown.ContainsKey(fsm) || fsm.ActiveState != null && states.Contains(fsm.ActiveState)) {
            Logger.Info(
                $"{told}, and plays that catch here already, in '{fsm.ActiveStateName}' of '{fsm.Name}'{after}"
            );
            return;
        }

        if (fsm.ActiveStateName != fromThere && !CanCatch(catcherPath)) {
            var where = waited != null && CatchWaits(machine, update.Tag, catcherPath, fromThere)
                ? "is still on its way there"
                : "is through here already";
            Logger.Info($"{told}, and {where}, in '{fsm.ActiveStateName}' of '{fsm.Name}'{after}");
            return;
        }

        ThrownThings.TurnTo(mark, figure);
        var at = figure.transform.position + beside;
        mark.transform.position = new Vector3(at.x, at.y, mark.transform.position.z);

        var kept = new List<(FsmStateAction Action, FieldInfo? Field, object? Before)>();
        foreach (var action in CoopSave.PlayersOwnIn(fsm, states)) {
            if (FsmReader.PointAtFigure(action, figure) is { } pointed) {
                kept.Add((action, pointed.Field, pointed.Before));
            } else {
                action.Enabled = false;
                kept.Add((action, null, null));
            }
        }

        _thrownCatchesShown[fsm] = new ShownCatch(mark, states, kept);
        Logger.Info(
            $"{told}, and goes from '{fsm.ActiveStateName}' to '{into.Name}' of '{fsm.Name}' here too, on their " +
            $"figure, with {kept.Count} of what it does to the player caught kept off the local player{after}"
        );
        _showingThrownCatch = true;
        try {
            fsm.Event(way.FsmEvent);
        } finally {
            _showingThrownCatch = false;
        }
    }

    /// <summary>
    /// What the game of another player told of a catch of theirs by a thrown thing (see <see cref="TellThrownCatch"/>):
    /// where the thing was from the player, the path of the part of it that caught them and the state that it caught
    /// them from.
    /// </summary>
    private static (Vector3 Beside, string CatcherPath, string FromThere) ReadCatch(CoopHitUpdate update) {
        using var reader = new BinaryReader(new MemoryStream(update.Hit));
        var beside = new Vector3(reader.ReadSingle(), reader.ReadSingle(), 0f);
        return (beside, reader.ReadString(), reader.ReadString());
    }

    /// <summary>
    /// The way by which a state machine of a thrown thing goes on by the event of a catch from a state: a way of the
    /// state, or of every state.
    /// </summary>
    private static FsmTransition? CatchWay(Fsm fsm, FsmState? state, string eventName) {
        return state?.Transitions.FirstOrDefault(each => each.EventName == eventName) ??
               fsm.GlobalTransitions.FirstOrDefault(each => each.EventName == eventName);
    }

    /// <summary>
    /// Whether the part of a thrown thing that caught another player in their game, by its path, catches a player here
    /// now: it is out, and touches what comes into it.
    /// </summary>
    private static bool CanCatch(string catcherPath) {
        return ThrownThings.Find(catcherPath) is { } catcher && catcher.activeInHierarchy &&
               Array.Exists(catcher.GetComponents<Collider2D>(), collider => collider.enabled);
    }

    /// <summary>
    /// Whether the catch of another player by a thrown thing waits for the thing here (see
    /// <see cref="ShowThrownCatch"/>): its part that caught them there catches no one here yet (see
    /// <see cref="CanCatch"/>), but the state machine comes to the state that theirs caught them from by itself and is
    /// not past it (see ComesToTake), as it is a moment behind there: a sickle still being summoned, a tornado whose
    /// state machine has not started yet. It waits a second at most (see HoldReplay), and is played as soon as it is
    /// in that state or its part catches a player here.
    /// </summary>
    private static bool CatchWaits(PlayMakerFSM machine, string eventName, string catcherPath, string fromThere) {
        var fsm = machine.Fsm;
        return !CanCatch(catcherPath) && ComesToTake(
            machine, fromThere, state => state.Name == fromThere ? CatchWay(fsm, state, eventName) : null
        );
    }

    /// <summary>
    /// Lets this game's player back into what a state machine of a thrown thing that played the catch of another player
    /// here kept off them (see <see cref="ShowThrownCatch"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="why">What it does, for the log.</param>
    private void LetThrownCatchGo(Fsm fsm, string why) {
        if (!_thrownCatchesShown.Remove(fsm, out var shown)) {
            return;
        }

        foreach (var (action, field, before) in shown.Kept) {
            if (field != null) {
                FsmReader.PointBack(action, field, before);
            } else {
                action.Enabled = true;
            }
        }

        Logger.Info(
            $"[Thrown] '{shown.Mark.Key}' ({fsm.Name}) is through the catch of another player that it played here, " +
            $"as it {why}, with the local player let back in"
        );
    }

    /// <summary>
    /// Lets this game's player back into every catch of another player that a thrown thing played here, as the thing
    /// goes back into the pool or is gone (see ThrownThings.Forgetting), and it carries this game's player no more.
    /// </summary>
    private void LetThrownCatchesGoOf(ThrownMark mark) {
        if (_carriedBy?.Thing == mark) {
            _carriedBy = null;
        }

        foreach (var pair in _thrownCatchesShown.Where(pair => pair.Value.Mark == mark).ToList()) {
            LetThrownCatchGo(pair.Key, "is switched off");
        }
    }

    /// <summary>
    /// Lets this game's player back into every catch of another player that a thrown thing plays here.
    /// </summary>
    private void LetThrownCatchesGo() {
        foreach (var fsm in _thrownCatchesShown.Keys.ToList()) {
            LetThrownCatchGo(fsm, "is let go of");
        }
    }

    /// <summary>
    /// A catch of another player that a state machine of a thrown thing plays here (see <see cref="ShowThrownCatch"/>).
    /// </summary>
    /// <param name="Mark">The mark of the thing.</param>
    /// <param name="States">The states of the catch.</param>
    /// <param name="Kept">What of them is kept off this game's player: each action, with the field that named the
    /// player and what it held where it is pointed at the figure of the player caught, or with none where it is
    /// switched off.</param>
    private sealed record ShownCatch(
        ThrownMark Mark,
        HashSet<FsmState> States,
        List<(FsmStateAction Action, FieldInfo? Field, object? Before)> Kept
    );
}
