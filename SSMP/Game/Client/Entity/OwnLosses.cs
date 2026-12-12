using System.Collections.Generic;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The health of the creatures that every game runs by itself, which each game keeps by itself and which goes the same
/// way in all of them: what a creature loses is worked out in one game, which takes it off at once and tells the others
/// how much it was, and each of them takes off as much (see CoopHits.Losses).
///
/// Each game's creature is given its health anew by itself, as its state machines go on to the next part of its fight
/// or bring it back from a death. The scene host's game numbers these and tells the others of each, and every loss goes
/// with the number that the game which worked it out had heard of then: one from before the health that the creature
/// was given last there is let go of in every game, and one that comes before the word of the health that it is of
/// waits for it (USER 12-01 "让游戏自己改，转阶段也核对，转阶段前收到的就丢掉"). Health that a step of a state machine adds or
/// takes goes the same way in every game, whenever the losses of the other games come. A member who comes into the room
/// is told the health of each creature there, and its number.
/// </summary>
internal static class OwnLosses {
    /// <summary>
    /// The least health that the game leaves a creature (HealthManager.TakeDamage).
    /// </summary>
    private const int LeastHealth = -1000;

    /// <summary>
    /// How the health of a creature goes here.
    /// </summary>
    private sealed class Kept {
        /// <summary>
        /// How many times it was given its health anew in the scene host's game, as this game knows.
        /// </summary>
        public ushort Sets;

        /// <summary>
        /// The health that it was given there last, or that it had there as the local player came into the room, as that
        /// game told; null for no word of it.
        /// </summary>
        public int? Told;

        /// <summary>
        /// What it lost since it was given its health there last.
        /// </summary>
        public int Lost;

        /// <summary>
        /// In a game that follows the scene host's, the step that gave it its health anew here last, whose word has not
        /// come yet, with how much it gave and what it had lost before; null for none.
        /// </summary>
        public (string Step, int To, int LostBefore)? Early;

        /// <summary>
        /// In a game that follows the scene host's, the step that gave it its health anew there last, as that game told,
        /// which it has not taken here yet, or null.
        /// </summary>
        public string? Late;

        /// <summary>
        /// What it lost in other games, as they told, of health that this game has not heard of yet.
        /// </summary>
        public readonly List<(ushort Sets, int Amount)> Owed = [];

        /// <summary>
        /// How many times it healed by itself in the scene host's game, as that told, and not yet here.
        /// </summary>
        public int Heals;
    }

    /// <summary>
    /// How the health of each creature goes here, of those that lost some or were given some anew.
    /// </summary>
    private static readonly Dictionary<HealthManager, Kept> Keeps = new();

    /// <summary>
    /// How many times a creature was given its health anew in the scene host's game, as this game knows.
    /// </summary>
    public static ushort SetsOf(HealthManager health) {
        return Keeps.TryGetValue(health, out var kept) ? kept.Sets : (ushort) 0;
    }

    /// <summary>
    /// Notes what a creature loses that this game works out.
    /// </summary>
    public static void Lose(HealthManager health, int amount) {
        KeptOf(health).Lost += amount;
    }

    /// <summary>
    /// Takes in what a creature lost in another game, as it told, returning how much of it comes off here now: all of
    /// it, or none where the creature was given its health anew since, or where this game has not heard yet that it was
    /// before, after which it comes off.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="amount">How much it lost there.</param>
    /// <param name="sets">How many times it had been given its health anew, as that game knew.</param>
    public static int Take(HealthManager health, int amount, ushort sets) {
        var kept = KeptOf(health);
        if (sets == kept.Sets) {
            kept.Lost += amount;
            return amount;
        }

        if (amount != 0) {
            Logger.Info(
                $"[Own creatures] '{health.name}' lost {amount} in another game of the health that it was given the " +
                $"{sets}. time, and has that of the {kept.Sets}. here: " +
                (sets > kept.Sets ? "it comes off as the word of that comes" : "let go of")
            );
            if (sets > kept.Sets) {
                kept.Owed.Add((sets, amount));
            }
        }

        return 0;
    }

    /// <summary>
    /// Takes off a creature what it lost in another game, as it told, with no blow here (see <see cref="Take"/>).
    /// </summary>
    public static void TakeOff(HealthManager health, int amount, ushort sets) {
        health.hp = Mathf.Max(health.hp - Take(health, amount, sets), LeastHealth);
    }

    /// <summary>
    /// Notes that the game gave a creature its health anew here. Where the word of that came before, it has what that
    /// told, but for what it lost since. In the scene host's game, how much it was given, which the others are to be
    /// told; null for nothing to tell.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="step">The step of a state machine that gave it to it.</param>
    /// <param name="leads">Whether this game is the scene host's.</param>
    public static int? SetAnew(HealthManager health, string step, bool leads) {
        var kept = KeptOf(health);
        if (leads) {
            var given = health.hp;
            kept.Sets++;
            kept.Lost = 0;
            TakeOwed(health, kept);
            return given;
        }

        if (kept.Late != step || kept.Told is not { } told) {
            kept.Early = (step, health.hp, kept.Lost);
            return null;
        }

        kept.Late = null;
        if (health.hp != told) {
            Logger.Info(
                $"[Own creatures] '{health.name}' was given {health.hp} health anew in '{step}' here, and {told} in " +
                "the scene host's game, which it has"
            );
        }

        health.hp = Mathf.Max(told - kept.Lost, LeastHealth);
        return null;
    }

    /// <summary>
    /// Takes in that a creature was given its health anew in the scene host's game, as it told: it has that health here
    /// from now on, with what the steps of its state machines added since, if this game's own step gave it already.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="sets">How many times it had been given its health anew there then.</param>
    /// <param name="to">The health that it was given there.</param>
    /// <param name="step">The step of a state machine that gave it to it, or null for the health that it has there as
    /// the local player comes into the room.</param>
    public static void TakeSet(HealthManager health, ushort sets, int to, string? step) {
        var kept = KeptOf(health);
        var had = health.hp;
        var given = kept.Early is { } early && early.Step == step ? early : ((string, int To, int LostBefore)?) null;
        health.hp = given is { } here ? had + to - here.To + kept.Lost - here.LostBefore : to;
        Logger.Info(
            $"[Own creatures] '{health.name}' has {to} health in the scene host's game, " +
            (step == null ? "" : $"given anew in '{step}', ") + $"time {sets}, " +
            (given is { } before ? $"and was given {before.To} here before" : "and not yet here") +
            $": it has {health.hp} here from now on, rather than {had}"
        );
        kept.Early = null;
        kept.Late = given == null ? step : null;
        kept.Sets = sets;
        kept.Told = to;
        kept.Lost = 0;
        TakeOwed(health, kept);
    }

    /// <summary>
    /// Has a creature have the health that it has in the scene host's game, as the local player came into the room,
    /// where the states that it went through to get to where it is there may have given it other: that which that game
    /// told (see <see cref="TakeSet"/>), but for what it lost since.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="there">The health that it had there as its state was told.</param>
    public static void PutBack(HealthManager health, int there) {
        if (!Keeps.TryGetValue(health, out var kept) || kept.Told is not { } told) {
            health.hp = there;
            return;
        }

        kept.Early = null;
        health.hp = Mathf.Max(told - kept.Lost, LeastHealth);
    }

    /// <summary>
    /// Takes in that a creature healed by itself in the scene host's game, as it told, which it does here too (see
    /// <see cref="TakeHeal"/>).
    /// </summary>
    public static void OweHeal(HealthManager health) {
        KeptOf(health).Heals++;
    }

    /// <summary>
    /// Has a creature heal as it did in the scene host's game, if it has not yet. One that has all its health here, as
    /// what it lost there is still on its way, heals once it has come.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="heal">Has the game heal it.</param>
    public static void TakeHeal(HealthManager health, System.Action heal) {
        if (!Keeps.TryGetValue(health, out var kept) || kept.Heals == 0) {
            return;
        }

        var had = health.hp;
        heal();
        if (health.hp > had) {
            kept.Heals--;
        }
    }

    /// <summary>
    /// Forgets the creatures, as the room is left.
    /// </summary>
    public static void Clear() {
        Keeps.Clear();
    }

    /// <summary>
    /// How the health of a creature goes here, from now on if it was not noted yet.
    /// </summary>
    private static Kept KeptOf(HealthManager health) {
        if (!Keeps.TryGetValue(health, out var kept)) {
            kept = Keeps[health] = new Kept();
        }

        return kept;
    }

    /// <summary>
    /// Takes off a creature that was given its health anew what it lost of it in other games, as they told before.
    /// </summary>
    private static void TakeOwed(HealthManager health, Kept kept) {
        foreach (var (sets, amount) in kept.Owed) {
            if (sets == kept.Sets) {
                kept.Lost += amount;
                health.hp = Mathf.Max(health.hp - amount, LeastHealth);
            }
        }

        kept.Owed.RemoveAll(owed => owed.Sets <= kept.Sets);
    }
}
