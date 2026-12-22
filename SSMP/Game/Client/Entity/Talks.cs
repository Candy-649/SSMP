using System;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Hooks;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The talks with a creature, which every game runs by itself, as its state machine plays them: where it waits for a
/// player to talk to it, whether more of a talk comes, and where a talk is over. Each player talks to it in their own
/// game, as to any character (USER 10-10: "凭什么只能由先进房的角色触发啊"; see CoopSave.OwnTalks).
/// </summary>
internal static class Talks {
    /// <summary>
    /// How many states that each go on to the next by themselves are looked through for more of a talk, after a state
    /// that ended its dialogue (see <see cref="MoreFollows"/>), or for the way back to where its character waits to be
    /// talked to (see <see cref="ComesBack"/>).
    /// </summary>
    private const int LookAhead = 8;

    /// <summary>
    /// The FSM that a talking character tells about its talk when nothing else is set to hear it.
    /// </summary>
    private static readonly FieldInfo? NpcDialogueFsmField = typeof(PlayMakerNPC).GetField(
        "dialogueFsm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    /// <summary>
    /// The hook on how a talking character tells its FSM about a talk.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the hook is set.
    /// </summary>
    private static bool _hooked;

    /// <summary>
    /// Puts the hook on how a talking character tells its FSM about a talk in place, once.
    /// </summary>
    public static void PutHookInPlace() {
        if (_hooked) {
            return;
        }

        var send = typeof(PlayMakerNPC).GetMethod(
            "SendEvent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            [typeof(string)], null
        );
        if (send == null || send.ReturnType != typeof(bool)) {
            Logger.Warn(
                "Could not find how a talking character tells its FSM about a talk, so a talk of the local player " +
                "with a creature is not known for theirs"
            );
            return;
        }

        _hooked = Hooks.Add(send, OnNpcSendEvent);
    }

    /// <summary>
    /// Hook for a talking character telling its FSM about a talk: a creature takes the talk as the game has it, and the
    /// step that the talk takes it on is the local player's (see CoopSave.OwnTalks).
    /// </summary>
    private static bool OnNpcSendEvent(Func<PlayMakerNPC, string, bool> orig, PlayMakerNPC self, string eventName) {
        var told = self.CustomEventTarget != null
            ? self.CustomEventTarget
            : NpcDialogueFsmField?.GetValue(self) as PlayMakerFSM;
        if (told == null || OwnCreatures.Owning(told.gameObject) == null) {
            return orig(self, eventName);
        }

        OwnCreatures.LocalTalk = told.Fsm;
        try {
            return orig(self, eventName);
        } finally {
            OwnCreatures.LocalTalk = null;
        }
    }

    /// <summary>
    /// Whether an FSM that plays a talk is through it as it goes to a state: it leaves the state that ended its
    /// dialogue on this visit, and no more of the talk comes after (see <see cref="MoreFollows"/>).
    /// </summary>
    public static bool Ends(HutongGames.PlayMaker.Fsm fsm, FsmState toState) {
        if (fsm.ActiveState is not { } leaving) {
            return false;
        }

        // Whether this visit ended the dialogue, which is cleared for the next one
        var ended = Array.Exists(leaving.Actions, action => action is EndDialogue { Entered: true });
        ForgetEndsEntered(leaving);

        // A talk with a pause in it goes on: a creature ends its call, wakes, bows and then speaks again, and all of it
        // is the talk of the player who started it. Cut at the pause, the rest was played in the scene host's game, to
        // its player, who had not talked at all, and the player who had never heard it.
        return ended && !MoreFollows(fsm, toState);
    }

    /// <summary>
    /// Clears that the actions of a state that end dialogue were entered. The game sets it the first time one is
    /// entered and never clears it (FsmState.ActivateActions, checked in IL): from the second talk on, every state that
    /// ends dialogue read as having ended it, whether it got that far that time or not.
    /// </summary>
    private static void ForgetEndsEntered(FsmState state) {
        foreach (var action in state.Actions) {
            if (action is EndDialogue end) {
                end.Entered = false;
            }
        }
    }

    /// <summary>
    /// Whether a talk goes on from a state by itself: a line or a prompt comes within a few states that each go on to
    /// the next once they are done (see <see cref="LookAhead"/>).
    /// </summary>
    public static bool MoreFollows(HutongGames.PlayMaker.Fsm fsm, FsmState from) {
        return GoesOnInto(fsm, from, Runs);
    }

    /// <summary>
    /// Whether a state machine comes back from a state by itself to where its character waits for a player to talk to
    /// it (see <see cref="WaitsForOne"/>), within a few states that each go on to the next once they are done (see
    /// <see cref="LookAhead"/>), like the map seller after a no to her spar, who stands up and waits again.
    /// </summary>
    public static bool ComesBack(HutongGames.PlayMaker.Fsm fsm, FsmState from) {
        return GoesOnInto(fsm, from, WaitsForOne);
    }

    /// <summary>
    /// Whether a state of a talking character waits for a player to talk to it: a way out of it goes by the word that
    /// the character tells its FSM as a player starts a talk with it (see <see cref="OnNpcSendEvent"/>).
    /// </summary>
    public static bool WaitsForOne(FsmState state) {
        return Array.Exists(state.Transitions, transition => transition.EventName == "INTERACT");
    }

    /// <summary>
    /// Whether a state, or one of the few after it that each go on to the next once they are done (see
    /// <see cref="LookAhead"/>), is one that a test holds for.
    /// </summary>
    private static bool GoesOnInto(HutongGames.PlayMaker.Fsm fsm, FsmState from, Predicate<FsmState> test) {
        var state = from;
        for (var i = 0; i < LookAhead && state != null; i++) {
            if (test(state)) {
                return true;
            }

            state = Array.Find(state.Transitions, transition => transition.EventName == "FINISHED") is { } finished
                ? finished.ToFsmState ?? fsm.GetState(finished.ToState)
                : null;
        }

        return false;
    }

    /// <summary>
    /// Whether a state runs a line of a talk or a prompt.
    /// </summary>
    public static bool Runs(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && action is RunDialogueBase or YesNoAction);
    }
}
