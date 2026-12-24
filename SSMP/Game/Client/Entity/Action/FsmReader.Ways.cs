using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;

namespace SSMP.Game.Client.Entity.Action;

// Where a state machine goes from its states, and which of its states make up a move
internal static partial class FsmReader {
    /// <summary>
    /// The states that a state machine goes into from a state by itself, one after another as each is done, up to one
    /// that waits for something else. Where it goes round, the last is the first one that it comes to again, which the
    /// given one may be.
    /// </summary>
    /// <param name="from">The state, which is not one of them otherwise.</param>
    internal static IEnumerable<FsmState> StatesAfter(FsmState from) {
        var seen = new HashSet<FsmState> { from };
        for (var at = from;;) {
            if (Array.Find(at.Transitions, way => way.EventName == FsmEvent.Finished.Name) is not { } finished ||
                (finished.ToFsmState ?? at.Fsm.GetState(finished.ToState)) is not { } next) {
                yield break;
            }

            yield return next;
            if (!seen.Add(next)) {
                yield break;
            }

            at = next;
        }
    }

    /// <summary>
    /// Adds to some states of an FSM the states entered from those states alone, until there are no more: the slashes
    /// after a catch, the pull after a stab. A state that a global transition leads to can be entered from any state.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="found">The states, which the states found are added to.</param>
    private static void AddStatesEnteredOnlyFrom(HutongGames.PlayMaker.Fsm fsm, HashSet<FsmState> found) {
        var globalTargets = new HashSet<string>();
        foreach (var transition in fsm.GlobalTransitions) {
            globalTargets.Add(transition.ToState);
        }

        var sources = new Dictionary<string, List<FsmState>>();
        foreach (var state in fsm.States) {
            foreach (var transition in state.Transitions) {
                if (!sources.TryGetValue(transition.ToState, out var from)) {
                    sources[transition.ToState] = from = [];
                }

                from.Add(state);
            }
        }

        bool added;
        do {
            added = false;
            foreach (var state in fsm.States) {
                if (found.Contains(state) || globalTargets.Contains(state.Name) ||
                    !sources.TryGetValue(state.Name, out var from) || !from.TrueForAll(found.Contains)) {
                    continue;
                }

                found.Add(state);
                added = true;
            }
        } while (added);
    }

    /// <summary>
    /// The states of an FSM that it only ever gets to through the given one: that state, and every state it leads to
    /// that is entered from those states alone - loops among them too, which <see cref="AddStatesEnteredOnlyFrom"/>
    /// leaves out, like a tendril that reels the player up and back each time they struggle. The first state and a
    /// state that a global transition leads to can be entered from outside, and so can every state after them.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="through">The state.</param>
    internal static HashSet<FsmState> StatesOnlyThrough(HutongGames.PlayMaker.Fsm fsm, FsmState through) {
        return StatesOnlyThrough(fsm, [through], null);
    }

    /// <summary>
    /// The states of a move of an FSM from its first state (the user, 11-17): that state, and every state it leads to
    /// that only the move leads into (see the states only through a state above), but for the ways in from a state
    /// where the FSM rests (see <see cref="Rests"/>), each of which starts a move of its own: a state that another move
    /// starts at and this one goes on into is this one's too, like the knight's hold of the player, which its catch for
    /// its blows goes on into after it looked at whether it holds them, and which its other catch starts at. The move
    /// ends where the FSM rests, or comes to a state that other moves come to as they end, like the wait for the next
    /// move (review of the user's log: as only the states that its first state alone leads to, the knight's catch for
    /// its blows was over at the hold, whose way on waited for a step of the scene host's that never came, with the
    /// player held there). Other states may start moves of their own as these do: the move ends at them, and a state
    /// that one of them and the move both go on into is the move's too, and so is one that the move goes on into which
    /// the moves of those others lead into otherwise, where those are given.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="first">The first state of the move.</param>
    /// <param name="startsMove">Whether a state other than those where the FSM rests starts a move of its own, or
    /// null if none does.</param>
    /// <param name="ofOtherMoves">Whether a state is of the move of a state that starts a move of its own, or null
    /// for none.</param>
    internal static HashSet<FsmState> MoveFrom(
        HutongGames.PlayMaker.Fsm fsm,
        FsmState first,
        Func<FsmState, bool>? startsMove = null,
        Func<FsmState, bool>? ofOtherMoves = null
    ) {
        var move = startsMove == null
            ? StatesOnlyThrough(fsm, [first], Rests, Rests)
            : StatesOnlyThrough(
                fsm, [first], state => Rests(state) || state != first && startsMove(state),
                state => Rests(state) || startsMove(state) || ofOtherMoves?.Invoke(state) == true
            );
        move.RemoveWhere(state => state != first && Rests(state));
        return move;
    }

    /// <summary>
    /// The states where an FSM ends up after a move: each state with no way out of its own that states of the move
    /// lead into and no other state does. The FSM waits there for something outside it to take it on (see
    /// <see cref="Rests"/>), so the move is over as it comes there, and the move leaves such a state out (see
    /// <see cref="MoveFrom"/>); but what the state does as the FSM comes into it is the last of what the move does.
    /// What is kept off this game's player through a catch of another player is kept off them there too, as it is done
    /// to the player caught: the large fly of the prison takes the player it caught to the prison in such a state, and
    /// a game that played the catch of another player took its own player there by that state, 0.8 s before the game
    /// of the player caught did; the barnacle gives the bite that kills the player it holds in such a state, which
    /// took a mask off the player of the other game too, who stood at the door of the room (two test games, 12-24).
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="move">The states of the move.</param>
    internal static List<FsmState> EndsOf(HutongGames.PlayMaker.Fsm fsm, HashSet<FsmState> move) {
        var ends = new List<FsmState>();
        foreach (var state in move) {
            foreach (var transition in state.Transitions) {
                if (transition.ToFsmState is { Transitions.Length: 0 } end && !move.Contains(end) &&
                    !ends.Contains(end) && IsEnteredOnlyFrom(fsm, end, move)) {
                    ends.Add(end);
                }
            }
        }

        return ends;
    }

    /// <summary>
    /// Whether an FSM gets to a state from some of its states alone: it does not start there, no way that every state
    /// has leads there, and every state with a way there is one of them.
    /// </summary>
    private static bool IsEnteredOnlyFrom(HutongGames.PlayMaker.Fsm fsm, FsmState state, HashSet<FsmState> from) {
        if (state.Name == fsm.StartState ||
            Array.Exists(fsm.GlobalTransitions, transition => transition.ToState == state.Name)) {
            return false;
        }

        foreach (var other in fsm.States) {
            if (!from.Contains(other) &&
                Array.Exists(other.Transitions, transition => transition.ToFsmState == state)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether an FSM rests in a state, where it waits for something outside it: none of the ways out of it is one
    /// that it takes by itself, as the actions of the state are through, or by an event that one of them is given.
    /// </summary>
    /// <param name="state">The state.</param>
    internal static bool Rests(FsmState state) {
        foreach (var transition in state.Transitions) {
            if (transition.EventName == "FINISHED") {
                return false;
            }

            foreach (var action in state.Actions) {
                if (action.Enabled && IsGiven(action, transition.EventName)) {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// The states of an FSM that it only ever gets to through some of its states: those states, and every state they
    /// lead to that is entered from those states alone (see the one for a single state above), not going on past the
    /// states it ends at, which are counted in themselves. A way in from a state that starts moves of its own, if
    /// those are given, leaves the state that it leads into to these (see <see cref="MoveFrom"/>).
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="through">The states, which are all counted in.</param>
    /// <param name="endsAt">Whether a state is one to end at, or null to go on wherever the states lead.</param>
    /// <param name="startsMoves">Whether a state starts moves of its own, or null if none is.</param>
    private static HashSet<FsmState> StatesOnlyThrough(
        HutongGames.PlayMaker.Fsm fsm,
        HashSet<FsmState> through,
        Func<FsmState, bool>? endsAt,
        Func<FsmState, bool>? startsMoves = null
    ) {
        var found = new HashSet<FsmState>(through);
        var toGo = new Stack<FsmState>(through);
        while (toGo.Count > 0) {
            var from = toGo.Pop();
            if (endsAt != null && endsAt(from)) {
                continue;
            }

            foreach (var transition in from.Transitions) {
                if (transition.ToFsmState is { } to && found.Add(to)) {
                    toGo.Push(to);
                }
            }
        }

        var entries = new HashSet<string>();
        foreach (var transition in fsm.GlobalTransitions) {
            entries.Add(transition.ToState);
        }

        entries.Add(fsm.StartState);

        var sources = new Dictionary<FsmState, List<FsmState>>();
        foreach (var state in fsm.States) {
            foreach (var transition in state.Transitions) {
                if (transition.ToFsmState is not { } to) {
                    continue;
                }

                if (!sources.TryGetValue(to, out var from)) {
                    sources[to] = from = [];
                }

                from.Add(state);
            }
        }

        // Every state that it gets to is taken away again if it can be entered some other way, until none can
        bool removed;
        do {
            removed = false;
            foreach (var state in new List<FsmState>(found)) {
                if (through.Contains(state) || !entries.Contains(state.Name) &&
                    (!sources.TryGetValue(state, out var from) ||
                     from.TrueForAll(source => found.Contains(source) || startsMoves?.Invoke(source) == true))) {
                    continue;
                }

                found.Remove(state);
                removed = true;
            }
        } while (removed);

        return found;
    }

    /// <summary>
    /// The fields of each kind of action that hold events it may send its own FSM on with, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> EventFields = new();

    /// <summary>
    /// Whether an action is given an event that it may send its own FSM on to another state with.
    /// </summary>
    private static bool DecidesWhereItGoes(FsmStateAction action) {
        foreach (var field in FieldsOf(action.GetType(), EventFields, IsEventField)) {
            switch (field.GetValue(action)) {
                case FsmEvent { Name.Length: > 0 }:
                case FsmEvent[] events when Array.Exists(events, fsmEvent => fsmEvent is { Name.Length: > 0 }):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action chooses where its own FSM goes: it is given an event that it may send it on with (see
    /// <see cref="DecidesWhereItGoes"/>) other than one that it sends only as it runs its course (see
    /// <see cref="IsCourseEvent"/>), which says when the state goes on but not where: the same way in every game, a
    /// moment apart. The needles of the boss at the end of the second act fly to where they strike from and back to
    /// their hand over a time by how far it is, and the end of each flight counted as a choice by where they were: the
    /// games that follow the scene host's put them where the scene host's were as its step came, while they were still
    /// on their way, up to 15.7 away as one flew back to its hand (the partner's log of 11-22, 20:44:40.198; the user).
    /// </summary>
    internal static bool ChoosesWhereItGoes(FsmStateAction action) {
        foreach (var field in FieldsOf(action.GetType(), EventFields, IsEventField)) {
            if (IsCourseEvent(field)) {
                continue;
            }

            switch (field.GetValue(action)) {
                case FsmEvent { Name.Length: > 0 }:
                case FsmEvent[] events when Array.Exists(events, fsmEvent => fsmEvent is { Name.Length: > 0 }):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an event field of an action is one that the action sends only as it runs its course: as it finishes
    /// (finishEvent), or as its animation completes (animationCompleteEvent) or comes to a frame
    /// (animationTriggerEvent).
    /// </summary>
    private static bool IsCourseEvent(FieldInfo field) {
        return field.Name.Equals("finishEvent", StringComparison.OrdinalIgnoreCase) ||
               field.Name.Equals("animationCompleteEvent", StringComparison.OrdinalIgnoreCase) ||
               field.Name.Equals("animationTriggerEvent", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether an action is given an event of a name, which it may send its own FSM on to another state with.
    /// </summary>
    private static bool IsGiven(FsmStateAction action, string eventName) {
        foreach (var field in FieldsOf(action.GetType(), EventFields, IsEventField)) {
            switch (field.GetValue(action)) {
                case FsmEvent fsmEvent when fsmEvent.Name == eventName:
                    return true;
                case FsmEvent[] events when Array.Exists(events, each => each?.Name == eventName):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a field of an action holds an event, or events, that it may send its own FSM on with.
    /// </summary>
    private static bool IsEventField(FieldInfo field) {
        return field.FieldType == typeof(FsmEvent) || field.FieldType == typeof(FsmEvent[]);
    }
}
