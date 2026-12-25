using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// What the creatures that every game runs by itself lose of their health, which one game works out, and every other
/// takes as many off as that one tells, with no reckoning of its own (the user, 12-01):
/// - At a blow of a player, of what they threw or set, or at a tick of what they left on the creature, their own game,
///   at once, and the blow tells the others how much it was (see CoopHitUpdate.Took).
/// - At a blow of anything else, a rock, a coal, a cog, spikes, another creature, and at a tick of what the room left
///   on it, the scene host's game alone, which deals it and sends it to the others as a blow by no player, which they
///   replay as the blow of a player, with its hurt and what the creature does at it (see TakeByNoPlayer). A game that
///   follows that one takes none of its own (the user, 12-16). Before, it was taken in every game where it came to the
///   creature, the health only in the scene host's, and spikes killed it in the game that it came to first.
/// - At what else hurts it by no player, with no blow, the scene host's game, which tells the others what it took
///   (see CoopSave.OwnLosses). A game that follows takes nothing of it there.
/// - At what a state machine of its own does to it in a move that the game of the player it acts on leads, like the
///   blow of a player in the maw that holds them, that game, which tells the others too (see CoopSave.OwnLedMoves):
///   the scene host's dealt it by the needle of its own player (review of 74d457b).
///
/// Reckoned in each game, a blow took less or more than in the game of the player who struck: by the needle and the
/// tools of this game's player, by what was left over from rounding here, by how many blows of a quick attack it had
/// counted here in that moment. And what hurt a creature beside the players' blows hurt it in the games where it came
/// to it alone: 45 and 77 such hits of the two logs of 11-29 have none in the other. A creature had no health left in
/// one game and some in another, and died there at a blow of another player that it lived through in theirs.
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// A blow on the health of a creature that every game runs by itself, or what it loses with no blow, as it is dealt
    /// here: of the local player's, with what it takes, which goes with the word of it, or of another player's, with
    /// that word, of which it takes what it took there.
    /// </summary>
    private sealed class Loss : IDisposable {
        /// <summary>
        /// The one that this one is dealt within, or null.
        /// </summary>
        private readonly Loss? _within;

        /// <summary>
        /// The health that is struck, or null for a blow on something else, which this stands for nothing of.
        /// </summary>
        public readonly HealthManager? Struck;

        /// <summary>
        /// For a blow of another player, or one by no player that another game took, the word of it.
        /// </summary>
        public readonly CoopHitUpdate? Told;

        /// <summary>
        /// Whether the creature lost something by it here yet.
        /// </summary>
        public bool Taken;

        /// <summary>
        /// For a blow of the local player's, what the creature lost by it, and how many times it had been given its
        /// health anew as it did (see <see cref="OwnLosses"/>).
        /// </summary>
        public int Took;

        /// <inheritdoc cref="Took" />
        public ushort Sets;

        public Loss(HealthManager? struck, CoopHitUpdate? told = null) {
            _within = _loss;
            Struck = struck;
            Told = told;
            if (struck != null) {
                _loss = this;
            }
        }

        /// <summary>
        /// Writes what the creature lost into the word of the blow.
        /// </summary>
        public void WriteTo(CoopHitUpdate update) {
            update.Took = Took;
            update.Sets = Sets;
        }

        public void Dispose() {
            if (Struck == null) {
                return;
            }

            // What it took there that took nothing here, as the creature kept it off itself, or is dead here and is
            // given its health anew later
            if (Told is { Took: > 0 } && !Taken) {
                if (Struck.isDead) {
                    OwnLosses.TakeOff(Struck, Told.Took, Told.Sets);
                } else {
                    Struck.ApplyExtraDamage(0);
                }
            }

            _loss = _within;
        }
    }

    /// <summary>
    /// The blow of a player on the health of a creature that is dealt here now, or null.
    /// </summary>
    private static Loss? _loss;

    /// <summary>
    /// Whether a creature takes the blow here now that it died of in the game that tells it, whose word of the death
    /// comes right behind (see CoopHitUpdate.Killed).
    /// </summary>
    internal static bool TakesWhatKilledItThere(HealthManager health) {
        return _loss is { Told.Killed: true } loss && loss.Struck == health;
    }

    /// <summary>
    /// What this game does as a creature that every game runs by itself loses health by no blow of a player's, as this
    /// game works out, and lives on (see CoopSave.TellOwnLoss).
    /// </summary>
    public static Action<HealthManager, int>? TellsLoss { get; set; }

    /// <summary>
    /// What this game does as a creature that another game runs came into what kills it here, like the sea, which it
    /// does in that game alone (see CoopSave.AskWhereItIs).
    /// </summary>
    public static Action<HealthManager>? KeptAlive { get; set; }

    /// <summary>
    /// Whether a state machine of such a creature is in a move that this game leads, or that another does, or null for
    /// neither (see CoopSave.OwnLedMoves).
    /// </summary>
    public static Func<Fsm, bool?>? LeadsMove { get; set; }

    /// <summary>
    /// What came of what a creature loses now where it goes by another game, for its line in the log, or null.
    /// </summary>
    private static string? _lossNote;

    /// <summary>
    /// Registers the hooks on where the game takes health off a creature.
    /// </summary>
    private void RegisterLossHooks() {
        _hooks.Change(
            typeof(HealthManager).GetMethod("TakeDamage", InstanceFlags, null, [typeof(HitInstance)], null),
            TakeBlowsLoss
        );
        _hooks.Change(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.ApplyExtraDamage), InstanceFlags, null, [typeof(HitInstance)], null
            ),
            TakeLossWithNoBlow
        );
        _hooks.Change(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.ApplyExtraDamage), InstanceFlags, null, [typeof(int)], null
            ),
            TakeLossWithNoBlow
        );
        _hooks.Add(
            typeof(KillOnContact).GetMethod("Kill", InstanceFlags, null, [typeof(GameObject)], null),
            new Action<Action<KillOnContact, GameObject>, KillOnContact, GameObject>(OnKillOnContact)
        );
        _hooks.Add(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.TakeDamage), InstanceFlags, null, [typeof(HitInstance)], null
            ),
            new Action<Action<HealthManager, HitInstance>, HealthManager, HitInstance>(OnUntakenHurt)
        );
        _hooks.Add(
            typeof(HealthManager).GetMethod("Invincible", InstanceFlags, null, [typeof(HitInstance)], null),
            new Action<Action<HealthManager, HitInstance>, HealthManager, HitInstance>(OnUntakenBlock)
        );
        _hooks.Add(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.Hit), InstanceFlags, null, [typeof(HitInstance)], null
            ),
            new Func<Func<HealthManager, HitInstance, IHitResponder.HitResponse>, HealthManager, HitInstance,
                IHitResponder.HitResponse>(OnCreatureHit)
        );
    }

    /// <summary>
    /// Hook for a hit on the health of a creature, through which every hit comes: of an attack (see
    /// <see cref="OnDamagerHit"/>), of a state machine's action (TakeDamage, through HitTaker), one that the game deals
    /// by itself after a blow (see <see cref="OnLagHit"/>), or one of its own, like that of the moss flies that strike
    /// themselves dead for 9999 as their room tells them (EnemyKillEventListener). One by no player, of a thing of the
    /// room, a hazard or another creature, on a creature that every game runs by itself is the scene host's alone: that
    /// game takes it for every game, whose creatures take it as it went there (see <see cref="TakeByNoPlayer"/>), and a
    /// game that follows takes none of its own, neither the hurt nor what the creature does at it, while what struck it
    /// goes on as the game has it (see <see cref="AnswerUntaken"/>; the user, 12-16). Before, the scene host's game
    /// told the others what it took off, and every game played its own hurt and what its creature did at it, so that
    /// where one game's creature was struck alone, they showed in that game alone: the shell of a dead bomber burst on
    /// the cannon pirate in her game, and not in the user's, the scene host's (both logs of 12-12, 20:41:51.179 in
    /// hers). What is dealt as a blow here already and the hits of the local player go as the game has them, and so
    /// does what the creature is immune to, of which the game does nothing at it: spikes strike at every step of the
    /// physics, and a jellyfish that touched them had up to 142 such strikes in a second told (two test games, 12-23).
    /// Of an explosion its state machines hear also then, and some turn it away (BLOCKED EXPLOSION).
    /// </summary>
    private IHitResponder.HitResponse OnCreatureHit(
        Func<HealthManager, HitInstance, IHitResponder.HitResponse> orig,
        HealthManager self,
        HitInstance hit
    ) {
        if (_untaken == self || Blow.Now != null || IsLocalPlayersHit(hit) ||
            hit.AttackType != AttackTypes.Explosion && self.IsImmuneTo(hit, false)) {
            return orig(self, hit);
        }

        return TakesByNoPlayer(self) switch {
            true => TakeByNoPlayer(self, hit, "a hit", () => orig(self, hit)),
            false => AnswerUntaken(self, hit),
            _ => orig(self, hit)
        };
    }

    /// <summary>
    /// Whether this game takes a hurt by no player on a creature for every game, as the scene host's (see
    /// <see cref="TakeByNoPlayer"/>): true for this game, false for none, as another game takes it, and null where the
    /// game takes it as ever, on a creature that goes alike in no other game in the room (the user, 12-16).
    /// </summary>
    private bool? TakesByNoPlayer(HealthManager health) {
        return IsShared(health) ? RoleInLoss(health) : null;
    }

    /// <summary>
    /// The creature that answers a blow that this game does not take now, or null (see <see cref="AnswerUntaken"/>).
    /// </summary>
    private static HealthManager? _untaken;

    /// <summary>
    /// The answer of a creature to a blow by no player that this game does not take, as another game takes it (see
    /// <see cref="TakesByNoPlayer"/>): the game's own (HealthManager.Hit), with what the creature does at it left out,
    /// its hurt and its block, so that what struck it goes on as the game has it, a rock breaking and a shell bursting
    /// on it as they do in the scene host's game, not passing on through it. One that would have died of the blow, as
    /// of that of the sea, is put where it is in the game that runs it, if it lives on there (see
    /// <see cref="CameIntoWhatKills"/>).
    /// </summary>
    private static IHitResponder.HitResponse AnswerUntaken(HealthManager health, HitInstance hit) {
        if (TryGetPlace(health.gameObject, out var scene, out var path)) {
            NoteTraffic(
                scene, path,
                $"struck here{(hit.Source != null ? $" by '{hit.Source.name}'" : "")}, no player's, which the scene " +
                "host's game alone takes"
            );
        }

        var outer = _untaken;
        _untaken = health;
        try {
            return health.Hit(hit);
        } finally {
            _untaken = outer;
        }
    }

    /// <summary>
    /// Hook for the block of a creature (HealthManager.Invincible): none while it answers a blow that this game does
    /// not take (see <see cref="AnswerUntaken"/>).
    /// </summary>
    private static void OnUntakenBlock(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        if (self != _untaken) {
            orig(self, hit);
        }
    }

    /// <summary>
    /// Hook for the hurt of a creature (HealthManager.TakeDamage), by a blow that it does not block: none either while
    /// it answers a blow that this game does not take. What the thing that struck it is told then sets off nothing that
    /// hurts another creature at once (review of 14da193c), which goes on as ever. A blow that it would have died of
    /// here says that it came into what kills it (see <see cref="CameIntoWhatKills"/>).
    /// </summary>
    private static void OnUntakenHurt(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        if (self != _untaken) {
            orig(self, hit);
        } else if (self.hp > 0 && !self.IsImmuneTo(hit, false) &&
                   Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier) >= self.hp) {
            CameIntoWhatKills(self, hit.Source);
        }
    }

    /// <summary>
    /// The creatures that are in what kills them here, with what that is (see <see cref="CameIntoWhatKills"/>).
    /// </summary>
    private static readonly HashSet<(DamageEnemies Killer, HealthManager Health)> InWhatKills = [];

    /// <summary>
    /// Has a creature that another game runs, and that came into what kills it here, put where it is there (see
    /// <see cref="KeptAlive"/>), once for each time that it comes into it: spikes strike at every step of the physics.
    /// </summary>
    private static void CameIntoWhatKills(HealthManager health, GameObject? source) {
        if (source == null || !source.TryGetComponent<DamageEnemies>(out var killer)) {
            KeptAlive?.Invoke(health);
        } else if (InWhatKills.Add((killer, health))) {
            KeptAlive?.Invoke(health);
            MonoBehaviourUtil.Instance.StartCoroutine(StrikeAgainOnceOut((killer, health)));
        }
    }

    /// <summary>
    /// Has what kills a creature strike it again as it next comes into it, once it is out of it: the game has the sea
    /// strike each thing once. One that was put back onto its deck went through the sea the next time that it fell in,
    /// down to the bounds of the room, 7 s later (two test games, 12-26).
    /// </summary>
    private static IEnumerator StrikeAgainOnceOut((DamageEnemies Killer, HealthManager Health) within) {
        var (killer, health) = within;
        do {
            yield return null;
        } while (killer != null && health != null && killer.enteredColliders.Any(IsOfIt));

        InWhatKills.Remove(within);
        if (killer != null && health != null) {
            killer.damagedColliders.RemoveWhere(IsOfIt);
            killer.damagePrevented.Remove(health);
        }

        yield break;

        bool IsOfIt(Collider2D touching) {
            return touching != null && touching.GetComponentInParent<HealthManager>() == health;
        }
    }

    /// <summary>
    /// Hook for a part of the room that kills what comes into it, like the bounds of every room: a creature that every
    /// game runs by itself dies of it in the scene host's game alone, which tells the others of the death, as any hurt
    /// by no player is that game's alone (see TakeByNoPlayer; the user, 12-16).
    /// Before, it died in the game that it came to first, which told the others. One that lives on there is put where
    /// it is there (see <see cref="KeptAlive"/>).
    /// </summary>
    private void OnKillOnContact(Action<KillOnContact, GameObject> orig, KillOnContact self, GameObject other) {
        if ((self.targets & KillOnContact.Targets.HealthManager) != 0 &&
            other.TryGetComponent<HealthManager>(out var health) && !health.isDead &&
            TakesByNoPlayer(health) == false) {
            if (TryGetPlace(other, out var scene, out var path)) {
                NoteTraffic(
                    scene, path, $"came into '{self.name}' here, which kills it in the scene host's game alone"
                );
            }

            KeptAlive?.Invoke(health);
            return;
        }

        orig(self, other);
    }

    /// <summary>
    /// IL hook on the game taking a blow on a creature, which has what it loses go through <see cref="TakeLoss"/> once
    /// it is worked out. A blow that kills nothing (HitInstance.NonLethal, of the harpoon and the dash stab of one
    /// crest), which the game has leave it 1 health, takes only as much as that: with a blow of another player that it
    /// crosses, the creature would have died in one game and been left with 1 in the other.
    /// </summary>
    private void TakeBlowsLoss(ILContext il) {
        try {
            var c = new ILCursor(il);
            var amount = 0;
            c.GotoNext(
                MoveType.After, i => i.MatchCall(typeof(Mathf), nameof(Mathf.RoundToInt)),
                i => i.MatchStloc(out amount)
            );
            c.GotoNext(
                MoveType.AfterLabel, i => i.MatchLdarg(0), i => i.MatchLdcI4(1),
                i => i.MatchStfld<HealthManager>(nameof(HealthManager.hasTakenDamage))
            );
            c.Emit(OpCodes.Ldloc, il.Body.Variables[amount]);
            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<int, HealthManager, HitInstance, int>>(
                (lost, struck, hit) => struck.sendDamageTo != null
                    ? TakeLoss(struck, struck.sendDamageTo, lost)
                    : TakeLoss(struck, struck, hit.NonLethal ? Mathf.Min(lost, struck.hp - 1) : lost)
            );
            c.Emit(OpCodes.Stloc, il.Body.Variables[amount]);
        } catch (Exception e) {
            Logger.Error($"Could not change what a blow takes off a creature:\n{e}");
        }
    }

    /// <summary>
    /// IL hook on the game taking health off a creature with no blow, which has what it loses go through
    /// <see cref="TakeLoss"/>.
    /// </summary>
    private void TakeLossWithNoBlow(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.GotoNext(MoveType.Before, i => i.MatchSub());
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<int, HealthManager, int>>((lost, struck) => TakeLoss(struck, struck, lost));
        } catch (Exception e) {
            Logger.Error($"Could not change what a creature loses with no blow:\n{e}");
        }
    }

    /// <summary>
    /// What a creature loses now: of one that every game runs by itself, as much as the game that works it out has it
    /// lose (see <see cref="CoopHits"/>).
    /// </summary>
    /// <param name="struck">The health that was struck.</param>
    /// <param name="health">The health that goes down, another's where the one struck passes it on.</param>
    /// <param name="amount">What it would lose as this game works it out.</param>
    private int TakeLoss(HealthManager struck, HealthManager health, int amount) {
        _lossNote = null;
        if (!GoesAlike(struck)) {
            return amount;
        }

        if (_loss is { } loss && loss.Struck == struck) {
            // One by no player is no hit of a player on the creature
            if (Blow.Now is not { ByNoPlayer: true }) {
                CreatureHitEvent?.Invoke(struck, null);
            }

            if (loss.Told is { } told) {
                if (loss.Taken) {
                    return 0;
                }

                loss.Taken = true;
                _lossNote = $"as told, {told.Took} of the health given anew {told.Sets} time(s)";
                return OwnLosses.Take(health, told.Took, told.Sets);
            }

            if (!loss.Taken) {
                loss.Taken = true;
                loss.Sets = OwnLosses.SetsOf(health);
            }

            loss.Took += amount;
            OwnLosses.Lose(health, amount);
            return amount;
        }

        if (!IsAnyMemberInRoom()) {
            return amount;
        }

        switch (RoleInLoss(health)) {
            case false:
                _lossNote = $"{amount} by no player, which another game takes";
                return 0;
            case true:
                OwnLosses.Lose(health, amount);

                // The word of its death tells it where it dies of it
                if (health.hp - amount > 0 || struck != health ||
                    health.hasSpecialDeath && !CoopSave.HearsNoHealth(health)) {
                    TellsLoss?.Invoke(health, amount);
                }

                return amount;
            default:
                return amount;
        }
    }

    /// <summary>
    /// Whether this game works out what a creature that every game runs by itself loses now by no blow of a player's,
    /// or another game does, or null for one that does so by itself (see <see cref="CoopHits"/>).
    /// </summary>
    private static bool? RoleInLoss(HealthManager health) {
        return (FsmExecutionStack.ExecutingFsm is { } fsm ? LeadsMove?.Invoke(fsm) : null) ??
               (OwnCreatures.OwningHealth(health) is { } creature
                   ? OwnCreatures.RoleOf(creature)
                   : OwnCreatures.SceneRole?.Invoke());
    }

    /// <summary>
    /// Whether this game works out what a creature loses by the blow that is dealt to it now, rather than taking as
    /// much as another game tells (see <see cref="TakeLoss"/>): what is left over from rounding here is of the losses
    /// that it works out alone (see EnemyHealthCoop).
    /// </summary>
    internal bool WorksOutLoss(HealthManager struck) {
        return !IsShared(struck) || (_loss is { } loss && loss.Struck == struck
            ? loss.Told == null
            : RoleInLoss(struck) != false);
    }

    /// <summary>
    /// What came of what a creature lost where it goes by another game (see <see cref="TakeLoss"/>), for its line in the
    /// log, once.
    /// </summary>
    internal static string? TakeLossNote() {
        var note = _lossNote;
        _lossNote = null;
        return note;
    }

    /// <summary>
    /// Whether the health of a creature goes alike in every game (see <see cref="CoopHits"/>): one that every game runs
    /// by itself, or a part of one, and not one that each player has to themselves.
    /// </summary>
    private static bool GoesAlike(HealthManager health) {
        return OwnCreatures.OwningHealth(health) != null && !PersonalPlaces.Contains(health.gameObject);
    }

    /// <summary>
    /// Whether the health of a creature goes alike here and in the game of another member, who is in the room (see
    /// <see cref="GoesAlike"/>).
    /// </summary>
    private bool IsShared(HealthManager health) {
        return GoesAlike(health) && IsAnyMemberInRoom();
    }
}
