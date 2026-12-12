using System;
using System.Collections.Generic;
using System.Text;
using HutongGames.PlayMaker;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Writes down every hurt of the local player: what hit them, whether it could be seen, and where. A player was hit by
/// what looked like thin air coming down from a ledge (USER 10-10, "朋友被空气打到"), and nothing in either log could
/// say what reached them, because only deaths were written down.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Raised as an attack of a creature, or an explosion, takes health from the local player: the kinds of harm that
    /// the game does not answer by putting the player back at a safe place (see IsTheRoomsHarm). It keeps the fight of
    /// the outline of the player's own hero going (Game.Client.FightOutline).
    /// </summary>
    internal static event Action? HurtByCreature;

    /// <summary>
    /// How the name of every event of the hero's wound FSM for a combo of blows starts (see <see cref="CatcherOf"/>).
    /// </summary>
    private const string ComboEventStart = "MULTI ";

    /// <summary>
    /// The states of the hero's wound FSM that play a combo of blows (see <see cref="ComboStatesOf"/>), once found.
    /// </summary>
    private static HashSet<string>? _comboStates;

    /// <summary>
    /// Writes down a hurt of the local player that took health, once the game is done with it.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="source">What hit the player, as the game was given it.</param>
    /// <param name="damageAmount">The damage the game was asked to deal.</param>
    /// <param name="hazardType">The kind of harm.</param>
    /// <param name="flags">What else the damage was marked with.</param>
    /// <param name="healthBefore">The health of the player before the hurt.</param>
    /// <param name="sourceText">What hit the player as it was when the game told it of the hurt (see
    /// <see cref="DescribeHurtSource"/>), or null to describe it as it is now.</param>
    private static void NoteHurt(
        HeroController hero,
        GameObject? source,
        int damageAmount,
        GlobalEnums.HazardType hazardType,
        GlobalEnums.DamagePropertyFlags flags,
        int healthBefore,
        string? sourceText
    ) {
        var playerData = PlayerData.instance;
        if (playerData == null) {
            return;
        }

        // A hit that took nothing - the player was safe from it for the moment - is not a hurt
        var healthAfter = playerData.health;
        if (healthAfter >= healthBefore) {
            return;
        }

        if (hazardType is GlobalEnums.HazardType.NON_HAZARD or GlobalEnums.HazardType.ENEMY or
            GlobalEnums.HazardType.EXPLOSION) {
            HurtByCreature?.Invoke();
        }

        var line = new StringBuilder();
        line.Append($"[Hurts] {healthBefore} -> {healthAfter}/{playerData.maxHealth} from {damageAmount} damage");
        line.Append($" ({hazardType}{(((int) flags & 2) != 0 ? ", not lethal" : "")})");
        line.Append(sourceText ?? DescribeHurtSource(hero, source));

        var heroPosition = hero.transform.position;
        line.Append($"; the player at ({heroPosition.x:0.00}, {heroPosition.y:0.00})");
        Logger.Info(line.ToString());
    }

    /// <summary>
    /// Writes down health that the game takes from the local player around their defences, with no hit of its own
    /// (HeroController.DoSpecialDamage): frost, salt, and the first half of a catch that wounds the player over and
    /// over. Such a catch - a big drilling shell, a grabbing claw - takes 1 as it catches ('Roar and Wound States',
    /// 'Multihit', TakeQuickDamage) and 1 more at its end with a hit of the creature. Only that second one came by
    /// <see cref="NoteHurt"/>, so a catch that took 2 read as taking 1 (USER 12-05, "那个吐超大三角块的小怪真的是1伤？").
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="damageAmount">The damage the game was asked to deal.</param>
    /// <param name="damageEvent">The event the game plays the hero's damage effects with.</param>
    /// <param name="deathType">What the player would die of by it, as the game tells its deaths apart.</param>
    /// <param name="healthBefore">The health of the player before it.</param>
    private static void NoteSpecialHurt(
        HeroController hero,
        int damageAmount,
        string damageEvent,
        HeroController.DeathTypes deathType,
        int healthBefore
    ) {
        var playerData = PlayerData.instance;
        if (playerData == null || playerData.health >= healthBefore) {
            return;
        }

        var line = new StringBuilder();
        line.Append($"[Hurts] {healthBefore} -> {playerData.health}/{playerData.maxHealth} from {damageAmount} damage");
        line.Append(
            $" around the defences ({(deathType == HeroController.DeathTypes.Normal ? damageEvent : deathType)})"
        );
        line.Append(
            CatcherOf(hero) is { } catcher
                ? $" as '{PathOf(catcher.transform)}' caught them"
                : ", with no hit to go with it"
        );

        var heroPosition = hero.transform.position;
        line.Append($"; the player at ({heroPosition.x:0.00}, {heroPosition.y:0.00})");
        Logger.Info(line.ToString());
    }

    /// <summary>
    /// What holds the local player in a catch for a combo of blows now (see Entity.CatchEvents): the part of a creature,
    /// or of a thing that it threw, that the player's own wound FSM plays the catch out with, as its 'Multi Wounder', to
    /// the hit at its end; or null when nothing does. Only while the wound FSM plays a combo: the game never clears the
    /// 'Multi Wounder', and out of its rest for a roar, a grab or a bonk it named the last that caught the player, as a
    /// thrown thing taken from the pool again is that same thing.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    internal static GameObject? CatcherOf(HeroController hero) {
        var wound = hero.gameObject.LocateMyFSM("Roar and Wound States");
        return wound != null && ComboStatesOf(wound.Fsm).Contains(wound.ActiveStateName) ? WounderOf(hero) : null;
    }

    /// <summary>
    /// What the local player's own wound FSM names as what wounds them in a combo of blows, its 'Multi Wounder', or
    /// null: the part that catches them names itself so just before it tells its creature or thing that it caught
    /// them, and the game never clears it (see <see cref="CatcherOf"/>).
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    internal static GameObject? WounderOf(HeroController hero) {
        var wound = hero.gameObject.LocateMyFSM("Roar and Wound States");
        return wound != null && wound.FsmVariables.FindFsmGameObject("Multi Wounder")?.Value is { } wounder &&
               wounder != null
            ? wounder
            : null;
    }

    /// <summary>
    /// The states of the hero's wound FSM, by their names, in which it plays a combo of blows: those that it goes to
    /// from its rest by an event of a combo (all named "MULTI ..."), and on from there by those and as each finishes,
    /// back to its rest. Found once: every hero has the same.
    /// </summary>
    private static HashSet<string> ComboStatesOf(HutongGames.PlayMaker.Fsm wound) {
        if (_comboStates != null) {
            return _comboStates;
        }

        var rest = wound.GetState("Idle");
        var found = new HashSet<string>();
        var next = new Queue<string>();
        foreach (var way in rest.Transitions) {
            if (way.EventName.StartsWith(ComboEventStart, StringComparison.Ordinal)) {
                next.Enqueue(way.ToState);
            }
        }

        while (next.Count > 0) {
            var name = next.Dequeue();
            if (name == rest.Name || wound.GetState(name) is not { } state || !found.Add(name)) {
                continue;
            }

            foreach (var way in state.Transitions) {
                if (way.EventName == FsmEvent.Finished.Name ||
                    way.EventName.StartsWith(ComboEventStart, StringComparison.Ordinal)) {
                    next.Enqueue(way.ToState);
                }
            }
        }

        return _comboStates = found;
    }

    /// <summary>
    /// What hits the local player, for <see cref="NoteHurt"/>: what it is and belongs to, how much of it is drawn,
    /// where it is and which way it goes.
    /// </summary>
    /// <param name="hero">The hero controller.</param>
    /// <param name="source">What hits the player, as the game was given it.</param>
    private static string DescribeHurtSource(HeroController hero, GameObject? source) {
        if (source == null) {
            return ", with nothing named as its source";
        }

        try {
            var line = new StringBuilder();
            var heroPosition = hero.transform.position;
            var sourcePosition = source.transform.position;
            line.Append($" by '{PathOf(source.transform)}'");
            line.Append(source.activeInHierarchy ? "" : " (switched off)");
            line.Append($", {DescribeDrawn(source)} on it");

            // The creature it belongs to: the nearest object above it that can be hurt itself
            var creature = source.GetComponentInParent<HealthManager>(true);
            if (creature != null && creature.gameObject != source) {
                line.Append($", part of '{creature.name}' ({DescribeDrawn(creature.gameObject)})");
            }

            var copied = Entity.Entity.FindByCopyPart(source);
            line.Append(copied != null
                ? $", which is this game's copy of entity {copied.Id} ({copied.Type})"
                : ThrownThings.IsThrown(source)
                    ? ", which a creature threw and every game has"
                    : ", which is this game's own");
            line.Append(
                $", {Vector2.Distance(sourcePosition, heroPosition):0.0} away at " +
                $"({sourcePosition.x:0.00}, {sourcePosition.y:0.00})"
            );

            // Which way it faces and goes, and which side of it the player is on: a creature that charged a player
            // back first (USER 10-10, "飞天怪用屁股撞") shows here as one going towards the player while its x scale
            // says it faces the other way
            var body = creature != null ? creature.gameObject : source;
            line.Append($", {DescribeFacing(body, copied, heroPosition)}");
            return line.ToString();
        } catch (Exception e) {
            return $", by something that could not be described: {e.Message}";
        }
    }

    /// <summary>
    /// Which way a creature faces (the sign of its x scale) and goes, which side of it the player is on, and for a copy
    /// what the game that runs it last said of which way it faces.
    /// </summary>
    /// <param name="body">The creature.</param>
    /// <param name="copied">The entity whose copy it is, or null for this game's own.</param>
    /// <param name="heroPosition">Where the player is.</param>
    private static string DescribeFacing(GameObject body, Entity.Entity? copied, Vector3 heroPosition) {
        var transform = body.transform;
        var text = new StringBuilder($"x scale {(transform.lossyScale.x >= 0f ? "+" : "-")}");
        Vector3? velocity = null;
        if (copied != null) {
            velocity = copied.CopyVelocity;
        } else if (body.TryGetComponent<Rigidbody2D>(out var rigidbody)) {
            velocity = rigidbody.linearVelocity;
        }

        if (velocity is { } going) {
            text.Append($" going ({going.x:0.0}, {going.y:0.0})");
        }

        text.Append($", the player on its {(heroPosition.x >= transform.position.x ? "right" : "left")}");
        if (copied != null) {
            text.Append($", {copied.DescribeToldFacing()}");
        }

        return text.ToString();
    }

    /// <summary>
    /// How much of an object is drawn: of the sprites and meshes switched on under it, how many the camera draws.
    /// </summary>
    private static string DescribeDrawn(GameObject root) {
        var drawn = 0;
        var shown = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>()) {
            if (renderer is ParticleSystemRenderer || !renderer.enabled) {
                continue;
            }

            shown++;
            if (renderer.isVisible && !IsSeeThrough(renderer)) {
                drawn++;
            }
        }

        return shown == 0 ? "nothing to draw" : $"{drawn} of {shown} drawn";
    }

    /// <summary>
    /// Whether a sprite is drawn fully see-through.
    /// </summary>
    private static bool IsSeeThrough(Renderer renderer) {
        return renderer.TryGetComponent<tk2dBaseSprite>(out var sprite) ? sprite.color.a <= 0.01f
            : renderer is SpriteRenderer spriteRenderer && spriteRenderer.color.a <= 0.01f;
    }
}
