using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// A mechanism that the interact button starts, like a toll machine or a door that takes an item. Its FSM waits for the
/// interact event in an idle state, runs a prompt in which the hero pays or confirms, and then changes the world, which
/// two-player saves replay in the game of the partner. FsmScan's --interactions sorts the FSMs of all scenes with the
/// same rules, which is how they were checked.
/// </summary>
internal sealed class CoopMechanism {
    /// <summary>
    /// The event that the interact button sends to the FSM of an interactable object.
    /// </summary>
    private const string InteractEvent = "INTERACT";

    /// <summary>
    /// Events that a state waits for while a dialogue or a yes/no box is open.
    /// </summary>
    private static readonly HashSet<string> WaitEvents = ["YES", "NO", "CONVO_END", "LINE_END"];

    /// <summary>
    /// Events that leave a prompt without paying or confirming.
    /// </summary>
    private static readonly HashSet<string> CancelEvents = ["CANCEL", "NO", "FALSE", "HERO DAMAGED", "CONVO_END_FORCED"];

    /// <summary>
    /// Actions of the part of an interaction that belongs to the hero who pressed the button: prompts, payment,
    /// dialogue and moving the hero.
    /// </summary>
    private static readonly string[] PromptPrefixes = [
        "RunFSM", "DialogueYesNo", "RunDialogue", "TakeCurrency", "CurrencyCounterMethod",
        "RespondToCurrencyCounterEvents", "CollectableItemTake", "AddHeroInputBlocker", "HeroRelinquishControl",
        "WaitForHeroInPosition", "DoHeroMovement", "RelicBoardOwnerYesNo", "QuestCompleteYesNo"
    ];

    /// <summary>
    /// Actions of a prompt that pay for or confirm what comes after it.
    /// </summary>
    private static readonly string[] PaymentPrefixes = ["RunFSM", "DialogueYesNo", "TakeCurrency", "CollectableItemTake"];

    /// <summary>
    /// Actions that give the hero something, which makes an interaction belong to each player.
    /// </summary>
    private static readonly string[] GivePrefixes = [
        "SavedItemGet", "CollectableItemCollect", "AddCurrency", "SpawnPowerUpGetMsg", "SpawnSkillGetMsg",
        "SetShopItemPurchased", "OpenSimpleShopMenu", "SilkRationMachineGetRation"
    ];

    /// <summary>
    /// Actions that only test, switch or set the FSM's own variables. A state made of them alone changes nothing, so on
    /// the way from a prompt to the payment, like a lock working out which key the hero has, it belongs to the prompt.
    /// </summary>
    private static readonly HashSet<string> SilentActions = [
        "StringSwitch", "IntSwitch", "BoolTest", "BoolAllTrue", "BoolAnyTrue", "BoolNoneTrue", "IntCompare",
        "FloatCompare", "StringCompare", "PlayerDataBoolTest", "PlayerDataVariableTest", "SetStringValue",
        "SetObjectValue", "SetBoolValue", "SetIntValue", "SetFloatValue", "BuildString", "NextFrameEvent"
    ];

    /// <summary>
    /// The uses of things of the room that cost nothing and ask nothing, so that no payment or prompt tells them from
    /// a thing that a player only looks at, but that change the room for whoever is in it: a door that its button
    /// opens once its machines run, a floor that gives way under what a player reads, and what a player reaches for
    /// that wakes the fight around it. By the scene, the object and its FSM, with the state in which the change of the
    /// room starts; the states before it are the part of the player who pressed the button. As a player reaches for
    /// what wakes a fight, the music before it ends for everybody: started a state later, it went on under the fight
    /// for the other player (two test games, 12-23). What lies on the table of the cellar was the business of the one
    /// who reached for it: the ants came for both, but for the other player the table and the two walls that they come
    /// through stood whole, the way out stayed open, and they could reach for it again, which shuts the way out until
    /// a fight ends (two test games, 12-24).
    /// </summary>
    private static readonly Dictionary<(string Scene, string Object, string Fsm), string> FreeStarts = new() {
        [("ant_08", "BattleStart Inspect Region", "Control")] = "Crash",
        [("bay_island", "door_control", "Control")] = "Open",
        [("bay_island_basement_boss", "Inspect Region", "Control")] = "Break Antic",
        [("bay_cave_11", "Inspect Region", "Control")] = "Hornet Reach",
        [("bay_raft", "Inspect Region", "Control")] = "Hornet Kneel",
        [("bay_island_test", "Inspect Region Battle Start", "Control")] = "Hornet React"
    };

    private CoopMechanism(
        HashSet<string> idleStates,
        HashSet<string> promptStates,
        Dictionary<string, HashSet<string>> worldStarts
    ) {
        IdleStates = idleStates;
        PromptStates = promptStates;
        WorldStarts = worldStarts;
    }

    /// <summary>
    /// The states in which the FSM waits for the interact button.
    /// </summary>
    public HashSet<string> IdleStates { get; }

    /// <summary>
    /// The states of the prompt, in which the hero pays or confirms.
    /// </summary>
    public HashSet<string> PromptStates { get; }

    /// <summary>
    /// The states in which the change to the world starts, each with the states it goes through until the FSM waits
    /// for the interact button again.
    /// </summary>
    public Dictionary<string, HashSet<string>> WorldStarts { get; }

    /// <summary>
    /// Whether an action belongs to the prompt of the hero who pressed the button.
    /// </summary>
    public static bool IsPromptAction(FsmStateAction action) => HasPrefix(action, PromptPrefixes);

    /// <summary>
    /// The state in which the change of the room starts of a thing of it whose use costs nothing and asks nothing (see
    /// <see cref="FreeStarts"/>), or null for any other FSM.
    /// </summary>
    public static string? FreeStartOf(Fsm fsm) {
        return fsm.GameObject is { } owner && owner != null
            ? FreeStarts.GetValueOrDefault((owner.scene.name.ToLowerInvariant(), owner.name, fsm.Name))
            : null;
    }

    /// <summary>
    /// Finds out whether an FSM is a mechanism, and which of its states are idle, prompt and change the world.
    /// </summary>
    /// <returns>The mechanism, or null if the FSM isn't one.</returns>
    public static CoopMechanism? Analyze(Fsm fsm) {
        var allStates = fsm.States ?? [];
        if (!allStates.Any(state => state != null && GetTransitions(state).Any(t => t.EventName == InteractEvent))) {
            return null;
        }

        var states = new Dictionary<string, FsmState>(StringComparer.Ordinal);
        foreach (var state in allStates) {
            if (state != null && state.Name != null) {
                states.TryAdd(state.Name, state);
            }
        }

        var idle = new HashSet<string>(
            states.Values.Where(state => GetTransitions(state).Any(t => t.EventName == InteractEvent))
                .Select(state => state.Name),
            StringComparer.Ordinal
        );
        if (IsCharacterOrBench(fsm, states.Values)) {
            return null;
        }

        var targets = states.Values.Where(state => idle.Contains(state.Name))
            .SelectMany(GetTransitions)
            .Where(t => t.EventName == InteractEvent && t.ToState != null && states.ContainsKey(t.ToState) &&
                        !idle.Contains(t.ToState))
            .Select(t => t.ToState)
            .Distinct()
            .ToList();

        if (FreeStartOf(fsm) is { } freeStart) {
            return new CoopMechanism(
                idle,
                Reach(states, targets, [.. idle, freeStart]),
                new Dictionary<string, HashSet<string>> { [freeStart] = Reach(states, [freeStart], idle) }
            );
        }

        // The prompt: the states from the interaction on that belong to the hero. The world starts in the states that
        // the prompt leads to when the hero paid or confirmed
        var prompt = new HashSet<string>(StringComparer.Ordinal);
        var starts = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var target in targets.Where(target => IsPrompt(states[target]))) {
            prompt.Add(target);
            queue.Enqueue(target);
        }

        while (queue.Count > 0) {
            foreach (var transition in GetTransitions(states[queue.Dequeue()])) {
                if (transition.ToState is not { } to || !states.TryGetValue(to, out var next) || idle.Contains(to)) {
                    continue;
                }

                if (IsPrompt(next)) {
                    if (prompt.Add(to)) {
                        queue.Enqueue(to);
                    }
                } else if (CancelEvents.Contains(transition.EventName ?? "")) {
                    continue;
                } else if (LeadsToPrompt(states, to, idle, [])) {
                    // Only works things out on the way to another prompt, which the payment may be in
                    if (prompt.Add(to)) {
                        queue.Enqueue(to);
                    }
                } else {
                    starts.Add(to);
                }
            }
        }

        // Wishes, rewards and travel belong to each player or to other rules, and so does an item lying in the world.
        // Only what follows the prompt counts: the bell at the shared house gives money at another use of it, once it
        // is up, and putting it up is for both
        var actions = Reach(states, prompt, idle).SelectMany(name => GetActions(states[name]));
        if (actions.Any(action => action.GetType().Namespace == "QuestPlaymakerActions" ||
                                  HasPrefix(action, GivePrefixes) ||
                                  action.GetType().Name.StartsWith("BeginSceneTransition", StringComparison.Ordinal)) ||
            (fsm.GameObject != null && fsm.GameObject.GetComponent<CollectableItemPickup>() != null)) {
            return null;
        }

        if (starts.Count == 0 ||
            !prompt.SelectMany(name => GetActions(states[name])).Any(action => HasPrefix(action, PaymentPrefixes))) {
            return null;
        }

        // A text that the prompt shows before the payment, like what a lock says, belongs to the prompt; talk after it
        // makes the interaction a conversation, which belongs to each player
        if (Reach(states, starts, idle).Where(name => !prompt.Contains(name))
            .SelectMany(name => GetActions(states[name]))
            .Any(action => action.GetType().Name.StartsWith("RunDialogue", StringComparison.Ordinal))) {
            return null;
        }

        return new CoopMechanism(
            idle,
            prompt,
            starts.ToDictionary(start => start, start => Reach(states, [start], idle), StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// Whether the FSM belongs to a character, whose conversations aren't mechanisms, or to a bench, which has rules of
    /// its own.
    /// </summary>
    private static bool IsCharacterOrBench(Fsm fsm, IEnumerable<FsmState> states) {
        var gameObject = fsm.GameObject;
        if (gameObject != null) {
            if (gameObject.name.Contains("NPC")) {
                return true;
            }

            foreach (var component in gameObject.GetComponents<MonoBehaviour>()) {
                var name = component == null ? "" : component.GetType().Name;
                if (name != nameof(PlayMakerNPC) && (name.Contains("NPC") || name.Contains("Npc"))) {
                    return true;
                }
            }
        }

        return states.SelectMany(GetTransitions)
            .Concat(fsm.GlobalTransitions ?? [])
            .Any(transition => transition.EventName?.StartsWith("BENCHREST", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// Whether a state belongs to a prompt: it pays, talks or moves the hero, or waits for a dialogue or a yes/no box.
    /// </summary>
    private static bool IsPrompt(FsmState state) {
        return GetActions(state).Any(action => HasPrefix(action, PromptPrefixes)) ||
               GetTransitions(state).Any(transition => WaitEvents.Contains(transition.EventName ?? ""));
    }

    /// <summary>
    /// Whether a state only tests, switches or sets variables, and leads through more such states to a prompt.
    /// </summary>
    private static bool LeadsToPrompt(
        Dictionary<string, FsmState> states,
        string name,
        HashSet<string> idle,
        HashSet<string> seen
    ) {
        if (!seen.Add(name) || !states.TryGetValue(name, out var state) ||
            !GetActions(state).All(action => SilentActions.Contains(action.GetType().Name))) {
            return false;
        }

        foreach (var transition in GetTransitions(state)) {
            if (transition.ToState is not { } to || !states.TryGetValue(to, out var next) || idle.Contains(to)) {
                continue;
            }

            if (IsPrompt(next) || LeadsToPrompt(states, to, idle, seen)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The states that the FSM can go through from the given states until it waits for the interact button again.
    /// </summary>
    private static HashSet<string> Reach(
        Dictionary<string, FsmState> states,
        IEnumerable<string> starts,
        HashSet<string> idle
    ) {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var start in starts) {
            if (states.ContainsKey(start) && reached.Add(start)) {
                queue.Enqueue(start);
            }
        }

        while (queue.Count > 0) {
            foreach (var transition in GetTransitions(states[queue.Dequeue()])) {
                if (transition.ToState is { } to && states.ContainsKey(to) && !idle.Contains(to) && reached.Add(to)) {
                    queue.Enqueue(to);
                }
            }
        }

        return reached;
    }

    private static IEnumerable<FsmStateAction> GetActions(FsmState state) {
        return (state.Actions ?? []).Where(action => action != null && action.Enabled);
    }

    private static FsmTransition[] GetTransitions(FsmState state) => state.Transitions ?? [];

    private static bool HasPrefix(FsmStateAction action, string[] prefixes) {
        var name = action.GetType().Name;
        foreach (var prefix in prefixes) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }
}
