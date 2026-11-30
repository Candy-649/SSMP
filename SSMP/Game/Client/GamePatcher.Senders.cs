using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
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
/// CoopSave.OwnTells), so that the same creature leaps there in every game. Players whose places are so near that the
/// stretches where it sends at each of them overlap, up to its reach on either side of a player, are sent at by one
/// game, that of the first of them in the order that every game has the players in (see <see cref="OrderOfPlayer"/>),
/// which rolls for each creature at whom of them it goes. Each game takes its creatures out of a share of the pool of
/// its own (see <see cref="PicksForSender"/>), which holds as many for each of four players as the room gives it for
/// one ("假设一片蛆水的虫免费不限量", see <see cref="GrowSenderPools"/>).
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
    /// A thing that sends creatures out of a pool at the players in its ranges.
    /// </summary>
    private sealed class Sender(GameObject thing, SenderPool pool, float reach) {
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
        /// The range it last asked as it watched for players, between the creatures it sends, or null.
        /// </summary>
        public AlertRange? Watch;

        /// <summary>
        /// The frame in which it last chose whom a creature goes at, and whom.
        /// </summary>
        public int SendFrame = -1;

        public GameObject? SendsAt;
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

        /// <summary>
        /// The number in this game's share of them of the one that this game sent last.
        /// </summary>
        public int Last = -1;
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
    /// The players whom one game sends at, as it is asked about, the local player first.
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
                    $"ranges, up to {sender.Reach} from the player, each game at its own player; at players less " +
                    $"than {2 * sender.Reach} apart the game of the first of them sends, which rolls for each creature"
                );
            }
        }

        return sender;
    }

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
                !EntityRegistry.TryGetEntry(under.GetChild(0).gameObject, out var entry) || !entry.OwnInEachGame ||
                !HasAwarenessRanges(thing) || ReachOf(fsm) is not (> 0f and var reach)) {
                continue;
            }

            if (!SenderPools.TryGetValue(under, out var pool)) {
                SenderPools[under] = pool = new SenderPool(under);
            }

            return new Sender(thing, pool, reach);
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
    /// Answers whether the player that a thing that sends creatures asks about is inside one of its ranges. In a state
    /// of its FSM that aims at a player, it asks about the player whom the creature it sends now goes at (see
    /// <see cref="SendsAt"/>). Otherwise it watches for players: the range answers yes where this game sends at the local
    /// player inside it, as the game of the first of those whom one game sends at, once it is known which game the scene
    /// host's is, which tells the others of what is sent.
    /// </summary>
    /// <param name="sender">The thing.</param>
    /// <param name="range">The range.</param>
    /// <param name="local">The local player.</param>
    private static bool AnswerForSender(Sender sender, AlertRange range, GameObject local) {
        if (FsmExecutionStack.ExecutingState is { } state && Aims(state)) {
            return IsValidTargetForAlertRange(range, SendsAt(sender, local));
        }

        if (OwnCreatures.SceneRole?.Invoke() == null) {
            return false;
        }

        sender.Watch = range;
        FindSharers(sender, local);
        return Sharers.Count == 1 || Sharers.Count > 1 && Sharers.OrderBy(OrderOf).First() == local;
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
    /// Whom the creature that a thing sends now goes at, chosen once in each frame in which the thing aims: the local
    /// player, or, while this game sends at others too, one of them rolled for, each having equal chances. The FSM's aims
    /// at a player read the place of the one chosen.
    /// </summary>
    /// <param name="sender">The thing.</param>
    /// <param name="local">The local player.</param>
    private static GameObject SendsAt(Sender sender, GameObject local) {
        if (sender.SendFrame == Time.frameCount && sender.SendsAt != null) {
            return sender.SendsAt;
        }

        sender.SendFrame = Time.frameCount;
        FindSharers(sender, local);
        var target = Sharers.Count == 0 ? local : Sharers[Random.Range(0, Sharers.Count)];
        sender.SendsAt = target;
        EnemyApprovedTargets[sender.Thing.GetInstanceID()] = target;
        Logger.Info(
            $"[Senders] '{sender.Thing.name}' aims what it sends now at {DescribePlayer(target)}" +
            (Sharers.Count > 1 ? $", rolled among the {Sharers.Count} players whom this game sends at" : "")
        );
        return target;
    }

    /// <summary>
    /// Fills <see cref="Sharers"/> with the players whom one game sends at, the local player among them: the standing
    /// players inside the range that a thing watches for players with, less than twice its reach apart, one from the
    /// next, starting from the local player. Empty while the local player is not inside it.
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
    /// another of those of this game's share that lie there, or any other that lies there while its share is all out.
    /// No two games send one creature at once so, and none comes up again right after it went back, which another game
    /// is a moment behind with.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>Whether it did: for any other action, and a room whose creatures this game runs alone, the action picks
    /// as the game has it.</returns>
    internal static bool PicksForSender(GetRandomChild action) {
        if (OwnCreatures.Count == 0 || action.Fsm.GameObject is not { } thing || thing == null ||
            SenderOf(thing) is not { } sender || LocalPlayerObject() is not { } local) {
            return false;
        }

        var pool = sender.Pool;
        var creatures = pool.Creatures ??= CreaturesOf(pool.Pool);
        var each = creatures.Length / SenderPoolPlayers;
        var share = OrderOf(local) % SenderPoolPlayers;
        GameObject? picked = null;
        for (var i = 1; i <= each && picked == null; i++) {
            var number = (pool.Last + i) % each;
            if (LiesThere(creatures[share * each + number])) {
                picked = creatures[share * each + number];
                pool.Last = number;
            }
        }

        picked ??= Array.Find(creatures, LiesThere);
        if (picked == null) {
            return false;
        }

        Logger.Info($"[Senders] '{thing.name}' takes '{picked.name}' out of the share {share + 1} of its pool");
        action.storeResult.Value = picked;
        return true;

        bool LiesThere(GameObject creature) => creature != null && creature.transform.parent == pool.Pool;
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
    /// with a number. Every game sends creatures of its own share of them, and a pool that ran out had the thing take
    /// the creature it took last, which it sent again from wherever it was. Done in every game alike as the room starts,
    /// before its creatures are taken as those that every game runs by itself, so that each game has the same creatures
    /// under the same names.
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
