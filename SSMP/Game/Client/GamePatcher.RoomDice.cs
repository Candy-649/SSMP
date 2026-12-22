using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// Parts of the room that roll their own dice as they start or move, with no player in it, which every game rolled by
/// itself, so that the same part did a different thing in each. Each rolls now by dice that every game has alike: those
/// of its place in the room, the visit of the room, what it rolls, and how many times it rolled that before in the
/// visit (USER 12-17 "长矛为啥随机延迟不同步，不就是同步个骰子的事？", of the gates "随即延迟。。。同步一下种子"):
/// - What a part switches on a moment after it is switched on itself (ActivateObjectRandomDelay): the spears that each
///   wave of a fight in a dream brings up, 0-0.05 s or 0-0.5 s apart, came up at another moment in each game.
/// - How far a part is turned as it starts (RandomRotationRange): those same spears, by up to 3 degrees, and the many
///   things of the rooms that are only to look at.
/// - How long a gate waits before it opens (Gate.Open): the 16 spiked gates of a room, 0-0.15 s each, and the bridges
///   that flip in another, 0-0.3 s.
/// - Where along its sway a floating platform starts (FloatingPlatform.Start), which sways by the time of the room as
///   well (see GamePatcher.RoomTimed).
/// - Where around its place a mine of a boss's room comes up, each time it does (MegaJellyZap.OnEnable,
///   up to half a unit each way): the same mine was up to a unit off in another game (USER 12-17 "那就同步骰子").
///
/// How many times a part rolled is counted by each game, and told by the scene host's game with each roll, as the
/// larvae's rounds are (see GamePatcher.PlainCreatures; USER 11-30 "如果已经定了房主了，房主就发过来那是那个种子的第几轮骰子"):
/// counted by each game alone, a game that came into the room after a part had rolled began at the first round, and
/// rolled another round than the other games for as long as it stayed (USER 12-18 "这个为啥不每次骰都把第几轮发过去校准，
/// 这样客机下一轮不就对了嘛", "为什么这里差了就一直岔了"). A player who comes in hears how many times each part rolled
/// more than once there.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// What the parts of the room roll, by their number in the words of the rounds: what each rolls, and the part.
    /// </summary>
    private static readonly (string What, Type Part)[] RoomRollKinds = [
        ("delay", typeof(ActivateObjectRandomDelay)),
        ("turn", typeof(RandomRotationRange)),
        ("open", typeof(Gate)),
        ("sway", typeof(FloatingPlatform)),
        ("place", typeof(MegaJellyZap))
    ];

    /// <summary>
    /// The rolls of each thing of each part of the room in this visit of the room.
    /// </summary>
    private static readonly Dictionary<(Component Part, string What), RoomRoll> RoomRolls = new();

    /// <summary>
    /// The rolls of this frame in this game, the scene host's, which it tells the members in the room as the next frame
    /// starts, all in one word: the part, what it rolls, and the round that it rolls next.
    /// </summary>
    private static readonly List<(Component Part, int Kind, int Next)> UntoldRoomRolls = [];

    /// <summary>
    /// Tells the members in the room the rounds that parts of a scene of it roll next in this game, the scene host's:
    /// the scene, the paths of the parts, and for each the number of what it rolls and the round.
    /// </summary>
    internal static Action<string, List<string>, List<int>>? TellsRoomRolls { get; set; }

    /// <summary>
    /// What the parts of the room rolled in this visit in this game, by scene, for a player who comes in: the parts that
    /// rolled more than once, with the number of what they roll and the round that they roll next. One that rolled
    /// once rolled as the room loaded, as it does in their game too, or its next roll is put right by the word that goes
    /// with it. Every scene of the room where a part rolled is told, with no parts if none rolled more than once, as the
    /// word also tells their game that what it rolled so far gets no word of its own (see
    /// <see cref="TakeRoomRollsCameIn"/>).
    /// </summary>
    internal static IEnumerable<(string Scene, List<(string Path, int Kind, int Next)> Parts)> RoomRollsToTell =>
        RoomRolls.Where(roll => roll.Key.Part != null)
            .GroupBy(roll => roll.Key.Part.gameObject.scene.name)
            .Select(scene => (
                scene.Key,
                scene.Where(roll => roll.Value.Next > 1)
                    .Select(roll => (ScenePath.Get(roll.Key.Part.transform), KindOf(roll.Key.What), roll.Value.Next))
                    .ToList()
            ));

    /// <summary>
    /// The number of what a part of the room rolls, in the words of the rounds (see <see cref="RoomRollKinds"/>).
    /// </summary>
    private static int KindOf(string what) {
        return Array.FindIndex(RoomRollKinds, kind => kind.What == what);
    }

    /// <summary>
    /// The paths of parts of the room for a word, the part that they share first, then what each has after it, which
    /// keeps a word of a wave of spears short: they lie under one object. Each keeps at least its own name.
    /// </summary>
    internal static List<string> SharedPathParts(List<string> paths) {
        if (paths.Count == 0) {
            return [""];
        }

        var split = paths.Select(path => path.Split('/')).ToList();
        var shared = split.Min(parts => parts.Length) - 1;
        for (var i = 0; i < shared; i++) {
            if (split.Any(parts => parts[i] != split[0][i])) {
                shared = i;
                break;
            }
        }

        var names = new List<string> { string.Join("/", split[0].Take(shared)) };
        names.AddRange(split.Select(parts => string.Join("/", parts.Skip(shared))));
        return names;
    }

    /// <summary>
    /// The paths of parts of the room from a word of them (see <see cref="SharedPathParts"/>).
    /// </summary>
    internal static List<string> PathsFromShared(List<string> names) {
        if (names.Count == 0) {
            return [];
        }

        var shared = names[0];
        return names.Skip(1).Select(rest => shared.Length == 0 ? rest : shared + "/" + rest).ToList();
    }

    /// <summary>
    /// Registers the hooks on the parts of the room that roll their own dice.
    /// </summary>
    private void RegisterRoomDiceHooks() {
        _hooks.Add(typeof(ActivateObjectRandomDelay), "OnEnable", OnDelayedSwitchOn);
        _hooks.Add(typeof(RandomRotationRange), "RandomRotate", OnRandomTurn);
        _hooks.Add(typeof(Gate), "Open", OnGateOpen);
        _hooks.Add(typeof(FloatingPlatform), "Start", OnFloatingPlatformStart);
        _hooks.Add(typeof(MegaJellyZap), "OnEnable", OnMineComesUp);
        MonoBehaviourUtil.Instance.OnUpdateEvent += TellRoomRolls;
    }

    /// <summary>
    /// Forgets the rolls of the room.
    /// </summary>
    private void ForgetRoomRolls() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= TellRoomRolls;
        RoomRolls.Clear();
        UntoldRoomRolls.Clear();
    }

    /// <summary>
    /// Forgets the rolls of the room that is left.
    /// </summary>
    private static void ClearRoomRolls() {
        RoomRolls.Clear();
        UntoldRoomRolls.Clear();
    }

    /// <summary>
    /// Hook for a part that switches something on a moment after it is switched on, which waits by the dice of the room.
    /// </summary>
    private static void OnDelayedSwitchOn(Action<ActivateObjectRandomDelay> orig, ActivateObjectRandomDelay self) {
        RollAsRoom(self, "delay", () => orig(self));
    }

    /// <summary>
    /// Hook for a part that turns itself as it starts, which turns by the dice of the room.
    /// </summary>
    private static void OnRandomTurn(Action<RandomRotationRange> orig, RandomRotationRange self) {
        RollAsRoom(self, "turn", () => orig(self));
    }

    /// <summary>
    /// Hook for a gate that opens, which waits before it does by the dice of the room.
    /// </summary>
    private static void OnGateOpen(Action<Gate> orig, Gate self) {
        var wasOpening = self.activated;
        var round = RollAsRoom(self, "open", () => orig(self));
        if (wasOpening || !self.activated) {
            return;
        }

        Logger.Info(
            $"[Room dice] Gate '{ScenePath.Get(self.transform)}' opens after {self.openDelay.Start:0.###}-" +
            $"{self.openDelay.End:0.###} s by the dice of the room, round {round}"
        );
    }

    /// <summary>
    /// Hook for a mine that comes up, which comes up around its place by the dice of the room.
    /// </summary>
    private static void OnMineComesUp(Action<MegaJellyZap> orig, MegaJellyZap self) {
        RollAsRoom(self, "place", () => orig(self));
    }

    /// <summary>
    /// Hook for the start of a floating platform, which starts along its sway by the dice of the room.
    /// </summary>
    private static void OnFloatingPlatformStart(Action<FloatingPlatform> orig, FloatingPlatform self) {
        RollAsRoom(self, "sway", () => orig(self));
        Logger.Info(
            $"[Room dice] Floating platform '{ScenePath.Get(self.transform)}' sways from {self.overallSinOffset:0.###} " +
            "by the dice of the room"
        );
    }

    /// <summary>
    /// Rolls what a part of the room rolls by dice that every game has alike: those of its place in the room and the
    /// visit of the room (see OwnCreatures.RoomRollName), what it rolls and the round of it in the visit, then gives
    /// the game its own dice back. The round is the one after the last, or the one that the scene host's game told it
    /// rolled where this game has not rolled that one yet (see <see cref="TakeRoomRoll"/>); the scene host's game tells
    /// it. A part that is not one of the room, such as one taken from the pool, rolls as the game does. Which round
    /// of the visit it was.
    /// </summary>
    private static int RollAsRoom(Component part, string what, Action roll) {
        if (!IsOfTheRoom(part)) {
            roll();
            return 0;
        }

        var key = (part, what);
        if (!RoomRolls.TryGetValue(key, out var rolls)) {
            RoomRolls[key] = rolls = new RoomRoll();
        }

        var role = OwnCreatures.SceneRole?.Invoke();
        int round;
        if (rolls.Told is { } told) {
            round = told - 1;
            if (round != rolls.Next) {
                Logger.Info(
                    $"[Room dice] '{ScenePath.Get(part.transform)}' rolls its {what} for round {round}, as the scene " +
                    $"host's game did, where this game was at round {rolls.Next}"
                );
            }

            rolls.Next = told;
            rolls.Told = null;
        } else {
            round = rolls.Next++;

            // A roll of a game that is not the scene host's, which the word of the scene host's roll answers. Not one
            // before it is settled who that is: the scene host's game rolled that one with no word, and its next word
            // is of a roll after it
            if (role == false) {
                rolls.RolledUntold = true;
            }
        }

        var own = Random.state;
        Random.InitState(SeedOf($"{OwnCreatures.RoomRollName(part.gameObject)} {what} {round}"));
        try {
            roll();
        } finally {
            Random.state = own;
        }

        if (role == true) {
            UntoldRoomRolls.Add((part, KindOf(what), round + 1));
        }

        return round;
    }

    /// <summary>
    /// Tells the members in the room the rolls of the last frame in this game, the scene host's, one word for each
    /// scene of the room.
    /// </summary>
    private static void TellRoomRolls() {
        if (UntoldRoomRolls.Count == 0) {
            return;
        }

        foreach (var scene in UntoldRoomRolls.Where(roll => roll.Part != null)
                     .GroupBy(roll => roll.Part.gameObject.scene.name)) {
            var paths = new List<string>();
            var amounts = new List<int>();
            foreach (var (part, kind, next) in scene) {
                paths.Add(ScenePath.Get(part.transform));
                amounts.Add(kind);
                amounts.Add(next);
            }

            TellsRoomRolls?.Invoke(scene.Key, paths, amounts);
        }

        UntoldRoomRolls.Clear();
    }

    /// <summary>
    /// Takes the round that a part of the room rolls next in the scene host's game. Where this game rolled since the
    /// last word, the word is of that roll, and this game goes on from the round told; and so it does with what the
    /// part rolled before the player of this game came in. Otherwise the scene host's game rolled one that this game has
    /// not yet, which this game then rolls for the round told.
    /// </summary>
    /// <param name="thing">The object of the part.</param>
    /// <param name="kind">The number of what it rolls (see <see cref="RoomRollKinds"/>).</param>
    /// <param name="next">The round that it rolls next there.</param>
    /// <param name="cameIn">Whether the word is of what it rolled before the player of this game came in.</param>
    internal static void TakeRoomRoll(GameObject thing, int kind, int next, bool cameIn) {
        // The game of the scene host goes by its own rounds: a word of the one before it, still on its way as this game
        // became it, is not taken
        if (OwnCreatures.SceneRole?.Invoke() == true || kind < 0 || kind >= RoomRollKinds.Length ||
            thing.GetComponent(RoomRollKinds[kind].Part) is not { } part) {
            return;
        }

        var what = RoomRollKinds[kind].What;
        var key = (part, what);
        if (!RoomRolls.TryGetValue(key, out var rolls)) {
            RoomRolls[key] = rolls = new RoomRoll();
        }

        if (!cameIn && !rolls.RolledUntold) {
            rolls.Told = next;
            return;
        }

        if (rolls.Next != next) {
            Logger.Info(
                $"[Room dice] '{ScenePath.Get(thing.transform)}' goes on from round {next} of its {what} as the scene " +
                $"host's game, where this game was at round {rolls.Next}"
            );
        }

        rolls.Next = next;
        rolls.Told = null;
        rolls.RolledUntold = false;
    }

    /// <summary>
    /// Takes the word of the scene host's game, as the player of this game comes into the room or it is settled whose
    /// game that is, that what this game rolled in a scene of the room so far gets no word of its own: it rolled as the
    /// room loaded, as the scene host's game did with no word, or before the scene host's game knew that this one was
    /// there. Kept as rolls that a word answers, they took the word of the next roll of the scene host's game for theirs,
    /// and this game rolled one round ahead of it from then on.
    /// </summary>
    /// <param name="scene">The name of the scene.</param>
    internal static void TakeRoomRollsCameIn(string scene) {
        if (OwnCreatures.SceneRole?.Invoke() == true) {
            return;
        }

        foreach (var (key, rolls) in RoomRolls) {
            if (key.Part != null && key.Part.gameObject.scene.name == scene) {
                rolls.RolledUntold = false;
            }
        }
    }

    /// <summary>
    /// How one thing of a part of the room rolls in this visit of the room.
    /// </summary>
    private sealed class RoomRoll {
        /// <summary>
        /// The round that it rolls next in this game.
        /// </summary>
        public int Next;

        /// <summary>
        /// The round after one that the scene host's game told it rolled, which this game has not rolled yet and rolls
        /// next, or null.
        /// </summary>
        public int? Told;

        /// <summary>
        /// Whether this game rolled it since the last word of the scene host's game, so that the next word is of that
        /// roll.
        /// </summary>
        public bool RolledUntold;
    }
}
