using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the players leave on the creatures that every game runs by itself, which hurts them on by and by (a tag of
/// damage): the poison of a tool, the zap of a rod, the venom of an imbued needle, the dust of a bomb. The game of the
/// player who left it counts its ticks, and each goes to the others as a blow of theirs, which the creature loses in
/// every game as much by as there (see CoopHits.Losses), with the flash and the spark of it; in the others one that
/// ends by itself shows on the creature and ticks by nothing but those. The fire of an imbued needle strikes again by
/// itself, and goes as any blow of that kind (see CoopHits.LagHits). What a room leaves on them, like the dust of a
/// barnacle, ticks as any hurt by no player does: in the scene host's game alone, which sends each tick to the others
/// as a blow by no player (see TakeByNoPlayer). Before, it ticked in every game, and took health in the scene host's
/// alone.
///
/// Before, what a blow brought with it ticked in every game by that game's own reckoning, and what an imbued needle or a
/// cloud left on the creature ticked in the game of the player who left it alone, and showed nowhere else (found in the
/// code on 12-01; in no log at hand).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The tags on the creatures here that a player left on them, with whether it was the local player, whose ticks this
    /// game counts, rather than another, whose ticks come from their game. One that the room left has none.
    /// </summary>
    private static readonly ConditionalWeakTable<TagDamageTaker, Dictionary<DamageTag, bool>> OwnTags = new();

    /// <summary>
    /// When a tag that the local player put on a creature that every game runs by itself went to the members last.
    /// </summary>
    private static readonly Dictionary<(HealthManager Creature, DamageTag Tag), float> OwnTagsSentAt = new();

    /// <summary>
    /// Whether what puts a tag on something now, a thing that leaves it on what it touches or an imbued needle, is the
    /// local player's, or null for nothing of those.
    /// </summary>
    private static bool? _tagIsOwn;

    /// <summary>
    /// Whether a tag of another player is put on a creature here now to be shown.
    /// </summary>
    private static bool _showingTag;

    /// <summary>
    /// Whether a tick that came from another game is played here now.
    /// </summary>
    private static bool _playingTick;

    /// <summary>
    /// Registers the hooks on what puts tags on creatures and on their ticks.
    /// </summary>
    private void RegisterOwnTagHooks() {
        _hooks.Add(
            typeof(TagDamager).GetMethod("OnTriggerEnter2D", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<TagDamager, Collider2D>, TagDamager, Collider2D>(
                (orig, self, other) => PutTags(IsOwnTagDamager(self), () => orig(self, other))
            )
        );
        _hooks.Add(
            typeof(DamageEnemies).GetMethod(
                "DoEnemyDamageNailImbuement", InstanceFlags, null, [typeof(HealthManager), typeof(HitInstance)], null
            ),
            new Action<Action<DamageEnemies, HealthManager, HitInstance>, DamageEnemies, HealthManager, HitInstance>(
                (orig, self, creature, hit) => PutTags(
                    IsOwnPlayerBlow(hit), () => orig(self, creature, hit)
                )
            )
        );
        _hooks.Add(
            typeof(TagDamageTaker).GetMethod(
                nameof(TagDamageTaker.AddDamageTagToStack), InstanceFlags, null, [typeof(DamageTag), typeof(int)], null
            ),
            new Action<Action<TagDamageTaker, DamageTag, int>, TagDamageTaker, DamageTag, int>(OnTagPut)
        );
        _hooks.Add(
            typeof(DamageTag).GetMethod(
                nameof(DamageTag.OnHit), InstanceFlags, null, [typeof(ITagDamageTakerOwner)], null
            ),
            new Action<Action<DamageTag, ITagDamageTakerOwner>, DamageTag, ITagDamageTakerOwner>(OnTagTick)
        );
    }

    /// <summary>
    /// Whether a thing that leaves tag damage on what it touches is this game's player's: marked as one of their tools,
    /// on their hero, or spawned. The census of the game (10-11) has only the things that the player's tools and
    /// skills spawn - the dust of their bombs, the poison trail of their brew, the poison that bursts from their
    /// health - and the dust of the barnacles of a few rooms, which is the room's. Those of other players are copies,
    /// which leave none (see ToolCopies and FleaBrew).
    /// </summary>
    /// <param name="damager">The thing.</param>
    private static bool IsOwnTagDamager(TagDamager damager) {
        var gameObject = damager.gameObject;
        if (RemoteAttackComponent.IsRemoteAttack(gameObject)) {
            return false;
        }

        if (LocalToolComponent.IsLocalTool(gameObject) || gameObject.GetComponentInParent<HeroController>() != null) {
            return true;
        }

        for (var transform = gameObject.transform; transform != null; transform = transform.parent) {
            if (ObjectPool.IsSpawned(transform.gameObject)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a blow is one of this game's player: of their attacks, tools and what their skills leave in the world,
    /// which the game marks as the player's (HitInstance.IsHeroDamage, as SSMP takes the player's hits), or of a thing
    /// that they threw or set. Never of a copy of another player's attack, which the game marks as the player's too.
    /// </summary>
    /// <param name="hit">The blow.</param>
    private static bool IsOwnPlayerBlow(HitInstance hit) {
        return (hit.IsHeroDamage || LocalToolComponent.IsLocalTool(hit.Source)) &&
               !RemoteAttackComponent.IsRemoteAttack(hit.Source);
    }

    /// <summary>
    /// Has something put tags on creatures as what it is (see <see cref="_tagIsOwn"/>).
    /// </summary>
    private static void PutTags(bool own, Action put) {
        var before = _tagIsOwn;
        _tagIsOwn = own;
        try {
            put();
        } finally {
            _tagIsOwn = before;
        }
    }

    /// <summary>
    /// Hook for a tag put on something, or put on it again. On a creature that every game runs by itself, one that the
    /// local player puts on while it is off, or only shown, is theirs (see <see cref="OwnTags"/>), and goes to the
    /// others; one that a blow brings goes with the blow. One of another player's leaves one of the local player's that
    /// is on as it is, as each game counts its own player's, and one that the room puts on is the room's from then on.
    /// </summary>
    private void OnTagPut(
        Action<TagDamageTaker, DamageTag, int> orig,
        TagDamageTaker self,
        DamageTag tag,
        int ticks
    ) {
        if (tag == null || self.owner is not HealthManager creature || !GoesAlike(creature)) {
            orig(self, tag!, ticks);
            return;
        }

        var tags = OwnTags.GetOrCreateValue(self);
        var isOn = self.taggedDamage.ContainsKey(tag);
        var isKept = tags.TryGetValue(tag, out var isOwn) && isOn;
        var blow = _loss is { } loss && loss.Struck == creature ? loss : null;
        if (_showingTag || blow?.Told != null) {
            if (isKept && isOwn) {
                return;
            }

            orig(self, tag, ticks);
            if (!isOn) {
                tags[tag] = false;
            }

            return;
        }

        orig(self, tag, ticks);
        if (blow == null && _tagIsOwn != true) {
            tags.Remove(tag);
            return;
        }

        var isNew = !isOn || isKept && !isOwn;
        if (isNew) {
            tags[tag] = true;
        }

        if (blow == null) {
            TellTagPut(creature, tag, ticks, isNew);
        }
    }

    /// <summary>
    /// Tells the members in the room of a tag that the local player put on a creature that every game runs by itself,
    /// whose games show it (see <see cref="ShowTagPut"/>). One that is on already goes at most every
    /// <see cref="TagAgainInterval"/>: it only lasts as long again. One with no end of its own, like the dust of a
    /// bomb, which lasts as long as the creature is in it, goes not at all: it has no look but those of its ticks, and
    /// stayed on in the other games, where the next that their own player left on the creature then never ended either
    /// (review of 74d457b).
    /// </summary>
    private void TellTagPut(HealthManager creature, DamageTag tag, int ticks, bool isNew) {
        var key = (creature, tag);
        var now = Time.unscaledTime;
        if (ticks <= 0 && tag.TotalHitLimit <= 0 || !IsAnyMemberInRoom() ||
            !TryGetPlace(creature.gameObject, out var scene, out var path) ||
            !isNew && OwnTagsSentAt.TryGetValue(key, out var sentAt) && now - sentAt < TagAgainInterval) {
            return;
        }

        if (OwnTagsSentAt.Count > 256) {
            OwnTagsSentAt.Clear();
        }

        OwnTagsSentAt[key] = now;
        SendToRoomMembers(new CoopHitUpdate {
            Kind = CoopHitKind.EnemyTag,
            Scene = scene,
            Path = path,
            Responder = tag.name,
            Hit = BitConverter.GetBytes(ticks)
        });
        Logger.Info(
            $"[Tags] This player put '{tag.name}' on '{path}'{(isNew ? "" : " again")}, " +
            $"{(ticks > 0 ? $"{ticks} ticks" : "all its ticks")}; sent to the members in the room"
        );
    }

    /// <summary>
    /// Shows a tag that another player put on a creature that every game runs by itself on it here (see
    /// <see cref="TellTagPut"/>).
    /// </summary>
    private void ShowTagPut(CoopHitUpdate update) {
        if (FindPlace(update) is not { activeInHierarchy: true } found ||
            !found.TryGetComponent<HealthManager>(out var creature) || creature.isDead ||
            creature.tagDamageTaker is not { } taker || FindTag(update.Responder) is not { } tag) {
            return;
        }

        Logger.Info($"[Tags] Another player put '{tag.name}' on '{update.Path}'");
        _showingTag = true;
        try {
            taker.AddDamageTagToStack(tag, BitConverter.ToInt32(update.Hit, 0));
        } finally {
            _showingTag = false;
        }
    }

    /// <summary>
    /// Hook for a tick of a tag. One of the local player's on a creature that every game runs by itself goes to the
    /// members in the room as a blow of theirs, and one of another player's ticks here as their game tells (see
    /// <see cref="PlayTick"/>). One that the room left ticks in the scene host's game alone, which tells the others.
    /// </summary>
    private void OnTagTick(Action<DamageTag, ITagDamageTakerOwner> orig, DamageTag self, ITagDamageTakerOwner owner) {
        if (_playingTick || owner is not HealthManager { isDead: false } creature || !GoesAlike(creature) ||
            creature.tagDamageTaker is not { } taker) {
            orig(self, owner);
            return;
        }

        var hit = new HitInstance {
            AttackType = AttackTypes.Generic,
            NailElement = self.NailElement,
            DamageDealt = 1,
            Multiplier = 1f
        };
        Func<IHitResponder.HitResponse> tick = () => {
            orig(self, owner);
            return IHitResponder.Response.DamageEnemy;
        };

        // One that the room left, like the dust of a barnacle, is a hurt by no player, whose ticks the scene host's
        // game alone deals, for every game, and a game that follows deals none of its own (see TakeByNoPlayer; USER
        // 12-16 "要么就都以房主那边为准")
        if (!OwnTags.TryGetValue(taker, out var tags) || !tags.TryGetValue(self, out var isOwn)) {
            switch (TakesByNoPlayer(creature)) {
                case true:
                    TakeByNoPlayer(creature, hit, $"a tick of '{self.name}'", tick, extra: true, tag: self.name);
                    break;
                case false:
                    break;
                default:
                    orig(self, owner);
                    break;
            }

            return;
        }

        if (!isOwn) {
            return;
        }

        if (!IsAnyMemberInRoom()) {
            orig(self, owner);
            return;
        }

        StrikeCreature(creature, hit, $"a tick of '{self.name}'", tick, extra: true, tag: self.name);
    }

    /// <summary>
    /// Plays a tick of a tag of another player on a creature, as their game told, returning whether there is one of
    /// that name. One full of lifeblood, which the game keeps from healing while a tag is on it, waits to heal anew
    /// from it on, as the tag may not be on it here (see <see cref="TellTagPut"/>).
    /// </summary>
    private static bool PlayTick(HealthManager creature, string name) {
        if (FindTag(name) is not { } tag) {
            return false;
        }

        _playingTick = true;
        try {
            tag.OnHit(creature);
        } finally {
            _playingTick = false;
        }

        if (creature.TryGetComponent<LifebloodState>(out var lifeblood)) {
            lifeblood.timer = 0f;
        }

        return true;
    }
}
