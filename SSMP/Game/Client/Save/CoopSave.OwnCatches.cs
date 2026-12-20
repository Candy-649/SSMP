using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The catches of the creatures that every game runs by itself (see OwnCreatures): a part of the creature's own feels
/// the player of its game and tells the creature that it caught them for a combo of blows (see Catches.CatchEvents), as
/// the mites that hide under the cloth catch with their leap. It catches whoever it touches, whomever the creature goes
/// after, as the dash of the gardener of the shrines hits whoever it runs into (USER 12-04 "我觉得像沙克拉冲刺一样，谁都能
/// 被打到", "同理其他抓人比如说藏在布下面的小蜘蛛之类的也可以用类似的逻辑"): the game of the player caught plays the catch and
/// tells every other, which plays it too on the figure of that player while its creature is still in that move and its
/// own player is not caught, and plays none of it where its own player was caught before the word came (USER 12-04
/// "如果本地玩家被抓早于消息到达就不管这条"). Two players caught so are each caught in their own game, which the mod leaves
/// as it is, and the games need not show the same player caught (USER 12-04 "如果有两个人被抓，就都由游戏自己表演抓，mod
/// 不用去干涉这个，也不需要看到被抓的是一个人"). Before, a creature caught only the player it went after, and went through
/// any other unfelt: the charge of the lace of the tower ran through the user twice at 22:23:14 and 22:23:27 of 12-03.
///
/// Whether it caught them only the game of that player can tell: in another game they are a figure that no part of a
/// creature feels. A leap is one whole move, which that game plays to its end by itself, the combo of blows and the
/// backing off after it if it caught them, the landing if not, and then goes on from the latest step of the scene
/// host's (USER 11-16 "扑人不管扑没扑到都是一个完整的动作", "客机应该自己完成连斩，或者扑空", "求你了，让螃蟹自己扑好吗",
/// "扑完之后跟最新的动作"; see <see cref="PlaysOwnLeap"/>, <see cref="UpdateOwnLeaps"/>). It tells the scene host's game
/// that it caught them (USER 11-16 "实际上当然是客机自己回复扑到了"; see <see cref="TellOwnCatch"/>), which plays the
/// catch too while its creature is still in that leap, and not once it landed (USER 11-16 "如果延迟大，房主那边已经没扑
/// 到了，那就不演扑到了"; see <see cref="TakeOwnCatch"/>): every other game takes it from there as a step of the scene
/// host's. Before, the catch waited there for a step of the scene host's, as a step that another state machine told
/// the creature does, and the scene host's game said whether it caught them by where its own creature was as the word
/// came, a round trip late: the player was held for the blows of a creature that landed and walked off. A game that
/// plays the catch of another player has the creature go after that player's figure, and keeps off its own player
/// what it does to the player it caught (see <see cref="KeepOut"/>): the large mite pulls the player it caught up to
/// its blows, and played as a step of the scene host's, it would pull the player of every game there.
///
/// Nothing of the mod turns, moves or ends a catch while it holds a player, in whichever state machine of the creature
/// or of a part of it the catch is: the steps and words of other games for every state machine of it wait or go
/// nowhere until it is through (see <see cref="HoldsAPlayer"/>; USER 12-06 "类似的其他东西排查一下", "总之写成通用规则，
/// 用蕾丝那套"), and so for a thing that it threw (see CoopHits.ThrownCatches). Before, only the state machine that caught
/// waited: the scene host's step of the other state machine of the charging stick insect pulled it 0.4 as it drilled
/// the user, and set off the check of the ground there that cancels its attack, as its catch bounced it up (the user's
/// log of 12-05, 21:42:31.259 and 31.503).
///
/// A catch that something of the room tells the creature of, in whatever state it is, as the strands of the boss at
/// the end of the second act tell it, is played so too by the game of the player caught, through the whole move of
/// the catch, and the scene host's game plays it as well, but over a catch that it plays already: whenever a
/// player is caught, the catch is played, and only their own game hurts them (USER 11-09 "只要有玩家被抓了就演抓人，至于
/// 扣不扣血看本机先前的判定"; see <see cref="StartsOwnRoomCatch"/>).
///
/// A grab (see <see cref="IsGrabEvent"/>), which a part of the creature, or a state machine of it that each game runs
/// by itself, tells it of as it feels the player of its game, goes on by what befalls the player held, like a hurt that
/// lets them drop, which only their own game has: their game leads it, the scene host's game takes its every step
/// from there, and every other game takes those of the scene host's (see CoopSave.OwnLedMoves; USER 11-25 "套现有规
/// 则"). It grabs whoever it touches, as any catch of its own. Another player's strike may free the player held (see
/// CoopSave.OwnStruckFree). So goes a grab that the creature's state machine feels itself, as it goes into the game's
/// own grab at what a trigger of its own felt, like the scissors that snap at the player (see
/// <see cref="IsFeltGrab"/>), and one of a part that grabs the player itself before it tells the creature, like the
/// charge of the ghost of the maze.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells that a part of the creature's own
    /// caught the player of the game that sent it (see <see cref="TellOwnCatch"/>).
    /// </summary>
    private const ushort OwnCatchPart = 4;

    /// <summary>
    /// The events by which a part of a creature tells it that it grabbed the player, whom the creature then holds in a
    /// move that goes on by what befalls them, which the game of that player leads (see CoopSave.OwnLedMoves), and
    /// those by which a creature tells itself so, as it looks at what a thing of its own that grabbed the player set:
    /// the lost one of the cocoon goes into its cross slash, at the player that its catcher holds until the slash
    /// lets them go, as it sees that the catcher caught them (see <see cref="CatchesLocalPlayer"/>).
    /// </summary>
    private static readonly HashSet<string> GrabEvents = ["GRAB HERO", "CS TELE", "CS READY"];

    /// <summary>
    /// How many grabs of this game's player this game led, and moves that go by what its player has (see
    /// CoopSave.OwnTells), which numbers each (see OwnLeap.Move).
    /// </summary>
    private ulong _grabsLed;

    /// <summary>
    /// The latest catch of this game's player that each state machine of a creature that every game runs by itself
    /// was let go of, by the state that it would have gone to and the frame (see <see cref="RefuseCatch"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (string Into, int Frame)> _refusedCatches = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that play a catch of another player's, with the
    /// states of the catch, what is kept off this game's player meanwhile and the state that the catch came from (see
    /// <see cref="KeepOut"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (HashSet<FsmState> States, List<FsmStateAction> Muted, FsmState From)> _keptOut =
        new();

    /// <summary>
    /// The other state machines of creatures that every game runs by itself that a catch of another player tells to do
    /// something, with the states it tells them into and what is kept off this game's player in those (see
    /// <see cref="KeepOutTold"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (HashSet<FsmState> States, List<FsmStateAction> Muted)> _keptOutTold = new();

    /// <summary>
    /// The actions of a catch of another player that go by the figure of the player caught meanwhile, with the field
    /// that named this game's player and what it held (see <see cref="KeepOffLocalPlayer"/>).
    /// </summary>
    private readonly Dictionary<FsmStateAction, (System.Reflection.FieldInfo Field, object? Before)> _pointedAtCaught =
        new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself, each with the first state of a catch of each of
    /// its states that are of the move of a catch (see <see cref="CatchStateOf"/>).
    /// </summary>
    private readonly Dictionary<Fsm, Dictionary<FsmState, FsmState>> _catchStates = new();

    /// <summary>
    /// The state machines of creatures that every game runs by itself that leap at this game's player, in a game that
    /// follows the scene host's, which plays the leap here by itself until it is through (see
    /// <see cref="PlaysOwnLeap"/>).
    /// </summary>
    private readonly Dictionary<Fsm, OwnLeap> _ownLeaps = new();

    /// <summary>
    /// The latest step of the scene host's of each part of a creature that every game runs by itself that came while
    /// the creature played a move here by itself, and of each other state machine of a creature that held this game's
    /// player in a catch here meanwhile (see <see cref="HoldsAPlayer"/>), which each goes on from once the creature is
    /// through (see <see cref="TakeStepsHeldInMove"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (ClientPlayerData Host, CoopSaveUpdate Step)> _stepsHeldInMove = new();

    /// <summary>
    /// The catches of other players that came to the scene host's game before its creature got to the state that the
    /// catch came from there, each to be played as the creature gets there (see <see cref="TakeOwnCatch"/>,
    /// <see cref="TakeEarlyCatch"/>).
    /// </summary>
    private readonly Dictionary<Fsm, (ClientPlayerData Player, CoopSaveUpdate Word)> _earlyCatches = new();

    /// <summary>
    /// The state machine and the way of a catch of another player's that the scene host's game plays, while it takes
    /// it: the way, taken as the state machine runs, is sent by the state machine itself, and is taken as one from
    /// outside it, as it is when the word of the catch comes while the creature is there already, and not as a catch of
    /// this game's player (review of 3919e68: taken so, as a creature then caught only the player it went after, it was
    /// refused, and the scene host's game played none of it).
    /// </summary>
    private (Fsm Fsm, FsmTransition Way)? _othersCatchWay;

    /// <summary>
    /// Whether an event of a state machine of a creature, or of a part of it, is one by which a part of the creature
    /// tells it that it caught the player: for a combo of blows (see Catches.CatchEvents), or a grab (see
    /// <see cref="IsGrabEvent"/>), or one with which the creature's kind catches whoever touches what it watches, as
    /// its entry names it, like the CATCH of the large fly of the prison as its cage falls on the player (see
    /// EntityRegistry.IsCatchEventOf).
    /// </summary>
    private static bool IsCatchEvent(Fsm fsm, string name) {
        return Entity.Catches.CatchEvents.Contains(name) || IsGrabEvent(fsm, name) ||
               EntityRegistry.IsAnyCatchEvent(name) && OwnCreatures.Owning(fsm.GameObject) is { } creature &&
               EntityRegistry.IsCatchEventOf(creature, name);
    }

    /// <summary>
    /// Whether an event of a state machine of a creature, or of a part of it, is one by which a part of the creature
    /// tells it that it grabbed the player: one of the <see cref="GrabEvents"/>, or one that the entry of the
    /// creature's kind names so, under a name that other creatures give to other things (see
    /// EntityRegistry.IsGrabEventOf), like the GRAB that the ghost of the maze is told as its charge grabs the player.
    /// </summary>
    private static bool IsGrabEvent(Fsm fsm, string name) {
        return GrabEvents.Contains(name) || EntityRegistry.IsAnyGrabEvent(name) &&
               OwnCreatures.Owning(fsm.GameObject) is { } creature && EntityRegistry.IsGrabEventOf(creature, name);
    }

    /// <summary>
    /// Whether a way of a state machine of a creature out of a state into another is a grab of the player that it
    /// feels itself, rather than one that a part of it tells it of (see <see cref="GrabEvents"/>): into a state that
    /// grabs the player by the game's own grab (see Catches.GrabsThePlayerIn), out of one that does not, at an event
    /// that an action of that state sends as it feels what touches it, a trigger, a collision or a count of what is in
    /// a zone, as the scissors that snap at the player feel them in their blades, and the thief of rosaries as it
    /// lands on them. The partner's figure in this game touches nothing, so what it feels is this game's player, as
    /// what a part that grabs feels is.
    /// </summary>
    private static bool IsFeltGrab(FsmState from, string eventName, FsmState? to) {
        return to != null && Entity.Catches.GrabsThePlayerIn(to) && !Entity.Catches.GrabsThePlayerIn(from) &&
               Feels(from, eventName);
    }

    /// <summary>
    /// Whether a way of a state machine of a creature out of a state into another is the start of a combo of blows on
    /// the player that it feels itself, rather than one that a part of it tells it of (see Catches.CatchEvents): at an
    /// event that an action of the state sends as it feels what touches it, into a state that looks whether the player
    /// can be hurt and then goes on into the one that a catch leads to, as the charge of the lace fights goes into the
    /// combo as it runs into the player. No part told it, so that it was taken for a step as any other: every game
    /// played it on its own player (USER 12-01 "这个蕾丝真的抓房主抓到我！").
    /// </summary>
    private static bool IsFeltCombo(FsmState from, string eventName, FsmState? to) {
        return to != null && Array.Exists(to.Actions, action => action is CanHeroTakeDamage) &&
               Array.Exists(
                   to.Transitions,
                   way => way.EventName == FsmEvent.Finished.Name && Array.Exists(
                       to.Fsm.States,
                       state => Array.Exists(
                           state.Transitions,
                           caught => caught.ToState == way.ToState && IsCatchEvent(to.Fsm, caught.EventName)
                       )
                   )
               ) && Feels(from, eventName);
    }

    /// <summary>
    /// Whether an action of a state sends an event as it feels what touches it, a trigger, a collision or a count of
    /// what is in a zone.
    /// </summary>
    private static bool Feels(FsmState from, string eventName) {
        if (eventName == FsmEvent.Finished.Name) {
            return false;
        }

        foreach (var action in from.Actions) {
            var kind = action.GetType().Name;
            var feels = kind.StartsWith("Trigger", StringComparison.Ordinal) ||
                        kind.StartsWith("Collision", StringComparison.Ordinal) ||
                        kind.StartsWith("CheckTrackTriggerCount", StringComparison.Ordinal);
            if (!action.Enabled || !feels) {
                continue;
            }

            foreach (var field in EventFieldsOf(action.GetType())) {
                var value = field.GetValue(action);
                if (value is FsmEvent sent && sent.Name == eventName ||
                    value is FsmEvent[] events && Array.Exists(events, each => each?.Name == eventName)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a way out of a state of a state machine of a creature takes it into a catch of the player: at an event
    /// by which a part of the creature tells it (see <see cref="IsCatchEvent"/>), or into a grab or a combo that it
    /// feels itself (see <see cref="IsFeltGrab"/>, <see cref="IsFeltCombo"/>).
    /// </summary>
    private static bool IsCatchWay(FsmState from, FsmTransition transition) {
        var to = transition.ToFsmState ?? from.Fsm.GetState(transition.ToState);
        return IsCatchEvent(from.Fsm, transition.EventName) || IsFeltGrab(from, transition.EventName, to) ||
               IsFeltCombo(from, transition.EventName, to);
    }

    /// <summary>
    /// Whether a way out of a state of a state machine of a creature takes it into a grab of the player: at an event by
    /// which a part of the creature or the state machine itself tells it of one (see <see cref="GrabEvents"/>), or into
    /// one that it feels itself (see <see cref="IsFeltGrab"/>).
    /// </summary>
    private static bool IsGrabWay(FsmState from, FsmTransition transition) {
        return IsGrabEvent(from.Fsm, transition.EventName) ||
               IsFeltGrab(from, transition.EventName, transition.ToFsmState ?? from.Fsm.GetState(transition.ToState));
    }

    /// <summary>
    /// Whether a creature goes after this game's player, or after no one in particular, so that what it aims at a
    /// player goes at this game's player, as it does in a game of one.
    /// </summary>
    private static bool GoesAfterLocalPlayer(GameObject creature) {
        return GamePatcher.TargetOf(creature) is not { } target ||
               HeroController.SilentInstance is { } hero && target == hero.gameObject;
    }

    /// <summary>
    /// Lets go of the start of a combo that a creature that every game runs by itself goes into as it feels this
    /// game's player, who cannot be hurt just now, which the game goes into and out of again (see
    /// <see cref="IsFeltCombo"/>). The creature goes on as if it felt nothing, until the player comes into it again;
    /// one that feels them every frame while they stay there tries again every frame, which the log tells once (see
    /// <see cref="_refusedCatches"/>).
    /// </summary>
    /// <param name="fsm">The state machine that felt them.</param>
    /// <param name="creature">The creature.</param>
    /// <param name="toState">The state of the combo.</param>
    private void RefuseCatch(Fsm fsm, GameObject creature, FsmState toState) {
        MachineSwitchToStateField?.SetValue(fsm, null);
        var frame = Time.frameCount;
        var again = _refusedCatches.TryGetValue(fsm, out var last) && last.Into == toState.Name &&
                    frame - last.Frame <= 1;
        _refusedCatches[fsm] = (toState.Name, frame);
        if (!again) {
            Logger.Info(
                $"[Own creatures] '{fsm.Name}' of '{OwnCreatures.PlaceOf(creature)}' would go to " +
                $"'{toState.Name}' as it touched the local player, who cannot be hurt now, and catches nobody"
            );
        }
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes to a state because a part of the
    /// creature's own caught this game's player and told it so (see Catches.CatchEvents), or a part of the room did, as
    /// the strands of the boss at the end of the second act tell it: they catch the player of their own game only (see
    /// Catches.SetsOffRoomPart). So does a grab that it tells itself of, by what a thing of its own that grabbed
    /// the player set, which only this game's player sets off here: the catcher of the lost one of the cocoon, which
    /// grabs whoever touches it, has the game of the player it caught tell the creature so (see
    /// <see cref="GrabEvents"/>), and so does a grab or a combo that it feels itself (see <see cref="IsFeltGrab"/>,
    /// <see cref="IsFeltCombo"/>). What sent the event is the state machine that was running as it was sent: none as
    /// this game plays a step that another game took, which it does from outside every state machine, as it does a
    /// catch of another player's (see <see cref="_othersCatchWay"/>), and a step of the scene host's that it plays from
    /// within the state machine itself is no feel of its own either. So is a catch that the state machine felt through
    /// an object of its own that it watches, which comes from no state machine (see <see cref="FeltThroughWatched"/>),
    /// but for one that this game plays from outside.
    /// </summary>
    private bool CatchesLocalPlayer(Fsm fsm, FsmState toState, GameObject creature) {
        if (fsm.LastTransition is not { } transition || transition.ToState != toState.Name ||
            fsm.ActiveState is not { } from || !IsCatchWay(from, transition)) {
            return false;
        }

        if (Fsm.EventData?.SentByFsm is not { } part) {
            return _othersCatchWay?.Fsm != fsm && !OwnCreatures.PlaysSceneHostsStep(fsm) &&
                   FeltThroughWatched(fsm, from, transition.EventName);
        }

        return part == fsm
            ? (IsGrabWay(from, transition) || IsFeltCombo(from, transition.EventName, toState)) &&
              !OwnCreatures.PlaysSceneHostsStep(fsm)
            : part.GameObject is { } catcher && catcher != null &&
              (OwnCreatures.Owning(catcher) is { } owner
                  ? owner == creature
                  : CoopHits.IsRoomObject(catcher.transform));
    }

    /// <summary>
    /// Whether a state of a state machine of a creature goes on by an event as it feels this game's player touch an
    /// object other than its own that it watches, like the cage of the large fly of the prison, which its stomp watches
    /// for the player: the object tells the state machine of the touch through a component of its own, which no state
    /// machine sends (see TouchedByLocalPlayer), and the partner's figure touches nothing here, so a touch of the
    /// object now is this game's player's (see Catches.TouchesTheLocalPlayer).
    /// </summary>
    private static bool FeltThroughWatched(Fsm fsm, FsmState from, string eventName) {
        foreach (var action in from.Actions) {
            if (FeelsTouch(action, out _) && !FeelsLeaving(action) && Sends(action, eventName) &&
                TouchObjectOf(action) is { OwnerOption: OwnerDefaultOption.SpecifyGameObject } watched &&
                fsm.GetOwnerDefaultTarget(watched) is { } watchedObject && watchedObject != null &&
                Entity.Catches.TouchesTheLocalPlayer(watchedObject)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a catch takes a state machine to a state (see Catches.CatchEvents).
    /// </summary>
    private static bool IsCatchState(Fsm fsm, FsmState state) {
        return fsm.GlobalTransitions.Any(
                   transition => transition.ToState == state.Name && IsCatchEvent(fsm, transition.EventName)
               ) ||
               fsm.States.Any(
                   from => from.Transitions.Any(
                       transition => transition.ToState == state.Name && IsCatchWay(from, transition)
                   )
               );
    }

    /// <summary>
    /// Whether a grab takes a state machine to a state (see <see cref="GrabEvents"/>).
    /// </summary>
    private static bool IsGrabState(Fsm fsm, FsmState state) {
        return fsm.GlobalTransitions.Any(
                   transition => transition.ToState == state.Name && IsGrabEvent(fsm, transition.EventName)
               ) ||
               fsm.States.Any(
                   from => from.Transitions.Any(
                       transition => transition.ToState == state.Name && IsGrabWay(from, transition)
                   )
               );
    }

    /// <summary>
    /// The state that a catch takes a state machine to (see <see cref="IsCatchState"/>), if a state is of the move of
    /// the catch from there (see <see cref="MoveOf"/>), or null.
    /// </summary>
    private FsmState? CatchStateOf(Fsm fsm, FsmState state) {
        if (!_catchStates.TryGetValue(fsm, out var firsts)) {
            firsts = new Dictionary<FsmState, FsmState>();
            var catches = CatchFirstsOf(fsm);
            foreach (var each in fsm.States) {
                if (!catches.Contains(each)) {
                    continue;
                }

                foreach (var inCatch in MoveOf(fsm, each)) {
                    firsts.TryAdd(inCatch, each);
                }
            }

            _catchStates[fsm] = firsts;
        }

        return firsts.TryGetValue(state, out var first) ? first : null;
    }

    /// <summary>
    /// The states of the move of a state machine of a creature that every game runs by itself from a state (see
    /// Entity.Action.FsmReader.MoveFrom), where a catch starts a move of its own: the move of a catch ends where
    /// another catch starts, and what the two both go on into is the move of each, like the steal of the thief of
    /// rosaries, which it goes into from either of its two catches, and the blows of the combo that the lace fights go
    /// into from either of theirs (review of 8b9e97e: as a state that the other catch leads into too, the steal was of
    /// neither catch, and a game that played the catch of another player robbed and hurt its own player there). So is
    /// what it goes on into that the move of another catch leads into too (see <see cref="CatchMovesOf"/>).
    /// </summary>
    private static HashSet<FsmState> MoveOf(Fsm fsm, FsmState first) {
        return CatchMovesOf(fsm).TryGetValue(first, out var move)
            ? new HashSet<FsmState>(move)
            : Entity.Action.FsmReader.MoveFrom(fsm, first);
    }

    /// <summary>
    /// The moves of the catches of each state machine of the creatures that every game runs by itself, by their first
    /// states, found the first time they are asked for (see <see cref="CatchMovesOf"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<Fsm, Dictionary<FsmState, HashSet<FsmState>>> CatchMoves = new();

    /// <summary>
    /// The moves of the catches of a state machine (see <see cref="MoveOf"/>), found together until none grows: a state
    /// that the move of a catch goes on into, which the move of another catch leads into too, is of each, like the last
    /// blow of the lace fights, which the catch of the charge goes on into, and the combo of the other two catches
    /// (review of 635f0d8: as of the other catches alone, the move of the catch of the charge ended a state early, and
    /// the last blow went at the player that the scene host's game had it go after, or was kept off the player that it
    /// caught).
    /// </summary>
    private static Dictionary<FsmState, HashSet<FsmState>> CatchMovesOf(Fsm fsm) {
        if (CatchMoves.TryGetValue(fsm, out var moves)) {
            return moves;
        }

        var catches = CatchFirstsOf(fsm);
        var inMoves = new HashSet<FsmState>();
        moves = new Dictionary<FsmState, HashSet<FsmState>>();
        int found;
        do {
            found = inMoves.Count;
            foreach (var first in catches) {
                var move = Entity.Action.FsmReader.MoveFrom(fsm, first, catches.Contains, inMoves.Contains);
                moves[first] = move;
                inMoves.UnionWith(move);
            }
        } while (inMoves.Count > found);

        CatchMoves.Add(fsm, moves);
        return moves;
    }

    /// <summary>
    /// Whether a state of a creature is about the player whom it has: it does something to this game's player (see
    /// Entity.Action.FsmReader.DealsWithThePlayerIn), or is of the move of a catch (see <see cref="MoveOf"/>), whose
    /// looks are at the player caught, where the blows of it go on, and which the game of that player plays to its end
    /// by itself (see <see cref="PlaysOwnLeap"/>).
    /// </summary>
    internal static bool IsAboutAPlayer(FsmState state) {
        return Entity.Action.FsmReader.DealsWithThePlayerIn(state) ||
               CatchMovesOf(state.Fsm).Values.Any(move => move.Contains(state));
    }

    /// <summary>
    /// The states of each state machine of the creatures that every game runs by itself that a catch takes it to (see
    /// <see cref="IsCatchState"/>), found the first time they are asked for.
    /// </summary>
    private static readonly ConditionalWeakTable<Fsm, HashSet<FsmState>> CatchFirsts = new();

    /// <summary>
    /// The states of a state machine that a catch takes it to (see <see cref="CatchFirsts"/>).
    /// </summary>
    private static HashSet<FsmState> CatchFirstsOf(Fsm fsm) {
        if (!CatchFirsts.TryGetValue(fsm, out var states)) {
            states = new HashSet<FsmState>(fsm.States.Where(state => IsCatchState(fsm, state)));
            CatchFirsts.Add(fsm, states);
        }

        return states;
    }

    /// <summary>
    /// Whether a state is one of a leap that catches: one that a catch can come from (see Catches.CatchEvents), and
    /// that does something. A state of nothing but ways out is one where a state machine waits to hear of a catch, like
    /// the one by which the knight holds the player for its blows, which waits so all the time (review: one that came
    /// to it as a game that follows the scene host's took the room played every step of its own there ever after, and
    /// told the scene host's game of each catch of its own too).
    /// </summary>
    private static bool IsLeapState(FsmState state) {
        return state.Actions.Length > 0 &&
               state.Transitions.Any(transition => Entity.Catches.CatchEvents.Contains(transition.EventName));
    }

    /// <summary>
    /// The way of a catch out of a state into the given state, by a way out of the state or out of every state of its
    /// state machine, or null if none leads there.
    /// </summary>
    private static FsmTransition? CatchWay(FsmState state, string into) {
        return state.Transitions.FirstOrDefault(
                   transition => transition.ToState == into && IsCatchWay(state, transition)
               ) ??
               state.Fsm.GlobalTransitions.FirstOrDefault(
                   transition => transition.ToState == into && IsCatchEvent(state.Fsm, transition.EventName)
               );
    }

    /// <summary>
    /// Lets a state machine of a creature that every game runs by itself go to a state. Out of the states of a catch
    /// that was not of this game's player, what it does to the player it caught is let back in, but on a way that every
    /// state has, into what it does as it lets go of them (see <see cref="KeepOutOfTheAftermath"/>), and so it is as
    /// something tells it that it caught this game's player meanwhile, whose catch it is then (review: the strands of
    /// the boss at the end of the second act caught the player of a game that played a catch of another player, who
    /// was neither held nor hurt by their own catch). Into a state of a catch of another player from outside it, its
    /// first or one after it, as a member who comes in while it plays the catch is put there, it is kept off this
    /// game's player (see <see cref="KeepOut"/>; review: put into the slash of that boss, they were cut by it).
    /// </summary>
    private void EnterOwnState(Action<Fsm, FsmState> orig, Fsm fsm, FsmState toState) {
        GoOnFromCheck(fsm);
        if (_ownLeaps.TryGetValue(fsm, out var leap)) {
            leap.Played.Add(toState.Name);
        }

        _cameInFrame[fsm] = Time.frameCount;
        ForgetFreeOwed(fsm, toState);
        LetGoOfOwnFollow(fsm);
        NoteLeaving(fsm, toState);
        LetDieAsBeforeCatch(fsm, toState);
        if (!_statesBehind.TryGetValue(fsm, out var behind)) {
            _statesBehind[fsm] = behind = [];
        }

        behind.Add(toState.Name);
        if (_keptOutTold.TryGetValue(fsm, out var told) &&
            (!told.States.Contains(toState) || GoesAfterLocalPlayer(fsm.GameObject))) {
            foreach (var action in told.Muted) {
                LetLocalPlayerBackIn(action);
            }

            _keptOutTold.Remove(fsm);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes to '{toState.Name}' of '{fsm.Name}', " +
                "out of what a catch of another player told it, with the local player let back in"
            );
        }

        if (_keptOut.TryGetValue(fsm, out var kept) &&
            (CatchesLocalPlayer(fsm, toState, fsm.GameObject) ||
             !kept.States.Contains(toState) && !KeepOutOfTheAftermath(fsm, toState, kept))) {
            foreach (var action in kept.Muted) {
                LetLocalPlayerBackIn(action);
            }

            _keptOut.Remove(fsm);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' is through the catch in '{fsm.Name}' and " +
                $"goes to '{toState.Name}', with the local player let back in"
            );
        }

        // Not on its way on in the move of the catch it is in, which may be of another catch too (see CatchMovesOf)
        var startsCatch = false;
        if (!_keptOut.ContainsKey(fsm) && CatchStateOf(fsm, toState) is { } catchState &&
            !(CatchStateOf(fsm, fsm.ActiveState) is { } inCatch && MoveOf(fsm, inCatch).Contains(toState)) &&
            !GoesAfterLocalPlayer(fsm.GameObject)) {
            KeepOut(fsm, catchState);
            FollowGrab(fsm, catchState);
            startsCatch = toState == catchState && !CatchesUpInAFrame(fsm, toState);
        }

        // What it tells the parts of the room as the state starts is of the step (see CoopSave.PartLooks)
        var outer = _stepOf;
        _stepOf = OwnCreatures.Owning(fsm.GameObject);
        try {
            EnterQuietOnTheWay(orig, fsm, toState);
        } finally {
            _stepOf = outer;
        }

        if (startsCatch) {
            ShowCatchScene(fsm);
        }
    }

    /// <summary>
    /// Whether the health of each creature that is in a catch did not decide its death before it (see
    /// HealthManager.hasSpecialDeath), by the state machine that went into the catch (see
    /// <see cref="LetDieAsBeforeCatch"/>).
    /// </summary>
    private readonly Dictionary<Fsm, bool> _specialDeathBefore = new();

    /// <summary>
    /// Has a creature that something takes out of the middle of a catch die by its health as it did before the catch.
    /// The boss that takes a player off the screen keeps itself from dying meanwhile, and takes that back as it lets
    /// go of them. In the game nobody else is there to strike it, but a teammate can stun it as the grab begins, or by
    /// a blow that comes from their game as it stands aside for the scene of it (see CoopSave.OwnCatchScenes): it
    /// stayed so, and near the end of its fight it would have stood there with no health left and never died, until it
    /// grabbed someone again (found by reading; USER 12-14 "还有个boss有处决玩家的动画。。。虽然没打到，但是这个看看会不会有
    /// 问题").
    /// </summary>
    private void LetDieAsBeforeCatch(Fsm fsm, FsmState toState) {
        if (!fsm.GameObject.TryGetComponent<HealthManager>(out var health)) {
            return;
        }

        if (CatchStateOf(fsm, toState) != null) {
            _specialDeathBefore.TryAdd(fsm, health.hasSpecialDeath);
            return;
        }

        if (!_specialDeathBefore.TryGetValue(fsm, out var before)) {
            return;
        }

        var goesOn = Array.Exists(fsm.ActiveState.Transitions, way => way.ToState == toState.Name);
        if (goesOn && Entity.Action.FsmReader.Rests(toState)) {
            return;
        }

        _specialDeathBefore.Remove(fsm);
        if (goesOn || health.hasSpecialDeath == before) {
            return;
        }

        health.hasSpecialDeath = before;
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes out of the middle of a catch, from " +
            $"'{fsm.ActiveStateName}' to '{toState.Name}' of '{fsm.Name}', and " +
            (before ? "does not die" : "dies") + " by its health alone, as before it"
        );
    }

    /// <summary>
    /// Keeps off this game's player what a state machine of a creature that every game runs by itself does to the
    /// player it caught, as it goes into a catch of another player, of which the given state is the first, until it is
    /// through the move of the catch (see <see cref="MoveOf"/>): the knight, as it held another
    /// player for its blows, pulled this game's player up to it too. So is what it does to the player whose silk it
    /// looks at, in the move from the look (see CoopSave.OwnSilkLooks), and its putting out of the note of a grab of
    /// this game's player that it did not take yet (see <see cref="GrabNotesPutOutIn"/>).
    /// </summary>
    private void KeepOut(Fsm fsm, FsmState toState) {
        var states = MoveOf(fsm, toState);
        var muted = PlayersOwnIn(fsm, states);
        var notes = GrabNotesPutOutIn(fsm, states);
        muted.AddRange(notes);
        foreach (var action in muted) {
            KeepOffLocalPlayer(action);
        }

        _keptOut[fsm] = (states, muted, fsm.ActiveState);
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes into '{toState.Name}' of '{fsm.Name}', a " +
            $"catch of another player, with {muted.Count} of what it does to the player caught kept off the local " +
            "player" + (notes.Exists(note => ((SetBoolValue) note).boolVariable.Value)
                ? ", and the note of a grab of the local player that it did not take yet, which it takes after it"
                : "")
        );

        // What it tells its other state machines in the catch, which they go into here too, as it tells them here or
        // as the scene host's step of theirs comes
        foreach (var state in states) {
            foreach (var action in state.Actions) {
                if (!action.Enabled && !muted.Contains(action)) {
                    continue;
                }

                foreach (var (other, into) in Entity.Action.FsmReader.StatesToldBy(action)) {
                    KeepOutTold(other, into);
                }
            }
        }
    }

    /// <summary>
    /// Keeps an action that is this game's player's own off them while a creature that every game runs by itself plays
    /// a catch of another player: one with which it takes where the player is, or puts its own things at them, goes by
    /// the figure of the player it goes after, the one caught (see Entity.Action.FsmReader.PointAtFigure), and any
    /// other is switched off. The conch fly that drills along the player it caught took where the player was with an
    /// action that was switched off, drilled to the corner of the world and flew back from there, 92 away (Luminary's
    /// log of 11-29, 15:18:02.168; USER "这个小螺蝇好像有bug").
    /// </summary>
    private void KeepOffLocalPlayer(FsmStateAction action) {
        if (action.Fsm?.GameObject is { } creature && GamePatcher.TargetOf(creature) is { } caught &&
            !(HeroController.SilentInstance is { } hero && caught == hero.gameObject) &&
            Entity.Action.FsmReader.PointAtFigure(action, caught) is { } pointed) {
            _pointedAtCaught[action] = pointed;
            return;
        }

        action.Enabled = false;
    }

    /// <summary>
    /// Lets an action that was kept off this game's player in a catch of another player (see
    /// <see cref="KeepOffLocalPlayer"/>) back at them.
    /// </summary>
    private void LetLocalPlayerBackIn(FsmStateAction action) {
        if (_pointedAtCaught.Remove(action, out var pointed)) {
            Entity.Action.FsmReader.PointBack(action, pointed.Field, pointed.Before);
            return;
        }

        action.Enabled = true;
    }

    /// <summary>
    /// What a state machine of a creature does to this game's player in the given states (see
    /// Entity.Action.FsmReader.PlayersOwnActionsOf), and the templates that it runs on the player there and
    /// waits to end besides, which are left running as actions that may send it on: the scissors that snap at the
    /// player run the game's grab so, which hurts the player and holds them, and played for another player's grab they
    /// would have grabbed this game's player too. In a catch of another player where it goes on is the scene host's or
    /// the leading game's, not the end of a template here.
    /// </summary>
    internal static List<FsmStateAction> PlayersOwnIn(Fsm fsm, HashSet<FsmState> states) {
        var found = Entity.Action.FsmReader.PlayersOwnActionsOf(fsm).FindAll(
            action => states.Contains(action.State)
        );
        foreach (var state in states) {
            foreach (var action in state.Actions) {
                if (action.Enabled && !found.Contains(action) &&
                    Entity.Action.FsmReader.RunsSomethingOnThePlayer(action)) {
                    found.Add(action);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The actions in the given states of a state machine that put out its note that a thing of the creature's own
    /// grabbed the player, which it looks at to go into the grab (see <see cref="GrabEvents"/>): only this game's
    /// player sets the note off here, so in a catch of another player its putting out is this game's player's own,
    /// kept off them as what the catch does to the player caught (see <see cref="KeepOut"/>). The lost one of the
    /// cocoon puts it out as its cross slash starts: played for another player caught, the slash put out the note of
    /// a grab of this game's player by its catcher that it had not looked at yet, and the catcher held them for good,
    /// as the slash's letting go was kept off them (review of 9159c72: two players caught at once). Kept, the note
    /// takes the creature into the grab of this game's player at its next look, once it is through the other's.
    /// </summary>
    private static List<FsmStateAction> GrabNotesPutOutIn(Fsm fsm, HashSet<FsmState> states) {
        var notes = new HashSet<string>();
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (action is BoolTest { boolVariable.Name: { Length: > 0 } note, isTrue.Name: { } grab } &&
                    GrabEvents.Contains(grab)) {
                    notes.Add(note);
                }
            }
        }

        var found = new List<FsmStateAction>();
        foreach (var state in states) {
            foreach (var action in state.Actions) {
                if (action is SetBoolValue { Enabled: true, boolVariable.Name: { } note, boolValue.Value: false } &&
                    notes.Contains(note)) {
                    found.Add(action);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// follow a grab of another player's as it goes into it, with what it does to the player held kept off this
    /// game's (see <see cref="KeepOut"/>): the game of the player that it goes after leads it (see
    /// CoopSave.OwnLedMoves), and a hurt of this game's player would let that player drop here. The scene host's game
    /// follows a grab of another player's as it plays it, by the number that their game gave it (see
    /// <see cref="PlayOthersCatch"/>), and plays one that their game told it of with no number as a catch that it does
    /// not lead by itself (review of 4aae450: it followed it by no number, whose steps never came).
    /// </summary>
    private void FollowGrab(Fsm fsm, FsmState grabState) {
        if (OwnCreatures.RunsHere(fsm.GameObject) || _ledMoves.ContainsKey(fsm) || !IsGrabState(fsm, grabState) ||
            ThrownThings.CodeOf?.Invoke(GamePatcher.TargetOf(fsm.GameObject)) is not { } leader ||
            leader is ThrownThings.NoPlayer or ThrownThings.ThrowersPlayer) {
            return;
        }

        FollowLedMove(fsm, MoveOf(fsm, grabState), null, leader, 0);
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes into '{grabState.Name}' of '{fsm.Name}', " +
            $"a grab of the player {leader}, which goes on as their game leads it"
        );
    }

    /// <summary>
    /// Keeps off this game's player what a catch of another player tells another state machine of the creature to do
    /// to the player caught, in the states of the move that it tells it into, until it goes out of them: the knight's
    /// that puts the player it let go of back inside its arena, at where it has the player it goes after, put
    /// Luminary where it had let the user go, 12 units off, as the scene host's step of it came (her log of 11-19,
    /// 20:39:19.792; USER "还有我朋友有一次角色瞬移了"). Not into a catch of that state machine's own, which keeps itself
    /// (see <see cref="KeepOut"/>). Every move that the catch tells it into is kept so, as one: the handmaiden's spin
    /// tells its suck to start and to stop, and only the first of these that came up was kept, which was now the one
    /// and now the other (see CoopSave.OwnSilkLooks).
    /// </summary>
    private void KeepOutTold(Fsm fsm, FsmState into) {
        if (_keptOut.ContainsKey(fsm) || CatchStateOf(fsm, into) != null ||
            _keptOutTold.TryGetValue(fsm, out var kept) && kept.States.Contains(into)) {
            return;
        }

        var states = MoveOf(fsm, into);
        var muted = PlayersOwnIn(fsm, states);
        if (muted.Count == 0) {
            return;
        }

        foreach (var action in muted) {
            KeepOffLocalPlayer(action);
        }

        if (_keptOutTold.TryGetValue(fsm, out var told)) {
            told.States.UnionWith(states);
            told.Muted.AddRange(muted);
        } else {
            _keptOutTold[fsm] = (states, muted);
        }

        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' may be told into '{into.Name}' of " +
            $"'{fsm.Name}' by a catch of another player, with {muted.Count} of what it does there kept off the local " +
            "player"
        );
    }

    /// <summary>
    /// Keeps off this game's player what a state machine of a creature that every game runs by itself does to the
    /// player it caught on its way out of a catch of another player by a way that every state has, in the states that
    /// only that way leads to, until it is through them: a stun or the death of the creature as it holds a player lets
    /// go of them, and here that player is another: the boss at the end of the second act, stunned as it holds a
    /// player, gives them back control, their drawing and their gravity, which would take this game's player out of a
    /// dash. Not if the way leads back to where the creature was before the catch, which is its own life again. Whether
    /// it does.
    /// </summary>
    private bool KeepOutOfTheAftermath(
        Fsm fsm,
        FsmState toState,
        (HashSet<FsmState> States, List<FsmStateAction> Muted, FsmState From) kept
    ) {
        if (fsm.LastTransition is not { } way || way.ToState != toState.Name ||
            Array.IndexOf(fsm.GlobalTransitions, way) < 0) {
            return false;
        }

        var after = Entity.Action.FsmReader.StatesOnlyThrough(fsm, toState);
        if (after.Contains(kept.From)) {
            return false;
        }

        var muted = PlayersOwnIn(fsm, after);
        foreach (var action in muted) {
            KeepOffLocalPlayer(action);
        }

        kept.States.UnionWith(after);
        kept.Muted.AddRange(muted);
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' goes out of the catch in '{fsm.Name}' by " +
            $"'{way.EventName}' to '{toState.Name}', with {muted.Count} more of what it does to the player caught " +
            "kept off the local player"
        );
        return true;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// takes a step by itself as a part of a leap at this game's player, which this game plays to its end: from the
    /// first state that a catch can come from, through the catch, the combo and what the creature does after it by
    /// itself, or through the landing, until it comes to a state that goes by where the players are, whose way on is
    /// the scene host's, or to one that is of no such move (see <see cref="IsOfLeap"/>). The steps of the scene host's
    /// that come meanwhile wait, and it goes on from the latest of them once it is through (see
    /// <see cref="UpdateOwnLeaps"/>). A catch of this game's player is told to the scene host's game by the state
    /// machine that leapt (see <see cref="TellOwnCatch"/>), and the steps that the others of the creature are told
    /// meanwhile are this game's too (see <see cref="ToldInOwnLeap"/>). A talk is played so too, to its end (see
    /// CoopSave.OwnTalks).
    /// </summary>
    private bool PlaysOwnLeap(PlayMakerFSM machine, FsmState toState) {
        var fsm = machine.Fsm;
        var creature = machine.gameObject;
        // A catch that the leap plays, not one after it, which waits for the scene host's step here, nor one within a
        // move that this game leads, whose every step is told (review of 4aae450: the scene host's game played a grab
        // that this one did not, and waited for good for steps of it)
        _ownLeaps.TryGetValue(fsm, out var leap);
        if (leap is { Talk: false, Through: false, Led: false } && CatchesLocalPlayer(fsm, toState, creature)) {
            // It goes after the player it caught through the catch, as one that no leap led to does (see
            // StartsOwnRoomCatch): turned to another player in the move, as by the wound of their blow, or in the rest
            // of a move after a hurt of theirs, it kept the catch of this game's player off them (see KeepOut; review
            // of 5b1c183)
            GamePatcher.GoAfterGrabbed(creature, HeroController.instance.gameObject, fsm, MoveOf(fsm, toState));
            leap.Caught = true;
            TellOwnCatch(machine, toState);
        }

        // A talk that the local player starts before the fight is this game's to play (see CoopSave.OwnTalks)
        if (BeforeFight(fsm) && leap is not { Through: false } && OwnCreatures.LocalTalk == fsm) {
            StartsLocalTalk(machine, toState);
            return true;
        }

        // What a move that this game leads let out goes with it by itself (see CoopSave.OwnLedMoves). Nothing of its
        // own starts on the way through steps in a frame (see CatchesUpInAFrame)
        if (leap == null) {
            return GoesWithLedMove(machine, toState) ||
                   !CatchesUpInAFrame(fsm, toState) &&
                   (StartsOwnExtract(machine, toState) || StartsOwnRoomCatch(machine, toState) ||
                    StartsOwnStrikeBack(machine, toState) || StartsOwnLeap(machine, toState)) ||
                   ToldInOwnLeap(fsm, creature);
        }

        if (leap.Through) {
            return false;
        }

        // A talk goes on to its end, a catch that no leap led to through its move, and a leap until a state that goes
        // by where the players are. Every step of a move that this game leads is told, and so is the one out of it,
        // which is this game's too
        if (leap.Led) {
            TellLedStep(machine, toState, leap.Move, ++leap.Told);
        }

        if (leap.Talk ? !Entity.Talks.Ends(fsm, toState)
            : leap.Catch?.Contains(toState) ?? (!GoesByPlayers(toState) && IsOfLeap(leap, fsm, toState))) {
            return true;
        }

        leap.Through = true;
        Logger.Info(
            $"[Own creatures] '{leap.Place}' is through its {leap.What} in '{fsm.Name}', as it goes to " +
            $"'{toState.Name}'"
        );
        return leap.Led;
    }

    /// <summary>
    /// Whether a step of a state machine in a leap at this game's player is of the leap still: into a state that a
    /// catch can come from or that a catch leads to, or one of the move from one of those that it came to in the leap
    /// (see <see cref="MoveOf"/>). Past these, the creature is in a move of its own again, whose steps are found among
    /// the scene host's: the showman of the great stage, whose whirl is such a leap, went out of it by a blow, picked
    /// its next move and made that as of the leap, and the whirl in it, for 5 s in all, while the scene host's, which
    /// the player there struck a little later, was in another (both logs of 12-01, 20:53:27.021 to 31.935; USER
    /// "第16个boss似乎有骰子不一致"). Any other, like a strike back, goes on until a state that goes by where the players are.
    /// </summary>
    private static bool IsOfLeap(OwnLeap leap, Fsm fsm, FsmState toState) {
        if (leap.Moves == null) {
            return true;
        }

        if (IsLeapState(toState) || CatchFirstsOf(fsm).Contains(toState)) {
            leap.Moves.UnionWith(MoveOf(fsm, toState));
        }

        return leap.Moves.Contains(toState);
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// takes a step that another one of the creature or a part of it told it while the creature leaps at this game's
    /// player here, which is this game's to play as the leap is: the catch of this game's player and what it sets off,
    /// like the knight's hold of the player for its blows and the bounds of its arena that it keeps them in after it,
    /// which waited for a step of the scene host's that never came (review). So does a state machine of a part of it
    /// that takes its steps as the creature does, like the blades that the boss at the end of the second act sends
    /// away as it slashes the player it caught.
    /// </summary>
    private bool ToldInOwnLeap(Fsm fsm, GameObject creature) {
        var owner = OwnCreatures.Owning(creature);
        if (owner == null || Fsm.EventData?.SentByFsm is not { } sender || sender == fsm || sender.GameObject == null ||
            OwnCreatures.Owning(sender.GameObject) != owner) {
            return false;
        }

        foreach (var pair in _ownLeaps) {
            if (pair.Value is { Talk: false, Through: false } && pair.Key.GameObject == owner) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself plays a leap, a strike back, a catch or a talk here by itself
    /// now, in a game that follows the scene host's (see <see cref="PlaysOwnLeap"/>). Not one that is gone, which may
    /// have died in a move of its own that never got through here: the lace of the tower died in her leap at the user
    /// from 20:35:38.637 on, and the words of her corpse, of the side it turned to as it landed, would have waited for
    /// the end of it for good (the user's log of 12-01; review of 55ace97).
    /// </summary>
    private bool InOwnLeap(GameObject creature) {
        if (creature == null) {
            return false;
        }

        foreach (var pair in _ownLeaps) {
            if (!pair.Value.Through && pair.Key.GameObject == creature) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself holds a player in a catch here now, which nothing of the mod
    /// turns, moves or ends meanwhile (USER 12-06 "总之写成通用规则，用蕾丝那套"): a state machine of it, or of a part of it, is in
    /// the move of a catch (see <see cref="InCatchNow"/>). In the scene host's game, any such, of the scene host's
    /// player or of another's that it plays on their figure (see <see cref="PlayOthersCatch"/>); in a game that follows
    /// the scene host's, one that plays a move here by itself (see <see cref="PlaysOwnLeap"/>), in which it caught this
    /// game's player, as every other catch comes there with the steps of the scene host's. One that died in it holds no
    /// one any more, as the game lets go of the player then, though nothing here saw it through that move.
    /// </summary>
    /// <param name="creature">The creature, not a part of it.</param>
    private bool HoldsAPlayer(GameObject creature) {
        if (OwnCreatures.RunsHere(creature)) {
            foreach (var machine in PlayMakerFSM.FsmList) {
                if (OwnCreatures.Owning(machine.gameObject) == creature && InCatchNow(machine.Fsm)) {
                    return true;
                }
            }

            return false;
        }

        foreach (var pair in _ownLeaps) {
            if (!pair.Value.Through && InCatchNow(pair.Key) && OwnCreatures.Owning(pair.Key.GameObject) == creature) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself, switched on, is in the move of a catch now
    /// (see <see cref="CatchStateOf"/>).
    /// </summary>
    private bool InCatchNow(Fsm fsm) {
        return fsm.GameObject is { } holder && holder != null && holder.activeInHierarchy &&
               fsm.ActiveState is { } at && CatchStateOf(fsm, at) != null;
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself plays a catch of another player in a state,
    /// with what it does to the player caught kept off this game's player (see <see cref="KeepOut"/>).
    /// </summary>
    private bool KeepsLocalPlayerOut(Fsm fsm, FsmState state) {
        return _keptOut.TryGetValue(fsm, out var kept) && kept.States.Contains(state);
    }

    /// <summary>
    /// Has a creature that every game runs by itself, in a game that follows the scene host's, play by itself a catch
    /// of this game's player that no leap of its own led to: one that something of the room tells it of, in whatever
    /// state it is, as the strands of the boss at the end of the second act tell it that they caught the player. They
    /// catch the player of their own game only (see Catches.SetsOffRoomPart), so the catch is that player's: the
    /// creature goes after them, plays the catch here to its end, through its whole move, from the hold to the let go
    /// (see <see cref="MoveOf"/>), and the scene host's game is told, which plays it too (see
    /// <see cref="TakeOwnCatch"/>). Before, it waited for a step of the scene host's that never came, as a step that
    /// another state machine told it does, and the knight held the player it caught for as long, as its catch was over
    /// at the hold, which its other catch starts at (review of the user's log). So does a grab of this game's player
    /// that a part of it tells it of or that it feels itself (see <see cref="IsFeltGrab"/>), which this game leads.
    /// Whether it does.
    /// </summary>
    private bool StartsOwnRoomCatch(PlayMakerFSM machine, FsmState toState) {
        var creature = machine.gameObject;
        if (!CatchesLocalPlayer(machine.Fsm, toState, creature) || HeroController.SilentInstance is not { } hero) {
            return false;
        }

        GamePatcher.GoAfterGrabbed(creature, hero.gameObject, machine.Fsm, MoveOf(machine.Fsm, toState));
        var grab = IsGrabWay(machine.Fsm.ActiveState, machine.Fsm.LastTransition!);
        var what = grab ? "grab of the local player" : "catch of the local player";
        var leap = new OwnLeap(OwnCreatures.PlaceOf(creature), false, what) {
            Catch = MoveOf(machine.Fsm, toState),
            Led = grab,
            Move = grab ? ++_grabsLed : 0
        };
        _ownLeaps[machine.Fsm] = leap;
        Logger.Info(
            $"[Own creatures] '{leap.Place}' caught the local player into '{toState.Name}' of '{machine.FsmName}', " +
            "which it plays here by itself to its end" + (grab ? $", leading it as move {leap.Move}" : "")
        );
        TellOwnCatch(machine, toState, leap.Move);
        return true;
    }

    /// <summary>
    /// Has a state machine of a creature that every game runs by itself, in a game that follows the scene host's,
    /// play a leap at this game's player here by itself, as it goes to the first state of it, by itself or as a step
    /// of the scene host's (see <see cref="PlaysOwnLeap"/>). Whether it does.
    /// </summary>
    private bool StartsOwnLeap(PlayMakerFSM machine, FsmState toState) {
        if (!IsLeapState(toState) || !GoesAfterLocalPlayer(machine.gameObject) || _ownLeaps.ContainsKey(machine.Fsm)) {
            return false;
        }

        var leap = new OwnLeap(OwnCreatures.PlaceOf(machine.gameObject), false) {
            Moves = MoveOf(machine.Fsm, toState)
        };
        _ownLeaps[machine.Fsm] = leap;
        Logger.Info(
            $"[Own creatures] '{leap.Place}' leaps at the local player in '{toState.Name}' of '{machine.FsmName}', " +
            "which it plays here by itself to its end"
        );
        return true;
    }

    /// <summary>
    /// Keeps a step of the scene host's creature, in a game that follows it, while its creature here plays a leap at
    /// this game's player by itself (see <see cref="PlaysOwnLeap"/>), to go on from the latest once it is through.
    /// Whether it does.
    /// </summary>
    private bool KeepsForOwnLeap(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update) {
        if (!_ownLeaps.TryGetValue(fsm, out var leap)) {
            return false;
        }

        // The steps of the scene host's of the rest of a move after a hurt here go, whatever its creature did in it,
        // and the first one out of it ends that move here: the next move, or what cut the move short there (see
        // CoopSave.OwnHits; USER 11-22 "然后消失，等主机下一招")
        if (leap.Hit) {
            if (leap.Catch!.Contains(fsm.GetState(update.StateName))) {
                Logger.Info(
                    $"[Own creatures] '{leap.Place}' went to '{update.StateName}' of '{fsm.Name}' in " +
                    $"{player.Username}'s game, of the move after the hurt, which it plays here by itself"
                );
                return true;
            }

            _ownLeaps.Remove(fsm);
            Logger.Info(
                $"[Own creatures] '{leap.Place}' went to '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, out of the move after the hurt, and goes on from there here"
            );
            TakeStepsHeldInMove(fsm.GameObject);
            return false;
        }

        // A talk that is through here waits for the scene host's step out of it, as every one before that is let go
        // of (see CoopSave.OwnTalks)
        if (leap is { Talk: true, Through: true }) {
            EndsOwnTalkWait(player, fsm, leap, update);
            return false;
        }

        // It caught another player there meanwhile, and nobody here, where it plays that catch, as it is still in the
        // move (USER 12-04 "每个人那边只要还没有停，或者还没有抓到本地那个玩家就表演抓住了的挥刀"). The whirl of the showman of
        // the great stage went on here for a second past the player whom it had caught there (the user's log of 12-01,
        // 20:53:27.706)
        if (leap is { Moves: not null, Caught: false, Through: false } && update.PartCount == 0 &&
            CatchFirstsOf(fsm).Contains(fsm.GetState(update.StateName)) &&
            ThrownThings.FigureOf?.Invoke(update.Part, player.Id) is { } caught &&
            caught != HeroController.SilentInstance?.gameObject) {
            _ownLeaps.Remove(fsm);
            Logger.Info(
                $"[Own creatures] '{leap.Place}' caught another player into '{update.StateName}' of '{fsm.Name}' in " +
                $"{player.Username}'s game, and gives up its leap at the local player here, which caught nobody"
            );
            TakeStepsHeldInMove(fsm.GameObject);
            return false;
        }

        leap.Latest = update;
        leap.Host = player;
        leap.Steps.Add(update);
        Logger.Info(
            $"[Own creatures] '{leap.Place}' went to '{update.StateName}' of '{fsm.Name}' in {player.Username}'s " +
            $"game, which waits until its {leap.What} is through here"
        );
        return true;
    }

    /// <summary>
    /// Has a creature that every game runs by itself go on to the latest step of the scene host's that came while it
    /// played a leap at this game's player by itself, a frame after it is through here, outside of the step of its
    /// state machine (see <see cref="PlaysOwnLeap"/>; USER 11-16 "扑完之后跟最新的动作"): through the steps that came meanwhile,
    /// in that frame (see <see cref="GoThroughInAFrame"/>), from the first after the last one into a state that it went
    /// through in the leap here, or from the latest alone, where every one goes into such a state. Those are of the
    /// leap there, which it played here: every step of a grab that this game leads comes back to it from the scene
    /// host's game (the user's log of 12-01, from 22:16:04.805), and once the first of them was older here than the
    /// steps that it keeps of its own to find them by (see OwnStepsKeptFor), the states of the grab, which take hold of
    /// this game's player, would play on them again in that frame (review of e1c2f4c). Each is taken as any step: one
    /// that this game took already, at the same rolls, like the scene host's own landing, leaves it where it is, and it
    /// is put where the scene host's is at its next move (see OnOwnCreature). The rest of the
    /// steps of the scene host's come after those. A talk goes on from the latest alone, into which the rest of the
    /// talk there would take this game's player.
    /// </summary>
    private void UpdateOwnLeaps() {
        if (_ownLeaps.Count == 0) {
            return;
        }

        foreach (var pair in _ownLeaps.ToList()) {
            // A talk that is through waits for the scene host's step out of it, if none came while it went on (see
            // CoopSave.OwnTalks), and the rest of a move after a hurt waits so always (see KeepsForOwnLeap)
            var leap = pair.Value;
            if (!leap.Through || leap.Hit || leap is { Talk: true, Latest: null }) {
                continue;
            }

            _ownLeaps.Remove(pair.Key);
            var past = leap.Steps.FindLastIndex(each => leap.Played.Contains(each.StateName)) + 1;
            if (leap is not { Latest: { } latest, Host: { } host }) {
                Logger.Info(
                    $"[Own creatures] '{leap.Place}' is through its {leap.What} here, and no step of the scene " +
                    "host's came meanwhile"
                );
            } else if (leap.Talk) {
                Logger.Info(
                    $"[Own creatures] '{leap.Place}' is through its {leap.What} here, and goes on from the latest " +
                    $"step of {host.Username}'s game, to '{latest.StateName}'"
                );
                OnOwnCreature(host, latest);
            } else if (past == leap.Steps.Count) {
                Logger.Info(
                    $"[Own creatures] '{leap.Place}' is through its {leap.What} here, and every step of " +
                    $"{host.Username}'s game that came meanwhile goes into a state that it went through here, up to " +
                    $"the latest, '{latest.StateName}', from which it goes on"
                );
                LookInLeapFor(pair.Key, leap.Steps);
                OnOwnCreature(host, latest);
            } else {
                var left = leap.Steps.GetRange(past, leap.Steps.Count - past);
                Logger.Info(
                    $"[Own creatures] '{leap.Place}' is through its {leap.What} here, and goes in this frame through " +
                    $"the {left.Count} of the {leap.Steps.Count} step(s) of {host.Username}'s game that came " +
                    "meanwhile after the last into a state that it went through here, to the latest: " +
                    string.Join(", ", left.Select(each => $"'{each.StateName}'"))
                );

                // With them in that frame go the steps of the creature's other state machines that waited in line
                // behind them, in the order that that game made them (see WaitsInLine; USER 12-16
                // "就算真的要跳过中间的步骤飞起来好歹也把现在的招在一帧里跳完啊")
                var creature = OwnCreatures.Owning(pair.Key.GameObject)!;
                var words = left.Select(step => (Player: host, Step: step)).ToList();
                float? since = null;
                if (LineOf(creature) is { MoveThrough: null } line) {
                    _stepsInLine.Remove(creature);
                    since = line.Since;
                    Logger.Info(
                        $"[Own creatures] '{leap.Place}' goes through the {line.Steps.Count} step(s) of " +
                        $"{host.Username}'s game that waited in line behind those with them, as that game made them: " +
                        string.Join(", ", line.Steps.Select(each => $"'{each.Step.StateName}'"))
                    );
                    words = words.Concat(line.Steps)
                        .OrderBy(each => each.Player.Id == host.Id ? each.Step.Order : uint.MaxValue).ToList();
                }

                GoThroughInAFrame(creature, pair.Key, words, since);
            }

            TakeStepsHeldInMove(pair.Key.GameObject);
        }
    }

    /// <summary>
    /// Has the latest of the steps of the scene host's that came while a creature played a leap here by itself be found
    /// among the steps that it took in the leap, however long ago, as the next step that it takes looks for it: those
    /// count as taken now, and the steps of the scene host's before the latest answer theirs first, so that the latest
    /// is not taken for an earlier one to the same state (see TakeOwnStep). An attack of a pilgrim at Luminary took
    /// 1.2 s, longer than a step is kept, and the pilgrim made it a second time in her game, as the scene host's step
    /// into it was not found any more (her log of 12-03, 21:58:46.281). The boss that takes a player off the screen
    /// would have come back so to where it caught them, for as long, from where it stands aside (review of cf1ed82c).
    /// </summary>
    private void LookInLeapFor(Fsm fsm, List<CoopSaveUpdate> steps) {
        // None where a step of the scene host's took it into the leap, and only such a step takes it out of it
        if (!_ownSteps.TryGetValue(fsm, out var own)) {
            return;
        }

        for (var i = 0; i < own.Count; i++) {
            own[i] = own[i] with { At = Time.unscaledTime };
        }

        foreach (var step in steps.Take(steps.Count - 1)) {
            TakeOwnStep(fsm, step, out _);
        }
    }

    /// <summary>
    /// Takes steps of the scene host's that came while a creature played a move here by itself one after another in
    /// this frame, as the steps that this game sets a creature onto half a second behind them are taken (see
    /// UpdateKeptSteps): every state on the way doing what it does, with no sound and no shake, and those of each
    /// state machine that the scene host's game made in the frame of the last of them as the game has them (see
    /// PlayLastFramesAsIs; USER 12-02 "你原本的做法会把后续步骤丢掉，这样不好，就换成一帧内把剩余函数做完"), and nothing of
    /// its own starting on the way, like a leap, but from those (see CatchesUpInAFrame). Set straight onto the latest,
    /// the lace of the tower went from where her own leap ended into
    /// the scene host's next dive, past the states that turn her round, stop her rings and aim her dive (the user's log
    /// of 12-01, 20:35:35.234). Up to one that still waits behind a step that another state machine of the creature
    /// than the one that played the move holds here, which stays in line with those after it (see HeldFor): the steps
    /// that that one kept from before the move are taken or let go of in this frame too, at its first (see
    /// TakeKeptStepsBefore; review of 3c95bf49: they held the rest back out of this frame).
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="mover">The state machine that played the move.</param>
    /// <param name="words">The steps, as that game made them.</param>
    /// <param name="since">When the line began whose steps are among them (see InLine.Since), or null.</param>
    private void GoThroughInAFrame(
        GameObject creature,
        Fsm mover,
        List<(ClientPlayerData Player, CoopSaveUpdate Step)> words,
        float? since
    ) {
        for (var count = 0; count < words.Count; count++) {
            if (HeldFor(words[count], mover) is var (machine, held)) {
                StayInLine(creature, words.GetRange(count, words.Count - count), machine, held, since);
                words = words.GetRange(0, count);
                break;
            }
        }

        PlayLastFramesAsIs(words);
        var taken = _lineTaken;
        if (since is { } began) {
            _lineTaken = (creature, began);
        }

        _takingStepsAfterMove = true;
        _settingOntoLatest = true;
        try {
            foreach (var (player, step) in words) {
                OnOwnCreature(player, step);
            }
        } finally {
            _lineTaken = taken;
            _takingStepsAfterMove = false;
            _settingOntoLatest = false;
            _stepsAsIs.Clear();
            _atStepAsIs.Clear();
        }
    }

    /// <summary>
    /// Has the parts of a creature that every game runs by itself, and its other state machines that waited while it
    /// held this game's player in a catch (see <see cref="HoldsAPlayer"/>), go on from the latest steps of the scene
    /// host's that came while it played a move here by itself, once it is through every one of them, behind the steps
    /// before them that wait in its line, if any (see WaitsInLine): they went on as the creature told them here
    /// meanwhile (review: one that the move told something, like the blades that the boss at the end of the second act
    /// sends away as it slashes, waited after it for the scene host's next word, at its next move).
    /// </summary>
    private void TakeStepsHeldInMove(GameObject leapt) {
        if (_stepsHeldInMove.Count == 0 || OwnCreatures.Owning(leapt) is not { } creature || InOwnLeap(creature) ||
            HoldsAPlayer(creature)) {
            return;
        }

        foreach (var pair in _stepsHeldInMove.ToList()) {
            if (OwnCreatures.Owning(pair.Key.GameObject) != creature) {
                continue;
            }

            _stepsHeldInMove.Remove(pair.Key);
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(pair.Key.GameObject)}' goes on from the latest step of " +
                $"{pair.Value.Host.Username}'s game, to '{pair.Value.Step.StateName}' of '{pair.Key.Name}', as its " +
                "creature is through its move here"
            );
            OnOwnCreature(pair.Value.Host, pair.Value.Step);
        }
    }

    /// <summary>
    /// Tells the scene host's game that a part of a creature that every game runs by itself caught this game's player
    /// in a game that follows it, which plays the catch by itself: the state it caught them from, with the rolls before
    /// it, where it was and how it went, as a step of the scene host's tells (see <see cref="TakeOwnCatch"/>), the
    /// state that the catch took it to, in <see cref="CoopSaveUpdate.Names"/>, and the number of a grab, which this
    /// game leads (see CoopSave.OwnLedMoves), or 0.
    /// </summary>
    private void TellOwnCatch(PlayMakerFSM machine, FsmState into, ulong move = 0) {
        var creature = machine.gameObject;
        SharedDice.NameOwn(creature);
        var word = OwnCreatureUpdate(
            machine,
            new OwnStep(
                machine.Fsm.ActiveStateName, SharedDice.RollCounts(creature), OwnCreatures.BodyOf(creature).position,
                OwnCreatures.BodyOf(creature).localScale.x
            )
        );
        word.PartCount = OwnCatchPart;
        word.Part = ThrownThings.ThrowersPlayer;
        word.Sequence = move;
        word.Names = [into.Name];
        Logger.Info(
            $"[Own creatures] '{word.ObjectPath}' caught the local player from '{word.StateName}' into " +
            $"'{into.Name}' of '{word.FsmName}' and plays the catch here by itself, as the game that runs it is told"
        );
        SendToRunnerOf(creature, word);
    }

    /// <summary>
    /// Plays in the scene host's game the catch of the player of another member's game, whose creature caught them
    /// there and plays it by itself (see <see cref="TellOwnCatch"/>), while its creature here is still in the leap: in
    /// a state that the catch can come from into the state that it went to there, taken at the rolls that the catch
    /// came with (see <see cref="PlayOthersCatch"/>). One that landed already, as the word came late, plays none of it
    /// (USER 11-16 "如果延迟大，房主那边已经没扑到了，那就不演扑到了"), and nor does one in a later leap, which rolled
    /// since (review: a word held up a second or two by a stall of the network came in the next leap, which was turned
    /// to that player with the dice set back, and its catch played again where it was over). A grab that takes the
    /// creature from wherever it is, it plays also where it lies away here again (see <see cref="PlayOthersCatch"/>).
    ///
    /// Their game may be ahead of this one, by a step that it took by itself, like the knight's strike back at a blow
    /// of their player that it blocked, which this game hears of a moment later: the catch at the start of its flurry
    /// came while the creature here was still in the dash before it. One that is still on its way into the state that
    /// the catch came from, and was not in it at those rolls yet, plays the catch as it gets there, so that the blows
    /// that only a catch leads to show here too (see <see cref="TakeEarlyCatch"/>; USER 11-17 "只要在不一样之前房主收到
    /// 消息客机抓到人了就可以演最后的横扫"). The rolls are the ones of the state that the catch came from, which the states
    /// on the way there roll on to (review: a word held for the same rolls as the step before the catch was never held,
    /// as the strike back rolls its sounds on the way).
    /// </summary>
    private void TakeOwnCatch(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        var place = update.ObjectPath;
        var fsm = MachineKeys.FindOn(creature, update.FsmName)!.Fsm;
        var into = CatchInto(update);
        var way = CatchWay(fsm.ActiveState, into);
        if (way == null && !WasAt(fsm, update) &&
            GoesOnInto(fsm.ActiveState, state => state.Name == update.StateName)) {
            _earlyCatches[fsm] = (player, update);
            Logger.Info(
                $"[Own creatures] '{place}' caught {player.Username} from '{update.StateName}' in their game, and is " +
                $"in '{fsm.ActiveStateName}' of '{fsm.Name}' here on its way there, where it plays the catch"
            );
            return;
        }

        // In a catch here already, as of this game's player, who was caught first, it plays no other (USER 12-04 "如果本地
        // 玩家被抓早于消息到达就不管这条")
        if (way == null) {
            Logger.Info(
                $"[Own creatures] '{place}' caught {player.Username} from '{update.StateName}' in their game, but is " +
                $"in '{fsm.ActiveStateName}' of '{fsm.Name}' here, " +
                (CatchStateOf(fsm, fsm.ActiveState) != null ? "in a catch already" : "through its leap") +
                ", and plays no catch here"
            );
            MeetOthersGrab(player, fsm, update);
            return;
        }

        // A catch that the creature goes into from wherever it is, as the boss at the end of the second act into the
        // one that its strands tell it of, is played whenever a player was caught, but over one that it plays already
        // (USER 11-09 "只要有玩家被抓了就演抓人"), of any of its catches: the lost one of the cocoon, holding the scene
        // host's player in the vanishing before its cross slash, would have gone into the slash at another player
        // caught there, whose own way in is the slash itself, and never let go of the scene host's
        if (fsm.GlobalTransitions.Contains(way)) {
            if (CatchStateOf(fsm, fsm.ActiveState) != null) {
                Logger.Info(
                    $"[Own creatures] '{place}' caught {player.Username} in their game, but plays a catch in " +
                    $"'{fsm.ActiveStateName}' of '{fsm.Name}' here already, and plays no other"
                );
                MeetOthersGrab(player, fsm, update);
                return;
            }

            // One that lies away here again plays none either, as it is through its leap (USER 11-16 "如果延迟大，房主那边
            // 已经没扑到了，那就不演扑到了"), but for a grab, which it comes out for (see PlayOthersCatch)
            if (update.Sequence == 0 && LiesUntilTold(fsm.ActiveState)) {
                Logger.Info(
                    $"[Own creatures] '{place}' caught {player.Username} in their game, but is in " +
                    $"'{fsm.ActiveStateName}' of '{fsm.Name}' here, through its leap, and plays no catch here"
                );
                return;
            }
        } else if (!AtRollsOf(fsm, update)) {
            Logger.Info(
                $"[Own creatures] '{place}' caught {player.Username} from '{update.StateName}' in their game, but is " +
                $"in '{fsm.ActiveStateName}' of '{fsm.Name}' here in a later leap, and plays no catch here"
            );
            MeetOthersGrab(player, fsm, update);
            return;
        }

        PlayOthersCatch(player, fsm, update, into, way);
    }

    /// <summary>
    /// Plays in the scene host's game a catch of another player's that came before its creature got to the state that
    /// the catch came from there, as the creature gets there (see <see cref="TakeOwnCatch"/>). One whose creature went
    /// another way, or rolled on its way there, plays none of it.
    /// </summary>
    private void TakeEarlyCatch(Fsm fsm, FsmState toState) {
        if (!_earlyCatches.TryGetValue(fsm, out var early) || fsm.ActiveState != toState) {
            return;
        }

        var word = early.Word;
        if (toState.Name != word.StateName && GoesOnInto(toState, state => state.Name == word.StateName)) {
            return;
        }

        _earlyCatches.Remove(fsm);
        var into = CatchInto(word);
        if (toState.Name != word.StateName || !AtRollsOf(fsm, word) || CatchWay(toState, into) is not { } way) {
            Logger.Info(
                $"[Own creatures] '{word.ObjectPath}' went to '{toState.Name}' of '{fsm.Name}' here on its way to " +
                $"'{word.StateName}', where it caught {early.Player.Username} in their game, and plays no catch here"
            );
            MeetOthersGrab(early.Player, fsm, word);
            return;
        }

        PlayOthersCatch(early.Player, fsm, word, into, way);
    }

    /// <summary>
    /// Plays in the scene host's game the catch of the player of another member's game (see
    /// <see cref="TakeOwnCatch"/>): the creature is put where theirs caught them, goes after the player it caught (see
    /// GamePatcher.GoAfterGrabbed) and takes the catch, which every other game takes from here, with what it does to
    /// that player kept off this game's (see <see cref="KeepOut"/>).
    ///
    /// One that lies away here, or goes on to lie so by itself, as it is through its leap, comes out for a grab first,
    /// as it does for one in a game that follows the scene host's (see WalkInto): the game hides the player held, whose
    /// figure hides in every game (see HeroHidden), and the creature draws them, as a bug of the maggot water has them
    /// in its mouth. With no grab here, they were nowhere to be seen until it let them go (USER 11-30 "需要处理的反而是被咬
    /// 住会不会把人物藏起来之类的"; all such bugs look alike, so that it is no matter which one holds them).
    /// </summary>
    private void PlayOthersCatch(
        ClientPlayerData player,
        Fsm fsm,
        CoopSaveUpdate update,
        string into,
        FsmTransition way
    ) {
        var creature = fsm.GameObject;

        // Nor over a catch that another state machine of the creature, or of a part of it, plays here (see
        // HoldsAPlayer), as over one of its own
        if (HoldsAPlayer(OwnCreatures.Owning(creature) ?? creature)) {
            Logger.Info(
                $"[Own creatures] '{update.ObjectPath}' caught {player.Username} from '{update.StateName}' in their " +
                $"game, but holds a player in a catch here already, in '{fsm.ActiveStateName}' of '{fsm.Name}' or " +
                "another of its state machines, and plays no other"
            );
            MeetOthersGrab(player, fsm, update);
            return;
        }

        var away = Vector2.Distance(
            OwnCreatures.BodyOf(creature).position, new Vector2(update.Values[0], update.Values[1])
        );
        Logger.Info(
            $"[Own creatures] '{update.ObjectPath}' caught {player.Username} from '{update.StateName}' in their " +
            $"game, and goes from '{fsm.ActiveStateName}' to '{into}' of '{fsm.Name}' here too, where it was there, " +
            $"{away:F1} away"
        );
        var grab = update.Sequence > 0;
        if (grab && LiesSoon(fsm.ActiveState)) {
            ComeOut(fsm);
        }

        PutAtSceneHostsStep(fsm, update, false);
        if (ThrownThings.FigureOf?.Invoke(update.Part, player.Id) is { } figure && figure != null) {
            GamePatcher.GoAfterGrabbed(creature, figure, fsm, MoveOf(fsm, fsm.GetState(into)));
        }

        // A grab, which their game leads, goes on by their steps from its start (see CoopSave.OwnLedMoves)
        if (grab) {
            FollowLedMove(
                fsm, MoveOf(fsm, fsm.GetState(into)), null, player.Id,
                update.Sequence
            );
        }

        // It turns to the player it caught where their game had them (see SeeTargetAsTold), as every other game then
        // does from here
        SeeTargetAsTold(fsm, update);

        // Taken at once, as the state machine runs: played as the creature gets to the state that the catch came from
        // there (see TakeEarlyCatch), the way waited for the step in which it was taken to end, and the led steps of a
        // grab that came before it were taken first, which let go of the way: the catch never played here, nor in the
        // games that follow this one (review of 635f0d8). A switch that the state set off as it ended at once, as the
        // creature got there, is let go of: their game took the catch from that state, and the game takes no event
        // while a switch is to be made, so the catch went nowhere, and the creature went on as the game had it
        // (review of ec079f9)
        MachineSwitchToStateField?.SetValue(fsm, null);
        _othersCatchWay = (fsm, way);
        try {
            fsm.DoAsItRuns(() => fsm.Event(way.FsmEvent));
        } finally {
            _othersCatchWay = null;
            OwnCreatures.SeeTargetHere();
        }

        if (grab) {
            MeetLedMove(fsm, player.Id, update.Sequence);
        }
    }

    /// <summary>
    /// Has the scene host's game note that it plays none of a grab of another player's (see
    /// <see cref="TakeOwnCatch"/>), whose steps go nowhere here (see CoopSave.OwnLedMoves): their game plays it by
    /// itself to its end (USER 12-04 "如果有两个人被抓，就都由游戏自己表演抓，mod不用去干涉这个").
    /// </summary>
    private void MeetOthersGrab(ClientPlayerData player, Fsm fsm, CoopSaveUpdate update) {
        if (update.Sequence > 0) {
            MeetLedMove(fsm, player.Id, update.Sequence);
        }
    }

    /// <summary>
    /// The state that a catch of another player's took their creature to, as their word tells (see
    /// <see cref="TellOwnCatch"/>): the first way of a catch out of the state that it caught them in was not always
    /// the one taken, as the lost one of the cocoon goes into its cross slash by two, from its wait for its catcher
    /// into the slash itself and from anywhere else into the vanishing before it.
    /// </summary>
    private static string CatchInto(CoopSaveUpdate catchWord) {
        return catchWord.Names[0];
    }

    /// <summary>
    /// Whether the creature of a state machine in the scene host's game is in its latest step at the rolls that a catch
    /// of another player's came with: it is in the leap that the catch came from, not in a later one. A catch comes
    /// with the rolls of the state that it came from too, as it was in it there: held against the rolls before it, as
    /// many a leap rolls as it starts, like for its sound, it was of another leap always, and the scene host's game
    /// played no catch of another player's (8 of 8 in both logs of 12-01; USER "这个二见蕾丝，我这边蕾丝老是冲出去").
    /// </summary>
    private static bool AtRollsOf(Fsm fsm, CoopSaveUpdate catchWord) {
        return SharedDice.SameRollsOf(fsm, SharedDice.RollCounts(fsm.GameObject), catchWord.Amounts);
    }

    /// <summary>
    /// Whether the creature of a state machine in the scene host's game went into the state that a catch of another
    /// player's came from, at the rolls that the catch came with (see <see cref="AtRollsOf"/>), so that it is through
    /// that state or in it (see <see cref="TakeOwnCatch"/>).
    /// </summary>
    private bool WasAt(Fsm fsm, CoopSaveUpdate catchWord) {
        if (KeptOwnSteps(fsm) is not { } steps) {
            return false;
        }

        for (var i = 0; i < steps.Count; i++) {
            if (steps[i].State == catchWord.StateName &&
                (i + 1 < steps.Count
                    ? SharedDice.SameRollsOf(fsm, steps[i + 1].Counts, catchWord.Amounts)
                    : AtRollsOf(fsm, catchWord))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a state machine in a state goes on by itself into a state that is one of those looked for, from state to
    /// state as each one finishes, like the knight from its strike back at a blocked blow through its dash into its
    /// flurry.
    /// </summary>
    private static bool GoesOnInto(FsmState state, Func<FsmState, bool> isTarget) {
        var seen = new HashSet<string>();
        for (var at = state; seen.Add(at.Name);) {
            if (at.Transitions.FirstOrDefault(transition => transition.EventName == "FINISHED") is not { } finished ||
                at.Fsm.GetState(finished.ToState) is not { } next) {
                return false;
            }

            if (isTarget(next)) {
                return true;
            }

            at = next;
        }

        return false;
    }

    /// <summary>
    /// A leap at this game's player, a strike back at their blow, a talk, or the rest of a move after a hurt of a
    /// player, that a creature that every game runs by itself plays here by itself, in a game that follows the scene
    /// host's (see <see cref="PlaysOwnLeap"/>, CoopSave.OwnStrikeBacks, CoopSave.OwnTalks, CoopSave.OwnHits).
    /// </summary>
    /// <param name="place">Where the creature is in the room (see OwnCreatures.PlaceOf).</param>
    /// <param name="talk">Whether it is a talk.</param>
    /// <param name="what">What it is, for the log, if it is not a leap or a talk.</param>
    private sealed class OwnLeap(string place, bool talk, string? what = null) {
        /// <summary>
        /// Where the creature is in the room.
        /// </summary>
        public readonly string Place = place;

        /// <summary>
        /// Whether it is a talk.
        /// </summary>
        public readonly bool Talk = talk;

        /// <summary>
        /// What it is, for the log.
        /// </summary>
        public string What => what ?? (Talk ? "talk" : "leap at the local player");

        /// <summary>
        /// When it began.
        /// </summary>
        public readonly float At = Time.unscaledTime;

        /// <summary>
        /// Whether the creature here is through the leap.
        /// </summary>
        public bool Through;

        /// <summary>
        /// Whether the leap caught this game's player.
        /// </summary>
        public bool Caught;

        /// <summary>
        /// For a plain leap, the states of the moves that it is of (see <see cref="IsOfLeap"/>), or null for any other.
        /// </summary>
        public HashSet<FsmState>? Moves;

        /// <summary>
        /// For a catch that no leap led to, the states of its move, through which it goes on (see
        /// <see cref="StartsOwnRoomCatch"/>), and for the rest of a move after a hurt, the states of that (see
        /// <see cref="Hit"/>); null for anything else.
        /// </summary>
        public HashSet<FsmState>? Catch;

        /// <summary>
        /// Whether it is the rest of a move after a hurt of a player, through the states in <see cref="Catch"/> (see
        /// CoopSave.OwnHits): the steps of the scene host's into those are let go of, through it and after it, until
        /// the first one out of them, which the creature here goes on from.
        /// </summary>
        public bool Hit;

        /// <summary>
        /// Whether it is a move that acts on this game's player that this game leads, through the states in
        /// <see cref="Catch"/>, whose every step it tells the scene host's game (see CoopSave.OwnLedMoves).
        /// </summary>
        public bool Led;

        /// <summary>
        /// The number that this game gave a move that it leads (see <see cref="Led"/>), which its steps carry: the
        /// number of the blow of this game's player that set off an extraction, and of the grab, for a grab.
        /// </summary>
        public ulong Move;

        /// <summary>
        /// How many steps of a move that this game leads it told, whose numbers the scene host's game takes them in
        /// the order of (see CoopSave.TakeLedStep).
        /// </summary>
        public ulong Told;

        /// <summary>
        /// The latest step of the scene host's creature that came meanwhile, which the creature here goes on to once
        /// it is through.
        /// </summary>
        public CoopSaveUpdate? Latest;

        /// <summary>
        /// The steps of the scene host's creature that came meanwhile, as they came, which the creature here goes
        /// through in a frame to the latest once it is through (see UpdateOwnLeaps).
        /// </summary>
        public readonly List<CoopSaveUpdate> Steps = [];

        /// <summary>
        /// The states that the creature here went through in it, by their names: the steps of the scene host's into
        /// these that came meanwhile are of the leap there, which it played here (see UpdateOwnLeaps).
        /// </summary>
        public readonly HashSet<string> Played = [];

        /// <summary>
        /// The game that the step came from.
        /// </summary>
        public ClientPlayerData? Host;
    }
}
