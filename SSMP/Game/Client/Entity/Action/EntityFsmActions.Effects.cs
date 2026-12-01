using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Component;
using SSMP.Networking.Packet.Data;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618

namespace SSMP.Game.Client.Entity.Action;

// What a creature shows besides its body and its parts moving: its colour changing and flashing, the screen flashing
// and the camera shaking with its blows, and its roars, which hold the player in place. None of it was done again on
// the other game. The copy runs these actions itself, as its FSM would (RunInState), so a tween, an ease, a delayed or
// repeating shake and a looping one that its state stops all play out there as they do here.
//
// None of it is done when the creature's first states are set up (RunMoment). The copy may be set up long after the
// creature left them, for a player who walks in later, and would keep the colour of a state it left long ago until
// the creature next changed it.
//
// A shake or a flash from a state that deals with the player character stays with that player's game
// (IsAboutThePlayer).
//
// Left out: ScreenFader and CameraBlurPlaneFade, which fade or blur the whole screen where the game that runs the
// creature goes on into a sequence or a scene of its own. The other game does not follow it there, and would be left
// behind the fade. Left out too: SetSpriteRendererColor, whose OnEnter is that of a generic class that 33 kinds of
// action share, the talking of NPCs among them; hooking it would hook all of them.

internal static partial class EntityFsmActions {
    #region Tk2dSpriteSetColor

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteSetColor action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, Tk2dSpriteSetColor action) {
        RunMoment(data, action);
    }

    #endregion

    #region Tk2dSpriteTweenColor

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteTweenColor action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, Tk2dSpriteTweenColor action) {
        RunMoment(data, action);
    }

    #endregion

    #region SetSpriteColor

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetSpriteColor action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetSpriteColor action) {
        RunMoment(data, action);
    }

    #endregion

    #region EaseSpriteColor

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, EaseSpriteColor action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, EaseSpriteColor action) {
        RunMoment(data, action);
    }

    #endregion

    #region EaseColor

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, EaseColor action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, EaseColor action) {
        RunMoment(data, action);
    }

    #endregion

    #region SetColorValue

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetColorValue action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetColorValue action) {
        RunMoment(data, action);
    }

    #endregion

    #region CharacterAmbientLightLerp

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, CharacterAmbientLightLerp action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, CharacterAmbientLightLerp action) {
        RunMoment(data, action);
    }

    #endregion

    #region FadeNestedFadeGroup

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FadeNestedFadeGroup action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, FadeNestedFadeGroup action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoSpriteFlash

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoSpriteFlash action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoSpriteFlash action) {
        RunMoment(data, action);
    }

    #endregion

    #region ScreenFlash

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, ScreenFlash action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, ScreenFlash action) {
        RunMoment(data, action);
    }

    #endregion

    #region ScreenFlashTrobbio

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, ScreenFlashTrobbio action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, ScreenFlashTrobbio action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShake

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShake action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShake action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShakeV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV2 action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShakeV2 action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShakeV3

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV3 action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShakeV3 action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShakeV4

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV4 action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShakeV4 action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShakeRepeating

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeating action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShakeRepeating action) {
        RunMoment(data, action);
    }

    #endregion

    #region DoCameraShakeRepeatingV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeatingV2 action) {
        return !IsAboutThePlayer(action.State);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, DoCameraShakeRepeatingV2 action) {
        RunMoment(data, action);
    }

    #endregion

    #region CancelCameraShake

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, CancelCameraShake action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, CancelCameraShake action) {
        RunMoment(data, action);
    }

    #endregion

    #region StartRoarEmitter

    // A roar holds the player character of the game that does it in place, and shows its wave on that game's camera.
    // Done only in the game that runs the creature, it held that game's player while the other walked on through it.
    // The copy roars too, at its own game's player. It is sent whatever else its state does, because a roar is felt by
    // everyone in the room, not only by a player the creature is dealing with.

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, StartRoarEmitter action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, StartRoarEmitter action) {
        RunMoment(data, action);
    }

    #endregion

    #region StopRoarEmitter

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopRoarEmitter action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, StopRoarEmitter action) {
        RunMoment(data, action);
    }

    #endregion

    #region EnemyDeathEffectsRegular.SimulateDeath

    // A creature whose death its own FSM plays (HealthManager.hasSpecialDeath) is only told by the game that its health
    // ran out, and its FSM then throws out its body, bursts and counts the kill in the journal with one of these, often
    // to go back into hiding and be called up again, like what a boss summons. The copy's FSM never plays that death,
    // so on the other game the creature simply went out with nothing to show how it died. The copy dies the same way
    // here, its own kill counted in this player's journal as a creature dying any other way is.
    //
    // Such a death throws the body the way the last blow came from and holds the moment still, which each game took
    // from its own creature. The replay carries both from the game that runs the creature, with who struck the blow,
    // for the moment to be held in that player's game only (HealthManagerComponent.WriteDeathOf).

    /// <summary>
    /// Whether an action plays the death of a creature whose FSM plays its own death (see the replays below).
    /// </summary>
    /// <param name="action">The action.</param>
    public static bool IsSimulatedDeath(FsmStateAction action) {
        return action is EnemyDeathEffectsRegular.SimulateDeath or EnemyDeathEffectsRegular.SimulateDeathV2
            or EnemyDeathEffectsRegular.SimulateDeathNoCorpse;
    }

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeath action
    ) {
        HealthManagerComponent.WriteDeathOf(DyingCreature(action, action.target), data);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(
        EntityNetworkData? data,
        EnemyDeathEffectsRegular.SimulateDeath action
    ) {
        if (data != null) {
            HealthManagerComponent.TakeDeathOf(DyingCreature(action, action.target), data);
        }

        RunMoment(data, action);
    }

    /// <summary>
    /// The health manager of the creature whose death an action plays, if it has one.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="target">The object that the action plays the death of.</param>
    private static HealthManager? DyingCreature(FsmStateAction action, FsmOwnerDefault target) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(target);
        return gameObject != null ? gameObject.GetComponent<HealthManager>() : null;
    }

    #endregion

    #region EnemyDeathEffectsRegular.SimulateDeathV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathV2 action
    ) {
        HealthManagerComponent.WriteDeathOf(DyingCreature(action, action.Target), data);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(
        EntityNetworkData? data,
        EnemyDeathEffectsRegular.SimulateDeathV2 action
    ) {
        if (data != null) {
            HealthManagerComponent.TakeDeathOf(DyingCreature(action, action.Target), data);
        }

        RunMoment(data, action);
    }

    #endregion

    #region EnemyDeathEffectsRegular.SimulateDeathNoCorpse

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathNoCorpse action
    ) {
        HealthManagerComponent.WriteDeathOf(DyingCreature(action, action.Target), data);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(
        EntityNetworkData? data,
        EnemyDeathEffectsRegular.SimulateDeathNoCorpse action
    ) {
        if (data != null) {
            HealthManagerComponent.TakeDeathOf(DyingCreature(action, action.Target), data);
        }

        RunMoment(data, action);
    }

    #endregion

    /// <summary>
    /// Actions that do something to the player character or check whether it can be hit or caught, or show on the
    /// player's silk that a creature drains it.
    /// </summary>
    private static readonly HashSet<string> PlayerActionNames = [
        "SetHeroCState", "SetHeroCStateDelay", "HeroControllerMethods", "ClearHeroEffects", "ClearHeroEffectsInstant",
        "ClearHeroEffectsLite", "DamageHeroDirectly", "DamageHeroDirectlyV2", "CanHeroTakeDamage",
        "CanHeroTakeDamageIgnoreInvul", "CanHeroBeGrabbed", "CanHeroBeGrabbedV2", "SetHeroParent", "SetHeroStunned",
        "SetHeroMaggoted", "HeroRelinquishControlDynamic", "HeroInvulnerability", "HeroLockState", "HeroBoxControl",
        "DoHeroRecoil", "AddHeroInputBlocker", "SetHeroAffectedByGravity", "AddUsingSilk", "RemoveUsingSilk"
    ];

    /// <summary>
    /// The events that the player character's own FSM takes when a creature wounds, grabs, lets go of or spits it out.
    /// </summary>
    private static readonly HashSet<string> PlayerWoundEvents = [
        "WOUND START", "WOUND END", "HERO GRAB", "HERO GRAB BREAK", "HERO GRAB END", "HERO GRAB RELEASE",
        "HERO GRAB RELEASE FORCED", "HERO GRAB RELEASE SOFT", "HERO GRAB VULNERABLE", "HERO SPIT", "BONK BACK",
        "MULTI WOUND 3", "MULTI WOUND FORCED", "MULTI WOUND HAZARD", "MULTI WOUND HAZARD WEAK", "MULTI WOUND STEAM",
        "MULTI WOUND WEAK", "MULTI LAG HIT", "MULTI ZAP HIT", "MULTI DOUBLE STRIKE", "MULTI POLLEN HIT",
        "MULTI HIT NO EFFECT", "MULTI HIT RELEASE"
    ];

    /// <summary>
    /// The events with which a creature lets go of the player character it holds, which end the hold in the player
    /// character's own FSM (see <see cref="LetsGoOfThePlayer"/>).
    /// </summary>
    private static readonly HashSet<string> PlayerReleaseEvents = [
        "HERO GRAB END", "HERO GRAB RELEASE", "HERO GRAB RELEASE FORCED", "HERO GRAB RELEASE SOFT", "HERO SPIT",
        "WOUND END", "MULTI HIT RELEASE"
    ];

    /// <summary>
    /// Whether an action lets go of the player character that a creature holds: it sends one of the events that end
    /// the hold (see <see cref="PlayerReleaseEvents"/>), itself or in a template it runs, like the one with which a
    /// creature throws the player off at the end.
    /// </summary>
    internal static bool LetsGoOfThePlayer(FsmStateAction action) {
        if (SentEventName(action) is { } sent && PlayerReleaseEvents.Contains(sent)) {
            return true;
        }

        if (SubFsmOf(action) is not { States: { } states }) {
            return false;
        }

        foreach (var state in states) {
            foreach (var inner in state.Actions) {
                if (SentEventName(inner) is { } innerSent && PlayerReleaseEvents.Contains(innerSent)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The states of each FSM of the scene host's creatures that deal with the player character, found the first time
    /// one of its states shakes or flashes.
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<FsmState>> PlayerStates = new();

    /// <summary>
    /// Whether a creature's state deals with the player character: catches, stabs, wounds or lets go of them, tells
    /// the room they were hit or caught, or goes on from such states and from no other - the slashes after a catch, the
    /// pull after a stab. A shake of the camera or a flash of the screen there is part of what the game shows the
    /// player it happened to, like the rest of being hit, and is not shared with the other game's player (the camera
    /// shakes of the other game's player being hit are not shared either). The rest - blows on the ground, landings,
    /// roars - are shared. Stopping a shake is always shared, so nothing is left shaking.
    /// </summary>
    /// <param name="state">The state of the scene host's creature.</param>
    private static bool IsAboutThePlayer(FsmState state) {
        return PlayerStatesOf(state.Fsm).Contains(state);
    }

    /// <summary>
    /// The states of an FSM of the scene host's creature that deal with the player character (see
    /// <see cref="IsAboutThePlayer"/>), found the first time they are asked for.
    /// </summary>
    private static HashSet<FsmState> PlayerStatesOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!PlayerStates.TryGetValue(fsm, out var states)) {
            states = FindPlayerStates(fsm);
            PlayerStates.Add(fsm, states);
        }

        return states;
    }

    /// <summary>
    /// Finds the states of an FSM that deal with the player character (see <see cref="IsAboutThePlayer"/>): the ones
    /// that do something to them, the ones in which the creature holds them (see <see cref="HoldStatesOf"/>), and the
    /// ones entered from all those alone. Counted only as far as the states entered from them alone, a loop in a hold
    /// was left out, and what a tendril played in it - the shaking, the grunts of the player, the music muffled and put
    /// back - went to the other game's player too (USER 11-07). A loop is counted inside a hold alone: counted from
    /// every state that does something to the player, it took in the whole fight of a creature that does something to
    /// the player as it wakes.
    /// </summary>
    private static HashSet<FsmState> FindPlayerStates(HutongGames.PlayMaker.Fsm fsm) {
        var found = new HashSet<FsmState>();
        foreach (var state in fsm.States) {
            if (DealsWithThePlayer(state)) {
                found.Add(state);
            }
        }

        found.UnionWith(HoldStatesOf(fsm));
        AddStatesEnteredOnlyFrom(fsm, found);
        return found;
    }

    /// <summary>
    /// The states of each FSM of the scene host's creatures in which it holds the player character (see
    /// <see cref="HoldStatesOf"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, HashSet<FsmState>> HoldStates = new();

    /// <summary>
    /// Whether a creature holds the player character in a state (see <see cref="HoldStatesOf"/>).
    /// </summary>
    /// <param name="state">The state of the creature.</param>
    private static bool HoldsThePlayerIn(FsmState state) {
        return HoldStatesOf(state.Fsm).Contains(state);
    }

    /// <summary>
    /// The states of an FSM of a creature in which it holds the player character: the ones that take hold of them, and
    /// the ones the FSM only gets to through those and before it lets go, loops among them too, like a tendril chewing
    /// on the player it pulled up, back and forth with their struggling. Found the first time they are asked for, which
    /// is at the latest as the states that deal with the player are found, before any action is switched off.
    /// </summary>
    private static HashSet<FsmState> HoldStatesOf(HutongGames.PlayMaker.Fsm fsm) {
        if (!HoldStates.TryGetValue(fsm, out var states)) {
            states = new HashSet<FsmState>();
            foreach (var state in fsm.States) {
                if (Entity.GrabsThePlayerIn(state)) {
                    states.UnionWith(StatesOnlyThrough(fsm, [state], LetsGoOfThePlayerIn));
                }
            }

            HoldStates.Add(fsm, states);
        }

        return states;
    }

    /// <summary>
    /// Whether a state of a creature's FSM lets go of the player character it holds (see
    /// <see cref="LetsGoOfThePlayer"/>).
    /// </summary>
    private static bool LetsGoOfThePlayerIn(FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && LetsGoOfThePlayer(action));
    }

    /// <summary>
    /// Adds to some states of an FSM the states entered from those states alone, until there are no more: the slashes
    /// after a catch, the pull after a stab. A state that a global transition leads to can be entered from any state.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="found">The states, which the states found are added to.</param>
    /// <param name="never">A state that is never added, nor what it alone leads to, or null.</param>
    internal static void AddStatesEnteredOnlyFrom(
        HutongGames.PlayMaker.Fsm fsm,
        HashSet<FsmState> found,
        FsmState? never = null
    ) {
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
                if (found.Contains(state) || state == never || globalTargets.Contains(state.Name) ||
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
    /// The states of a move of an FSM from its first state (USER 11-17 "先把招式切好，一招一招切好"): that state, and
    /// every state it leads to that only the move leads into (see the states only through a state above), but for the
    /// ways in from a state where the FSM rests (see <see cref="Rests"/>), each of which starts a move of its own: a
    /// state that another move starts at and this one goes on into is this one's too, like the knight's hold of the
    /// player, which its catch for its blows goes on into after it looked at whether it holds them, and which its
    /// other catch starts at. The move ends where the FSM rests, or comes to a state that other moves come to as they
    /// end, like the wait for the next move (review of the user's log: as only the states that its first state alone
    /// leads to, the knight's catch for its blows was over at the hold, whose way on waited for a step of the scene
    /// host's that never came, with the player held there). Other states may start moves of their own as these do:
    /// the move ends at them, and a state that one of them and the move both go on into is the move's too, and so is
    /// one that the move goes on into which the moves of those others lead into otherwise, where those are given.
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
    /// Whether an action of a state does something to the player character (see <see cref="DealsWithThePlayer"/>),
    /// for what points a creature's actions at the player it goes after (GamePatcher.CanRetargetFsmGameObjectField).
    /// </summary>
    internal static bool DealsWithThePlayerIn(FsmState state) {
        return DealsWithThePlayer(state);
    }

    /// <summary>
    /// Whether an action of a state does something to the player character, checks whether it can be hit or caught,
    /// sends it the event of being wounded or caught, or tells the room about it.
    /// </summary>
    private static bool DealsWithThePlayer(FsmState state) {
        foreach (var action in state.Actions) {
            if (!action.Enabled) {
                continue;
            }

            if (PlayerActionNames.Contains(action.GetType().Name) || TellsTheRoomAboutThePlayer(action)) {
                return true;
            }

            var sent = SentEventName(action);
            if (sent != null && PlayerWoundEvents.Contains(sent)) {
                return true;
            }

            // Anything else done to the player character, apart from holding them in place for a roar, which every
            // player in the room feels
            if (sent?.StartsWith("ROAR") != true && WorksOnThePlayerCharacter(action, false)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action tells the whole room one of the events about the player that a creature has just dealt with
    /// (see <see cref="PlayerEvents"/>): the player was hurt, caught in a tendril, let go.
    /// </summary>
    private static bool TellsTheRoomAboutThePlayer(FsmStateAction action) {
        return BroadcastOf(action) is { } broadcast && PlayerEvents.Contains(broadcast);
    }

    /// <summary>
    /// The event that an action tells the whole room, for the actions that do, or null.
    /// </summary>
    private static string? BroadcastOf(FsmStateAction action) {
        return action switch {
            SendEventToRegister register => register.eventName.Value,
            SendEventToRegisterV2 register => register.EventName.Value,
            SendEventToRegisterDelay register => register.EventName.Value,
            _ => null
        };
    }

    /// <summary>
    /// The kinds of action that shake the camera or flash the screen.
    /// </summary>
    private static readonly HashSet<string> ShakeAndFlashNames = [
        "ScreenFlash", "ScreenFlashTrobbio", "DoCameraShake", "DoCameraShakeV2", "DoCameraShakeV3", "DoCameraShakeV4",
        "DoCameraShakeRepeating", "DoCameraShakeRepeatingV2"
    ];

    /// <summary>
    /// The kinds of action that change how the whole game sounds, like the music muffled while a creature chews on the
    /// player, which in a state that deals with the player is theirs the way a shake there is.
    /// </summary>
    private static readonly HashSet<string> PlayerMoodNames = ["TransitionToAudioSnapshot"];

    /// <summary>
    /// The kinds of action that act on the game of the player as a whole: they fade or blur its screen, take its player
    /// to another room, save it, set where its player comes back after a death, or call into the game's own code, like
    /// the capture that takes away what the prison takes and breaks what the player carries for a delivery. In a state
    /// that deals with the player they are that player's, the way a shake there is: played for the partner's catch,
    /// the creature that drops its cage on the partner and takes them to the prison would take this game's player there
    /// too, darken their screen first and give them a new place to come back to.
    /// </summary>
    private static readonly HashSet<string> PlayerGameNames = [
        "ScreenFader", "CameraBlurPlaneFade", "CameraBlurPlaneFadeTo", "CameraBlurPlaneFadeToV2",
        "CameraBlurPlaneFadeToV3", "BeginSceneTransition", "BeginSceneTransitionV2", "SaveGame", "SaveGameV2",
        "QueueSaveGame", "QueueSaveGameV2", "SetDeathRespawnMarker", "CallStaticMethod", "SetStaticVariable"
    ];

    /// <summary>
    /// The kinds of action that do nothing but wait, which a state that does nothing else but act on the player has
    /// besides (see <see cref="StartsSomethingOnThePlayer"/>).
    /// </summary>
    private static readonly HashSet<string> WaitNames = ["Wait", "WaitRandom", "NextFrameEvent"];

    /// <summary>
    /// The field of an action that runs a template of an FSM which holds the FSM it runs.
    /// </summary>
    private static readonly FieldInfo? RunFsmField = typeof(RunFSMAction).GetField(
        "runFsm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    /// <summary>
    /// The fields of each kind of action that hold an object, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> ObjectFields = new();

    /// <summary>
    /// The fields of each kind of action that hold events it may send its own FSM on with, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> EventFields = new();

    /// <summary>
    /// The actions of an FSM of a creature that are this game's player's own (see <see cref="IsThePlayersOwn"/>) and
    /// switched on.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    internal static List<FsmStateAction> PlayersOwnActionsOf(HutongGames.PlayMaker.Fsm fsm) {
        // Which states deal with the player is found once, from the actions that are switched on, so it is found
        // before any of these is switched off
        PlayerStatesOf(fsm);

        var found = new List<FsmStateAction>();
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (action.Enabled && IsThePlayersOwn(action)) {
                    found.Add(action);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Whether an action of a creature's FSM is this game's player's own: it does something to the player character -
    /// moves, holds or turns them, tells them or their FSMs something, plays or spawns something at them, looks at
    /// them - or to the camera that follows them, it runs a template that does any of that, like the one that grabs
    /// and hides them, or it tells the room that the player was caught or hurt. So is a shake of the camera, a flash
    /// of the screen, a change of how the game sounds or a sound in the player's own voice in a state that deals with
    /// them (see <see cref="IsAboutThePlayer"/>, <see cref="IsInThePlayersVoice"/>): the scene host, playing a catch of
    /// the partner, played the partner's grunts as they struggled. An action that may send its FSM on to another state
    /// is never counted, so that an FSM without these actions still goes where it would have gone - except one that
    /// listens for what the player presses: whether they struggle is theirs to say, and nobody else's buttons.
    ///
    /// A copy that plays what the local player did, or what caught them, runs these on the local player, whose own
    /// they are (see Entity.IsLeftToSceneHost). The scene host, playing the same for its partner, leaves them out: its
    /// own player was not the one caught (see Entity.PlayForPartner).
    ///
    /// So is, in a state that deals with the player, what acts on their game as a whole (see
    /// <see cref="PlayerGameNames"/>), and what the creature writes of their state into the player data - whether they
    /// can pause, open the inventory, use their skills or be hurt (see <see cref="HeroStateWrittenBy"/>) - and so is
    /// telling another FSM of the creature something that only acts on the player (see
    /// <see cref="StartsSomethingOnThePlayer"/>). Played for the partner's catch, the scene host's game would otherwise
    /// keep its own player from the pause menu and from harm, drain their silk, darken their screen and take them to
    /// the prison the moment the partner's catch did, wherever they were and whatever they did.
    /// </summary>
    internal static bool IsThePlayersOwn(FsmStateAction action) {
        return CountsAsThePlayersOwn(action, true);
    }

    /// <summary>
    /// Whether an action of a creature's FSM is this game's player's own (see <see cref="IsThePlayersOwn"/>).
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="followTells">Whether telling another FSM of the creature something counts by what that FSM does
    /// with it, which is not followed any further from there.</param>
    private static bool CountsAsThePlayersOwn(FsmStateAction action, bool followTells) {
        var name = action.GetType().Name;
        if (name.StartsWith("ListenFor", StringComparison.Ordinal)) {
            return true;
        }

        // A festival flea being tinked is not the player's: only the game that runs the fleas counts it
        var own = ShakeAndFlashNames.Contains(name) || PlayerMoodNames.Contains(name) ||
                  PlayerGameNames.Contains(name) || HeroStateWrittenBy(action) != null
            ? action.State != null && IsAboutThePlayer(action.State)
            : PlayerActionNames.Contains(name) || NamesThePlayer(action) ||
              TellsTheRoomAboutThePlayer(action) && BroadcastOf(action) != "FLEA TINKED" ||
              RunsSomethingOnThePlayer(action) || followTells && StartsSomethingOnThePlayer(action) ||
              IsInThePlayersVoice(action) && action.State != null && IsAboutThePlayer(action.State);
        return own && !DecidesWhereItGoes(action);
    }

    /// <summary>
    /// The field of the player data that an action writes, if it is one that holds the state of the player rather than
    /// progress - whether they can pause, open the inventory, use their skills or be hurt (see
    /// BossRoomCoop.IsHeroStateName) - as a creature writes for the player it holds; null for any other action.
    /// </summary>
    /// <param name="action">The action.</param>
    internal static string? HeroStateWrittenBy(FsmStateAction action) {
        var name = action switch {
            HutongGames.PlayMaker.Actions.SetPlayerDataBool set => set.boolName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataVariable set => set.VariableName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataInt set => set.intName?.Value,
            HutongGames.PlayMaker.Actions.SetPlayerDataFloat set => set.floatName?.Value,
            _ => null
        };
        return !string.IsNullOrEmpty(name) && BossRoomCoop.IsHeroStateName(name!) ? name : null;
    }

    /// <summary>
    /// Whether an action tells another FSM of the creature's own object something that takes it into a state that does
    /// nothing but act on the player and wait, like the rune of a creature that has caged the player telling the FSM
    /// that drains their silk to start.
    /// </summary>
    /// <param name="action">The action.</param>
    private static bool StartsSomethingOnThePlayer(FsmStateAction action) {
        foreach (var (_, to) in StatesToldBy(action)) {
            if (DoesNothingButActOnThePlayer(to)) {
                return true;
            }
        }

        return false;

        static bool DoesNothingButActOnThePlayer(FsmState state) {
            var acts = false;
            foreach (var inner in state.Actions) {
                if (!inner.Enabled || WaitNames.Contains(inner.GetType().Name)) {
                    continue;
                }

                if (!CountsAsThePlayersOwn(inner, false)) {
                    return false;
                }

                acts = true;
            }

            return acts;
        }
    }

    /// <summary>
    /// The states that an action tells the other FSMs of the creature's own object to go to, with those FSMs: one for
    /// each state of theirs that the event it sends takes them on from.
    /// </summary>
    /// <param name="action">The action.</param>
    internal static IEnumerable<(HutongGames.PlayMaker.Fsm Fsm, FsmState State)> StatesToldBy(FsmStateAction action) {
        var (target, eventName) = action switch {
            SendEventByName send => (send.eventTarget, send.sendEvent?.Value),
            SendEventByNameV2 send => (send.eventTarget, send.sendEvent?.Value),
            _ => (null, null)
        };
        var fsm = action.Fsm;
        if (target == null || string.IsNullOrEmpty(eventName) || fsm?.GameObject is not { } owner ||
            target.target is not (FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM) ||
            fsm.GetOwnerDefaultTarget(target.gameObject) != owner) {
            yield break;
        }

        foreach (var other in owner.GetComponents<PlayMakerFSM>()) {
            if (other.Fsm == fsm || target.target == FsmEventTarget.EventTarget.GameObjectFSM &&
                other.FsmName != target.fsmName?.Value) {
                continue;
            }

            foreach (var state in other.FsmStates) {
                if (FindTransition(other.Fsm, state, eventName!) is { } to) {
                    yield return (other.Fsm, to);
                }
            }
        }
    }

    /// <summary>
    /// The actions with which a creature puts one of its own things at the player character, turns it the way the
    /// player faces, or takes where the player is, or the angle and the distance of one of its things to them, by the
    /// name of their type: the field that names the player, and the field that names the thing that goes there or
    /// turns, if any. The silk sucker turns and stretches its threads to the player whose silk it sucks by the angle
    /// and the distance: switched off in the game of another player than the one sucked, they reached nobody there,
    /// and Luminary saw it suck the air (her log of 11-29, 14:48:05.374; USER "我朋友说它那边这个怪在吸空气").
    /// </summary>
    private static readonly Dictionary<string, (string Player, string? Thing)> PlayerReferences = new() {
        ["SetPositionToObject"] = ("targetObject", "gameObject"),
        ["SetPositionToObject2D"] = ("targetObject", "gameObject"),
        ["MatchScaleSign"] = ("MatchTo", "Target"),
        ["GetPosition"] = ("gameObject", null),
        ["GetPosition2D"] = ("gameObject", null),
        ["GetPosition2d"] = ("gameObject", null),
        ["GetAngleToTarget2D"] = ("target", "gameObject"),
        ["GetDistanceV2"] = ("target", "gameObject")
    };

    /// <summary>
    /// Points an action at another figure instead of this game's player character, when with it a creature puts one of
    /// its own things at the player - the creature itself, the stand-in of the player that it carries, a point it
    /// flies to - turns one the way the player faces, or takes where the player is for its own things to go by: the
    /// stand-in of a player it caught slides to the height it took. Nothing of the camera's is pointed elsewhere: the
    /// camera follows this game's player, whatever the creature does. Nor is one that puts the player somewhere: what a
    /// catch plays for the partner is the game's stand-in of the player, not the partner's figure, which goes only by
    /// where the partner's own game puts them. Put where a catch put the player, the figure was left there for good,
    /// 7.5 away from the partner, and the creature went after that spot (USER 11-09 "一直挪7格，这也太草台班子了",
    /// "虽然但是，演被抓似乎不需要挪人", "因为那是游戏的替换大黄蜂 而不是本来的大黄蜂（").
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="figure">The figure.</param>
    /// <returns>The field that named the player, with what it held, to point the action back with (see
    /// <see cref="PointBack"/>); null for any other action, which is left as it is.</returns>
    internal static (FieldInfo Field, object? Before)? PointAtFigure(FsmStateAction action, UnityEngine.GameObject figure) {
        var type = action.GetType();
        var hero = HeroController.instance;
        if (!PlayerReferences.TryGetValue(type.Name, out var names) || hero == null || action.Fsm == null) {
            return null;
        }

        var heroObject = hero.gameObject;
        var field = type.GetField(names.Player, BindingFlags.Instance | BindingFlags.Public);
        if (field == null || ObjectIn(action, field) != heroObject) {
            return null;
        }

        if (names.Thing != null) {
            var thingField = type.GetField(names.Thing, BindingFlags.Instance | BindingFlags.Public);
            var thing = thingField != null ? ObjectIn(action, thingField) : null;
            var cameras = GameCameras.instance;
            if (thing == null || thing.transform.IsChildOf(heroObject.transform) ||
                cameras != null && thing.transform.IsChildOf(cameras.transform)) {
                return null;
            }
        }

        object? pointed = field.FieldType == typeof(FsmGameObject)
            ? new FsmGameObject { Value = figure }
            : field.FieldType == typeof(FsmOwnerDefault)
                ? new FsmOwnerDefault {
                    OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                    GameObject = new FsmGameObject { Value = figure }
                }
                : null;
        if (pointed == null) {
            return null;
        }

        var before = field.GetValue(action);
        field.SetValue(action, pointed);
        return (field, before);
    }

    /// <summary>
    /// Points an action that <see cref="PointAtFigure"/> pointed at another figure back at what it named before.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="field">The field that named the player.</param>
    /// <param name="before">What the field held before.</param>
    internal static void PointBack(FsmStateAction action, FieldInfo field, object? before) {
        field.SetValue(action, before);
    }

    /// <summary>
    /// Whether an action runs a template of an FSM that deals with the player character (see
    /// <see cref="DealsWithThePlayer"/>), like the one with which a creature grabs the player, hides them and takes
    /// a mask.
    /// </summary>
    internal static bool RunsSomethingOnThePlayer(FsmStateAction action) {
        if (SubFsmOf(action) is not { States: { } states }) {
            return false;
        }

        foreach (var state in states) {
            if (DealsWithThePlayer(state)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The FSM that an action runs from a template, for the actions that do, or null.
    /// </summary>
    internal static HutongGames.PlayMaker.Fsm? SubFsmOf(FsmStateAction action) {
        return action is RunFSMAction ? RunFsmField?.GetValue(action) as HutongGames.PlayMaker.Fsm : null;
    }

    /// <summary>
    /// Whether any object that an action is given, under any name, is this game's player character or something they
    /// carry, or the camera that follows them, which a creature tells to rise with a player it reels up.
    /// </summary>
    private static bool NamesThePlayer(FsmStateAction action) {
        var hero = HeroController.instance;
        if (hero == null || action.Fsm == null) {
            return false;
        }

        var cameras = GameCameras.instance;
        foreach (var field in FieldsOf(action.GetType(), ObjectFields, IsObjectField)) {
            if (IsOnThePlayer(action, field, hero) ||
                cameras != null && ObjectIn(action, field) is { } target && target.transform.IsChildOf(cameras.transform)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether every object that an action is given, under any name, is the creature that every game runs by itself
    /// whose FSM runs it, or a part of that creature (see OwnCreatures.Owning). A needle of the boss at the end of the
    /// second act reads where it is itself as it flies to where it strikes from, and where its hand is as it flies
    /// back, with the kind of action by which a creature reads where a player is, and looks at no player either way.
    /// One that is given no object, or a name that holds none, is not, nor is one that is given a part that stands
    /// where a creature is that this one fights beside the players (see CoopSave.StandsForFought).
    /// </summary>
    internal static bool LooksOnlyAtItsCreature(FsmStateAction action) {
        if (action.Fsm?.GameObject is not { } owner || OwnCreatures.Owning(owner) is not { } creature) {
            return false;
        }

        var looks = false;
        foreach (var field in FieldsOf(action.GetType(), ObjectFields, IsObjectField)) {
            // A field that the action leaves unused, or where it keeps what it found
            if (field.GetValue(action) is FsmGameObject { IsNone: true } ||
                field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            if (ObjectIn(action, field) is not { } thing || OwnCreatures.Owning(thing) != creature ||
                Save.CoopSave.StandsForFought(thing)) {
                return false;
            }

            looks = true;
        }

        return looks;
    }

    /// <summary>
    /// Whether a field of an action holds an object: as the object itself, as the owner or as where an event goes.
    /// </summary>
    private static bool IsObjectField(FieldInfo field) {
        return field.FieldType == typeof(FsmOwnerDefault) || field.FieldType == typeof(FsmGameObject) ||
               field.FieldType == typeof(FsmEventTarget);
    }

    /// <summary>
    /// Whether an action is given an event that it may send its own FSM on to another state with.
    /// </summary>
    internal static bool DecidesWhereItGoes(FsmStateAction action) {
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
    /// on their way, up to 15.7 away as one flew back to its hand (Luminary's log of 11-22, 20:44:40.198; USER "为啥直接
    /// 放回去，这个不算一招之内吗").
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

    /// <summary>
    /// The public fields of a kind of action that the given test picks, found once for each kind.
    /// </summary>
    private static FieldInfo[] FieldsOf(Type type, Dictionary<Type, FieldInfo[]> found, Func<FieldInfo, bool> picks) {
        if (!found.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(type.GetFields(BindingFlags.Public | BindingFlags.Instance), field => picks(field));
            found[type] = fields;
        }

        return fields;
    }

    /// <summary>
    /// The name of the event an action sends, for the actions that send one by its name or as an event.
    /// </summary>
    private static string? SentEventName(FsmStateAction action) {
        return action.GetType().GetField("sendEvent", BindingFlags.Public | BindingFlags.Instance)?.GetValue(action)
            switch {
                FsmString name => name.Value,
                FsmEvent fsmEvent => fsmEvent.Name,
                _ => null
            };
    }
}
