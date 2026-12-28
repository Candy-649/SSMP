using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Parts of the room that roll their own dice as they start or move, with no player in it, which every game rolled by
/// itself, so that the same part did a different thing in each. Each rolls now by dice that every game has alike: those
/// of its place in the room, the visit of the room, what it rolls, and how many times it rolled that before in the
/// visit (the user, 12-17, of the gates):
/// - What a part switches on a moment after it is switched on itself (ActivateObjectRandomDelay): the spears that each
///   wave of a fight in a dream brings up, 0-0.05 s or 0-0.5 s apart, came up at another moment in each game.
/// - How far a part is turned as it starts (RandomRotationRange): those same spears, by up to 3 degrees, and the many
///   things of the rooms that are only to look at.
/// - How long a gate waits before it opens (Gate.Open): the 16 spiked gates of a room, 0-0.15 s each, and the bridges
///   that flip in another, 0-0.3 s.
/// - Where along its sway a floating platform starts (FloatingPlatform.Start), and a thing that sways about and that a
///   player can touch (AmbientSway.Start), which sway by the time of the room as well (see GamePatcher.RoomTimed).
/// - Where around its place a mine of a boss's room comes up, each time it does (MegaJellyZap.OnEnable, up to half a
///   unit each way): the same mine was up to a unit off in another game (the user, 12-17).
/// - Which of its children a group lets out (ActivateRandomChild.DoActivateRandomChildren): the next worm of a group
///   that burrows, how the drillers of a room are laid out, what a barrel looks like (see CoopSave.RoomPicks).
/// - Which of its children a group is made of as it is switched on (ActivateRandomChildren), outside the maze: the
///   gulls of a room of the fort, the silk flies of a town (see CoopSave.RoomLayouts).
/// - Whether an egg bursts at a player's touch, and where rubble rolls at one (see FigureBodyParts.RollTouch), the
///   touches of each player counted for themselves.
///
/// How many times a part rolled is counted by each game, and told by the scene host's game with each roll, as the
/// larvae's rounds are (see GamePatcher.PlainCreatures; the user, 11-30): counted by each game alone, a game that came
/// into the room after a part had rolled began at the first round, and rolled another round than the other games for as
/// long as it stayed (the user, 12-18). A player who comes in hears how many times each part rolled there since the
/// room had loaded. A game counts by how many rolls it is ahead of the words or behind them (see
/// <see cref="RoomRoll.Ahead"/>): it kept only whether it had rolled since the last word, so that two touches of an egg
/// within a word's way had the first word put it back to the round after that one, and it rolled another round than the
/// scene host's at about half of such touches from then on (review of 12-22, counted in a model of it).
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The rolls of each thing of each part of the room in this visit of the room.
    /// </summary>
    private static readonly Dictionary<(GameObject Part, string What), RoomRoll> RoomRolls = new();

    /// <summary>
    /// The rolls of this frame in this game, the scene host's, which it tells the members in the room as the next frame
    /// starts, all in one word: the part, what it rolls, and the round that it rolls next.
    /// </summary>
    private static readonly List<(GameObject Part, string What, int Next)> UntoldRoomRolls = [];

    /// <summary>
    /// What stands between the path of a part and what it rolls in the words of the rounds: no name has it.
    /// </summary>
    private const char BeforeWhat = '\n';

    /// <summary>
    /// Tells the members in the room the rounds that parts of a scene of it roll next in this game, the scene host's:
    /// the scene, the path of each part with what it rolls (see <see cref="BeforeWhat"/>), and the round of each.
    /// </summary>
    internal static Action<string, List<string>, List<int>>? TellsRoomRolls { get; set; }

    /// <summary>
    /// Takes a group of the room that has just let one of its children out by the dice of the room, with the round that
    /// it rolled (see CoopSave.RoomPicks).
    /// </summary>
    internal static Action<ActivateRandomChild, int>? LetChildOut { get; set; }

    /// <summary>
    /// What the parts of the room rolled in this visit in this game, by scene, for a player who comes in: the parts that
    /// rolled since the room had loaded, with what they roll and the round that they roll next. One that rolled only as
    /// the room loaded does so in their game too. Every scene of the room where a part rolled is told, with no parts if
    /// none rolled since, as the word also tells their game that what it rolled so far gets no word of its own (see
    /// <see cref="TakeRoomRollsCameIn"/>).
    /// </summary>
    internal static IEnumerable<(string Scene, List<string> Parts, List<int> Next)> RoomRollsToTell =>
        RoomRolls.Where(roll => roll.Key.Part != null)
            .GroupBy(roll => roll.Key.Part.scene.name)
            .Select(scene => {
                var since = scene.Where(roll => roll.Value.Next > 1 || roll.Value.SinceLoaded).ToList();
                return (
                    scene.Key, since.Select(roll => WordOf(roll.Key.Part, roll.Key.What)).ToList(),
                    since.Select(roll => roll.Value.Next).ToList()
                );
            });

    /// <summary>
    /// A part of the room and what it rolls, as the words of the rounds name them.
    /// </summary>
    private static string WordOf(GameObject part, string what) => ScenePath.Get(part.transform) + BeforeWhat + what;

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
        _hooks.Add(typeof(AmbientSway), "Start", OnSwayStart);
        _hooks.Add(typeof(MegaJellyZap), "OnEnable", OnMineComesUp);
        _hooks.Add(typeof(ActivateRandomChild), "DoActivateRandomChildren", OnRandomChild);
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
        RollAsRoom(self.gameObject, "delay", () => orig(self));
    }

    /// <summary>
    /// Hook for a part that turns itself as it starts, which turns by the dice of the room.
    /// </summary>
    private static void OnRandomTurn(Action<RandomRotationRange> orig, RandomRotationRange self) {
        RollAsRoom(self.gameObject, "turn", () => orig(self));
    }

    /// <summary>
    /// Hook for a gate that opens, which waits before it does by the dice of the room.
    /// </summary>
    private static void OnGateOpen(Action<Gate> orig, Gate self) {
        var wasOpening = self.activated;
        var round = RollAsRoom(self.gameObject, "open", () => orig(self));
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
        RollAsRoom(self.gameObject, "place", () => orig(self));
    }

    /// <summary>
    /// Hook for a group that lets one of its children out, which picks it by the dice of the room.
    /// </summary>
    private static void OnRandomChild(Action<ActivateRandomChild> orig, ActivateRandomChild self) {
        var round = RollAsRoom(self.gameObject, "child", () => orig(self));
        LetChildOut?.Invoke(self, round);
    }

    /// <summary>
    /// Hook for the start of a floating platform, which starts along its sway by the dice of the room.
    /// </summary>
    private static void OnFloatingPlatformStart(Action<FloatingPlatform> orig, FloatingPlatform self) {
        RollAsRoom(self.gameObject, "sway", () => orig(self));
        Logger.Info(
            $"[Room dice] Floating platform '{ScenePath.Get(self.transform)}' sways from {self.overallSinOffset:0.###} " +
            "by the dice of the room"
        );
    }

    /// <summary>
    /// Hook for the start of a thing that sways about. One of the room that a player can touch starts along its sway by
    /// the dice of the room, and goes by the time of the room from then on (see <see cref="OnSwayUpdate"/>). Not a
    /// creature, whose state machine starts and stops its sway, and whose steps tell it (see <see cref="WriteWalk"/>):
    /// some pods to bounce off have health as well, but none.
    /// </summary>
    private static void OnSwayStart(Action<AmbientSway> orig, AmbientSway self) {
        var health = self.GetComponentInParent<HealthManager>(true);
        if (!IsOfTheRoom(self) || self.GetComponentInChildren<Collider2D>(true) == null ||
            health != null && health.GetComponent<PlayMakerFSM>() != null) {
            orig(self);
            return;
        }

        RollAsRoom(self.gameObject, "sway", () => orig(self));
        RoomTimed.Add(self);
        Logger.Info(
            $"[Room dice] '{ScenePath.Get(self.transform)}' sways about from {self.timeOffset:0.###} by the dice of " +
            "the room"
        );
    }

    /// <summary>
    /// Rolls what a part of the room rolls by dice that every game has alike: those of its place in the room and the
    /// visit of the room (see OwnCreatures.RoomRollName), what it rolls and the round of it in the visit, then gives
    /// the game its own dice back. The round is the one after the last, which the words of the scene host's game, which
    /// tells each of its rolls, keep to that game's (see <see cref="TakeRoomRoll"/>). A part that is not one of the
    /// room, such as one taken from the pool, rolls as the game does. Which round of the visit it was.
    /// </summary>
    internal static int RollAsRoom(GameObject part, string what, Action roll) {
        if (!IsOfTheRoom(part.transform)) {
            roll();
            return 0;
        }

        var key = (part, what);
        if (!RoomRolls.TryGetValue(key, out var rolls)) {
            RoomRolls[key] = rolls = new RoomRoll();
        }

        rolls.Stir();
        var round = rolls.Next++;

        // Before it is settled whose game runs the room, it rolls as the room loads, in the scene host's game as here,
        // which tells no word of that
        var role = OwnCreatures.SceneRole?.Invoke();
        rolls.SinceLoaded |= role != null;
        if (role == false) {
            rolls.Ahead++;
        }

        Save.SharedDice.Rolling($"{OwnCreatures.RoomRollName(part)} {what} {round}", roll);
        if (role == true) {
            UntoldRoomRolls.Add((part, what, round + 1));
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
                     .GroupBy(roll => roll.Part.scene.name)) {
            TellsRoomRolls?.Invoke(
                scene.Key, scene.Select(roll => WordOf(roll.Part, roll.What)).ToList(),
                scene.Select(roll => roll.Next).ToList()
            );
        }

        UntoldRoomRolls.Clear();
    }

    /// <summary>
    /// Takes the round that a part of the room rolls next in the scene host's game: this game rolls next for that one,
    /// on by the rolls that it made and that no word came for yet, or back by those told that it has not made yet (see
    /// <see cref="RoomRoll.Ahead"/>).
    /// </summary>
    /// <param name="scene">The scene of the part.</param>
    /// <param name="word">The part and what it rolls, as the word names them (see <see cref="WordOf"/>).</param>
    /// <param name="next">The round that it rolls next there.</param>
    /// <param name="cameIn">Whether the word is of what it rolled before the player of this game came in.</param>
    internal static void TakeRoomRoll(string scene, string word, int next, bool cameIn) {
        // The game of the scene host goes by its own rounds: a word of the one before it, still on its way as this game
        // became it, is not taken
        var ends = word.IndexOf(BeforeWhat);
        if (OwnCreatures.SceneRole?.Invoke() == true || ScenePath.Find(word[..ends], scene) is not { } thing) {
            return;
        }

        var what = word[(ends + 1)..];
        var key = (thing, what);
        if (!RoomRolls.TryGetValue(key, out var rolls)) {
            RoomRolls[key] = rolls = new RoomRoll();
        }

        rolls.Stir();
        rolls.SinceLoaded = true;
        if (!cameIn) {
            rolls.Ahead--;
        }

        if (rolls.Next != next + rolls.Ahead) {
            Logger.Info(
                $"[Room dice] '{ScenePath.Get(thing.transform)}' goes on from round {next + rolls.Ahead} of its " +
                $"{what} as the scene host's game, which rolls round {next} next, where this game was at round " +
                rolls.Next
            );
            rolls.Next = next + rolls.Ahead;
        }
    }

    /// <summary>
    /// Takes the word of the scene host's game, as the player of this game comes into the room or it is settled whose
    /// game that is, that what this game rolled in a scene of the room so far gets no word of its own: it rolled as the
    /// room loaded, as the scene host's game did with no word, or before the scene host's game knew that this one was
    /// there. Kept as rolls that a word comes for, they took the word of the next roll of the scene host's game for
    /// theirs, and this game rolled one round ahead of it from then on.
    /// </summary>
    /// <param name="scene">The name of the scene.</param>
    internal static void TakeRoomRollsCameIn(string scene) {
        if (OwnCreatures.SceneRole?.Invoke() == true) {
            return;
        }

        foreach (var (key, rolls) in RoomRolls) {
            if (key.Part != null && key.Part.scene.name == scene) {
                rolls.Ahead = 0;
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
        /// How many rolls of this game no word of the scene host's game came for yet, or, less than 0, how many it told
        /// that this game has not made yet.
        /// </summary>
        public int Ahead;

        /// <summary>
        /// Whether it rolled since it was settled whose game runs the room, and not only as the room loaded.
        /// </summary>
        public bool SinceLoaded;

        /// <summary>
        /// When it last rolled here, or was last told to have rolled in the scene host's game.
        /// </summary>
        private float _stirredAt;

        /// <summary>
        /// Notes that it rolls here now, or is told to have rolled in the scene host's game. Where nothing came of it
        /// for as long as a step here waits for its word, what this game is ahead or behind by is of rolls that only
        /// one of the games made, as at a touch of a player whose figure went by beside it in the other: it goes on
        /// from the round of the scene host's then.
        /// </summary>
        public void Stir() {
            if (Time.unscaledTime - _stirredAt >= Save.CoopSave.OwnStepsKeptFor) {
                Next -= Ahead;
                Ahead = 0;
            }

            _stirredAt = Time.unscaledTime;
        }
    }
}
