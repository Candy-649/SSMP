using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// The mechanisms of the room that the bodies of other players may feel (see <see cref="FigureBodyRules"/>) which the
/// game made for its own player alone, made to bear several players at once and to roll alike in every game:
/// - Plates, and platforms that tilt or sink under a player, keep only the last thing that stood on them, and let go
///   as that one leaves: with the local player on a plate and a partner's body stepping on and off it again, the plate
///   came up under the local player. Each now keeps all that stand on it and lets go once the last of them left.
/// - Eggs that burst at a touch, three times in ten, and rubble that rolls away at a touch by the dice, each game
///   rolled by itself for the same touch. A touch of a player now rolls from the room, what was touched, who touched
///   it and how many times they did, the same in every game, with nothing sent (USER 12-20 "就一定要发随机数才可以？").
/// </summary>
internal static class FigureBodyParts {
    /// <summary>
    /// What stands on each plate or platform that keeps only one, as the game took each.
    /// </summary>
    private static readonly Dictionary<Component, HashSet<GameObject>> StoodOn = new();

    /// <summary>
    /// How many times each player touched each thing that rolls at a touch, in the rooms there are.
    /// </summary>
    private static readonly Dictionary<(Component Part, string Player), int> Touches = new();

    /// <summary>
    /// The methods hooked here, each with what is done in its place.
    /// </summary>
    internal static IEnumerable<(MethodInfo? Method, Delegate Detour)> GetHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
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
            typeof(TouchBreak).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<TouchBreak, Collider2D>, TouchBreak, Collider2D>(
                (orig, self, other) => RollAlike(self, other, () => orig(self, other))
            )
        );
        yield return (
            typeof(PushableRubble).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<PushableRubble, Collider2D>, PushableRubble, Collider2D>(
                (orig, self, other) => RollAlike(self, other, () => orig(self, other))
            )
        );
    }

    /// <summary>
    /// Forgets what stood on the parts of a room that went, and what touched them.
    /// </summary>
    internal static void ForgetGone() {
        foreach (var part in StoodOn.Keys.Where(part => part == null).ToList()) {
            StoodOn.Remove(part);
        }

        foreach (var key in Touches.Keys.Where(key => key.Part == null).ToList()) {
            Touches.Remove(key);
        }
    }

    /// <summary>
    /// Forgets all that stood on parts and touched them, as the bodies go.
    /// </summary>
    internal static void Forget() {
        StoodOn.Clear();
        Touches.Clear();
    }

    /// <summary>
    /// Something stands on a plate: the first of them presses it, as the game has it for its player; the others only
    /// keep it down.
    /// </summary>
    private static void OnPlateTouchStart(Action<PressurePlateBase, GameObject> orig, PressurePlateBase self, GameObject toucher) {
        var on = StandOn(self, toucher);
        if (on.Count == 1 || self.player == null) {
            orig(self, toucher);
        }
    }

    /// <summary>
    /// Something got off a plate: it lets go only as the last of them did, and keeps one that is still on it as the
    /// one on it.
    /// </summary>
    private static void OnPlateTouchEnd(Action<PressurePlateBase, GameObject> orig, PressurePlateBase self, GameObject toucher) {
        if (GetOff(self, toucher) is not { } still) {
            orig(self, toucher);
            return;
        }

        if (self.player == toucher) {
            self.player = still;
        }
    }

    /// <summary>
    /// The pad shakes for the local player's weight on a plate, not for a partner's body.
    /// </summary>
    private static void OnPlateVibration(
        Action<PressurePlateBase, VibrationDataAsset> orig,
        PressurePlateBase self,
        VibrationDataAsset vibration
    ) {
        if (!FigureBody.IsBody(self.player)) {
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
            StandOn(self, collision.transform.gameObject);
        }
    }

    /// <summary>
    /// Something gets off a platform that tilts: it comes up only as the last of them did, tilting toward one that is
    /// still on it until then.
    /// </summary>
    private static void OnTiltPlatExit(Action<TiltPlat, Collision2D> orig, TiltPlat self, Collision2D collision) {
        if (!self.useChildColliders && GetOff(self, collision.transform.gameObject) is { } still) {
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
            StandOn(self, collision.gameObject);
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
        if (!self.useChildColliders && GetOff(self, collision.gameObject) != null) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Keeps something among what stands on a part, and gives what stands on it now.
    /// </summary>
    private static HashSet<GameObject> StandOn(Component part, GameObject toucher) {
        if (!StoodOn.TryGetValue(part, out var on)) {
            on = [];
            StoodOn[part] = on;
        }

        on.RemoveWhere(each => each == null);
        on.Add(toucher);
        return on;
    }

    /// <summary>
    /// Takes something off what stands on a part, giving something that still stands on it, or null if nothing does.
    /// </summary>
    private static GameObject? GetOff(Component part, GameObject toucher) {
        if (!StoodOn.TryGetValue(part, out var on)) {
            return null;
        }

        on.Remove(toucher);
        on.RemoveWhere(each => each == null);
        if (on.Count > 0) {
            return on.First();
        }

        StoodOn.Remove(part);
        return null;
    }

    /// <summary>
    /// Lets a player's touch of a thing that rolls at a touch roll from what is the same in every game: the room and
    /// its visit, where the thing is, who touched it and how many times they did. A touch of anything else rolls with
    /// the game's own dice, which go on afterwards as they were.
    /// </summary>
    private static void RollAlike(Component part, Collider2D other, Action touch) {
        if (FigureBody.PlayerOf(other) is not { } player) {
            touch();
            return;
        }

        var key = (part, player);
        var times = Touches.TryGetValue(key, out var before) ? before + 1 : 1;
        Touches[key] = times;

        var dice = Random.state;
        Random.InitState(unchecked((int) StableHash.Of(
            $"{OwnCreatures.RoomRollName(part.gameObject)} touched by {player} {times}"
        )));
        try {
            touch();
        } finally {
            Random.state = dice;
        }
    }
}
