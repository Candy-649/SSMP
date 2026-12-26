using System;
using System.Collections.Generic;
using GlobalEnums;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Animation.Effects;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The blows of the Knight of a player who plays him with KnightInSilksong. He strikes by ways of the first game that
/// this one still has and uses for nothing itself: with his nail, his spells and some of his charms, a state machine
/// strikes what they touch (the action TakeDamage, through HitTaker); the clouds of two charms take health at each tick
/// (DamageEffectTicker); each fluke takes some as it bursts (SpellFluke); and the state machines of three companions
/// set the health of what they touch to less (SetHP). The mod saw none of them, as the blows of Hornet all come through
/// DamageEnemies: they went to no other game, and took nothing off a creature that another game runs, like one that is
/// after the partner (two test games, 12-26: five blows of his nail). They go the way of hers now.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Registers the hooks on the ways that only the Knight strikes by.
    /// </summary>
    private void RegisterKnightHooks() {
        _hooks.Change(
            typeof(HitTaker), nameof(HitTaker.Hit), MakeHitsHere,
            typeof(GameObject), typeof(HitInstance), typeof(int), typeof(HashSet<IHitResponder>)
        );
        _hooks.Change(typeof(DamageEffectTicker), "Update", TakeByCloud);
        _hooks.Change(typeof(SpellFluke), "DoDamage", TakeByFluke);
        _hooks.Add(typeof(SetHP), nameof(SetHP.OnEnter), new Action<Action<SetHP>, SetHP>(OnSetHealth));
    }

    /// <summary>
    /// IL hook on the ticks of a cloud, each of which goes through <see cref="TakeByThing"/>.
    /// </summary>
    private void TakeByCloud(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(
                MoveType.Before,
                i => i.MatchCallvirt(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage))
            );
            c.Remove();
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Action<HealthManager, int, DamageEffectTicker>>(TakeByThing);
        } catch (Exception e) {
            Logger.Error($"Could not change the ticks of a cloud:\n{e}");
        }
    }

    /// <summary>
    /// IL hook on a fluke bursting on a creature, where what it takes off its health, with the death that this can be,
    /// goes through <see cref="TakeByThing"/>.
    /// </summary>
    private void TakeByFluke(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(
                MoveType.Before, i => i.MatchDup(), i => i.MatchLdfld<HealthManager>(nameof(HealthManager.hp))
            );
            var death = new ILCursor(c);
            death.GotoNext(
                MoveType.After, i => i.MatchCallvirt(typeof(HealthManager), nameof(HealthManager.Die))
            );
            c.RemoveRange(death.Index - c.Index);
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Action<HealthManager, SpellFluke>>(
                (health, fluke) => TakeByThing(health, fluke.damage, fluke)
            );
        } catch (Exception e) {
            Logger.Error($"Could not change what a fluke takes:\n{e}");
        }
    }

    /// <summary>
    /// Hook for a step that sets the health of a creature: what a companion of the Knight takes off by one goes through
    /// <see cref="TakeByThing"/>. The state machine goes on by what is left, and strikes what has none dead: the death
    /// came with the blow, so it goes on as with one that lives. His shade sets its own health so, which is no blow.
    /// </summary>
    private void OnSetHealth(Action<SetHP> orig, SetHP self) {
        var companion = self.Fsm.GameObject;
        if (!KnightLook.IsOfHim(companion.transform) || self.target.GetSafe(self) is not { } struck ||
            struck == companion || !struck.TryGetComponent<HealthManager>(out var health)) {
            orig(self);
            return;
        }

        TakeByThing(health, health.hp - self.hp.Value, companion.transform);
        self.hp.Value = Mathf.Max(health.hp, 1);
        self.Finish();
    }

    /// <summary>
    /// Takes health off a creature with no blow, by a thing of the local player's Knight. A creature that dies of it
    /// counts for the player's journal, as it does in the games of the others (see ReplayHit): the game notes that at a
    /// blow alone.
    /// </summary>
    private void TakeByThing(HealthManager health, int amount, Component thing) {
        OwnCreatures.AwardJournalKill(health);
        DealExtraDamage(health, new HitInstance {
            Source = thing.gameObject,
            AttackType = AttackTypes.Generic,
            DamageDealt = amount,
            Multiplier = 1f,
            IgnoreInvulnerable = true,
            IsHeroDamage = true
        });
    }
}
