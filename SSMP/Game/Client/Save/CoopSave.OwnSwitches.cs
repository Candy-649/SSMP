using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What a state machine of a creature that every game runs by itself switches of it, for a member who has come into the
/// room, whose creature is put into the step of the scene host's from where the room started it (see CoopSave.WalkInto):
/// what the states between switch on or off, show, hide, or make something that can be touched stands as there. A step
/// tells how all that stands as the scene host's takes it (see <see cref="WriteSwitches"/>), and one that puts such a
/// member's creature has it stand here as there (see <see cref="PutSwitches"/>). A creature that a game runs already
/// has what it switches as its own states switched it, on a way into a step of the scene host's as well (USER 12-06
/// "改吧", of "一帧过渡里'抄房主开关'那套删掉，开关全交给游戏自己的状态去开关"): put as the scene host's stood before the
/// step, a box that the state which that game left there still had on stayed on here, as no state here switched it off
/// again, and struck the user four times (the user's log of 12-06, 21:35:26.577). Such a creature was put so from 12-01
/// on, for a creature that slept in its web, set into its stand with the web on it (USER "这个小怪，带着身上的蜘蛛网站起
/// 来了，而且一冲就没头了"), and a boss set on from the middle of a teleport, which the walls let through ("蕾丝老是冲出去，
/// 最后还不见了"): the one gets up as the game has it on its way into the step now, and the other goes through what is
/// left of its own way first (see CoopSave.WalkInto, CoopSave.PlayOnInAFrame).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What of a thing is switched.
    /// </summary>
    private enum SwitchKind {
        /// <summary>
        /// Whether it is out.
        /// </summary>
        Active,

        /// <summary>
        /// Whether it is drawn, by a mesh or by a sprite.
        /// </summary>
        Mesh,

        /// <inheritdoc cref="Mesh"/>
        Sprite,

        /// <summary>
        /// Whether nothing moves its body but what moves it on purpose.
        /// </summary>
        Kinematic,

        /// <summary>
        /// Whether it hurts the player who touches it.
        /// </summary>
        Hurts,

        /// <summary>
        /// Whether it goes along its ground by itself, by the code of the game that crawls or that climbs.
        /// </summary>
        Crawls,

        /// <inheritdoc cref="Crawls"/>
        Climbs,

        /// <summary>
        /// Whether its sound is on.
        /// </summary>
        Sounds,

        /// <summary>
        /// Which of its colliders are on, and which of them are felt rather than in the way.
        /// </summary>
        Colliders,

        /// <inheritdoc cref="Colliders"/>
        Triggers,

        /// <summary>
        /// The layer it is on.
        /// </summary>
        Layer,

        /// <summary>
        /// How much it hurts.
        /// </summary>
        Damage,

        /// <summary>
        /// Whether no blow hurts it, or none from a side.
        /// </summary>
        Invincible,

        /// <summary>
        /// Whether a blow that does not hurt it pushes it.
        /// </summary>
        InvincibleRecoil,

        /// <summary>
        /// Which ways no blow pushes it.
        /// </summary>
        Recoil
    }

    /// <summary>
    /// Something that a state machine switches: what of which thing, as one of its actions has it.
    /// </summary>
    private readonly record struct OwnSwitch(SwitchKind Kind, FsmOwnerDefault Thing, string Name);

    /// <summary>
    /// What a step tells of something that is not here to be told, or that the state which the step leaves puts back
    /// as it ends.
    /// </summary>
    private const byte NotTold = byte.MaxValue;

    /// <summary>
    /// What each state machine of a creature that every game runs by itself switches of it, found once for each.
    /// </summary>
    private readonly Dictionary<Fsm, List<OwnSwitch>> _ownSwitches = new();

    /// <summary>
    /// How all that stood in the scene host's game as it took the step that is put here (see
    /// <see cref="PutAtSceneHostsStep"/>).
    /// </summary>
    private byte[] _switchesThere = [];

    /// <summary>
    /// What an action of a state switches of which thing, and whether the state puts it back as it ends, or null for
    /// one that switches nothing.
    /// </summary>
    private static (SwitchKind Kind, FsmOwnerDefault Thing, bool PutBack)? SwitchOf(FsmStateAction action) {
        return action switch {
            ActivateGameObject set => (SwitchKind.Active, set.gameObject, set.resetOnExit),
            SetMeshRenderer set => (SwitchKind.Mesh, set.gameObject, false),
            SetSpriteRenderer set => (SwitchKind.Sprite, set.gameObject, false),
            SetIsKinematic2d set => (SwitchKind.Kinematic, set.gameObject, false),
            SetDamageHero set => (SwitchKind.Hurts, set.Target, false),
            StartCrawler set => (SwitchKind.Crawls, set.Target, false),
            StopCrawler set => (SwitchKind.Crawls, set.Target, false),
            StartClimber set => (SwitchKind.Climbs, set.Target, false),
            StopClimber set => (SwitchKind.Climbs, set.Target, false),
            SetAudioSource set => (SwitchKind.Sounds, set.gameObject, false),
            SetCollider set => (SwitchKind.Colliders, set.gameObject, set.resetOnExit),
            SetPolygonCollider set => (SwitchKind.Colliders, set.gameObject, false),
            SetCircleCollider set => (SwitchKind.Colliders, set.gameObject, false),
            ActivateBoxCollider2D set => (SwitchKind.Colliders, set.gameObject, false),
            SetCollider2dIsTrigger set => (SwitchKind.Triggers, set.gameObject, false),
            SetBoxColliderTrigger set => (SwitchKind.Triggers, set.gameObject, false),
            SetLayer set => (SwitchKind.Layer, set.gameObject, false),
            SetDamageHeroAmount set => (SwitchKind.Damage, set.target, false),
            SetInvincible set => (SwitchKind.Invincible, set.target, false),
            SetInvincibleRecoil set => (SwitchKind.InvincibleRecoil, set.target, false),
            SetRecoilBlocked set => (SwitchKind.Recoil, set.Target, false),
            SetRecoilFreeze set => (SwitchKind.Recoil, set.target, false),
            _ => null
        };
    }

    /// <summary>
    /// Whether an action takes the creature whose state machine runs it out of sight or out of reach, its renderer or
    /// its collider off, onto a layer that no attack touches or wounded from no side, false for one that brings it back
    /// from there, or null for neither, as for one that its state puts back as it ends.
    /// </summary>
    private static bool? TakesAway(FsmStateAction action) {
        if (SwitchOf(action) is not { PutBack: false } set ||
            action.Fsm.GetOwnerDefaultTarget(set.Thing) != action.Fsm.GameObject) {
            return null;
        }

        return action switch {
            SetMeshRenderer mesh => !mesh.active.Value,
            SetSpriteRenderer sprite => !sprite.active.Value,
            SetCollider collider => !collider.active.Value,
            SetPolygonCollider collider => !collider.active.Value,
            SetCircleCollider collider => !collider.active.Value,
            ActivateBoxCollider2D collider => !collider.active.Value,
            SetLayer put => Physics2D.GetIgnoreLayerCollision((int) PhysLayers.HERO_ATTACK, put.layer),
            SetInvincible { resetOnStateExit: false } guard =>
                guard.Invincible.Value && guard.InvincibleFromDirection.Value == 0,
            _ => null
        };
    }

    /// <summary>
    /// What names the thing of a switch within its state machine: the variable that holds it, or itself.
    /// </summary>
    private static string NameOfThing(FsmOwnerDefault thing) {
        return thing.OwnerOption == OwnerDefaultOption.UseOwner ? ""
            : thing.GameObject.UseVariable ? "$" + thing.GameObject.Name
            : thing.GameObject.Value is { } held && held != null ? held.name + held.GetInstanceID()
            : "$";
    }

    /// <summary>
    /// What a state machine of a creature that every game runs by itself switches of it, in the same order in every
    /// game. Nothing of a thing in a variable that its states put one thing and then another in, which may hold
    /// another here than there.
    /// </summary>
    private List<OwnSwitch> SwitchesOf(Fsm fsm) {
        if (_ownSwitches.TryGetValue(fsm, out var switches)) {
            return switches;
        }

        var changing = fsm.States.SelectMany(state => state.Actions)
            .Where(action => !action.GetType().Name.StartsWith("Find", StringComparison.Ordinal))
            .SelectMany(action => VariablesOf(action, true))
            .GroupBy(name => name).Where(stored => stored.Count() > 1).Select(stored => stored.Key).ToHashSet();
        switches = [];
        var seen = new HashSet<(SwitchKind, string)>();
        foreach (var action in fsm.States.SelectMany(state => state.Actions)) {
            if (SwitchOf(action) is not { PutBack: false } set) {
                continue;
            }

            var name = NameOfThing(set.Thing);
            if (name != "$" && (!name.StartsWith("$", StringComparison.Ordinal) || !changing.Contains(name[1..])) &&
                seen.Add((set.Kind, name))) {
                switches.Add(new OwnSwitch(set.Kind, set.Thing, name));
            }
        }

        _ownSwitches[fsm] = switches;
        return switches;
    }

    /// <summary>
    /// The thing of a switch of a state machine, where it is of the creature: the creature but for whether it is out,
    /// or something under it. Null for any other, like a part of the room, or a creature of its own under it.
    /// </summary>
    private static GameObject? ThingOf(Fsm fsm, OwnSwitch each) {
        return fsm.GetOwnerDefaultTarget(each.Thing) is { } thing && thing != null &&
               OwnCreatures.Owning(fsm.GameObject) is { } creature && OwnCreatures.Owning(thing) == creature &&
               thing.transform.IsChildOf(creature.transform) &&
               (each.Kind != SwitchKind.Active || thing != creature && thing != fsm.GameObject)
            ? thing
            : null;
    }

    /// <summary>
    /// How something that a state machine switches stands here.
    /// </summary>
    private static byte ReadSwitch(SwitchKind kind, GameObject thing) {
        return kind switch {
            SwitchKind.Active => Of(thing.activeSelf),
            SwitchKind.Mesh when thing.TryGetComponent<MeshRenderer>(out var mesh) => Of(mesh.enabled),
            SwitchKind.Sprite when thing.TryGetComponent<SpriteRenderer>(out var sprite) => Of(sprite.enabled),
            SwitchKind.Kinematic when thing.TryGetComponent<Rigidbody2D>(out var body) =>
                Of(body.bodyType == RigidbodyType2D.Kinematic),
            SwitchKind.Hurts when thing.TryGetComponent<DamageHero>(out var damager) => Of(damager.enabled),
            SwitchKind.Crawls when thing.TryGetComponent<Crawler>(out var crawler) => Of(crawler.IsCrawling),
            SwitchKind.Climbs when thing.TryGetComponent<Climber>(out var climber) => Of(climber.enabled),
            SwitchKind.Sounds when thing.TryGetComponent<AudioSource>(out var sound) => Of(sound.enabled),
            SwitchKind.Colliders => Bits(thing.GetComponents<Collider2D>().Select(each => each.enabled)),
            SwitchKind.Triggers => Bits(thing.GetComponents<Collider2D>().Select(each => each.isTrigger)),
            SwitchKind.Layer => (byte) thing.layer,
            SwitchKind.Damage when thing.TryGetComponent<DamageHero>(out var damager) =>
                (byte) Mathf.Clamp(damager.damageDealt, 0, NotTold - 1),
            SwitchKind.Invincible when thing.TryGetComponent<HealthManager>(out var health) =>
                (byte) Mathf.Clamp(health.InvincibleFromDirection * 2 + Of(health.IsInvincible), 0, NotTold - 1),
            SwitchKind.InvincibleRecoil when thing.TryGetComponent<HealthManager>(out var health) =>
                Of(health.invincibleRecoil),
            SwitchKind.Recoil when thing.TryGetComponent<Recoil>(out var recoil) => Bits([
                recoil.IsUpBlocked, recoil.IsDownBlocked, recoil.IsLeftBlocked, recoil.IsRightBlocked,
                recoil.FreezeInPlace
            ]),
            _ => NotTold
        };

        static byte Of(bool on) => (byte) (on ? 1 : 0);
    }

    /// <summary>
    /// The first seven of some switches in a number.
    /// </summary>
    private static byte Bits(IEnumerable<bool> on) {
        return (byte) on.Take(7).Select((each, index) => each ? 1 << index : 0).Sum();
    }

    /// <summary>
    /// Has something that a state machine switches stand as in the scene host's game.
    /// </summary>
    private static void PutSwitch(SwitchKind kind, GameObject thing, byte value) {
        var on = value == 1;
        switch (kind) {
            case SwitchKind.Active:
                thing.SetActive(on);
                break;
            case SwitchKind.Mesh:
                thing.GetComponent<MeshRenderer>().enabled = on;
                break;
            case SwitchKind.Sprite:
                thing.GetComponent<SpriteRenderer>().enabled = on;
                break;
            case SwitchKind.Kinematic:
                thing.GetComponent<Rigidbody2D>().bodyType =
                    on ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
                break;
            case SwitchKind.Hurts:
                thing.GetComponent<DamageHero>().enabled = on;
                break;
            case SwitchKind.Crawls when on:
                var crawler = thing.GetComponent<Crawler>();
                crawler.StartCrawling(scheduleTurn: false);

                // One that lies idle until it is first hurt would only lie down again (Crawler.StartCrawling)
                crawler.EndAmbientIdle();
                break;
            case SwitchKind.Crawls:
                thing.GetComponent<Crawler>().StopCrawling();
                break;
            case SwitchKind.Climbs:
                thing.GetComponent<Climber>().enabled = on;
                break;
            case SwitchKind.Sounds:
                thing.GetComponent<AudioSource>().enabled = on;
                break;
            case SwitchKind.Colliders:
                EachOf(thing.GetComponents<Collider2D>(), (collider, isOn) => collider.enabled = isOn);
                break;
            case SwitchKind.Triggers:
                EachOf(thing.GetComponents<Collider2D>(), (collider, isOn) => collider.isTrigger = isOn);
                break;
            case SwitchKind.Layer:
                thing.layer = value;
                break;
            case SwitchKind.Damage:
                thing.GetComponent<DamageHero>().damageDealt = value;
                break;
            case SwitchKind.Invincible:
                var health = thing.GetComponent<HealthManager>();
                health.IsInvincible = (value & 1) != 0;
                health.InvincibleFromDirection = value >> 1;
                break;
            case SwitchKind.InvincibleRecoil:
                thing.GetComponent<HealthManager>().invincibleRecoil = on;
                break;
            case SwitchKind.Recoil:
                var recoil = thing.GetComponent<Recoil>();
                recoil.IsUpBlocked = (value & 1) != 0;
                recoil.IsDownBlocked = (value & 2) != 0;
                recoil.IsLeftBlocked = (value & 4) != 0;
                recoil.IsRightBlocked = (value & 8) != 0;
                recoil.FreezeInPlace = (value & 16) != 0;
                break;
        }

        void EachOf(Collider2D[] colliders, Action<Collider2D, bool> put) {
            for (var i = 0; i < Mathf.Min(colliders.Length, 7); i++) {
                put(colliders[i], (value & (1 << i)) != 0);
            }
        }
    }

    /// <summary>
    /// Whether a switch is told as one of four in a byte, as it is on, off or not told.
    /// </summary>
    private static bool IsOnOrOff(SwitchKind kind) => kind <= SwitchKind.Sounds;

    /// <summary>
    /// Writes how all that a state machine of a creature that every game runs by itself switches of it stands here, as
    /// it takes a step: but for what the state that it leaves puts back as it ends.
    /// </summary>
    private void WriteSwitches(BinaryWriter writer, Fsm fsm) {
        var putBack = (fsm.ActiveState?.Actions ?? [])
            .Where(action => action.Enabled && SwitchOf(action) is { PutBack: true })
            .Select(action => SwitchOf(action)!.Value).Select(set => (set.Kind, NameOfThing(set.Thing))).ToHashSet();
        var flags = new List<byte>();
        var numbers = new List<byte>();
        var count = 0;
        foreach (var each in SwitchesOf(fsm)) {
            var value = !putBack.Contains((each.Kind, each.Name)) && ThingOf(fsm, each) is { } thing
                ? ReadSwitch(each.Kind, thing)
                : NotTold;
            if (!IsOnOrOff(each.Kind)) {
                numbers.Add(value);
                continue;
            }

            if (count % 4 == 0) {
                flags.Add(0);
            }

            flags[^1] |= (byte) (Mathf.Min(value, 2) << (count % 4 * 2));
            count++;
        }

        writer.Write((ushort) (flags.Count + numbers.Count));
        writer.Write(flags.ToArray());
        writer.Write(numbers.ToArray());
    }

    /// <summary>
    /// Reads what <see cref="WriteSwitches"/> wrote.
    /// </summary>
    private static byte[] ReadSwitches(BinaryReader reader) => reader.ReadBytes(reader.ReadUInt16());

    /// <summary>
    /// Has all that a state machine of a creature that every game runs by itself switches of it stand as it stood in
    /// the scene host's game as that took the step that the state machine is about to take here (see above). Nothing
    /// of it is put back as the state here ends, which may be another one than there (review).
    /// </summary>
    /// <returns>The actions of that state that would put some of it back, until
    /// <see cref="LetPutBack"/>.</returns>
    private List<FsmStateAction> PutSwitches(Fsm fsm, byte[] there, string stateName) {
        var kept = new List<FsmStateAction>();
        var switches = SwitchesOf(fsm);
        var count = switches.Count(each => IsOnOrOff(each.Kind));
        var numbers = (count + 3) / 4;
        if (there.Length != numbers + switches.Count - count) {
            return kept;
        }

        var flag = 0;
        var changed = new List<string>();
        foreach (var each in switches) {
            var value = IsOnOrOff(each.Kind) ? (byte) ((there[flag / 4] >> (flag++ % 4 * 2)) & 3) : there[numbers++];
            if (value == NotTold || IsOnOrOff(each.Kind) && value > 1 || ThingOf(fsm, each) is not { } thing) {
                continue;
            }

            kept.AddRange((fsm.ActiveState?.Actions ?? []).Where(
                action => SwitchOf(action) is { PutBack: true } set && set.Kind == each.Kind &&
                          NameOfThing(set.Thing) == each.Name
            ));
            if (ReadSwitch(each.Kind, thing) is var here && (here == NotTold || here == value)) {
                continue;
            }

            PutSwitch(each.Kind, thing, value);
            changed.Add($"'{thing.name}' {each.Kind} {here} -> {value}");
        }

        LetPutBack(kept, false);

        if (changed.Count > 0) {
            Logger.Info(
                $"[Own creatures] '{OwnCreatures.PlaceOf(fsm.GameObject)}' is as in the scene host's game before " +
                $"'{stateName}' of '{fsm.Name}': {string.Join(", ", changed)}"
            );
        }

        return kept;
    }

    /// <summary>
    /// Has actions put back what they switched as their state ends, or not.
    /// </summary>
    private static void LetPutBack(List<FsmStateAction> actions, bool puts) {
        foreach (var action in actions) {
            if (action is ActivateGameObject activate) {
                activate.resetOnExit = puts;
            } else if (action is SetCollider collider) {
                collider.resetOnExit = puts;
            }
        }
    }
}
