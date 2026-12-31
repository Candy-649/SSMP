using System;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the local player runs through as they dash along their harpoon. A box at their front (BreakableBreaker) strikes
/// every thing of the room that it touches and that takes such a strike, through no attack, before the dash itself
/// comes to it, so the mod heard of none of it but that a breakable had broken (see CoopHits.Breaks): a pod of silk
/// burst in the game of the player who dashed through it and stood in the other's (both logs of 12-31, 22:23:44.6). It
/// is a hit of the player's like any other, and every game in the room takes it. The attacks of creatures and of traps
/// have such boxes too, which strike in every game by themselves.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Registers the hook on what such a box does to a thing that it touches.
    /// </summary>
    private void RegisterBreakerHooks() {
        _hooks.Add(
            typeof(BreakableBreaker).GetMethod("HandleCollider", InstanceFlags),
            new Action<Action<BreakableBreaker, Collider2D>, BreakableBreaker, Collider2D>(OnBreaker)
        );
    }

    /// <summary>
    /// Whether an object is such a box of the local player's.
    /// </summary>
    private static bool IsOwnBreaker(GameObject source) {
        return source.TryGetComponent<BreakableBreaker>(out _) && HeroController.SilentInstance is { } hero &&
               source.transform.IsChildOf(hero.transform);
    }

    /// <summary>
    /// Has a thing that a box of the local player's touches take it the way of every hit of theirs (see
    /// <see cref="OnDamagerHit"/>).
    /// </summary>
    private void OnBreaker(Action<BreakableBreaker, Collider2D> orig, BreakableBreaker self, Collider2D collision) {
        if (HasMembers && IsOwnBreaker(self.gameObject) &&
            collision.TryGetComponent<IBreakerBreakable>(out var thing) &&
            HitOfBreaker(thing, self) is var (struck, hit)) {
            OnDamagerHit(struck, hit);
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// The hit that the game makes of the touch of such a box (IBreakerBreakable.HitFromBreaker), and what takes it, or
    /// null for a thing that takes no hit of it. A rock of rosaries has its state machine told what a nail on it tells
    /// it, by what the state machine has on it to take hits.
    /// </summary>
    private static (IHitResponder Struck, HitInstance Hit)? HitOfBreaker(IBreakerBreakable thing, BreakableBreaker by) {
        var from = by.transform.position;
        IHitResponder struck;
        switch (thing) {
            case HitResponse { simulateHitFromBreaker: true } response:
                return (response, new HitInstance {
                    Source = by.gameObject,
                    AttackType = AttackTypes.Generic,
                    Direction = Vector2.Angle(Vector2.right, from - response.transform.position)
                });
            case HitResponse { passHitToBreakable: { } passed }:
                return HitOfBreaker(passed, by);
            case Breakable { immuneToBreakableBreaker: false }:
            case BreakableHolder { canBreakFromBreaker: true }:
            case SilkcatcherPlant:
                struck = (IHitResponder) thing;
                break;
            case GeoRock rock when rock.TryGetComponent<ReceivedDamageProxy>(out var takesHits):
                struck = takesHits;
                break;
            default:
                return null;
        }

        return (struck, new HitInstance {
            Source = by.gameObject,
            AttackType = AttackTypes.Generic,
            DamageDealt = 1,
            Direction = from.x > ((Component) thing).transform.position.x ? 180f : 0f,
            Multiplier = 1f,
            MagnitudeMultiplier = thing is BreakableHolder ? 1f : 0f
        });
    }
}
