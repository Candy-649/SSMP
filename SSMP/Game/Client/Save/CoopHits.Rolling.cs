using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The carts of the rooms: the things on wheels that a strike or a bump sends rolling and that then roll by themselves
/// in each game: the cannons of the pirates, the baskets of the high halls, the chairs and beds of the wards and the
/// lamps on wheels, 24 in all rooms (census of 12-27). Each is put where it stood in the game of the player who set it
/// going, so that it rolls from there in every game: each game rolled its own from where it stood there, and after a
/// few strikes the carts of the two games stood apart (the user, 12-20). One who comes into the room is told where they
/// stand, as their game loaded them where they start: a cart that had rolled to the other end of the room came 28 back
/// in one step as the friend struck theirs, onto the player who stood there, whom it threw into the wall (the user's
/// log of 12-26, 20:43:59). A player who stands on one brakes it in every game (see FigureBodyRules), and is told by
/// where they are on it (see <see cref="CarryingFloor"/>).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// How far, in units, a player who stands on a cart may be in it, and how far beside them one is put that would be
    /// on them: a little more than the 0.01 that the physics keeps two solid things apart.
    /// </summary>
    private const float CartGap = 0.05f;

    /// <summary>
    /// The name of the part of a cart that sounds its wheels, which each has and nothing else.
    /// </summary>
    private const string WheelsName = "Wheel Audio";

    /// <summary>
    /// Whether a thing of the room is a cart: one that rolls by itself (see <see cref="RollingPlace"/>), on wheels.
    /// </summary>
    internal static bool IsCart(GameObject thing) {
        return RollingPlace(thing) != null && thing.transform.Find(WheelsName) != null;
    }

    /// <summary>
    /// Tells a member who comes into the room where its carts are and how fast they go.
    /// </summary>
    /// <param name="player">The member.</param>
    /// <param name="send">Sends an update of the save to them.</param>
    internal static void SendCartsTo(ClientPlayerData player, Action<CoopSaveUpdate> send) {
        foreach (var body in Object.FindObjectsByType<Rigidbody2D>(FindObjectsSortMode.None)) {
            if (!IsCart(body.gameObject)) {
                continue;
            }

            var path = ScenePath.Get(body.transform);
            send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.Cart,
                Scene = body.gameObject.scene.name,
                ObjectPath = path,
                Values = [body.position.x, body.position.y, body.linearVelocity.x, body.linearVelocity.y]
            });
            Logger.Info($"[Strikes] {player.Username} is told that '{path}' is at {body.position} here");
        }
    }

    /// <summary>
    /// Puts a cart where it is in the game of a member whose room the local player came into, going as fast.
    /// </summary>
    internal static void OnCart(ClientPlayerData player, CoopSaveUpdate update) {
        if (ScenePath.Find(update.ObjectPath, update.Scene) is { } cart) {
            PutRolling(
                cart,
                new Vector2(update.Values[0], update.Values[1]),
                new Vector2(update.Values[2], update.Values[3]),
                $"is in the game of {player.Username}, whose room this player came into"
            );
        }
    }

    /// <summary>
    /// Whether a way that a state machine of the room took sets its body going. A character that turns round to greet a
    /// sign, which walks by itself in each game, is not put where it stood there.
    /// </summary>
    private static bool SetsItsBodyGoing(SignWay way) => way.States.Exists(state => SetsItsBodyGoing(way.Fsm, state));

    /// <summary>
    /// Whether a state of a state machine sets how fast its own object goes, or pushes it, as a cart is sent rolling.
    /// </summary>
    private static bool SetsItsBodyGoing(Fsm fsm, FsmState state) {
        return Array.Exists(state.Actions, action => action.Enabled && SetsGoing(fsm, action));
    }

    /// <summary>
    /// Whether an action sets how fast the object of its state machine goes, or pushes it: one of the kinds that set a
    /// velocity or add a force, given that object.
    /// </summary>
    private static bool SetsGoing(Fsm fsm, FsmStateAction action) {
        var name = action.GetType().Name;
        if (name.StartsWith("Get", StringComparison.Ordinal) ||
            !name.Contains("Velocity") && !name.Contains("Force")) {
            return false;
        }

        foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            if (field.FieldType == typeof(FsmOwnerDefault) && field.GetValue(action) is FsmOwnerDefault given &&
                fsm.GetOwnerDefaultTarget(given) == fsm.GameObject) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where a thing of the room stands that rolls or slides by itself once it is set going: one with a body of its own
    /// that the physics moves, not a creature, which goes as every game runs it, nor one held on a joint, like a
    /// lantern on its chain, which swings back to where its joint holds it. Null for anything else.
    /// </summary>
    /// <param name="thing">The thing.</param>
    private static Vector2? RollingPlace(GameObject thing) {
        return thing.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic &&
               body.simulated && !thing.TryGetComponent<Joint2D>(out _) &&
               thing.GetComponentInParent<HealthManager>() == null
            ? body.position
            : null;
    }

    /// <summary>
    /// Puts a thing that rolls by itself where it is in another game, so that it rolls from there here too: as it is
    /// set going, however near, as a creature is put as it makes a move, and as this player comes into the room.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="place">Where it is there.</param>
    /// <param name="speed">How fast it goes there, or null where what set it going there does so here too.</param>
    /// <param name="where">What that place is, for the log.</param>
    private static void PutRolling(GameObject thing, Vector2 place, Vector2? speed, string where) {
        if (RollingPlace(thing) is not { } here || !thing.TryGetComponent<Rigidbody2D>(out var body)) {
            return;
        }

        // The side of a cart that a player runs into is a body of its own, which goes after the cart at any speed: it
        // went through all that was between the two places in one step, and took the player there along into the wall
        var after = Object.FindObjectsByType<Rb2dFollowWithVelocity>(FindObjectsSortMode.None)
            .Where(each => each.Target.IsChildOf(thing.transform)).Select(each => each.body).ToList();
        var parts = after.SelectMany(each => each.GetComponentsInChildren<Collider2D>())
            .Concat(thing.GetComponentsInChildren<Collider2D>()).ToList();
        var free = BesideLocalPlayer(parts, here, place);
        body.position = free;
        thing.transform.position = new Vector3(free.x, free.y, thing.transform.position.z);
        foreach (var each in after) {
            each.position += free - here;
            each.transform.position += (Vector3) (free - here);
        }

        if (speed is { } goes) {
            body.linearVelocity = goes;
        }

        Logger.Info(
            $"[Strikes] '{thing.name}' is put where it {where}, {Vector2.Distance(here, place):F2} away" +
            (free == place ? "" : $", but {Vector2.Distance(free, place):F2} off it, as the local player is there")
        );
    }

    /// <summary>
    /// Where a solid thing that is put somewhere goes so that it is not on the local player, whom the physics would
    /// throw out of it, through whatever is there: where it is put, or beside them, on the side of them that it is on.
    /// </summary>
    /// <param name="parts">The colliders of the thing, of which those that no player runs into are taken out.</param>
    /// <param name="here">Where it is.</param>
    /// <param name="place">Where it is put.</param>
    private static Vector2 BesideLocalPlayer(List<Collider2D> parts, Vector2 here, Vector2 place) {
        if (HeroController.SilentInstance is not { } hero ||
            !LocalKnight.BodyOf(hero).TryGetComponent<Collider2D>(out var player)) {
            return place;
        }

        parts.RemoveAll(
            part => part.isTrigger || Physics2D.GetIgnoreLayerCollision(part.gameObject.layer, player.gameObject.layer)
        );
        if (parts.Count == 0) {
            return place;
        }

        var way = place - here;
        var left = parts.Min(part => part.bounds.min.x) + way.x;
        var right = parts.Max(part => part.bounds.max.x) + way.x;
        var them = player.bounds;
        if (right <= them.min.x || left >= them.max.x ||
            parts.Max(part => part.bounds.max.y) + way.y <= them.min.y + CartGap ||
            parts.Min(part => part.bounds.min.y) + way.y >= them.max.y) {
            return place;
        }

        var aside = here.x < them.center.x ? them.min.x - CartGap - right : them.max.x + CartGap - left;
        return place + aside * Vector2.right;
    }
}
