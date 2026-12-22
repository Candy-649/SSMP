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
/// takes goes the same way in every game, whenever the losses of the other games come, and so does what one full of
/// lifeblood heals, which goes as a loss the other way round. A member who comes into the room is told the health of
/// each creature there, and its number. What comes for one that has not started here yet, or for a summon that is not
/// made here yet, it takes as it has: it takes the health that it starts with, and the third act gives it as much
/// again, only then (review of 74d457b).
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
        /// The health that it was full at: what it had as it first lost some, since it was given its health anew last or
        /// had come to none, or was given then; null for none lost yet.
        /// </summary>
        public int? Full;

        /// <summary>
        /// The health that it was full at in the game that told of its health as the local player came into the room, for
        /// one that had lost some there, until it is given its health anew, or null (see <see cref="FullAsToldTo"/>).
        /// </summary>
        public int? FullAsTold;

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
        /// What it lost in other games, as they told, of health that this game has not heard of yet, or before it
        /// started here.
        /// </summary>
        public readonly List<(ushort Sets, int Amount)> Owed = [];

        /// <summary>
        /// The word of the health that it was given in the scene host's game last, for one that has not started here
        /// yet, or null (see <see cref="TakeSet"/>).
        /// </summary>
        public (ushort Sets, int To, string? Step, int? Full)? ToStart;
    }

    /// <summary>
    /// How the health of each creature goes here, of those that lost some or were given some anew.
    /// </summary>
    private static readonly Dictionary<HealthManager, Kept> Keeps = new();

    /// <summary>
    /// The creatures that have not started here yet for which something came.
    /// </summary>
    private static readonly HashSet<HealthManager> Starting = [];

    /// <summary>
    /// What summons that are not made here yet lost in other games, as they told, by their places.
    /// </summary>
    private static readonly Dictionary<string, List<(ushort Sets, int Amount)>> OwedToSummons = new();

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
        var kept = KeptOf(health);
        NoteFull(health, kept, amount);
        kept.Lost += amount;
    }

    /// <summary>
    /// Notes the health that a creature is full at, as it is about to lose some of it (see <see cref="Kept.Full"/>).
    /// </summary>
    private static void NoteFull(HealthManager health, Kept kept, int amount) {
        if (amount <= 0) {
            return;
        }

        if (kept.Full is not { } full || health.hp > full) {
            kept.Full = health.hp;
        }

        if (health.hp - amount <= 0) {
            kept.Full = null;
        }
    }

    /// <summary>
    /// The health that a creature is full at here, for a member who comes into the room (see <see cref="Kept.Full"/>).
    /// </summary>
    public static int FullOf(HealthManager health) {
        return Keeps.TryGetValue(health, out var kept) && kept.Full is { } full ? Mathf.Max(full, health.hp) : health.hp;
    }

    /// <summary>
    /// The health that a creature was full at in the game that told the local player of its health as they came into the
    /// room, or null for none told. Its bar is as full as that says (see Ui.EnemyHealthBars): from what it had as they
    /// came in, it was full with 790 of 1000 left (USER 12-22 "我朋友进酒馆再出酒馆怪血条又满血了呢").
    /// </summary>
    public static int? FullAsToldTo(HealthManager health) {
        return Keeps.TryGetValue(health, out var kept) ? kept.FullAsTold : null;
    }

    /// <summary>
    /// Takes in what a creature lost in another game, as it told, returning how much of it comes off here now: all of
    /// it, or none where the creature was given its health anew since, or where it has not started here yet, or this
    /// game has not heard yet that it was given its health anew before, after which it comes off.
    /// </summary>
    /// <param name="health">The health of the creature.</param>
    /// <param name="amount">How much it lost there.</param>
    /// <param name="sets">How many times it had been given its health anew, as that game knew.</param>
    public static int Take(HealthManager health, int amount, ushort sets) {
        var kept = KeptOf(health);
        if (sets == kept.Sets && health.hasStarted) {
            NoteFull(health, kept, amount);
            kept.Lost += amount;
            return amount;
        }

        if (amount != 0) {
            Logger.Info(
                $"[Own creatures] '{health.name}' lost {amount} in another game of the health that it was given the " +
                $"{sets}. time, and has that of the {kept.Sets}. here: " +
                (sets < kept.Sets ? "let go of"
                    : health.hasStarted ? "it comes off as the word of that comes"
                    : "it comes off once it has started here")
            );
            if (sets >= kept.Sets) {
                kept.Owed.Add((sets, amount));
                if (!health.hasStarted) {
                    Starting.Add(health);
                }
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
        kept.Full = null;
        kept.FullAsTold = null;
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

        kept.Full = told;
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
    /// <param name="full">The health that it is full at there, as the local player comes into the room.</param>
    public static void TakeSet(HealthManager health, ushort sets, int to, string? step, int? full) {
        var kept = KeptOf(health);

        // What came before the word of a member who comes in is in it
        if (step == null) {
            kept.Owed.RemoveAll(owed => owed.Sets <= sets);
        }

        if (health.hasStarted) {
            Give(health, kept, sets, to, step, full);
            return;
        }

        kept.ToStart = (sets, to, step, full);
        Starting.Add(health);
        Logger.Info(
            $"[Own creatures] '{health.name}' has {to} health in the scene host's game, time {sets}, which it has " +
            "here once it has started"
        );
    }

    /// <summary>
    /// Has a creature have the health that it was given in the scene host's game (see <see cref="TakeSet"/>).
    /// </summary>
    private static void Give(HealthManager health, Kept kept, ushort sets, int to, string? step, int? full) {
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
        kept.Full = full ?? to;
        kept.FullAsTold = full > to ? full : null;
        kept.Lost = 0;
        TakeOwed(health, kept);
        OwnThreads.TookHealth(health.gameObject);
    }

    /// <summary>
    /// Has the creatures that have started here meanwhile take what came for them before.
    /// </summary>
    public static void UpdateStarting() {
        if (Starting.Count > 0) {
            Starting.RemoveWhere(health => health == null || health.hasStarted && TakeAsStarted(health));
        }
    }

    /// <summary>
    /// Has a creature that has started here take what came for it before.
    /// </summary>
    private static bool TakeAsStarted(HealthManager health) {
        var kept = KeptOf(health);
        if (kept.ToStart is { } told) {
            kept.ToStart = null;
            Give(health, kept, told.Sets, told.To, told.Step, told.Full);
        } else {
            TakeOwed(health, kept);
        }

        return true;
    }

    /// <summary>
    /// Keeps what a summon that is not made here yet lost in another game, as it told, until it is (see
    /// <see cref="TakeOwedToSummon"/>).
    /// </summary>
    public static void OweToSummon(string place, int amount, ushort sets) {
        if (!OwedToSummons.TryGetValue(place, out var owed)) {
            owed = [];
            OwedToSummons[place] = owed;
        }

        Logger.Info($"[Own creatures] '{place}' lost {amount} in another game, which comes off once it is made here");
        owed.Add((sets, amount));
    }

    /// <summary>
    /// Has a summon that is made here now take what it lost in other games before (see <see cref="OweToSummon"/>).
    /// </summary>
    public static void TakeOwedToSummon(HealthManager health, string place) {
        if (OwedToSummons.Remove(place, out var owed)) {
            foreach (var (sets, amount) in owed) {
                TakeOff(health, amount, sets);
            }
        }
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
    /// Forgets the creatures, as the room is left.
    /// </summary>
    public static void Clear() {
        Keeps.Clear();
        Starting.Clear();
        OwedToSummons.Clear();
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
    /// Takes off a creature that was given its health anew, or has started here, what it lost of it in other games, as
    /// they told before.
    /// </summary>
    private static void TakeOwed(HealthManager health, Kept kept) {
        foreach (var (sets, amount) in kept.Owed) {
            if (sets == kept.Sets) {
                NoteFull(health, kept, amount);
                kept.Lost += amount;
                health.hp = Mathf.Max(health.hp - amount, LeastHealth);
            }
        }

        kept.Owed.RemoveAll(owed => owed.Sets <= kept.Sets);
    }
}
