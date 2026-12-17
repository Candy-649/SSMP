using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// The objects of a room that switch on some of their children at random every so often (ActivateRandomChildrenTimer):
/// the lightning of the sea that strikes the ground by a player and the rod of the boat as a player comes near it, and,
/// looking at nobody, the lightning far off in the sky and the bolts behind the island, the cannonballs and blasts in
/// the distance of the sea, the shapes in the swamp, the blooms of the memories, sparks of a broken cog and the threads
/// of a fight (census of the game 1.1.33404, 12-17: 95 of them, 13 that look at players, all in the sea). Each game
/// rolled when they pick and what by its own dice, and the lightning that strikes by a player looked at its own player
/// alone: each player was struck at in their own game, at other times and places than the other saw them struck at, and
/// never in the other's (USER 12-17 "天上的雷击是同步的吗", then "管一下啊！可以像怪物一样索敌，然后每次重新索，把频率放快一点").
///
/// With another player in the room:
/// - One that looks at players - it strikes within a reach of the player it strikes by, or while a player is in a range
///   of its own - picks in the scene host's game alone, which tells the members in the room which children it switched
///   on (see <see cref="EndPick"/>); every other game picks none by itself and switches those on as the word comes (see
///   <see cref="TakeTimedPick"/>), as a creature's move that looks at a player is the scene host's (USER 11-16 "看人的就
///   房主传过来招式"). Each time it strikes it turns to a player anew, by the rule of the creatures (see PickTarget):
///   among the players standing in its range who have a place it may strike within its reach, the one it struck by last
///   counts half, and one it left alone longer counts more, up to twice after 10 s. Nearness counts for nothing, as
///   lightning comes from no place of its own. One that strikes by whom it turns to among more places than one strikes
///   more often as there are more players to strike at, by less with each one more, and never twice as often as alone
///   (USER 12-17 "不能两个人1-3秒，万一连着好几次劈一个人就根本没得喘息了", then "不需要和单人频率一模一样，这应该是人越多，频率增长
///   的越慢的，最快到1-3秒"; see <see cref="StrikeSpeed"/>): the lightning of the ground strikes every 2 to 6 s alone,
///   1.3 to 4 s with two, 1.1 to 3.4 s with three, 1.1 to 3.2 s with four, and nearer 1 to 3 s with each one more.
/// - One that looks at nobody picks in every game by itself, by the time of the room and by dice that every game has
///   alike (USER 11-16 "不看人的优先采用两边同种子掷骰子"): its ticks fall where the gaps rolled under its name, from the
///   start of a window of the time of the room, put them, and each tick picks by dice of its own, so that every game
///   picks the same at the same time, whenever it loaded the room (see <see cref="NextTick"/>).
/// With nobody else in the room it picks as the game has it.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// How many of the longest gaps of a thing that looks at nobody a window of its ticks by the time of the room lasts
    /// (see <see cref="NextTick"/>). Its ticks begin anew at the start of each window, so that the one gap that runs
    /// into a window may be shorter or longer than the game rolls one: one in about this many or more. Chosen, not
    /// measured: what it shows does nothing to a player.
    /// </summary>
    private const int TickWindowGaps = 100;

    /// <summary>
    /// How many times as often as alone a timer that strikes by whom it turns to would strike for ever more players, a
    /// bound that it comes nearer to with each and never reaches (see <see cref="StrikeSpeed"/>): the lightning of the
    /// ground, every 2 to 6 s alone, never as often as every 1 to 3 s (USER 12-17 "最快到1-3秒").
    /// </summary>
    private const float MostStrikeSpeed = 2f;

    /// <summary>
    /// The state machine of the coroutine of the timer (ActivateRandomChildrenTimer.Routine), which waits, looks at its
    /// player and picks.
    /// </summary>
    private static readonly Type? TimerRoutine = typeof(ActivateRandomChildrenTimer)
        .GetNestedTypes(BindingFlags.NonPublic)
        .FirstOrDefault(type => type.Name.StartsWith("<Routine>", StringComparison.Ordinal));

    /// <summary>
    /// The players that a timer may strike at, filled again each time they are looked for (see
    /// <see cref="PlayersToStrikeAt"/>).
    /// </summary>
    private static readonly List<GameObject> StrikeCandidates = [];

    /// <summary>
    /// The player that each timer that looks at players struck by last, in the scene host's game.
    /// </summary>
    private static readonly Dictionary<ActivateRandomChildrenTimer, GameObject> LastStruckBy = new();

    /// <summary>
    /// The tick of the time of the room that each timer that looks at nobody waits for, by the number of its window and
    /// its number in it (see <see cref="NextTick"/>).
    /// </summary>
    private static readonly Dictionary<ActivateRandomChildrenTimer, (long Window, int Number)> TicksWaited = new();

    /// <summary>
    /// The children that the timer that picks now switched on, by their number under it.
    /// </summary>
    private static readonly List<int> PickedChildren = [];

    /// <summary>
    /// The timer that picks now by the dice of its tick, and the game's own dice, which it gets back as the pick ends.
    /// </summary>
    private static ActivateRandomChildrenTimer? _dicedTimer;

    /// <summary>
    /// The game's own dice, kept while <see cref="_dicedTimer"/> picks.
    /// </summary>
    private static Random.State _ownDice;

    /// <summary>
    /// The player that the timer that picks now strikes by, and how each of the players it may strike at counted, for
    /// the log.
    /// </summary>
    private static (GameObject? Player, int Of, string Weights) _strikesBy;

    /// <summary>
    /// Tells the members in the room which children a timer switched on in this game, the scene host's, by their number
    /// under it; set by the CoopSave.
    /// </summary>
    internal static Action<GameObject, List<int>>? TellsTimedPick { get; set; }

    /// <summary>
    /// The hooks on the timers.
    /// </summary>
    private readonly List<IDisposable> _timedPickHooks = [];

    /// <summary>
    /// Registers the hook on the coroutine of the timers.
    /// </summary>
    private void RegisterTimedPickHooks() {
        if (TimerRoutine == null) {
            Logger.Warn("ActivateRandomChildrenTimer no longer picks by a coroutine, so its picks are not the same");
            return;
        }

        if (CreateRoutineHook(typeof(ActivateRandomChildrenTimer), "Routine", ILTimedPick) is { } hook) {
            _timedPickHooks.Add(hook);
        }
    }

    /// <summary>
    /// Disposes the hook on the coroutine of the timers.
    /// </summary>
    private void DisposeTimedPickHooks() {
        foreach (var hook in _timedPickHooks) {
            hook.Dispose();
        }

        _timedPickHooks.Clear();
        ClearTimedPicks();
    }

    /// <summary>
    /// Forgets the timers of the room, with the room.
    /// </summary>
    private static void ClearTimedPicks() {
        LastStruckBy.Clear();
        TicksWaited.Clear();
        PickedChildren.Clear();
    }

    /// <summary>
    /// IL hook for the coroutine of the timer: how long it waits comes through <see cref="GapOfTimer"/>, whether its
    /// player is in its range through <see cref="IsAnyoneInRange"/>, whether it picks at all through
    /// <see cref="StartsPick"/>, the place of the player it strikes by through <see cref="StrikesBy"/>, each child it
    /// switches on through <see cref="SwitchOnPicked"/>, and the end of each pick through <see cref="EndPick"/>.
    /// </summary>
    private static void ILTimedPick(ILContext il, Type routine) {
        try {
            var self = routine.GetField("<>4__this", InstancePublicFlags | InstanceNonPublicFlags)!;
            var c = new ILCursor(il);

            // Where each round of it starts, which it goes back to after each pick and while it is switched off
            if (!c.TryGotoNext(
                    MoveType.Before,
                    i => i.MatchLdloc(out _),
                    i => i.MatchLdfld(typeof(ActivateRandomChildrenTimer), "isEnabled")
                )) {
                Logger.Warn("ActivateRandomChildrenTimer#Routine no longer starts its round where it was looked for");
                return;
            }

            var roundStart = c.Next;
            var gap = FindAfter(
                c,
                i => i.MatchLdflda(typeof(ActivateRandomChildrenTimer), "delayBetween"),
                i => i.MatchCall(typeof(TeamCherry.SharedUtils.MinMaxFloat), "GetRandomValue")
            );
            var inRange = FindAfter(c, i => i.MatchCallvirt(typeof(TrackTriggerObjects), "get_IsInside"));
            var pickStart = FindBefore(
                c,
                i => i.MatchLdloc(out _),
                i => i.MatchLdfld(typeof(ActivateRandomChildrenTimer), "temp"),
                i => i.MatchCallvirt(out var clear) && clear.Name == "Clear"
            );
            var heroPlace = FindAfter(
                c,
                i => i.MatchLdfld(out var hero) && hero.FieldType.Name == nameof(HeroController),
                i => i.MatchCallvirt(typeof(Component), "get_transform"),
                i => i.MatchCallvirt(typeof(Transform), "get_position"),
                i => i.MatchCall(out var cast) && cast.Name == "op_Implicit"
            );
            var afterPlace = c.Index;
            var switchOn = FindBefore(c, i => i.MatchCallvirt(typeof(GameObject), nameof(GameObject.SetActive)));
            c.Index = afterPlace;
            var pickEnds = new List<Instruction>();
            while (c.TryGotoNext(MoveType.Before, i => i.MatchLeave(out var to) && to.Target == roundStart)) {
                pickEnds.Add(c.Next);
                c.Index++;
            }

            if (gap == null || inRange == null || pickStart == null || heroPlace == null || switchOn == null ||
                pickEnds.Count == 0) {
                Logger.Warn(
                    "ActivateRandomChildrenTimer#Routine no longer waits, looks at its player and picks where it was " +
                    "looked for, so its picks are not the same"
                );
                return;
            }

            c.Goto(gap, MoveType.After);
            EmitTimer(c, self);
            c.EmitDelegate<Func<float, ActivateRandomChildrenTimer, float>>(GapOfTimer);

            c.Goto(inRange, MoveType.After);
            EmitTimer(c, self);
            c.EmitDelegate<Func<bool, ActivateRandomChildrenTimer, bool>>(IsAnyoneInRange);

            // Before the pick, which every way into it goes through: a game that does not pick goes back to the start
            // of the round
            var nextRound = c.DefineLabel();
            c.Goto(roundStart, MoveType.Before);
            c.MarkLabel(nextRound);
            c.Goto(pickStart, MoveType.AfterLabel);
            EmitTimer(c, self);
            c.EmitDelegate<Func<ActivateRandomChildrenTimer, bool>>(StartsPick);
            c.Emit(OpCodes.Brfalse, nextRound);

            c.Goto(heroPlace, MoveType.After);
            EmitTimer(c, self);
            c.EmitDelegate<Func<Vector2, ActivateRandomChildrenTimer, Vector2>>(StrikesBy);

            c.Goto(switchOn, MoveType.Before);
            c.Remove();
            EmitTimer(c, self);
            c.EmitDelegate<Action<GameObject, bool, ActivateRandomChildrenTimer>>(SwitchOnPicked);

            foreach (var end in pickEnds) {
                c.Goto(end, MoveType.AfterLabel);
                EmitTimer(c, self);
                c.EmitDelegate<Action<ActivateRandomChildrenTimer>>(EndPick);
            }
        } catch (Exception e) {
            Logger.Error($"Could not change ActivateRandomChildrenTimer#Routine IL:\n{e}");
        }
    }

    /// <summary>
    /// The instruction after which the next run of instructions that matches ends, from the cursor on, leaving the
    /// cursor there; null for none.
    /// </summary>
    private static Instruction? FindAfter(ILCursor c, params Func<Instruction, bool>[] match) {
        return c.TryGotoNext(MoveType.After, match) ? c.Prev : null;
    }

    /// <summary>
    /// The first instruction of the next run of instructions that matches, from the cursor on, leaving the cursor
    /// before it; null for none.
    /// </summary>
    private static Instruction? FindBefore(ILCursor c, params Func<Instruction, bool>[] match) {
        return c.TryGotoNext(MoveType.Before, match) ? c.Next : null;
    }

    /// <summary>
    /// Puts the timer whose coroutine runs on the stack.
    /// </summary>
    private static void EmitTimer(ILCursor c, FieldInfo self) {
        c.Emit(OpCodes.Ldarg_0);
        c.Emit(OpCodes.Ldfld, self);
    }

    /// <summary>
    /// Whether a timer looks at players: it strikes within a reach of the player it strikes by, or while a player is in
    /// a range of its own.
    /// </summary>
    private static bool LooksAtPlayers(ActivateRandomChildrenTimer timer) {
        return timer.heroRadius > Mathf.Epsilon || timer.heroTrigger != null;
    }

    /// <summary>
    /// Whether a timer that looks at players picks in this game for the others too: it is the scene host's, with
    /// another player in the room.
    /// </summary>
    private static bool PicksForOthers(ActivateRandomChildrenTimer timer) {
        return LooksAtPlayers(timer) && PlayerTargetRegistry.IsAnyoneElseHere &&
               OwnCreatures.SceneRole?.Invoke() == true;
    }

    /// <summary>
    /// How long a timer waits before it picks again, given what the game rolled: in the scene host's game, for one that
    /// strikes by whom it turns to among more places than one, that over how many times as often as alone it strikes
    /// for the players it may strike at (see <see cref="StrikeSpeed"/>); for one that looks at nobody, until its next
    /// tick by the time of the room (see <see cref="NextTick"/>), with another player in the room.
    /// </summary>
    private static float GapOfTimer(float rolled, ActivateRandomChildrenTimer timer) {
        if (LooksAtPlayers(timer)) {
            if (!PicksForOthers(timer) || timer.heroRadius <= Mathf.Epsilon || timer.transform.childCount < 2) {
                return rolled;
            }

            var players = PlayersToStrikeAt(timer).Count;
            return players > 1 ? rolled / StrikeSpeed(players) : rolled;
        }

        if (!IsOfTheRoom(timer)) {
            return rolled;
        }

        // The scene host's game tells the time of the room while such a thing is here, to a player who walks in at once
        // (review): with this one noted only once another was in, the word to the one who came in went untold, and
        // their first ticks went by the time of the room they came from for a few seconds
        RoomTimed.Add(timer);
        if (!PlayerTargetRegistry.IsAnyoneElseHere) {
            return rolled;
        }

        var now = RoomTimeNow;
        var (window, number, at) = NextTick(timer, now);
        TicksWaited[timer] = (window, number);
        return at - now;
    }

    /// <summary>
    /// How many times as often as alone a timer that strikes by whom it turns to strikes for a number of players it may
    /// strike at: each player more adds half as much as the one before, so that it comes nearer to
    /// <see cref="MostStrikeSpeed"/> with each and never to it - 1.5 times with two, 1.75 with three, 1.875 with four.
    /// The halves are mine, for the USER's "人越多，频率增长的越慢的" (12-17); the first, 1.5, as two players were not to be
    /// struck at twice as often ("不能两个人1-3秒").
    /// </summary>
    private static float StrikeSpeed(int players) {
        return MostStrikeSpeed - (MostStrikeSpeed - 1f) * Mathf.Pow(0.5f, players - 1);
    }

    /// <summary>
    /// The next tick of a timer that looks at nobody after a time of the room, by the number of its window and its
    /// number in it, and when it falls. The time of the room goes in windows of <see cref="TickWindowGaps"/> of its
    /// longest gaps; in each, its ticks fall at the gaps rolled one after another, from the window's start, with dice
    /// under its place in the room and the window's number, the same in every game.
    /// </summary>
    private static (long Window, int Number, float At) NextTick(ActivateRandomChildrenTimer timer, float now) {
        var length = TickWindowGaps * timer.delayBetween.End;
        var place = PlaceOf(timer);
        var own = Random.state;
        try {
            for (var window = (long) System.Math.Floor(now / length);; window++) {
                var start = window * length;
                Random.InitState(SeedOf($"{place} gaps {window.ToString(CultureInfo.InvariantCulture)}"));
                var at = start;
                for (var number = 0;; number++) {
                    at += timer.delayBetween.GetRandomValue();
                    if (at >= start + length) {
                        break;
                    }

                    if (at > now) {
                        return (window, number, at);
                    }
                }
            }
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// The place of a timer in the room, by its scene and its path, which every game has alike.
    /// </summary>
    private static string PlaceOf(ActivateRandomChildrenTimer timer) {
        return $"{timer.gameObject.scene.name}/{ScenePath.Get(timer.transform)}";
    }

    /// <summary>
    /// The seed of dice under a name, the same in every game.
    /// </summary>
    private static int SeedOf(string name) => unchecked((int) StableHash.Of(name));

    /// <summary>
    /// Whether a timer is one of the room itself, which every game has in the same place: in a scene rather than kept
    /// across scenes, like those of the hero and the camera, and not taken from the pool, which each game takes for its
    /// own.
    /// </summary>
    private static bool IsOfTheRoom(ActivateRandomChildrenTimer timer) {
        var scene = timer.gameObject.scene;
        if (!scene.IsValid() || scene.name == "DontDestroyOnLoad") {
            return false;
        }

        for (var part = timer.transform; part != null; part = part.parent) {
            if (ObjectPool.IsSpawned(part.gameObject)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a player is in the range of a timer, given whether the game found its own there: in the scene host's
    /// game, with another player in the room, whether any player it may strike at is (see
    /// <see cref="PlayersToStrikeAt"/>).
    /// </summary>
    private static bool IsAnyoneInRange(bool localInside, ActivateRandomChildrenTimer timer) {
        return PicksForOthers(timer) ? PlayersToStrikeAt(timer).Count > 0 : localInside;
    }

    /// <summary>
    /// Whether a timer picks now: not one that looks at players in a game that follows the scene host's, with another
    /// player in the room, which switches on what the scene host's game tells it (see <see cref="TakeTimedPick"/>). One
    /// that looks at nobody and waited for a tick by the time of the room picks by the dice of that tick.
    /// </summary>
    private static bool StartsPick(ActivateRandomChildrenTimer timer) {
        PickedChildren.Clear();
        _strikesBy = default;
        if (TicksWaited.Remove(timer, out var tick)) {
            _ownDice = Random.state;
            _dicedTimer = timer;
            Random.InitState(SeedOf(
                $"{PlaceOf(timer)} pick {tick.Window.ToString(CultureInfo.InvariantCulture)} " +
                tick.Number.ToString(CultureInfo.InvariantCulture)
            ));
            return true;
        }

        return !LooksAtPlayers(timer) || !PlayerTargetRegistry.IsAnyoneElseHere ||
               OwnCreatures.SceneRole?.Invoke() != false;
    }

    /// <summary>
    /// The place of the player a timer strikes by, given that of the game's own player: in the scene host's game, with
    /// another player in the room, the player it turns to among those it may strike at (see
    /// <see cref="PlayersToStrikeAt"/>), anew each time, by the rule of the creatures (see PickTarget), nearness left
    /// out; with none, a place where nothing is within its reach.
    /// </summary>
    private static Vector2 StrikesBy(Vector2 heroPlace, ActivateRandomChildrenTimer timer) {
        if (timer.heroRadius <= Mathf.Epsilon || !PicksForOthers(timer)) {
            return heroPlace;
        }

        var players = PlayersToStrikeAt(timer);
        if (players.Count == 0) {
            return Vector2.positiveInfinity;
        }

        LastStruckBy.TryGetValue(timer, out var last);
        var turns = TurnsFor(timer.gameObject);
        var target = players.Count > 1
            ? PickTarget(timer.gameObject, turns, players, last, byNearness: false)
            : players[0];
        if (last != null && target != last) {
            turns.LeftAt[last] = Time.unscaledTime;
        }

        LastStruckBy[timer] = target;
        _strikesBy = (target, players.Count, players.Count > 1 ? DescribeWeights(players) : "");
        return target.transform.position;
    }

    /// <summary>
    /// The players a timer that looks at players may strike at: those standing in the room (see
    /// PlayerTargetRegistry.GetTrackedPlayers), in its range if it has one, and within its reach of a place it may
    /// strike if it strikes by a player, as the game asks of its own player.
    /// </summary>
    /// <returns>The players, in a list that is filled again next time.</returns>
    private static List<GameObject> PlayersToStrikeAt(ActivateRandomChildrenTimer timer) {
        StrikeCandidates.Clear();
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if ((timer.heroTrigger == null || IsInTimerRange(timer.heroTrigger, player)) &&
                (timer.heroRadius <= Mathf.Epsilon || HasPlaceWithinReach(timer, player.transform.position))) {
                StrikeCandidates.Add(player);
            }
        }

        return StrikeCandidates;
    }

    /// <summary>
    /// Whether a player is in the range of a timer: the game's own player as the range has found them, another by their
    /// body, or by their place for a figure with its body off, as the range is switched on.
    /// </summary>
    private static bool IsInTimerRange(TrackTriggerObjects range, GameObject player) {
        if (IsLocalHero(player)) {
            return range.IsInside;
        }

        if (!range.isActiveAndEnabled) {
            return false;
        }

        var body = GetBody(player);
        foreach (var collider in range.GetComponents<Collider2D>()) {
            if (collider.enabled && (body != null
                    ? collider.Distance(body).isOverlapped
                    : collider.OverlapPoint(player.transform.position))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a timer has a child it may switch on within its reach of a place.
    /// </summary>
    private static bool HasPlaceWithinReach(ActivateRandomChildrenTimer timer, Vector2 place) {
        foreach (Transform child in timer.transform) {
            if ((!timer.onlyDisabled || !child.gameObject.activeSelf) &&
                Vector2.Distance(child.position, place) <= timer.heroRadius) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Switches on a child that a timer picked, and notes it if it was off: one that is still on from before goes on as
    /// it was, as the game has it.
    /// </summary>
    private static void SwitchOnPicked(GameObject child, bool on, ActivateRandomChildrenTimer timer) {
        if (!child.activeSelf) {
            PickedChildren.Add(child.transform.GetSiblingIndex());
        }

        child.SetActive(on);
    }

    /// <summary>
    /// The end of a pick of a timer: one that picked by the dice of its tick gives the game its own dice back, and,
    /// with another player in the room, what it switched on is written down, and in the scene host's game, for one that
    /// looks at players, told to the members in the room.
    /// </summary>
    private static void EndPick(ActivateRandomChildrenTimer timer) {
        var diced = _dicedTimer == timer;
        if (diced) {
            Random.state = _ownDice;
            _dicedTimer = null;
        }

        if (PickedChildren.Count == 0 || !PlayerTargetRegistry.IsAnyoneElseHere) {
            return;
        }

        var picked = DescribePicked(timer.transform, PickedChildren);
        if (PicksForOthers(timer)) {
            var by = _strikesBy.Player != null
                ? $" by {DescribePlayer(_strikesBy.Player)}, of {_strikesBy.Of} player(s) it may strike at" +
                  (_strikesBy.Weights.Length > 0 ? $" (weights {_strikesBy.Weights})" : "")
                : "";
            Logger.Info($"[Timed picks] '{ScenePath.Get(timer.transform)}' struck{by}: {picked}, told to the room");
            TellsTimedPick?.Invoke(timer.gameObject, [.. PickedChildren]);
        } else if (diced) {
            Logger.Info($"[Timed picks] '{ScenePath.Get(timer.transform)}' picked by the time of the room: {picked}");
        }
    }

    /// <summary>
    /// Switches on the children of a timer that the scene host's game switched on, by their number under it, if the
    /// timer is out here. One that is still on here from before, which went off there a moment sooner, as it came on
    /// there a moment sooner, starts again.
    /// </summary>
    /// <param name="timer">The object of the timer.</param>
    /// <param name="children">The numbers of the children.</param>
    /// <param name="from">Whose game it was, for the log.</param>
    internal static void TakeTimedPick(GameObject timer, List<int> children, string from) {
        var told = children.Where(index => index >= 0 && index < timer.transform.childCount).ToList();
        var picked = DescribePicked(timer.transform, told);
        var path = ScenePath.Get(timer.transform);
        if (!timer.activeInHierarchy) {
            Logger.Info($"[Timed picks] '{path}' struck in {from}'s game: {picked}, and is not out here");
            return;
        }

        foreach (var index in told) {
            var child = timer.transform.GetChild(index).gameObject;
            if (child.activeSelf) {
                child.SetActive(false);
            }

            child.SetActive(true);
        }

        Logger.Info($"[Timed picks] '{path}' strikes as in {from}'s game: {picked}");
    }

    /// <summary>
    /// The children of a timer by their numbers, for the log.
    /// </summary>
    private static string DescribePicked(Transform timer, List<int> children) {
        return children.Count > 0
            ? string.Join(", ", children.Select(index => $"'{timer.GetChild(index).name}'"))
            : "nothing";
    }
}
