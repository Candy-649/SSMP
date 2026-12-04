using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

internal partial class CoopSave {
    private enum SwitchKind {
        Active,

        Mesh,
        Sprite,

        Kinematic,

        Hurts,

        Colliders,
        Triggers,

        Layer,

        Damage,

        Invincible,

        Recoil
    }

    private readonly record struct OwnSwitch(SwitchKind Kind, FsmOwnerDefault Thing, string Name);

    private const byte NotTold = byte.MaxValue;

    private readonly Dictionary<Fsm, List<OwnSwitch>> _ownSwitches = new();

    private static (SwitchKind Kind, FsmOwnerDefault Thing, bool PutBack)? SwitchOf(FsmStateAction action) {
        return action switch {
            ActivateGameObject set => (SwitchKind.Active, set.gameObject, set.resetOnExit),
            SetMeshRenderer set => (SwitchKind.Mesh, set.gameObject, false),
            SetSpriteRenderer set => (SwitchKind.Sprite, set.gameObject, false),
            SetIsKinematic2d set => (SwitchKind.Kinematic, set.gameObject, false),
            SetDamageHero set => (SwitchKind.Hurts, set.Target, false),
            SetCollider set => (SwitchKind.Colliders, set.gameObject, set.resetOnExit),
            SetPolygonCollider set => (SwitchKind.Colliders, set.gameObject, false),
            SetCircleCollider set => (SwitchKind.Colliders, set.gameObject, false),
            ActivateBoxCollider2D set => (SwitchKind.Colliders, set.gameObject, false),
            SetCollider2dIsTrigger set => (SwitchKind.Triggers, set.gameObject, false),
            SetBoxColliderTrigger set => (SwitchKind.Triggers, set.gameObject, false),
            SetLayer set => (SwitchKind.Layer, set.gameObject, false),
            SetDamageHeroAmount set => (SwitchKind.Damage, set.target, false),
            SetInvincible set => (SwitchKind.Invincible, set.target, false),
            SetRecoilBlocked set => (SwitchKind.Recoil, set.Target, false),
            SetRecoilFreeze set => (SwitchKind.Recoil, set.target, false),
            _ => null
        };
    }

    private static string NameOfThing(FsmOwnerDefault thing) {
        return thing.OwnerOption == OwnerDefaultOption.UseOwner ? ""
            : thing.GameObject.UseVariable ? "$" + thing.GameObject.Name
            : thing.GameObject.Value is { } held && held != null ? held.name + held.GetInstanceID()
            : "$";
    }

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

    private static GameObject? ThingOf(Fsm fsm, OwnSwitch each) {
        return fsm.GetOwnerDefaultTarget(each.Thing) is { } thing && thing != null &&
               OwnCreatures.Owning(fsm.GameObject) is { } creature && OwnCreatures.Owning(thing) == creature &&
               thing.transform.IsChildOf(creature.transform) &&
               (each.Kind != SwitchKind.Active || thing != creature && thing != fsm.GameObject)
            ? thing
            : null;
    }

    private static byte ReadSwitch(SwitchKind kind, GameObject thing) {
        return kind switch {
            SwitchKind.Active => Of(thing.activeSelf),
            SwitchKind.Mesh when thing.TryGetComponent<MeshRenderer>(out var mesh) => Of(mesh.enabled),
            SwitchKind.Sprite when thing.TryGetComponent<SpriteRenderer>(out var sprite) => Of(sprite.enabled),
            SwitchKind.Kinematic when thing.TryGetComponent<Rigidbody2D>(out var body) =>
                Of(body.bodyType == RigidbodyType2D.Kinematic),
            SwitchKind.Hurts when thing.TryGetComponent<DamageHero>(out var damager) => Of(damager.enabled),
            SwitchKind.Colliders => Bits(thing.GetComponents<Collider2D>().Select(each => each.enabled)),
            SwitchKind.Triggers => Bits(thing.GetComponents<Collider2D>().Select(each => each.isTrigger)),
            SwitchKind.Layer => (byte) thing.layer,
            SwitchKind.Damage when thing.TryGetComponent<DamageHero>(out var damager) =>
                (byte) Mathf.Clamp(damager.damageDealt, 0, NotTold - 1),
            SwitchKind.Invincible when thing.TryGetComponent<HealthManager>(out var health) =>
                (byte) Mathf.Clamp(health.InvincibleFromDirection * 2 + Of(health.IsInvincible), 0, NotTold - 1),
            SwitchKind.Recoil when thing.TryGetComponent<Recoil>(out var recoil) => Bits([
                recoil.IsUpBlocked, recoil.IsDownBlocked, recoil.IsLeftBlocked, recoil.IsRightBlocked,
                recoil.FreezeInPlace
            ]),
            _ => NotTold
        };

        static byte Of(bool on) => (byte) (on ? 1 : 0);
    }

    private static byte Bits(IEnumerable<bool> on) {
        return (byte) on.Take(7).Select((each, index) => each ? 1 << index : 0).Sum();
    }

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

    private static bool IsOnOrOff(SwitchKind kind) => kind <= SwitchKind.Hurts;

    // Own-creature updates carry this snapshot in Records so older receivers can still read the state payload.
    private string? EncodeSwitches(Fsm fsm) {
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

        flags.AddRange(numbers);
        return flags.Count == 0 ? null : Convert.ToBase64String(flags.ToArray());
    }
    private List<FsmStateAction> PutSwitches(Fsm fsm, CoopSaveUpdate update) {
        if (update.Records is not [var encoded]) {
            return [];
        }

        var switches = SwitchesOf(fsm);
        var count = switches.Count(each => IsOnOrOff(each.Kind));
        var numbers = (count + 3) / 4;
        var length = numbers + switches.Count - count;
        if (length == 0 || encoded.Length != (length + 2) / 3 * 4) {
            return [];
        }

        var there = new byte[length];
        if (!Convert.TryFromBase64String(encoded, there, out var read) || read != length) {
            return [];
        }

        var kept = new List<FsmStateAction>();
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
                $"'{update.StateName}' of '{fsm.Name}': {string.Join(", ", changed)}"
            );
        }

        return kept;
    }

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
