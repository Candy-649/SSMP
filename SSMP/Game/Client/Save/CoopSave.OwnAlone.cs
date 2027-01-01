using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// A creature that every game runs by itself goes on by itself where it waits for a step of the game that runs it (see
/// OnOwnCreatureStep) while nothing comes of that game, as the link is held up or as that game stands still. The steps
/// of that game come late then, all at once, and until they did the creature here stood where it was, or flew on past
/// where it struck from there, to be put where that one had got to meanwhile (the user, 12-21). It takes the way that
/// it picked here, by the rolls that every game has alike and by where this game has the players, and so on from there,
/// however long nothing comes, so that it is behind by no more than the first wait. The steps of that game, as they
/// come, are found among those that it took here, which are kept as long as the link is held up (see
/// <see cref="KeptOwnSteps"/>), by their states alone, as it took them where this game has the players, after other
/// rolls than there: a boss whose game had stood still for a second rolled whether to leave here, as the player was far
/// off, and left there without a roll, as they were near it, and the user's game had it leave and throw its pins twice
/// (two test games, 12-23). From the first that went another way out of a state than here on, it takes that game's (see
/// <see cref="WentOtherwiseAlone"/>).
///
/// Only then, not after a while of waiting: of the 218 waits of more than 0.05 s in both logs of 12-20, 2.4 hours, 28
/// were for a step that came more than 0.05 s later than steps did in that minute, and this game had picked that step in
/// all 28. In the other 190 it was ahead of that game, or that game had not taken the step yet, mostly out of a flight
/// that ends as the player is in reach: going on by itself, the creature would have struck here before it did there,
/// from elsewhere.
///
/// Not into a move that reaches beyond the creature, like the call of a gull that lets another one out, which nothing
/// would take back where that game's picked another (see <see cref="ReachesOthers"/>), nor by what each game counts for
/// itself, like the health by which a boss goes into its next part (see <see cref="ChoosesByOwnValue"/>), whether it is
/// the first step that it takes by itself or one after it (see <see cref="WaitsAhead"/>). With three or four players,
/// each creature goes by the player whose game runs it, whatever comes of the others.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Whether the move from each state reaches beyond its creature (see <see cref="ReachesOthers"/>), found as it is
    /// first asked for.
    /// </summary>
    private readonly Dictionary<FsmState, bool> _reachesOthers = new();

    /// <summary>
    /// Whether each state sends its creature off at a player (see <see cref="SetsOffAtAPlayer"/>), found as it is first
    /// asked for.
    /// </summary>
    private readonly Dictionary<FsmState, bool> _setsOffAtAPlayer = new();

    /// <summary>
    /// The state machine that this game sends on by itself, after it waited, the way that it had picked (see
    /// <see cref="GoOnAlone"/>), until it goes.
    /// </summary>
    private Fsm? _sentAlone;

    /// <summary>
    /// The other player whose game runs the creature of a state machine: the one that it was handed to, or, for one
    /// never handed over, the one whose game told its last step, as a game that came in later knows of no other word of
    /// who runs the room; null for one whose fight has not come here yet (see <see cref="BeforeFight"/>), and once that
    /// player left the room, until the game that runs it then tells a step.
    /// </summary>
    private ClientPlayerData? RunnerOf(Fsm fsm) {
        ushort player;
        if (OwnCreatures.RunnerOf(OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject) is { } runner) {
            player = runner.Player;
        } else if (!_fightsOn.TryGetValue(fsm, out player)) {
            return null;
        }

        return _playerData.TryGetValue(player, out var member) && member.IsInLocalScene ? member : null;
    }

    /// <summary>
    /// How long nothing has come of the game that runs the creature of a state machine, in seconds, as of the frame
    /// before, as what came in this one may not have been looked at yet; 0 while steps of that game that came already
    /// wait here to be taken, which say where it goes.
    /// </summary>
    private float QuietFor(Fsm fsm) {
        return _keptOwnSteps.ContainsKey(fsm) || LineOf(fsm.GameObject) != null || RunnerOf(fsm) is not { } runner
            ? 0f
            : Time.unscaledTime - Time.unscaledDeltaTime - runner.HeardAt;
    }

    /// <summary>
    /// Whether a state machine of a creature may go into a state by itself once nothing comes of the game that runs the
    /// creature (see the summary above): not by a value that each game has for itself, nor into a move that reaches
    /// beyond the creature.
    /// </summary>
    private bool MayGoAlone(Fsm fsm, FsmState toState) {
        return !ChoosesByOwnValue(fsm.ActiveState) && !ReachesOthers(fsm, toState);
    }

    /// <summary>
    /// Whether a state machine that is ahead of the game that runs its creature waits for the step of that game before
    /// it goes into a state, unless that step came already. Into a move that reaches beyond the creature (see
    /// <see cref="ReachesOthers"/>), after it went on by itself as nothing came of that game, which may have gone
    /// another way meanwhile: a boss that went on so through its choice to its throw threw its pins, as it drew back
    /// there, and what throws them picked otherwise in each game from then on (two test games, 12-23). And into one
    /// that sends it off at the player that it goes after (see <see cref="SetsOffAtAPlayer"/>), whose aim is that
    /// game's: a fly of the clover woods, whose game had stood still for a moment in its wind-up, slashed off here
    /// 0.1 s before it did there, at where this game had that player then, and was put 4.4 away after it (both logs of
    /// 12-31, 21:28:46.754), and a boss between the two players evaded away from the one in each game, 7.7 apart (two
    /// test games, 2027-01-01). Not one on a way of its own from a blow here, which plays at once, nor one of a part,
    /// of whose steps the others are told only those that they wait for (see TakeStepHere).
    /// </summary>
    private bool WaitsAhead(Fsm fsm, FsmState toState) {
        return !OwnCreatures.IsPart(fsm.GameObject) &&
               (SetsOffAtAPlayer(toState) && !_ownWays.Contains(fsm) ||
                KeptOwnSteps(fsm) is { } steps && steps.Exists(own => own.Alone) && ReachesOthers(fsm, toState)) &&
               !(_keptOwnSteps.TryGetValue(fsm, out var kept) &&
                 kept.Exists(each => each.Step.StateName == toState.Name));
    }

    /// <summary>
    /// Whether a state sends its creature off at where the player that it goes after is, by one look as the state
    /// starts: at them, like the wild slash of a fly of the clover woods, as fast across as it works out from where
    /// they are, like the leap of a hunter of the coral that comes down beside them, or the way that it faces as it
    /// turns to them, like an evade away from them. Found once for each state.
    /// </summary>
    private bool SetsOffAtAPlayer(FsmState state) {
        if (_setsOffAtAPlayer.TryGetValue(state, out var sets)) {
            return sets;
        }

        var found = new HashSet<string>();
        var turned = false;
        foreach (var action in state.Actions) {
            if (!action.Enabled || !VariablesOf(action, false).Any(found.Contains) &&
                !(turned && action is SetVelocityByScale) &&
                !(GamePatcher.LooksOnce(action) && GamePatcher.LooksAtAPlayerByMake(action))) {
                continue;
            }

            if ((action is FireAtTarget || SetsSpeed(action)) && !IsGivenAnotherObject(action)) {
                sets = !IsAboutAPlayer(state);
                break;
            }

            found.UnionWith(VariablesOf(action, true));
            turned |= action.GetType().Name.StartsWith("Face", StringComparison.Ordinal);
        }

        _setsOffAtAPlayer[state] = sets;
        return sets;
    }

    /// <summary>
    /// Whether what tells a state machine of a creature to go on is another one of the creature or of a part of it,
    /// like the one that has it fly, which tells the one that shows it flying: that one goes with it as it goes on by
    /// itself. It waited, and a creature flew off for 0.5 to 0.8 s without a beat of its wings (two test games, 12-21).
    /// </summary>
    private static bool ToldByItsOwn(Fsm? teller, GameObject creature) {
        return teller?.FsmComponent is { } machine && machine != null && !OwnCreatures.RunsInEachGame(machine) &&
               OwnCreatures.Owning(machine.gameObject) is { } owner && owner == OwnCreatures.Owning(creature);
    }

    /// <summary>
    /// Whether a state machine that waits here for a step of the game that runs its creature, or is about to, goes on
    /// by itself now, by the event of the way that it picked, as nothing comes of that game: at once by a way that its
    /// state picks by itself, which it picks there too (see <see cref="PicksByItself"/>), that another state machine
    /// of the creature tells it to go, which goes with that one, or that goes round once more in a search, whose rolls
    /// are the same there (see <see cref="IsSearchRound"/>); and by one that something else set it off to, like a
    /// player in its reach, once nothing has come for <see cref="ClientPlayerData.QuietAfter"/> since then either: a
    /// flyer that had a player in its reach here as the link was held up for just that long aimed its shot 1.0 s before
    /// it did there, and was put back 6.5 (12-21, two test games). Not by what set it off longer than that before the
    /// last that came of that game, which had not gone on by then, and does not: one struck a moment after its slash in
    /// one of the two games, and a moment before its end in the other, where nothing answers a blow, answered it 0.9 s
    /// later as the link was held up, and was put back 6.4. Nor by another way than the one that it waits to go, as
    /// long as that game may have gone that one: two bosses threw away the place to come out at that they had rolled,
    /// as it was too near to the player, and waited to roll again, came meanwhile to the end of that state, which the
    /// game never comes to, and came out there, 16.3 and 12.1 from where they did in the other game (two test games,
    /// 2027-01-01).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="way">The event of the way.</param>
    /// <param name="told">Whether another state machine of the creature tells it to go that way.</param>
    private bool GoesOnAlone(Fsm fsm, string way, bool told) {
        if (QuietFor(fsm) <= ClientPlayerData.QuietAfter) {
            return false;
        }

        var waits = _heldOwnSteps.TryGetValue(fsm, out var held) && held.In == fsm.ActiveStateName;
        var mayHaveGone = waits && held.At > RunnerOf(fsm)!.HeardAt - ClientPlayerData.QuietAfter;
        if (!told && mayHaveGone && held.Way != way) {
            return false;
        }

        if (PicksByItself(fsm, way) || Array.Exists(
                fsm.ActiveState.Transitions,
                on => on.EventName == way && IsSearchRound(fsm, fsm.ActiveStateName, on.ToState)
            )) {
            return true;
        }

        return waits && held.Way == way
            ? mayHaveGone && (told || held.At < Time.unscaledTime - ClientPlayerData.QuietAfter)
            : told;
    }

    /// <summary>
    /// Whether the state that a state machine is in picks the way out of it by an event by itself, by its dice, its
    /// clock or its clip, or as it ends, alike in every game however late: an action of it sends the event, and none
    /// that does looks at a player or goes by such a look. Taken for one that a player had set off, a flyer's roll to
    /// hop after its shot was let go of as 0.25 s old, and it flew off another way than there (two test games, 12-21).
    /// </summary>
    private bool PicksByItself(Fsm fsm, string way) {
        if (way == FsmEvent.Finished.Name) {
            return true;
        }

        var stored = PlayerWayValuesOf(fsm);
        var sending = fsm.ActiveState.Actions.Where(action => action.Enabled && SendsIn(action, way) != null).ToList();
        return sending.Count > 0 && !sending.Exists(action => GoesByLook(action, stored));
    }

    /// <summary>
    /// Has a state machine that waits here for a step of the game that runs its creature go on by itself, if it does
    /// now (see <see cref="GoesOnAlone"/>): by the way that it picked first, or, where that game did not go that way,
    /// by the end of its state, if that came since, in a later frame (see <see cref="OwnHold.Ends"/>).
    /// </summary>
    private void GoOnAlone(Fsm fsm, OwnHold held) {
        if (held.Way == null || held.In != fsm.ActiveStateName) {
            return;
        }

        var way = GoesOnAlone(fsm, held.Way, held.Told) ? held.Way
            : held.Ends && GoesOnAlone(fsm, FsmEvent.Finished.Name, false) ? FsmEvent.Finished.Name
            : null;
        if (way == null) {
            return;
        }

        _sentAlone = fsm;
        try {
            fsm.Event(way);
        } finally {
            _sentAlone = null;
        }
    }

    /// <summary>
    /// Whether the move of a creature from a state (see <see cref="MoveOf"/>) reaches beyond the creature: it makes
    /// another one, or tells something that is no part of it, like a gull that it calls, those that sleep beside it,
    /// the battle that it wakes or the ring that it swings from. Found once for each state.
    /// </summary>
    private bool ReachesOthers(Fsm fsm, FsmState first) {
        if (!_reachesOthers.TryGetValue(first, out var reaches)) {
            var creature = (OwnCreatures.Owning(fsm.GameObject) ?? fsm.GameObject).transform;
            reaches = MoveOf(fsm, first).SelectMany(state => state.Actions).Any(
                action => action.Enabled && (ArenaCoop.MakesCreature(action) || TellsOthers(fsm, action, creature))
            );
            _reachesOthers[first] = reaches;
        }

        return reaches;
    }

    /// <summary>
    /// Whether an action tells an event to something that is no part of a creature: to the room, to what the creature
    /// is under, or to an object that is not the creature's, or that is not known yet.
    /// </summary>
    private static bool TellsOthers(Fsm fsm, FsmStateAction action, Transform creature) {
        if (action is SendEventByNameUpwards || Entity.Action.FsmReader.BroadcastOf(action) != null) {
            return true;
        }

        if (TellOf(action).Target is not { } target || target.target == FsmEventTarget.EventTarget.Self) {
            return false;
        }

        var told = target.target switch {
            FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM =>
                fsm.GetOwnerDefaultTarget(target.gameObject),
            FsmEventTarget.EventTarget.FSMComponent when target.fsmComponent != null => target.fsmComponent.gameObject,
            _ => null
        };
        return told == null || !told.transform.IsChildOf(creature);
    }

    /// <summary>
    /// Whether a step of the game that runs a creature leads out of a state that the state machine here went on from
    /// since it went on by itself as nothing came of that game, into another state than here: of the steps that no step
    /// of that game answered yet, the first out of that state. The rounds of a search, in either game, are no other way
    /// (see <see cref="IsSearchRound"/>), nor is what a blow of this game's player set off, which that game took its
    /// step before: taken for one, a creature that was struck between two steps of its own did the second again.
    /// </summary>
    private bool WentOtherwiseAlone(Fsm fsm, CoopSaveUpdate step) {
        return step.LeftThere is { } left && !IsSearchRound(fsm, left, step.StateName) &&
               KeptOwnSteps(fsm) is { } steps &&
               steps.Find(own => own.From == left && !own.OwnWay && !IsSearchRound(fsm, left, own.State)) is
                   { Alone: true } went && went.State != step.StateName;
    }

    /// <summary>
    /// Whether a step of the game that runs a creature goes round once more in a search that the state machine here
    /// went through in fewer rounds since it went on by itself as nothing came of that game: the way out of the search
    /// there is found among the steps that it took here.
    /// </summary>
    private bool SearchedOnThere(Fsm fsm, CoopSaveUpdate step) {
        return step.LeftThere is { } left && IsSearchRound(fsm, left, step.StateName) &&
               KeptOwnSteps(fsm) is { } steps && steps.Exists(own => own.Alone) &&
               !steps.Exists(own => own.From == left && own.State == step.StateName);
    }

    /// <summary>
    /// Whether the way from a state to another is a part of a round of a search: both do nothing but search (see
    /// <see cref="Searches"/>), and the other leads straight back, like that of a boss that looks for a place to come
    /// out at to its next try.
    /// </summary>
    private bool IsSearchRound(Fsm fsm, string from, string to) {
        return fsm.GetState(from) is { } search && fsm.GetState(to) is { } next && Searches(search) && Searches(next) &&
               Array.Exists(next.Transitions, way => way.ToState == from);
    }

    /// <summary>
    /// Lets go of the steps that a state machine took by itself here, if it took one of them as nothing came of the
    /// game that runs its creature, as it takes a step of that game that is none of them: it goes on from there, and
    /// what it did here is over.
    /// </summary>
    private void LetGoOfStepsAlone(Fsm fsm) {
        if (_ownSteps.TryGetValue(fsm, out var steps) && steps.Exists(own => own.Alone)) {
            _ownSteps.Remove(fsm);
        }
    }
}
