using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What a boss room does while its boss waits for every player. The room's own objects play their part of the intro
/// for each player as they come in, and only the boss waits. Meanwhile, a player in the room gets control back when the
/// intro keeps it, can't leave through the gates of the room, and can't hurt the boss. A player who gives up waiting
/// opens the gates for themselves.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// How long, in seconds, the intro of a waiting room may keep control from the local player before it is given back.
    /// Short breaks, like picking something up, are left alone.
    /// </summary>
    private const float FreeHeroDelay = 2f;

    /// <summary>
    /// How long, in seconds, a gate that kept the local player in a waiting room stays closed after the room started,
    /// before it opens again because the fight didn't close it.
    /// </summary>
    private const float UnclaimedGateTime = 8f;

    /// <summary>
    /// The name of the boolean of the player data that stops the player from pausing.
    /// </summary>
    private const string DisablePauseName = "disablePause";

    /// <summary>
    /// The events that close a gate, in the order they are tried. Gates only react to them while they are open.
    /// </summary>
    private static readonly string[] GateCloseEvents = ["BG CLOSE", "BG QUICK CLOSE"];

    /// <summary>
    /// The event that opens a gate. Gates only react to it while they are closed, unlike the quick open event, which
    /// they react to at any time.
    /// </summary>
    private static readonly string[] GateOpenEvents = [OpenGateEventName];

    /// <summary>
    /// The rooms that wait for the other players.
    /// </summary>
    private readonly List<BossRoom> _waitingRooms = [];

    /// <summary>
    /// Gates that kept the local player in a room that started, which open again unless the fight closes them in time.
    /// </summary>
    private readonly List<UnclaimedGate> _unclaimedGates = [];

    /// <summary>
    /// Registers the hooks for boss rooms that wait for every player.
    /// </summary>
    private void RegisterWaitHooks() {
        // Giving control back without arguments goes through the overload with one
        var regainControl = typeof(HeroController).GetMethods(InstanceFlags)
            .FirstOrDefault(method => method.Name == "RegainControl" && method.GetParameters().Length == 1);
        if (regainControl?.GetParameters()[0].ParameterType == typeof(bool)) {
            _hooks.Add(regainControl, new Action<Action<HeroController, bool>, HeroController, bool>(OnRegainControl));
        } else {
            _hooks.Add(
                typeof(HeroController).GetMethod("RegainControl", InstanceFlags, null, Type.EmptyTypes, null),
                new Action<Action<HeroController>, HeroController>(OnRegainControl)
            );
        }

        // Starting it over without arguments goes through the overload with one
        _hooks.Add(
            typeof(HeroAnimationController).GetMethod("StartControlToIdle", InstanceFlags, null, [typeof(bool)], null),
            new Action<Action<HeroAnimationController, bool>, HeroAnimationController, bool>(OnStartControlToIdle)
        );
        _hooks.Add(
            typeof(InteractableBase).GetMethod("EnableInteraction", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<InteractableBase>, InteractableBase>(OnInteractionEnds)
        );
    }

    /// <summary>
    /// Notices when the game gives control back to the local player through the overload with an argument.
    /// </summary>
    private void OnRegainControl(Action<HeroController, bool> orig, HeroController self, bool allowInput) {
        // A player lying in a cocoon waiting to be pulled back up gets no control back, whatever asks for it: the end
        // of a dialogue, a room that waits, a door, the game itself. The game refuses it to the dead
        // (HeroController.RegainControl), but a player lying down is not dead, and that refusal comes after the input
        // is already switched back on. Being pulled up gives control back once they are no longer down.
        if (PlayerTargetRegistry.IsPlayerDown(self.gameObject)) {
            return;
        }

        // Nor does the boss of a room whose challenge another player made give back what it never took here
        if (IsGiveBackForTheChallenger(!self.controlReqlinquished && self.acceptingInput)) {
            return;
        }

        orig(self, allowInput);
        ForgetTakenControl();
        StopHidingOthers("this player's character has control again");
    }

    /// <summary>
    /// Notices when the game gives control back to the local player through the overload without arguments.
    /// </summary>
    private void OnRegainControl(Action<HeroController> orig, HeroController self) {
        if (PlayerTargetRegistry.IsPlayerDown(self.gameObject) ||
            IsGiveBackForTheChallenger(!self.controlReqlinquished && self.acceptingInput)) {
            return;
        }

        orig(self);
        ForgetTakenControl();
        StopHidingOthers("this player's character has control again");
    }

    /// <summary>
    /// Leaves the animation of the local player's figure alone when the boss of a room whose challenge another player
    /// made starts it over while the figure runs on its own, as it does for the player whom the challenge took.
    /// </summary>
    private void OnStartControlToIdle(
        Action<HeroAnimationController, bool> orig,
        HeroAnimationController self,
        bool forcePlay
    ) {
        if (IsGiveBackForTheChallenger(self.controlEnabled && HeroController.instance is { controlReqlinquished: false })) {
            return;
        }

        orig(self, forcePlay);
    }

    /// <summary>
    /// Forgets that the intros of waiting rooms, and the dialogue of a fight held back for the other players, took
    /// control from the local player once the game gives it back itself, so that it isn't taken again when they go on.
    /// The map seller's spar, held 1.35 s after her talk while the user's harpoon took control and gave it back,
    /// took it again as it started, and nothing gave it back until her blow (the user's log of 11-22, 20:38:43.924 to
    /// 47.008; USER "最开始的时候我飞针完突然卡死在一个地方了，沙克拉打了一下我又好了").
    /// </summary>
    private void ForgetTakenControl() {
        if (HeroHold.IsChangingHero) {
            return;
        }

        foreach (var freed in FreedHeroes()) {
            freed.RegainedControl = false;
            freed.StartedAnimation = false;
            freed.EnabledPause = false;
        }
    }

    /// <summary>
    /// Forgets that an interaction took control from the local player as it ends by itself while they wait for the
    /// others, which would have given it back. A talk whose last state closes its box ends a moment later, as the box is
    /// gone, by when the wait had given control back and with that ended what blocked it: the game had nothing left to
    /// give back, and the player who was through the talk first was held again as the fight started, for good, until a
    /// blow of the boss (two test games, 12-23: they stood still for all of a fight).
    /// </summary>
    private void OnInteractionEnds(Action<InteractableBase> orig, InteractableBase self) {
        orig(self);
        foreach (var freed in FreedHeroes()) {
            if (freed.Interaction == self) {
                freed.RegainedControl = false;
                freed.StartedAnimation = false;
                freed.Interaction = null;
                Logger.Info($"The interaction with '{self.name}' is over during the wait, and holds the player no more");
            }
        }
    }

    /// <summary>
    /// Forgets that the intros of waiting rooms, and the dialogue of a fight held back, stopped the local player from
    /// pausing once the game allows it again itself.
    /// </summary>
    private void ForgetDisabledPause() {
        foreach (var freed in FreedHeroes()) {
            freed.EnabledPause = false;
        }
    }

    /// <summary>
    /// What was given back to the local player while rooms wait and fights after their dialogue are held back for the
    /// other players.
    /// </summary>
    private IEnumerable<FreedHero> FreedHeroes() {
        return _waitingRooms.Select(room => room.Wait).OfType<FreedHero>().Concat(_heldEvents.Values);
    }

    /// <summary>
    /// Starts waiting in a boss room for the other players. The local player gets control back right away if an
    /// interaction of theirs in the room took it, and a boss can't be hurt while it waits.
    /// </summary>
    /// <param name="room">The boss room.</param>
    /// <param name="shape">The part of the room that players must be in, or null to find it from the FSM that waits.
    /// </param>
    /// <param name="held">The event that is kept for it, or null for one that was passed on to the scene host and for the
    /// battle of an arena.</param>
    /// <param name="fsm">The FSM that waits for that event, or null.</param>
    /// <param name="freeHero">Whether to give control back to the local player right away, instead of after the intro
    /// kept it for a while. Not to one who is still walked in, whose way in gives it back as it ends.</param>
    private void BeginRoomWait(BossRoom room, RoomShape? shape, HeldEvent? held, Fsm? fsm, bool freeHero) {
        if (room.Wait is not { } wait) {
            if (shape == null && fsm == null) {
                return;
            }

            wait = new RoomWait(shape ?? GetRoomShape(room, GetLocalAnchor(room, fsm!)));
            room.Wait = wait;
            _waitingRooms.Add(room);
            Logger.Info($"Boss room '{GetRoomPath(room)}' waits for the other players");
        }

        if (held != null) {
            held.Room = room;
        }

        var heroController = HeroController.instance;
        if (freeHero && !IsLocalPlayerArriving && heroController != null &&
            wait.Shape.Contains(heroController.transform.position)) {
            FreeHero(wait);
        }

        if (fsm?.GameObject != null && GetInfo(fsm).IsCreature &&
            (fsm.GameObject.GetComponentInParent<HealthManager>(true) ??
             fsm.GameObject.GetComponentInChildren<HealthManager>(true)) is { } boss) {
            KeepFromHarm(wait, boss);
        }

        // What is out in an arena before its fight is a boss that waits, whatever calls it
        if (room.Arena != null) {
            foreach (var creature in room.Arena.GetComponentsInChildren<HealthManager>()) {
                KeepFromHarm(wait, creature);
            }
        }
    }

    /// <summary>
    /// Has a creature take no harm while a room waits (see <see cref="EndRoomWait"/>).
    /// </summary>
    private static void KeepFromHarm(RoomWait wait, HealthManager creature) {
        if (!wait.Invincible.ContainsKey(creature)) {
            wait.Invincible[creature] = creature.IsInvincible;
            creature.IsInvincible = true;
        }
    }

    /// <summary>
    /// Stops waiting in a boss room, because it starts or doesn't wait anymore. The intro takes control from the local
    /// player again like it did before, the boss can be hurt again, and the gates that kept the player in open again
    /// unless the fight closes them itself.
    /// </summary>
    /// <param name="room">The boss room.</param>
    /// <param name="restoreHero">Whether what waited goes on now, so that its intro takes control again. A wait that
    /// ended some other way, like when the object that waited moved on, leaves the local player's control alone.</param>
    private void EndRoomWait(BossRoom room, bool restoreHero) {
        if (room.Wait is not { } wait) {
            return;
        }

        room.Wait = null;
        _waitingRooms.Remove(room);

        // A player who left the room doesn't lose control where they are now
        var heroController = HeroController.instance;
        if (restoreHero && heroController != null && wait.Shape.Contains(heroController.transform.position)) {
            RestoreHero(wait);
        }

        foreach (var pair in wait.Invincible) {
            if (pair.Key != null) {
                pair.Key.IsInvincible = pair.Value;
            }
        }

        foreach (var gate in wait.LockedGates) {
            if (gate.GameObject != null) {
                _unclaimedGates.Add(new UnclaimedGate(gate, Time.unscaledTime + UnclaimedGateTime));
            }
        }

        Logger.Info($"Boss room '{GetRoomPath(room)}' doesn't wait anymore");
    }

    /// <summary>
    /// Whether something in a boss room waits for the other players: an event or a trigger that starts its fight, the
    /// fight after its dialogue, an event that the local player passed on to the scene host, or the battle of an arena.
    /// </summary>
    private bool IsRoomHeld(BossRoom room) {
        return room.ForwardPending || room.BattleHeld || HoldsEventOf(room);
    }

    /// <summary>
    /// Whether an event is kept with which a boss room waits for the other players.
    /// </summary>
    private bool HoldsEventOf(BossRoom room) {
        return _heldEvents.Values.Any(held => held.Room == room);
    }

    /// <summary>
    /// Whether the local player is in a boss room that waits for the other players.
    /// </summary>
    public bool IsLocalHeroInWaitingRoom() {
        var heroController = HeroController.instance;
        return heroController != null && _waitingRooms.Any(room =>
            room.Wait!.Shape.Contains(heroController.transform.position)
        );
    }

    /// <summary>
    /// Keeps the local player free to move and inside the boss room they wait in, and stops waiting in rooms that don't
    /// wait anymore.
    /// </summary>
    private void UpdateRoomWaits() {
        OpenUnclaimedGates();
        if (_waitingRooms.Count == 0) {
            return;
        }

        // Waits end meanwhile
        foreach (var room in _waitingRooms.ToList()) {
            ReleaseHeldBattle(room);
            if (room.Wait is not { } wait) {
                continue;
            }

            // An event that the local player passed on waits at the scene host until everyone is in the room
            var isForwardDone = room.ForwardPending && (room.FightBegan || AreAllInRoom(wait.Shape));
            if (isForwardDone) {
                room.ForwardPending = false;
                room.Started = true;
                OnBossFightStarting(room);
            }

            if (!IsRoomHeld(room)) {
                EndRoomWait(room, isForwardDone);
                continue;
            }

            var heroController = HeroController.instance;
            if (heroController == null || !wait.Shape.Contains(heroController.transform.position)) {
                wait.RestrictedSince = null;
                continue;
            }

            LockGates(room, wait);
            if (room.BattleHeld) {
                NotifyLocalWaits(ref wait.NextNoticeTime);
            }

            // An arena that waits at its own trigger took nothing from the player, who may be swimming in it, which has
            // their control too (review of dcaf9297)
            if (room.ForwardPending || HoldsEventOf(room)) {
                KeepHeroFree(heroController, wait);
            }
        }
    }

    /// <summary>
    /// Gives control back to the local player once the intro of their waiting room kept it for a while, since the fight
    /// that the intro leads to waits for the other players.
    /// </summary>
    private static void KeepHeroFree(HeroController heroController, RoomWait wait) {
        var isRestricted = heroController.controlReqlinquished ||
                           (heroController.AnimCtrl != null && !heroController.AnimCtrl.controlEnabled) ||
                           PlayerData.instance is { disablePause: true };

        // Dialogue, dying, lying down waiting to be pulled up and changing scenes need the control that they take
        if (!isRestricted || IsDialogueRunning() == true || heroController.cState.dead ||
            PlayerTargetRegistry.IsPlayerDown(heroController.gameObject) ||
            global::GameManager.instance is { IsInSceneTransition: true }) {
            wait.RestrictedSince = null;
            return;
        }

        if (wait.RestrictedSince is not { } restrictedSince) {
            wait.RestrictedSince = Time.unscaledTime;
            return;
        }

        if (Time.unscaledTime - restrictedSince < FreeHeroDelay) {
            return;
        }

        wait.RestrictedSince = null;
        Logger.Info("The intro of the waiting room kept control from the local player, giving it back");
        FreeHero(wait);
    }

    /// <summary>
    /// Closes the open gates of a waiting room for the local player inside it, so that they can't leave before the
    /// fight. The other players' games keep their own gates open.
    /// </summary>
    private void LockGates(BossRoom room, RoomWait wait) {
        foreach (var gate in room.Gates) {
            if (gate.GameObject == null || !gate.GameObject.activeInHierarchy || wait.LockedGates.Contains(gate) ||
                GetGateEventName(gate, GateCloseEvents) is not { } closeEvent) {
                continue;
            }

            wait.LockedGates.Add(gate);
            Logger.Info($"Closing gate '{GetPath(gate)}' to keep the local player in the waiting room");
            SendGateEvent(gate, closeEvent);
        }
    }

    /// <summary>
    /// Leaves a gate that is told to close to the fight that tells it, also where it kept the local player in a waiting
    /// room and is closed already: the fight opens it again.
    /// </summary>
    private void LeaveGateToFight(Fsm gate) {
        foreach (var room in _waitingRooms) {
            room.Wait!.LockedGates.Remove(gate);
        }

        _unclaimedGates.RemoveAll(unclaimed => unclaimed.Gate == gate);
    }

    /// <summary>
    /// Opens the gates that kept the local player in a room that started, once the fight had time to close them itself
    /// and didn't (see <see cref="LeaveGateToFight"/>).
    /// </summary>
    private void OpenUnclaimedGates() {
        for (var i = _unclaimedGates.Count - 1; i >= 0; i--) {
            var unclaimed = _unclaimedGates[i];
            if (unclaimed.Gate.GameObject == null) {
                _unclaimedGates.RemoveAt(i);
                continue;
            }

            if (Time.unscaledTime < unclaimed.OpenTime) {
                continue;
            }

            _unclaimedGates.RemoveAt(i);
            if (GetGateEventName(unclaimed.Gate, GateOpenEvents) is { } openEvent) {
                Logger.Info($"The fight didn't close gate '{GetPath(unclaimed.Gate)}', opening it again");
                SendGateEvent(unclaimed.Gate, openEvent);
            }
        }
    }


    /// <summary>
    /// Stops waiting in the boss rooms of the current scene, like after disconnecting, and opens the gates that kept
    /// the local player in if they are still there.
    /// </summary>
    private void ClearRoomWaits() {
        foreach (var room in _waitingRooms.ToList()) {
            // The scene may be changing, so the local player's control stays as it is
            if (room.Root != null) {
                EndRoomWait(room, false);
            }
        }

        _waitingRooms.Clear();
        foreach (var unclaimed in _unclaimedGates) {
            if (unclaimed.Gate.GameObject != null &&
                GetGateEventName(unclaimed.Gate, GateOpenEvents) is { } openEvent) {
                SendGateEvent(unclaimed.Gate, openEvent);
            }
        }

        _unclaimedGates.Clear();
    }

    /// <summary>
    /// Remembers that the boss room of a gate started because the gate closed. A room whose boss waits for every player
    /// doesn't start that way, since its gates close in each player's own intro before the boss starts.
    /// </summary>
    private void MarkRoomStartedByGate(Fsm gate) {
        if (GetBossRoom(gate) is { HasBossStarts: false } room) {
            room.Started = true;
            OnBossFightStarting(room);
        }
    }

    /// <summary>
    /// Whether the local player is in the room of an FSM: inside the camera locks of its boss room, or else inside the
    /// triggers of the FSM. Without either to check, they count as inside.
    /// </summary>
    private bool IsLocalHeroInBossRoom(Fsm fsm) {
        var heroController = HeroController.instance;
        if (heroController == null) {
            return false;
        }

        var position = (Vector2) heroController.transform.position;
        if (GetBossRoom(fsm) is { LockAreas.Count: > 0 } room) {
            return IsInRegions(room.LockAreas, position);
        }

        var regions = GetRegions(fsm);
        return regions.Count == 0 || IsInRegions(regions, position);
    }

    /// <summary>
    /// Gets the first of the given events that a gate reacts to in its current state, or null if it reacts to none of
    /// them, like a closed gate to an event that closes it.
    /// </summary>
    private static string? GetGateEventName(Fsm gate, string[] eventNames) {
        var transitions = gate.ActiveState?.Transitions;
        if (transitions == null) {
            return null;
        }

        foreach (var eventName in eventNames) {
            if (transitions.Any(transition => transition.EventName == eventName)) {
                return eventName;
            }
        }

        return null;
    }

    /// <summary>
    /// Sends an event to a gate past the rules for gates, since this class decides about the gate itself.
    /// </summary>
    private void SendGateEvent(Fsm gate, string eventName) {
        _bypassGates = true;
        try {
            gate.Event(eventName);
        } finally {
            _bypassGates = false;
        }
    }

    /// <summary>
    /// Gets the path of the root object of a boss room, for logging.
    /// </summary>
    private static string GetRoomPath(BossRoom room) {
        return room.Root != null ? ScenePath.Get(room.Root) : "(unloaded)";
    }

    /// <summary>
    /// A boss room that waits for the other players, and what it changed for the local player meanwhile.
    /// </summary>
    private sealed class RoomWait : FreedHero {
        /// <summary>
        /// The part of the room that players must be in.
        /// </summary>
        public readonly RoomShape Shape;

        /// <summary>
        /// The gates that were closed to keep the local player in the room.
        /// </summary>
        public readonly List<Fsm> LockedGates = [];

        /// <summary>
        /// The bosses that can't be hurt while the room waits, with whether each of them was invincible before.
        /// </summary>
        public readonly Dictionary<HealthManager, bool> Invincible = new();

        /// <summary>
        /// Since when, in unscaled seconds, the local player has been without control, or null while they have it.
        /// </summary>
        public float? RestrictedSince;

        /// <summary>
        /// When the players hear next that the local player waits for the battle of an arena, in unscaled seconds.
        /// </summary>
        public float NextNoticeTime;

        public RoomWait(RoomShape shape) {
            Shape = shape;
        }
    }

    /// <summary>
    /// A gate that kept the local player in a room that started, which opens again unless the fight closes it.
    /// </summary>
    private sealed class UnclaimedGate {
        /// <summary>
        /// The FSM of the gate.
        /// </summary>
        public readonly Fsm Gate;

        /// <summary>
        /// When the gate opens again, in unscaled seconds.
        /// </summary>
        public readonly float OpenTime;

        public UnclaimedGate(Fsm gate, float openTime) {
            Gate = gate;
            OpenTime = openTime;
        }
    }
}
