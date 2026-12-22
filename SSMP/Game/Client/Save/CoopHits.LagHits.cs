using System;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using SSMP.Animation.Effects;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The hits that the game deals by itself a moment after a blow of an attack that has them, one after another, to what
/// the blow struck (HealthManager.DoLagHits, which the attack starts as its blow lands): the drill of one crest grinds
/// on in what it struck, a slash of another strikes again for 1, a tool's poison bites. They come through no attack,
/// so the blow went to the others and they did not: on a creature that every game runs by itself, they took health in
/// the game of the player who struck alone. The boss at the end of the second act still had 13 in the user's game as
/// it fell in the scene host's, which alone took the 5 that Luminary's drill ground on with after its blows, as the
/// user's game alone took the 1 after the user's slashes (the logs of 11-24, 19:39:37 to 19:39:45; USER "伤害居然不是
/// 可靠了吗"). Each one on such a creature goes to the others now as a blow of the player who
/// struck, as the blow that started them did, and plays there as it played here: a wound, a block, or damage without a
/// hit (see CoopHitUpdate.ExtraDamage).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// Registers the hook on the routine of the hits that the game deals by itself after a blow.
    /// </summary>
    private void RegisterLagHitHooks() {
        _hooks.Change(
            typeof(HealthManager).GetNestedTypes(BindingFlags.NonPublic)
                .FirstOrDefault(type => type.Name.StartsWith("<LagHits>", StringComparison.Ordinal))
                ?.GetMethod("MoveNext", InstanceFlags),
            DealLagHitsAsBlows
        );
    }

    /// <summary>
    /// IL hook on the routine of the hits that the game deals by itself after a blow, which has each of them go through
    /// <see cref="OnLagHit"/> or <see cref="OnLagExtraDamage"/>.
    /// </summary>
    private void DealLagHitsAsBlows(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(
                MoveType.Before, i => i.MatchCall(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage))
            );
            c.Remove();
            c.EmitDelegate<Action<HealthManager, HitInstance>>(OnLagExtraDamage);

            c.GotoNext(MoveType.Before, i => i.MatchCall(typeof(HealthManager), nameof(HealthManager.Hit)));
            c.Remove();
            c.EmitDelegate<Func<HealthManager, HitInstance, IHitResponder.HitResponse>>(OnLagHit);
        } catch (Exception e) {
            Logger.Error($"Could not change the routine of the hits that the game deals after a blow:\n{e}");
        }
    }

    /// <summary>
    /// A hit that the game deals by itself after a blow: one of the local player's on a creature that every game runs
    /// by itself goes to the members in the room as a blow of theirs (see <see cref="StrikeCreature"/>), and one after
    /// a blow by no player as any hit by no player (see <see cref="OnCreatureHit"/>).
    /// </summary>
    private IHitResponder.HitResponse OnLagHit(HealthManager health, HitInstance hit) {
        return SendsLagHit(health, hit)
            ? StrikeCreature(health, hit, "a hit that the game dealt by itself after a blow", () => health.Hit(hit))
            : health.Hit(hit);
    }

    /// <summary>
    /// Damage without a hit that the game deals by itself after a blow: the local player's on a creature that every
    /// game runs by itself goes to the members in the room as a blow of theirs (see <see cref="StrikeCreature"/>), and
    /// one after a blow by no player as a blow by no player, in the scene host's game alone (see
    /// <see cref="TakeByNoPlayer"/>).
    /// </summary>
    private void OnLagExtraDamage(HealthManager health, HitInstance hit) {
        Func<IHitResponder.HitResponse> deal = () => {
            health.ApplyExtraDamage(hit);
            return IHitResponder.Response.DamageEnemy;
        };
        if (SendsLagHit(health, hit)) {
            StrikeCreature(
                health, hit, "damage without a hit that the game dealt by itself after a blow", deal, extra: true
            );
            return;
        }

        switch (TakesByNoPlayer(health)) {
            case true:
                TakeByNoPlayer(health, hit, "damage without a hit", deal, extra: true);
                break;
            case false:
                break;
            default:
                health.ApplyExtraDamage(hit);
                break;
        }
    }

    /// <summary>
    /// Whether a hit that the game deals by itself after a blow goes to the members in the room: one of the local
    /// player's on a creature that every game runs by itself, by what struck as their blow does (see MakeDamagerHit):
    /// their character, the needle that a throw of theirs left in the room, or a tool of theirs.
    /// </summary>
    private bool SendsLagHit(HealthManager health, HitInstance hit) {
        return HasMembers && OwnCreatures.OwningHealth(health) != null && IsLocalPlayersHit(hit);
    }

    /// <summary>
    /// Whether a hit is the local player's, by what struck as their blow does (see MakeDamagerHit): their character,
    /// the needle that a throw of theirs left in the room, or a tool of theirs.
    /// </summary>
    private static bool IsLocalPlayersHit(HitInstance hit) {
        return hit.IsHeroDamage || hit.Source != null && HeroHarpoon.IsLocalNeedlePart(hit.Source.transform) ||
               LocalToolComponent.IsLocalTool(hit.Source);
    }

    /// <summary>
    /// Deals a blow of the local player on a creature that every game runs by itself, of their attack (see
    /// MakeDamagerHit), a hit that the game deals by itself after one (see <see cref="OnLagHit"/>) or a tick of what
    /// they left on it (see OnTagTick), and sends it to the members in the room unless it did nothing here, whose games
    /// deal it as it was dealt here (see ReplayHit). The scene host's word that the health of the creature came to none
    /// names it when it was the one that emptied it (see CoopSave.TellOwnEmptied).
    /// </summary>
    /// <inheritdoc cref="DealAsBlow"/>
    private IHitResponder.HitResponse StrikeCreature(
        HealthManager health,
        HitInstance hit,
        string what,
        Func<IHitResponder.HitResponse> deal,
        bool extra = false,
        string tag = "",
        string by = ""
    ) {
        return DealAsBlow(health, hit, what, deal, extra, tag, by, false);
    }

    /// <summary>
    /// Deals a hurt by no player on a creature that every game runs by itself in the scene host's game, which alone
    /// takes such hurts, for every game: a blow of a thing of the room, a hazard or another creature (see
    /// <see cref="OnCreatureHit"/>), damage that the game deals by itself after one (see
    /// <see cref="OnLagExtraDamage"/>), or a tick of what the room left on it (see OnTagTick). It goes to the members in
    /// the room as a blow by no player under a number of its own (see <see cref="Blow"/>), as do the steps that it sets
    /// off here, and their games deal it as it was dealt here, with what it took off (see ReplayHit), unless it did
    /// nothing here. A game that follows deals none of its own (see <see cref="TakesByNoPlayer"/>).
    /// </summary>
    /// <inheritdoc cref="DealAsBlow"/>
    private IHitResponder.HitResponse TakeByNoPlayer(
        HealthManager health,
        HitInstance hit,
        string what,
        Func<IHitResponder.HitResponse> deal,
        bool extra = false,
        string tag = ""
    ) {
        var by = hit.Source != null ? $" by '{hit.Source.name}'" : "";
        return DealAsBlow(health, hit, what, deal, extra, tag, by, true);
    }

    /// <summary>
    /// Deals a hurt on a creature that every game runs by itself as a blow made here, one of the local player or one by
    /// no player, and sends it to the members in the room unless it did nothing here (see
    /// <see cref="StrikeCreature"/>, <see cref="TakeByNoPlayer"/>). A thing that a creature threw goes after the player
    /// who struck it, as it does in the others' games (see <see cref="TurnThrownToStriker"/>).
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="hit">The hit.</param>
    /// <param name="what">What it is, for the log.</param>
    /// <param name="deal">Deals it as the game does.</param>
    /// <param name="extra">Whether it is damage without a hit (see CoopHitUpdate.ExtraDamage).</param>
    /// <param name="tag">For a tick of a tag, its name (see CoopHits.OwnTags).</param>
    /// <param name="by">What struck, for the log.</param>
    /// <param name="byNoPlayer">Whether it is a blow by no player rather than one of the local player.</param>
    private IHitResponder.HitResponse DealAsBlow(
        HealthManager health,
        HitInstance hit,
        string what,
        Func<IHitResponder.HitResponse> deal,
        bool extra,
        string tag,
        string by,
        bool byNoPlayer
    ) {
        using var blow = Blow.Make(byNoPlayer);
        using var kept = _netClient.UpdateManager.KeepPlace();
        using var loss = new Loss(health);
        var deaths = OwnCreatures.DeathsOf(health.gameObject);
        var update = CreateUpdate(health, hit);
        GameObject? before = null;
        var turned = update != null && !byNoPlayer
            ? TurnThrownToLocalPlayer(health.gameObject, out before)
            : null;
        var response = default(IHitResponder.HitResponse);
        int[] dice = [];
        var hitName = update != null ? NextHitName() : null;
        var seeds = update != null ? new NamedSeeds() : null;
        var hero = byNoPlayer ? null : HeroController.SilentInstance;
        var striker = hero != null ? hero.gameObject : null;
        var nailGuarded = !extra && NailGuarded(health, hit);
        var answered = AnswersAttack(
            () => dice = SharedDice.Record(() => response = HitRoomObject(deal, health, striker)), hitName, seeds
        ) || response.response != IHitResponder.Response.None;
        NoteCounter(health.gameObject);
        if (update == null || !_netClient.IsConnected) {
            return response;
        }

        if (!answered) {
            if (!byNoPlayer) {
                NoteTraffic(
                    update.Scene, update.Path,
                    $"dealt {what} on {update.Responder}{by}, which did not answer: not sent ({DescribeMoves(health)})"
                );
                TurnThrownBack(turned, before);
            }

            return response;
        }

        update.Blocked = response.response == IHitResponder.Response.Invincible;
        update.Immune = !update.Blocked && nailGuarded;
        update.ExtraDamage = extra;
        update.Tag = tag;
        update.ByNoPlayer = byNoPlayer;
        update.AwardsJournal = byNoPlayer && health.WillAwardJournalKill;
        loss.WriteTo(update);
        update.Hit = AppendRolls(update.Hit, dice, hitName ?? "", seeds);
        update.Strike = blow.Number;
        update.Killed = OwnCreatures.DeathsOf(health.gameObject) > deaths;
        SendBlow(update, health, kept);
        NoteTraffic(
            update.Scene, update.Path,
            $"sent {what} on {update.Responder}{by}" +
            (byNoPlayer ? $", no player's, blow {update.Strike} here, which took {update.Took}" : "") +
            $" ({DescribeMoves(health)})"
        );
        return response;
    }
}
