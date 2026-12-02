using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// Things with no health that watch for players with ranges of their own and send creatures out of a pool at the place
/// of the one they find: the spawner that sends creatures up out of the maggot water beside a player. In a game with
/// one player it sends them at that player as often as its FSM goes round. The game that ran it sent them at its own
/// player alone, wherever the others stood, and one who stood alone elsewhere hardly saw any (USER 11-05 "那个会从蛆水里面
/// 跳出来咬人的虫，我这边好像比我朋友那边少很多").
///
/// Every game runs it by itself and sends at its own player, as often as at one alone, however many players there are
/// (USER 11-05 "最好是主机那边的放虫点所有人都咬，只在人的范围重合的时候掷骰子咬人", "因为你的方案总是不考虑人多的情况", "我们可以按照频
/// 率出虫而不是按照数量出虫"; USER 11-30 "就本机自己判断位置也不会有很大的失误，房主就给校准"). What it sends are creatures that
/// every game runs by itself: one leaps at once in the game that sends it, and that it was told to, where it comes out
/// and how it leaps go to the others, as whatever something outside such a creature tells it does (see
/// CoopSave.OwnTells), so that the same creature leaps there in every game. Whom one bites is whom it touches (USER
/// 11-30 "这个虫子实际上咬到谁就算谁在观感上更好一点").
///
/// At players whose places are so near that the stretches where it sends at each of them overlap, up to its reach on
/// either side of a player, each of their games sends the same creatures by itself, as often as at one alone: they go
/// by rounds of the time of the room, each at one of these players, and what each game rolls for a round, whose it is,
/// which creature of the pool goes and how it leaps, it rolls as the others do (USER 11-30 "出虫范围重合为什么不能两边投
/// 出来一样的骰子", "那为啥还要照着另一边出"; see <see cref="StartRound"/>). Each sends at the player where it has them,
/// which is as late as everything else of that player there ("就算你从房主那边过来是半个ping前的人物和虫子，直接用房主那边过来的
/// 人物位置也是半个ping", "而且就算有误差错的也只是某几只虫"). Before, the game of the first of them sent at all of them.
///
/// The creatures at each player come out of a share of the pool of that player's (see <see cref="PicksForSender"/>),
/// which holds as many for each of four players as the room gives it for one ("假设一片蛆水的虫免费不限量", see
/// <see cref="GrowSenderPools"/>).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The number of players for each of whom the pool of a thing that sends creatures holds as many as the room gives it
    /// for one.
    /// </summary>
    private const int SenderPoolPlayers = 4;

    /// <summary>
    /// How many players come before a player in the order that every game has the players in; set by the CoopSave.
    /// </summary>
    public static Func<GameObject, int>? OrderOfPlayer { get; set; }

    /// <summary>
    /// The time of the room in seconds, the same in every game in it but for how near a game's guess of it is; set by
    /// the CoopSave.
    /// </summary>
    public static Func<float>? RoomTime { get; set; }

    /// <summary>
    /// Whether things that send creatures are in the room, as far as they were asked about.
    /// </summary>
    public static bool SendsCreatures => Senders.Values.Any(sender => sender != null);

    /// <summary>
    /// How much longer, in seconds, a round of what a thing sends at players near each other is than the thing takes
    /// for it: it ends each of its waits at the first frame past it, and is through with a round a moment later in each
    /// game, which all start the next one together.
    /// </summary>
    private const float SenderRoundSlack = 0.1f;

    /// <summary>
    /// A thing that sends creatures out of a pool at the players in its ranges.
    /// </summary>
    private sealed class Sender(GameObject thing, SenderPool pool, float reach, FsmState[] takes, float roundTime) {
        /// <summary>
        /// The thing.
        /// </summary>
        public readonly GameObject Thing = thing;

        /// <summary>
        /// The pool.
        /// </summary>
        public readonly SenderPool Pool = pool;

        /// <summary>
        /// How far from a player it sends a creature at the most: the largest that it adds to the place of the player.
        /// </summary>
        public readonly float Reach = reach;

        /// <summary>
        /// The states of its FSM that take a creature out of the pool, one after another in a round, the one that a
        /// round starts with first.
        /// </summary>
        public readonly FsmState[] Takes = takes;

        /// <summary>
        /// How long a round of what it sends lasts, in seconds.
        /// </summary>
        public readonly float RoundTime = roundTime;

        /// <summary>
        /// The range it last asked as it watched for players, between the rounds, or null.
        /// </summary>
        public AlertRange? Watch;

        /// <summary>
        /// The number of the round that it sends, or sent last, in this game, by the time of the room.
        /// </summary>
        public int Round = -1;

        /// <summary>
        /// The player whom it sends at in that round, or null before the first.
        /// </summary>
        public GameObject? SendsAt;

        /// <summary>
        /// Whether that round is of players near each other, whose games all send it.
        /// </summary>
        public bool Shared;

        /// <summary>
        /// The creature that it took out of the pool last, to send it, or null if it took none.
        /// </summary>
        public GameObject? Taken;
    }

    /// <summary>
    /// A pool that things of the room send creatures out of.
    /// </summary>
    private sealed class SenderPool(Transform pool) {
        /// <summary>
        /// The object that the creatures lie under until they are sent, and again once they are through.
        /// </summary>
        public readonly Transform Pool = pool;

        /// <summary>
        /// The creatures that it held as the room loaded, in the order of their places there, the same in every game,
        /// found as this game first sends one.
        /// </summary>
        public GameObject[]? Creatures;
    }

    /// <summary>
    /// The things of the room by instance ID, as far as they were asked about, with null for one that sends nothing.
    /// </summary>
    private static readonly Dictionary<int, Sender?> Senders = new();

    /// <summary>
    /// The pools of the things that send creatures, by the object that the creatures lie under.
    /// </summary>
    private static readonly Dictionary<Transform, SenderPool> SenderPools = new();

    /// <summary>
    /// The players standing in the room as a thing is asked about, kept so that asking a range about one of them does not
    /// refill the list being gone through (see PlayerTargetRegistry.GetTrackedPlayers).
    /// </summary>
    private static readonly List<GameObject> StandingPlayers = [];

    /// <summary>
    /// The players inside the range of a thing as it is asked about.
    /// </summary>
    private static readonly List<GameObject> PlayersInRange = [];

    /// <summary>
    /// The players near each other, the local player among them, as a thing is asked about.
    /// </summary>
    private static readonly List<GameObject> Sharers = [];

    /// <summary>
    /// Whether each state of the FSM of a thing aims at a player, as it was first asked (see AimsAtAPlayerNow), so that
    /// what a thing asks every frame names no types.
    /// </summary>
    private static readonly Dictionary<FsmState, bool> AimingStates = new();

    /// <summary>
    /// An object as a thing that sends creatures, or null for any other (see <see cref="FindSender"/>).
    /// </summary>
    /// <param name="thing">The object.</param>
    private static Sender? SenderOf(GameObject thing) {
        var id = thing.GetInstanceID();
        if (!Senders.TryGetValue(id, out var sender)) {
            Senders[id] = sender = FindSender(thing);
            if (sender != null) {
                Logger.Info(
                    $"[Senders] '{thing.name}' sends creatures of '{sender.Pool.Pool.name}' at the players in its " +
                    $"ranges, up to {sender.Reach} from the player, {sender.Takes.Length} a round, each game at its " +
                    $"own player; at players less than {2 * sender.Reach} apart in rounds of {sender.RoundTime:F2}s, " +
                    "which their games all send alike"
                );
            }
        }

        return sender;
    }

    /// <summary>
    /// Whether an object is a thing that sends creatures at the player of each game.
    /// </summary>
    /// <param name="thing">The object.</param>
    public static bool SendsAtPlayers(GameObject thing) => SenderOf(thing) != null;

    /// <summary>
    /// Finds whether an object is a thing that sends creatures: with no health, watching for players with ranges of its
    /// own, with an FSM that takes creatures that every game runs by itself out of a pool at random and reckons from
    /// where it reads a player to be. A nest that drops the worms that hang under it, like those of the bone worms, reads
    /// no place of a player.
    /// </summary>
    /// <param name="thing">The object.</param>
    private static Sender? FindSender(GameObject thing) {
        if (thing.transform.parent is not { } parent || thing.GetComponentInParent<HealthManager>(true) != null) {
            return null;
        }

        foreach (var fsm in thing.GetComponents<PlayMakerFSM>()) {
            if (PoolOf(fsm) is not { } name || parent.Find(name) is not { childCount: > 0 } under ||
                !EntityRegistry.TryGetEntry(under.GetChild(0).gameObject, out var entry) || entry.EachGameAlone ||
                !HasAwarenessRanges(thing) || ReachOf(fsm) is not (> 0f and var reach)) {
                continue;
            }

            if (!SenderPools.TryGetValue(under, out var pool)) {
                SenderPools[under] = pool = new SenderPool(under);
            }

            var (takes, roundTime) = RoundOf(fsm);
            return new Sender(thing, pool, reach, takes, roundTime);
        }

        return null;
    }

    /// <summary>
    /// The name of the pool that an FSM takes creatures out of at random: the variable it takes them from, after which
    /// it finds the pool among the children of its parent (FindNamedChild); null for an FSM that takes none so.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    private static string? PoolOf(PlayMakerFSM fsm) {
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is GetRandomChild {
                        gameObject: { OwnerOption: OwnerDefaultOption.SpecifyGameObject, GameObject.UseVariable: true }
                    } takes) {
                    return takes.gameObject.GameObject.Name;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// How far from a player an FSM sends a creature at the most: the largest that it adds at random to where it reads a
    /// player to be, or 0 for one that does not.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    private static float ReachOf(PlayMakerFSM fsm) {
        var places = new HashSet<string>();
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is GetPosition2D { x.UseVariable: true } reads && LooksAtAPlayerByMake(reads)) {
                    places.Add(reads.x.Name);
                }
            }
        }

        var reach = 0f;
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is FloatAddRandom add && places.Contains(add.floatVariable.Name)) {
                    reach = Mathf.Max(reach, Mathf.Abs(add.addMin.Value), Mathf.Abs(add.addMax.Value));
                }
            }
        }

        return reach;
    }

    /// <summary>
    /// The states of an FSM that take a creature out of a pool at random, as it goes through them one after another in
    /// a round, as each state is finished, and how long a round of what it sends lasts: what it waits in all the states
    /// that it goes through, and a moment more (see <see cref="SenderRoundSlack"/>).
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    private static (FsmState[] Takes, float Time) RoundOf(PlayMakerFSM fsm) {
        var round = new List<FsmState>();
        var state = Array.Find(fsm.FsmStates, Takes);
        while (state != null && !round.Contains(state)) {
            round.Add(state);
            state = fsm.Fsm.GetState(Array.Find(state.Transitions, way => way.EventName == "FINISHED")?.ToState);
        }

        return (
            round.Where(Takes).ToArray(),
            round.SelectMany(each => each.Actions).OfType<Wait>().Sum(wait => wait.time.Value) + SenderRoundSlack
        );

        static bool Takes(FsmState each) => each.Actions.Any(action => action is GetRandomChild);
    }

    /// <summary>
    /// Answers whether the player that a thing that sends creatures asks about is inside one of its ranges. In a state
    /// of its FSM that aims at a player, as it sends a creature, it asks about the player whom it sends at, and the
    /// range answers yes only while the creature lies there that it took to send: another game may have sent it since.
    /// In a room whose creatures this game runs alone, where it takes them as the game has it, it asks about the local
    /// player. Otherwise it watches for players, between the rounds: the range answers yes where the local player is
    /// inside it, alone, or near others in a round that this game has not sent yet, once it is known which game the
    /// scene host's is, which tells the others of what is sent.
    /// </summary>
    /// <param name="sender">The thing.</param>
    /// <param name="range">The range.</param>
    /// <param name="local">The local player.</param>
    private static bool AnswerForSender(Sender sender, AlertRange range, GameObject local) {
        if (FsmExecutionStack.ExecutingState is { } state && Aims(state)) {
            var target = sender.Round < 0 ? local : sender.SendsAt;
            return PlayerTargetRegistry.CanRetargetTo(target) &&
                   (sender.SendsAt == null || LiesIn(sender.Pool, sender.Taken)) &&
                   IsValidTargetForAlertRange(range, target);
        }

        if (OwnCreatures.SceneRole?.Invoke() == null) {
            return false;
        }

        sender.Watch = range;
        FindSharers(sender, local);
        return Sharers.Count == 1 || Sharers.Count > 1 && sender.Round != RoundNow(sender);
    }

    /// <summary>
    /// The number of the round of what a thing sends that it is now, by the time of the room.
    /// </summary>
    /// <param name="sender">The thing.</param>
    private static int RoundNow(Sender sender) {
        return Mathf.FloorToInt((RoomTime?.Invoke() ?? 0f) / sender.RoundTime);
    }

    /// <summary>
    /// Starts a round of what a thing sends in this game: at the local player, or at one of the players near each
    /// other, each having equal chances. Whose it is of these, and what the thing rolls in the round, it rolls under
    /// names of the thing in this visit of the room, of the number of the round and of the player whose it is, so that
    /// the games of all of them send the same round with no word about it.
    /// </summary>
    /// <param name="sender">The thing.</param>
    /// <param name="local">The local player.</param>
    private static void StartRound(Sender sender, GameObject local) {
        FindSharers(sender, local);
        var among = Sharers.OrderBy(OrderOf).ToList();
        var name = OwnCreatures.RoomRollName(sender.Thing) + " ";
        sender.Round = RoundNow(sender);
        sender.Shared = among.Count > 1;
        var player = sender.Shared
            ? among[SharedDice.RollAs(name + Text(sender.Round), 0, () => Random.Range(0, among.Count))]
            : local;
        var id = sender.Thing.GetInstanceID();
        if (!TrySetApprovedTarget(id, player)) {
            sender.SendsAt = null;
            EnemyApprovedTargets.Remove(id);
            return;
        }

        sender.SendsAt = player;
        SharedDice.RollByName(sender.Thing, name + Text(sender.Round) + " " + Text(OrderOf(player)));
        Logger.Info(
            $"[Senders] '{sender.Thing.name}' sends round {sender.Round} at {DescribePlayer(player)}" +
            (sender.Shared ? $", rolled among the {among.Count} players near each other, as in their games" : "")
        );

        static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// How many players come before a player in the order that every game has the players in.
    /// </summary>
    private static int OrderOf(GameObject player) => OrderOfPlayer?.Invoke(player) ?? 0;

    /// <summary>
    /// Whether a state of the FSM of a thing aims at a player (see <see cref="AimingStates"/>).
    /// </summary>
    /// <param name="state">The state.</param>
    private static bool Aims(FsmState state) {
        if (!AimingStates.TryGetValue(state, out var aims)) {
            AimingStates[state] = aims = AimsAtAPlayerNow(state);
        }

        return aims;
    }

    /// <summary>
    /// Fills <see cref="Sharers"/> with the players near each other: the standing players inside the range that a thing
    /// watches for players with, less than twice its reach apart, one from the next, starting from the local player.
    /// Empty while the local player is not inside it.
    /// </summary>
    /// <param name="sender">The thing.</param>
    /// <param name="local">The local player.</param>
    private static void FindSharers(Sender sender, GameObject local) {
        Sharers.Clear();
        if (sender.Watch is not { } range) {
            return;
        }

        PlayersInRange.Clear();
        StandingPlayers.Clear();
        StandingPlayers.AddRange(PlayerTargetRegistry.GetTrackedPlayers());
        foreach (var standing in StandingPlayers) {
            if (IsValidTargetForAlertRange(range, standing)) {
                PlayersInRange.Add(standing);
            }
        }

        if (!PlayersInRange.Contains(local)) {
            return;
        }

        Sharers.Add(local);
        for (var i = 0; i < Sharers.Count; i++) {
            var x = Sharers[i].transform.position.x;
            foreach (var other in PlayersInRange) {
                if (!Sharers.Contains(other) && Mathf.Abs(other.transform.position.x - x) < 2 * sender.Reach) {
                    Sharers.Add(other);
                }
            }
        }
    }

    /// <summary>
    /// Picks the creature that a thing sends next, for its action that takes one out of its pool at random: one after
    /// another, round after round, of the share of the player whom it sends at, so that none comes up again right after
    /// it went back, which another game is a moment behind with. In a round of players near each other, whose games all
    /// send it, it takes none where that one does not lie there, as another game sent it a moment before, or as it is
    /// still out. At the local player alone, it takes the next of their share that lies there, or any other while their
    /// share is all out.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>Whether it did: for any other action, a room whose creatures this game runs alone, and a thing whose
    /// ranges were not asked here yet, as the link was lost or made in the middle of a round, which came to its other
    /// creatures with no player that it sends at (review of 6a3ac11), the action picks as the game has it.</returns>
    internal static bool PicksForSender(GetRandomChild action) {
        if (OwnCreatures.Count == 0 || action.Fsm.GameObject is not { } thing || thing == null ||
            SenderOf(thing) is not { Watch: not null } sender || LocalPlayerObject() is not { } local) {
            return false;
        }

        var take = Array.IndexOf(sender.Takes, action.State);
        if (take == 0) {
            StartRound(sender, local);
        }

        var target = sender.Round < 0 ? local : sender.SendsAt;
        if (!PlayerTargetRegistry.CanRetargetTo(target)) {
            sender.Taken = null;
            action.storeResult.Value = null;
            return true;
        }

        if (take < 0 || sender.Round < 0) {
            return false;
        }

        var pool = sender.Pool;
        var creatures = pool.Creatures ??= CreaturesOf(pool.Pool);
        var each = creatures.Length / SenderPoolPlayers;
        var share = OrderOf(target!) % SenderPoolPlayers * each;
        var number = sender.Round * sender.Takes.Length + take;
        var picked = creatures[share + number % each];
        if (!sender.Shared) {
            picked = Enumerable.Range(number, each).Select(i => creatures[share + i % each]).Concat(creatures)
                .FirstOrDefault(creature => LiesIn(pool, creature));
        }

        sender.Taken = LiesIn(pool, picked) ? picked : null;
        action.storeResult.Value = sender.Taken;
        Logger.Info(
            $"[Senders] '{thing.name}' takes " +
            (sender.Taken != null ? $"'{sender.Taken.name}'" : "none") + $" out of its pool in round {sender.Round}" +
            (sender.Taken == null && picked != null ? $", as '{picked.name}' is out" : "")
        );
        return true;
    }

    /// <summary>
    /// Whether a creature lies in a pool.
    /// </summary>
    /// <param name="pool">The pool.</param>
    /// <param name="creature">The creature, or null.</param>
    private static bool LiesIn(SenderPool pool, GameObject? creature) {
        return creature != null && creature.transform.parent == pool.Pool;
    }

    /// <summary>
    /// The creatures that a pool held as the room loaded, in the order of their places there (see
    /// <see cref="SenderPool.Creatures"/>).
    /// </summary>
    /// <param name="pool">The pool.</param>
    private static GameObject[] CreaturesOf(Transform pool) {
        var under = ScenePath.Get(pool) + "/";
        return OwnCreatures.All
            .Where(each => each.Value.Place.StartsWith(under, StringComparison.Ordinal))
            .OrderBy(each => each.Value.Place, StringComparer.Ordinal)
            .Select(each => each.Key)
            .ToArray();
    }

    /// <summary>
    /// Forgets the things that send creatures with the room, or as the hooks go with a lost link.
    /// </summary>
    private static void ClearSenders() {
        Senders.Clear();
        SenderPools.Clear();
        AimingStates.Clear();
    }

    /// <summary>
    /// Fills the pool of each thing that sends creatures in a room that starts, so that it holds as many for each of
    /// <see cref="SenderPoolPlayers"/> players as the room gives it for one: copies of its first creature, named after it
    /// with a number: each player's creatures come out of a share of their own. Done in every game alike as the room
    /// starts, before its creatures are taken as those that every game runs by itself, so that each game has the same
    /// creatures under the same names.
    /// </summary>
    /// <param name="scene">The room.</param>
    internal static void GrowSenderPools(Scene scene) {
        var grown = new HashSet<SenderPool>();
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            if (fsm.gameObject.scene != scene || SenderOf(fsm.gameObject) is not { } sender ||
                !grown.Add(sender.Pool)) {
                continue;
            }

            var pool = sender.Pool.Pool;
            var first = pool.GetChild(0).gameObject;
            var each = pool.childCount;
            for (var number = 1; number <= each * (SenderPoolPlayers - 1); number++) {
                Object.Instantiate(first, pool).name = $"{first.name} (Coop {number})";
            }

            Logger.Info(
                $"[Senders] The pool '{pool.name}' of '{fsm.name}' holds {pool.childCount} creatures now, {each} for " +
                $"each of {SenderPoolPlayers} players"
            );
        }
    }
}
