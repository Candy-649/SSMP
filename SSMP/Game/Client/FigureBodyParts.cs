using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Collision2dEvent = HutongGames.PlayMaker.Actions.Collision2dEvent;
using CollisionEnter2DChildren = HutongGames.PlayMaker.Actions.CollisionEnter2DChildren;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The mechanisms of the room that the bodies of other players may feel (see <see cref="FigureBodyRules"/>) which the
/// game made for its own player alone, made to bear several players at once and to roll alike in every game:
/// - Plates, platforms that tilt or sink under a player and the state machines of the mechanisms that hear solid
///   touches - cages that sway, the pans of the scales, floors that dip - keep only the last thing that stood on them,
///   or let go as anything leaves: with the local player on one and a partner's body stepping on and off it again, it
///   came up under the local player. Each now keeps all that stand on it and lets go once the last of them left. So
///   does a range that has a group of creatures out while its player is in it, and the zones by which a room has its
///   creatures out (the user, 12-03): the partner killed a group in the coral tower that never came out in the user's
///   game (the logs of 12-01, 22:04:08 to 22:04:30).
/// - The platforms that dip toward where the local player is, 158 in all rooms, dip for that player alone: the state
///   machine that has them dip hears no body, and what else hears the same collider does.
/// - A plate that comes up again throws the local hero off it in a short bounce, whatever of the player's tag it comes
///   up under, and shakes the pad as it goes down and comes up: neither for the body of another player, whose own game
///   does it to them, nor for a plate that went down for a member who was here first (see <see cref="PressAlone"/>).
/// - Eggs that burst at a touch, three times in ten, and rubble that rolls away at a touch by the dice, each game
///   rolled by itself for the same touch. A touch of a player now rolls from the room, what was touched, who touched it
///   and how many times they did, the same in every game (the user, 12-20), as one of the things that roll by the dice
///   of the room (see GamePatcher.RollAsRoom), whose rounds the scene host's game tells. Each game counted the touches
///   by itself at first: one whose player came in after the partner had run through a heap of rubble began at the first
///   of them, and threw the pieces another way for as long as both stayed.
/// </summary>
internal static class FigureBodyParts {
    /// <summary>
    /// What stands on each plate or platform that keeps only one, as the game took each.
    /// </summary>
    private static readonly Dictionary<Component, HashSet<GameObject>> StoodOn = new();

    /// <summary>
    /// What stands on each state machine of a mechanism that hears solid touches.
    /// </summary>
    private static readonly Dictionary<Fsm, HashSet<GameObject>> MachineStoodOn = new();

    /// <summary>
    /// The players in the trigger of each state machine that feels the bodies.
    /// </summary>
    private static readonly Dictionary<Fsm, HashSet<GameObject>> MachineInside = new();

    /// <summary>
    /// Whether each state machine that a player touched is a mechanism that bodies may feel, worked out once.
    /// </summary>
    private static readonly Dictionary<Fsm, bool> Mechanisms = new();

    /// <summary>
    /// What holds each plate down, or held it as it went down: the plate forgets it as its collider goes away under it,
    /// before it opens or calls what it is wired to, and before it comes up again.
    /// </summary>
    private static readonly Dictionary<PressurePlateBase, GameObject> Holders = new();

    /// <summary>
    /// Whether a plate is being pressed for a member who was here first, which nothing stands on.
    /// </summary>
    private static bool _pressingAlone;

    /// <summary>
    /// The methods hooked here, each with what is done in its place.
    /// </summary>
    internal static IEnumerable<(MethodInfo? Method, Delegate Detour)> GetHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        yield return (
            typeof(PressurePlateBase).GetMethod("OnCollisionEnter2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<PressurePlateBase, Collision2D>, PressurePlateBase, Collision2D>(OnPlateCollisionEnter)
        );
        yield return (
            typeof(PressurePlateBase).GetMethod("OnTouchStart", flags, null, [typeof(GameObject)], null),
            new Action<Action<PressurePlateBase, GameObject>, PressurePlateBase, GameObject>(OnPlateTouchStart)
        );
        yield return (
            typeof(PressurePlateBase).GetMethod("OnTouchEnd", flags, null, [typeof(GameObject)], null),
            new Action<Action<PressurePlateBase, GameObject>, PressurePlateBase, GameObject>(OnPlateTouchEnd)
        );
        yield return (
            typeof(PressurePlateBase).GetMethod("PlayVibration", flags, null, [typeof(VibrationDataAsset)], null),
            new Action<Action<PressurePlateBase, VibrationDataAsset>, PressurePlateBase, VibrationDataAsset>(
                OnPlateVibration
            )
        );
        yield return (
            typeof(TiltPlat).GetMethod("OnCollisionEnter2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<TiltPlat, Collision2D>, TiltPlat, Collision2D>(OnTiltPlatEnter)
        );
        yield return (
            typeof(TiltPlat).GetMethod("OnCollisionExit2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<TiltPlat, Collision2D>, TiltPlat, Collision2D>(OnTiltPlatExit)
        );
        yield return (
            typeof(FloatingPlatform).GetMethod("OnCollisionEnter2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<FloatingPlatform, Collision2D>, FloatingPlatform, Collision2D>(OnFloatingPlatformEnter)
        );
        yield return (
            typeof(FloatingPlatform).GetMethod("OnCollisionExit2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<FloatingPlatform, Collision2D>, FloatingPlatform, Collision2D>(OnFloatingPlatformExit)
        );
        yield return (
            typeof(Fsm).GetMethod("OnCollisionEnter2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<Fsm, Collision2D>, Fsm, Collision2D>(OnMachineCollisionEnter)
        );
        yield return (
            typeof(Fsm).GetMethod("OnCollisionExit2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<Fsm, Collision2D>, Fsm, Collision2D>(OnMachineCollisionExit)
        );
        yield return (
            typeof(Collision2dEvent).GetMethod("CollisionExit2D", flags, null, [typeof(Collision2D)], null),
            new Action<Action<Collision2dEvent, Collision2D>, Collision2dEvent, Collision2D>(OnPartCollisionExit)
        );
        yield return (
            typeof(CollisionEnter2DChildren).GetMethod(
                "TrackerOnCollision", flags, null, [typeof(Collision2D)], null
            ),
            new Action<Action<CollisionEnter2DChildren, Collision2D>, CollisionEnter2DChildren, Collision2D>(
                OnDipCollision
            )
        );
        yield return (
            typeof(Fsm).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<Fsm, Collider2D>, Fsm, Collider2D>(OnMachineTriggerEnter)
        );
        yield return (
            typeof(Fsm).GetMethod("OnTriggerExit2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<Fsm, Collider2D>, Fsm, Collider2D>(OnMachineTriggerExit)
        );
        yield return (
            typeof(ActivationRange).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<ActivationRange, Collider2D>, ActivationRange, Collider2D>(OnRangeEnter)
        );
        yield return (
            typeof(ActivationRange).GetMethod("OnTriggerExit2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<ActivationRange, Collider2D>, ActivationRange, Collider2D>(OnRangeExit)
        );
        yield return (
            typeof(TouchBreak).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<TouchBreak, Collider2D>, TouchBreak, Collider2D>(
                (orig, self, other) => RollTouch(self, other, () => orig(self, other))
            )
        );
        yield return (
            typeof(PushableRubble).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<PushableRubble, Collider2D>, PushableRubble, Collider2D>(
                (orig, self, other) => RollTouch(self, other, () => orig(self, other))
            )
        );
    }

    /// <summary>
    /// Forgets what stood on the parts of a room that went.
    /// </summary>
    internal static void ForgetGone() {
        foreach (var part in StoodOn.Keys.Where(part => part == null).ToList()) {
            StoodOn.Remove(part);
        }

        foreach (var machine in MachineStoodOn.Keys.Where(machine => machine.FsmComponent == null).ToList()) {
            MachineStoodOn.Remove(machine);
        }

        foreach (var machine in MachineInside.Keys.Where(machine => machine.FsmComponent == null).ToList()) {
            MachineInside.Remove(machine);
        }

        foreach (var plate in Holders.Keys.Where(plate => plate == null).ToList()) {
            Holders.Remove(plate);
        }

        Mechanisms.Clear();
    }

    /// <summary>
    /// Forgets all that stood on parts, as the bodies go.
    /// </summary>
    internal static void Forget() {
        StoodOn.Clear();
        MachineStoodOn.Clear();
        MachineInside.Clear();
        Mechanisms.Clear();
        Holders.Clear();
    }

    /// <summary>
    /// Presses a plate of a door for a member who was here first, in whose game it is down with nothing on it any more
    /// (see CoopSave.SendDownDoorPlatesTo): it stands on itself, which nothing gets off, as before the bodies.
    /// </summary>
    internal static void PressAlone(PressurePlateBase plate) {
        _pressingAlone = true;
        try {
            plate.OnTouchStart(plate.gameObject);
        } finally {
            _pressingAlone = false;
        }
    }

    /// <summary>
    /// Whether a plate is held down, or went down, for another player than the local one: under the body of another
    /// player, or standing on itself for a member who was here first.
    /// </summary>
    internal static bool IsPressedForAnother(PressurePlateBase plate) {
        var holder = plate.player != null ? plate.player : Holders.TryGetValue(plate, out var held) ? held : null;
        return holder != null && (holder == plate.gameObject || FigureBody.IsBody(holder));
    }

    /// <summary>
    /// A plate that has just come up again throws the local hero off it, whatever of the player's tag it comes up under:
    /// not for a body, whose player's own game throws them.
    /// </summary>
    private static void OnPlateCollisionEnter(
        Action<PressurePlateBase, Collision2D> orig,
        PressurePlateBase self,
        Collision2D collision
    ) {
        if (Time.fixedTime <= self.forceTouchedTime && FigureBody.IsBody(collision.collider)) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Something stands on a plate: the first of them presses it, as the game has it for its player; the others only
    /// keep it down.
    /// </summary>
    private static void OnPlateTouchStart(
        Action<PressurePlateBase, GameObject> orig,
        PressurePlateBase self,
        GameObject toucher
    ) {
        if (_pressingAlone) {
            orig(self, toucher);
            Holders[self] = toucher;
            return;
        }

        var on = StandOn(StoodOn, self, toucher);
        if (on.Count == 1 || self.player == null || !self.player.activeInHierarchy) {
            orig(self, toucher);
            Holders[self] = toucher;
        }
    }

    /// <summary>
    /// Something got off a plate: it lets go only as the last of them did, and keeps one that is still on it as the
    /// one on it. A plate whose collider went away under them went down, and keeps who held it.
    /// </summary>
    private static void OnPlateTouchEnd(
        Action<PressurePlateBase, GameObject> orig,
        PressurePlateBase self,
        GameObject toucher
    ) {
        if (GetOff(StoodOn, self, toucher) is { } still) {
            if (self.player == toucher) {
                self.player = still;
                Holders[self] = still;
            }

            return;
        }

        orig(self, toucher);
        if (self.col.enabled && self.player == null) {
            Holders.Remove(self);
        }
    }

    /// <summary>
    /// The pad shakes for the local player's weight on a plate, not for another player's.
    /// </summary>
    private static void OnPlateVibration(
        Action<PressurePlateBase, VibrationDataAsset> orig,
        PressurePlateBase self,
        VibrationDataAsset vibration
    ) {
        if (!IsPressedForAnother(self)) {
            orig(self, vibration);
        }
    }

    /// <summary>
    /// Something lands on a platform that tilts toward where its player stands: the platform takes it as it takes its
    /// player, and it is kept among what stands on it. A platform that counts its own colliders that are stood on is
    /// left as it is.
    /// </summary>
    private static void OnTiltPlatEnter(Action<TiltPlat, Collision2D> orig, TiltPlat self, Collision2D collision) {
        orig(self, collision);
        if (!self.useChildColliders && self.heroTrans == collision.transform) {
            StandOn(StoodOn, self, collision.transform.gameObject);
        }
    }

    /// <summary>
    /// Something gets off a platform that tilts: it comes up only as the last of them did, tilting toward one that is
    /// still on it until then.
    /// </summary>
    private static void OnTiltPlatExit(Action<TiltPlat, Collision2D> orig, TiltPlat self, Collision2D collision) {
        if (!self.useChildColliders && GetOff(StoodOn, self, collision.transform.gameObject) is { } still) {
            if (self.heroTrans == collision.transform) {
                self.heroTrans = still.transform;
            }

            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Something lands on a platform that sinks under its player: one that the platform took sinks it anew, as a
    /// landing of its player does, and is kept among what stands on it.
    /// </summary>
    private static void OnFloatingPlatformEnter(
        Action<FloatingPlatform, Collision2D> orig,
        FloatingPlatform self,
        Collision2D collision
    ) {
        var landing = self.landReactRoutine;
        orig(self, collision);
        if (!self.useChildColliders && self.landReactRoutine != landing) {
            StandOn(StoodOn, self, collision.gameObject);
        }
    }

    /// <summary>
    /// Something gets off a platform that sinks: it rises only as the last of them did.
    /// </summary>
    private static void OnFloatingPlatformExit(
        Action<FloatingPlatform, Collision2D> orig,
        FloatingPlatform self,
        Collision2D collision
    ) {
        if (!self.useChildColliders && GetOff(StoodOn, self, collision.gameObject) != null) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// A player touches a state machine of a mechanism that hears solid touches: it is kept among what stands on it.
    /// </summary>
    private static void OnMachineCollisionEnter(Action<Fsm, Collision2D> orig, Fsm self, Collision2D collision) {
        orig(self, collision);
        if (IsPlayer(collision.collider) && IsMechanism(self)) {
            StandOn(MachineStoodOn, self, collision.collider.gameObject);
        }
    }

    /// <summary>
    /// A player gets off a state machine of a mechanism that hears solid touches: the machine hears it only as the last
    /// of them did, so a cage or a pan of the scales comes up only once nobody stands on it any more.
    /// </summary>
    private static void OnMachineCollisionExit(Action<Fsm, Collision2D> orig, Fsm self, Collision2D collision) {
        if (IsPlayer(collision.collider) && GetOff(MachineStoodOn, self, collision.collider.gameObject) != null) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// A player gets off a part of the room that a state machine hears, also one of another object, as a basket on
    /// wheels hears its top: the machine hears it only as the last of them did. Such a machine hears a player get on
    /// only while nobody is, so what stands on the part is asked of the physics rather than kept.
    /// </summary>
    private static void OnPartCollisionExit(
        Action<Collision2dEvent, Collision2D> orig,
        Collision2dEvent self,
        Collision2D collision
    ) {
        if (!IsPlayer(collision.collider) || !FigureBody.AnotherTouches(collision.otherCollider, collision.collider)) {
            orig(self, collision);
        }
    }

    /// <summary>
    /// Something lands on or gets off a platform that dips toward where the local player is: it hears no body.
    /// </summary>
    private static void OnDipCollision(
        Action<CollisionEnter2DChildren, Collision2D> orig,
        CollisionEnter2DChildren self,
        Collision2D collision
    ) {
        if (!FigureBody.IsBody(collision.collider)) {
            orig(self, collision);
        }
    }

    /// <summary>
    /// A player comes into the trigger of a state machine that feels the bodies.
    /// </summary>
    private static void OnMachineTriggerEnter(Action<Fsm, Collider2D> orig, Fsm self, Collider2D other) {
        orig(self, other);
        if (other != null && IsPlayer(other) && IsMechanism(self)) {
            StandOn(MachineInside, self, other.gameObject);
        }
    }

    /// <summary>
    /// A player goes out of the trigger of a state machine that feels the bodies: the machine hears it only as the last
    /// of them goes, so what is on while someone is in it stays on for the one still in it (review 12-21: a machine
    /// that hears ENTER and EXIT went off as either player left).
    /// </summary>
    private static void OnMachineTriggerExit(Action<Fsm, Collider2D> orig, Fsm self, Collider2D other) {
        if (other != null && IsPlayer(other) && GetOff(MachineInside, self, other.gameObject) != null) {
            return;
        }

        orig(self, other);
    }

    /// <summary>
    /// A player comes into a range that has what is under it out while its player is in it: the first of them has it
    /// out, and it is not switched on anew for the next.
    /// </summary>
    private static void OnRangeEnter(Action<ActivationRange, Collider2D> orig, ActivationRange self, Collider2D other) {
        if (!IsPlayer(other)) {
            orig(self, other);
            return;
        }

        var inIt = StandOn(StoodOn, self, other.gameObject).Count;
        Logger.Info($"[Ranges] {FigureBody.PlayerOf(other)} came into '{ScenePath.Get(self.transform)}', {inIt} in it");
        if (inIt == 1) {
            orig(self, other);
        }
    }

    /// <summary>
    /// A player leaves such a range: what is under it is taken in only as the last of them does.
    /// </summary>
    private static void OnRangeExit(Action<ActivationRange, Collider2D> orig, ActivationRange self, Collider2D other) {
        if (!IsPlayer(other)) {
            orig(self, other);
            return;
        }

        var still = GetOff(StoodOn, self, other.gameObject) != null;
        Logger.Info(
            $"[Ranges] {FigureBody.PlayerOf(other)} left '{ScenePath.Get(self.transform)}', " +
            (still ? "with another player still in it" : "and nobody is in it")
        );
        if (!still) {
            orig(self, other);
        }
    }

    /// <summary>
    /// Whether a collider is a player's: the local hero's, or the body of another player.
    /// </summary>
    private static bool IsPlayer(Collider2D collider) {
        if (FigureBody.IsBody(collider)) {
            return true;
        }

        var hero = HeroController.SilentInstance;
        return hero != null && collider.gameObject == hero.gameObject;
    }

    /// <summary>
    /// Whether a state machine is a mechanism that bodies may feel.
    /// </summary>
    private static bool IsMechanism(Fsm machine) {
        if (Mechanisms.TryGetValue(machine, out var mechanism)) {
            return mechanism;
        }

        var settled = true;
        mechanism = machine.FsmComponent is { } component && FigureBodyRules.FeelsBodies(component, out settled);
        if (settled) {
            Mechanisms[machine] = mechanism;
        }

        return mechanism;
    }

    /// <summary>
    /// Keeps something among what stands on a part, and gives what stands on it now. What was switched off without
    /// getting off is taken off first.
    /// </summary>
    private static HashSet<GameObject> StandOn<TPart>(
        Dictionary<TPart, HashSet<GameObject>> all,
        TPart part,
        GameObject toucher
    ) where TPart : notnull {
        if (!all.TryGetValue(part, out var on)) {
            on = [];
            all[part] = on;
        }

        on.RemoveWhere(each => each == null || !each.activeInHierarchy);
        on.Add(toucher);
        return on;
    }

    /// <summary>
    /// Takes something off what stands on a part, giving something that still stands on it, or null if nothing does.
    /// </summary>
    private static GameObject? GetOff<TPart>(
        Dictionary<TPart, HashSet<GameObject>> all,
        TPart part,
        GameObject toucher
    ) where TPart : notnull {
        if (!all.TryGetValue(part, out var on)) {
            return null;
        }

        on.Remove(toucher);
        on.RemoveWhere(each => each == null || !each.activeInHierarchy);
        if (on.Count > 0) {
            return on.First();
        }

        all.Remove(part);
        return null;
    }

    /// <summary>
    /// Lets a player's touch of a thing that rolls at a touch roll by the dice of the room, the rounds of each player's
    /// touches for themselves. A touch of anything else rolls with the game's own dice.
    /// </summary>
    private static void RollTouch(Component part, Collider2D other, Action touch) {
        if (FigureBody.PlayerOf(other) is { } player) {
            GamePatcher.RollAsRoom(part.gameObject, "touch by " + player, touch);
        } else {
            touch();
        }
    }
}
