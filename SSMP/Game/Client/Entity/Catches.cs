using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Action;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// What catches or grabs a player, as the state machines of creatures and of the room have it, and what touches the
/// local player. Each game alone says whether its own player was caught (see CoopSave.OwnCatches).
/// </summary>
internal static class Catches {
    /// <summary>
    /// The events with which the game's catching parts - a blade, a claw, a coil that holds the player for a string of
    /// blows - tell the creature they belong to that they caught the player, and which start its combo. The strands of
    /// the boss at the end of the second act tell it from the room that they hang in.
    /// </summary>
    public static readonly HashSet<string> CatchEvents = ["MULTI HIT CONNECT", "HORNET CAUGHT"];

    /// <summary>
    /// The events with which the game grabs the player: holds them, stuns them and hides them, until the creature that
    /// grabbed them lets go.
    /// </summary>
    private static readonly HashSet<string> GrabEvents = ["HERO GRAB", "HERO GRAB VULNERABLE"];

    /// <summary>
    /// Whether each state of the FSMs of creatures and their parts grabs the player, found the first time it is asked
    /// (see <see cref="GrabsThePlayerIn"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<FsmState, StrongBox<bool>> GrabbingStates = new();

    /// <summary>
    /// The fields of each kind of action that hold the name of an event or an event, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> EventNameFields = new();

    /// <summary>
    /// The local player's character and the collider of their hit box, found once for each character.
    /// </summary>
    private static (HeroController Hero, Collider2D? Box)? _heroBox;

    /// <summary>
    /// Whether what came into a part of the room that catches the player sets it off: only the local player's own body
    /// does, as in a game of one. The strands of one boss take whatever of a few kinds of thing comes into them - they
    /// name no tag - and then ask only whether the player can be hurt, so anything else that came into them caught this
    /// game's player wherever they stood (USER 11-09 "有几次我绝对没有在丝线的范围内但是被抓了"). Only a part of the room
    /// whose touch leads to a state that asks it (see <see cref="AsksWhetherThePlayerCanBeCaught"/>).
    /// </summary>
    /// <param name="action">The action that heard the touch.</param>
    /// <param name="other">What came into the part.</param>
    public static bool SetsOffRoomPart(Trigger2dEvent action, Collider2D other) {
        if (other != null && HeroController.SilentInstance is { } hero && other.transform.IsChildOf(hero.transform) ||
            !string.IsNullOrEmpty(action.collideTag.Value) || action.sendEvent == null ||
            action.Fsm is not { ActiveState: { } state } fsm ||
            FsmReader.FindTransition(fsm, state, action.sendEvent.Name) is not { } into ||
            !AsksWhetherThePlayerCanBeCaught(into)) {
            return true;
        }

        return fsm.Owner is not PlayMakerFSM owner || !CoopHits.IsRoomObject(owner);
    }

    /// <summary>
    /// Whether a state asks whether the player can be hurt or grabbed, as a part does that catches them.
    /// </summary>
    private static bool AsksWhetherThePlayerCanBeCaught(FsmState state) {
        foreach (var action in state.Actions) {
            var name = action.GetType().Name;
            if (name.StartsWith("CanHeroTakeDamage", StringComparison.Ordinal) ||
                name.StartsWith("CanHeroBeGrabbed", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether what touched something is a strike of the local player: an attack of theirs on the layer of the players'
    /// attacks - their blade, the harpoon, a tool they threw - and no copy of the partner's, whose game says what
    /// theirs struck (see CoopHits.IsLocalAttack).
    /// </summary>
    /// <param name="collider">The collider that touched it.</param>
    public static bool IsStrikeOfTheLocalPlayer(Collider2D? collider) {
        return collider != null && collider.gameObject.layer == (int) GlobalEnums.PhysLayers.HERO_ATTACK &&
               !RemoteAttackComponent.IsRemoteAttack(collider.gameObject) && CoopHits.IsLocalAttack(collider);
    }

    /// <summary>
    /// Whether a state of a creature's FSM grabs the player: it asks whether they can be grabbed or names the game's
    /// grab (see <see cref="GrabEvents"/>), itself or in a template it runs, like the one that grabs and hides them,
    /// which picks the name of the grab it sends out of two.
    /// </summary>
    public static bool GrabsThePlayerIn(FsmState state) {
        if (GrabbingStates.TryGetValue(state, out var known)) {
            return known.Value;
        }

        var grabs = Array.Exists(
            state.Actions,
            action => AsksOrNamesTheGrab(action) ||
                      FsmReader.SubFsmOf(action) is { States: { } states } &&
                      Array.Exists(states, sub => Array.Exists(sub.Actions, AsksOrNamesTheGrab))
        );
        GrabbingStates.Add(state, new StrongBox<bool>(grabs));
        return grabs;

        static bool AsksOrNamesTheGrab(FsmStateAction action) {
            return action.GetType().Name.StartsWith("CanHeroBeGrabbed", StringComparison.Ordinal) ||
                   NamesAGrabEvent(action);
        }
    }

    /// <summary>
    /// Whether an action is given one of the <see cref="GrabEvents"/>, as an event or by its name.
    /// </summary>
    private static bool NamesAGrabEvent(FsmStateAction action) {
        var type = action.GetType();
        if (!EventNameFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.FieldType == typeof(FsmString) || field.FieldType == typeof(FsmString[]) ||
                         field.FieldType == typeof(FsmEvent)
            );
            EventNameFields[type] = fields;
        }

        foreach (var field in fields) {
            switch (field.GetValue(action)) {
                case FsmString { Value: { } name } when GrabEvents.Contains(name):
                case FsmEvent { Name: { } eventName } when GrabEvents.Contains(eventName):
                case FsmString[] names
                    when Array.Exists(names, name => name?.Value is { } value && GrabEvents.Contains(value)):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a collider of a part is touching the body or the hit box of the local player right now.
    /// </summary>
    /// <param name="part">The part.</param>
    public static bool TouchesTheLocalPlayer(GameObject part) {
        if (HeroController.SilentInstance is not { } hero) {
            return false;
        }

        var (body, box) = CollidersOf(hero);
        foreach (var collider in part.GetComponents<Collider2D>()) {
            if (collider.isActiveAndEnabled && (Touches(collider, body) || Touches(collider, box))) {
                return true;
            }
        }

        return false;

        static bool Touches(Collider2D collider, Collider2D? other) {
            return other != null && other.isActiveAndEnabled &&
                   (collider.IsTouching(other) || collider.Distance(other).isOverlapped);
        }
    }

    /// <summary>
    /// Whether a part of a creature that hurts the local player would touch their body or their hit box, were the
    /// creature moved by the given amount: a collider that is on, of an object of it whose damager of the player is
    /// on, at its place moved by that much.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="by">How far it would be moved.</param>
    public static bool WouldTouchTheLocalPlayer(GameObject creature, Vector2 by) {
        if (HeroController.SilentInstance is not { } hero) {
            return false;
        }

        var (body, box) = CollidersOf(hero);
        foreach (var damager in creature.GetComponentsInChildren<DamageHero>()) {
            if (!damager.enabled || damager.damageDealt <= 0) {
                continue;
            }

            foreach (var collider in damager.GetComponents<Collider2D>()) {
                if (collider.isActiveAndEnabled &&
                    (TouchesMoved(collider, by, body) || TouchesMoved(collider, by, box))) {
                    return true;
                }
            }
        }

        return false;

        // Unity places a collider at a given place by the body that it moves with, and can't place one without a body:
        // the box around such a one, moved, stands for it
        static bool TouchesMoved(Collider2D collider, Vector2 by, Collider2D? other) {
            if (other == null || !other.isActiveAndEnabled) {
                return false;
            }

            var itsBody = collider.attachedRigidbody;
            var otherBody = other.attachedRigidbody;
            if (itsBody == null || otherBody == null) {
                var moved = collider.bounds;
                var with = other.bounds;
                return Mathf.Abs(moved.center.x + by.x - with.center.x) < moved.extents.x + with.extents.x &&
                       Mathf.Abs(moved.center.y + by.y - with.center.y) < moved.extents.y + with.extents.y;
            }

            return Physics2D.Distance(
                collider, (Vector2) itsBody.transform.position + by, itsBody.rotation,
                other, otherBody.position, otherBody.rotation
            ).isOverlapped;
        }
    }

    /// <summary>
    /// The collider of the body of the local player's character and that of their hit box, the latter found once for
    /// each character.
    /// </summary>
    private static (Collider2D? Body, Collider2D? Box) CollidersOf(HeroController hero) {
        if (_heroBox is not { } known || known.Hero != hero) {
            var box = hero.GetComponentInChildren<HeroBox>(true);
            _heroBox = known = (hero, box != null ? box.GetComponent<Collider2D>() : null);
        }

        return (hero.GetComponent<Collider2D>(), known.Box);
    }
}
