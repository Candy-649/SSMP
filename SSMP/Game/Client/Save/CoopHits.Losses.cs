using System;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the creatures that every game runs by itself lose of their health, which one game works out, and every other
/// takes as many off as that one tells, with no reckoning of its own (USER 12-01 "掉血不核对为什么掉的吗", "怎么还有只在一边
/// 扣血的漏网之鱼（，你这个结算后怎么定的"):
/// - At a blow of a player, of what they threw or set, or at a tick of what they left on the creature, their own game,
///   at once, and the blow tells the others how much it was (see CoopHitUpdate.Took).
/// - At anything else that hurts it, a rock, a coal, a cog, another creature, the scene host's game, which tells the
///   others (see CoopSave.OwnLosses). What hurts it so in a game that follows that one takes nothing there, but for
///   what kills outright, like spikes, of which it dies in the game that it comes to first, as that game tells.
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
        /// For a blow of another player, the word of it.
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
    /// What this game does, as the scene host's, as a creature that every game runs by itself loses health by no blow of
    /// a player's, and lives on (see CoopSave.TellOwnLoss).
    /// </summary>
    public static Action<HealthManager, int>? TellsLoss { get; set; }

    /// <summary>
    /// What came of what a creature loses now where it goes by another game, for its line in the log, or null.
    /// </summary>
    private static string? _lossNote;

    /// <summary>
    /// Registers the hooks on where the game takes health off a creature.
    /// </summary>
    private void RegisterLossHooks() {
        AddILHook(
            typeof(HealthManager).GetMethod("TakeDamage", InstanceFlags, null, [typeof(HitInstance)], null),
            TakeBlowsLoss
        );
        AddILHook(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.ApplyExtraDamage), InstanceFlags, null, [typeof(HitInstance)], null
            ),
            TakeLossWithNoBlow
        );
        AddILHook(
            typeof(HealthManager).GetMethod(
                nameof(HealthManager.ApplyExtraDamage), InstanceFlags, null, [typeof(int)], null
            ),
            TakeLossWithNoBlow
        );
    }

    /// <summary>
    /// IL hook on the game taking a blow on a creature, which has what it loses go through <see cref="TakeLoss"/> once
    /// it is worked out.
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
            c.EmitDelegate<Func<int, HealthManager, int>>(
                (lost, struck) => TakeLoss(struck, struck.sendDamageTo != null ? struck.sendDamageTo : struck, lost)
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

        switch (OwnCreatures.SceneRole?.Invoke()) {
            case false when !KillsOutright(health, amount):
                _lossNote = $"{amount} by no player's blow, which the scene host's game tells";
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
    /// Whether this game works out what a creature loses by the blow that is dealt to it now, rather than taking as
    /// much as another game tells (see <see cref="TakeLoss"/>): what is left over from rounding here is of the losses
    /// that it works out alone (see EnemyHealthCoop).
    /// </summary>
    internal bool WorksOutLoss(HealthManager struck) {
        return !IsShared(struck) || (_loss is { } loss && loss.Struck == struck
            ? loss.Told == null
            : OwnCreatures.SceneRole?.Invoke() != false);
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

    /// <summary>
    /// Whether what hurts a creature kills it whatever health it has.
    /// </summary>
    private static bool KillsOutright(HealthManager health, int amount) {
        return amount >= Mathf.Max(health.hp, health.initHp);
    }
}
