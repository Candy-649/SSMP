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
///   房主传过来招式").
/// - One that strikes by a player among more places than one, the lightning of the ground, keeps there a clock for each
///   player standing in the room, which comes after a gap rolled as the game rolls one (2 to 6 s), the first after its
///   first wait too (5 s), as the game has it for a player who comes into the room (see <see cref="UntilNextClock"/>).
///   As a player's clock comes while they are in its range, it strikes by them, at a place within its reach of them
///   that it picks as the game does, and their clock begins again, and so does that of every other player standing in
///   what that strike hurts (see <see cref="BeginClocksAgain"/>): players apart are each struck by as often as alone,
///   and players together by each of their clocks but those that a strike where they stood began again (USER 12-17
///   "那我们搞一个神奇的逻辑吧！房主那边在每个玩家身上放一个2-6秒的计数器，一个计数器到了就按照这个玩家的位置打雷，然后把周围一部分
///   玩家（尺寸或许可以是一次雷击范围）的计数器重置，如果同时有多个计数器响了就在一个地方的下一个雷，不在这里的也下一个雷这样", then,
///   asked whether what a strike hurts or its whole reach of where it struck begins them again, "居然这么温和吗，这个雷，team
///   cherry还是太良心了，我不想这么温和，按照2做吧"). One that strikes at one place alone strikes by any player it may
///   strike at, after the game's own gaps.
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
    /// When each timer that keeps a clock for each player first saw each player standing in the room, in every game
    /// (see <see cref="NoteSeen"/>).
    /// </summary>
    private static readonly Dictionary<ActivateRandomChildrenTimer, Dictionary<GameObject, float>> PlayersSeen = new();

    /// <summary>
    /// When the clock of each player comes for each timer that keeps a clock for each player, in the scene host's game
    /// with another player in the room (see <see cref="UntilNextClock"/>).
    /// </summary>
    private static readonly Dictionary<ActivateRandomChildrenTimer, Dictionary<GameObject, float>> PlayerClocks = new();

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
    /// The players that a timer no longer sees standing in the room, gathered to be forgotten (see
    /// <see cref="NoteSeen"/>).
    /// </summary>
    private static readonly List<GameObject> GoneFromSight = [];

    /// <summary>
    /// The player that the timer that picks now strikes by, in the scene host's game.
    /// </summary>
    private static GameObject? _struckBy;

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

        MonoBehaviourUtil.Instance.OnUpdateEvent += NoteSeenEveryFrame;
    }

    /// <summary>
    /// Disposes the hook on the coroutine of the timers.
    /// </summary>
    private void DisposeTimedPickHooks() {
        foreach (var hook in _timedPickHooks) {
            hook.Dispose();
        }

        _timedPickHooks.Clear();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= NoteSeenEveryFrame;
        ClearTimedPicks();
    }

    /// <summary>
    /// Forgets the timers of the room, with the room.
    /// </summary>
    private static void ClearTimedPicks() {
        PlayersSeen.Clear();
        PlayerClocks.Clear();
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
    /// How long a timer waits before it picks again, given what the game rolled: for one that keeps a clock for each
    /// player, in the scene host's game with another player in the room, until the next of them comes (see
    /// <see cref="UntilNextClock"/>); for one that looks at nobody, until its next tick by the time of the room (see
    /// <see cref="NextTick"/>), with another player in the room.
    /// </summary>
    private static float GapOfTimer(float rolled, ActivateRandomChildrenTimer timer) {
        if (LooksAtPlayers(timer)) {
            if (!HasPlayerClocks(timer)) {
                return rolled;
            }

            NoteSeen(timer);
            if (!PicksForOthers(timer)) {
                PlayerClocks.Remove(timer);
                return rolled;
            }

            return UntilNextClock(timer, rolled);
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
    /// Whether a timer strikes by a player among more places than one, and so keeps a clock for each player (the
    /// lightning of the ground; see the class).
    /// </summary>
    private static bool HasPlayerClocks(ActivateRandomChildrenTimer timer) {
        return timer.heroRadius > Mathf.Epsilon && timer.transform.childCount > 1;
    }

    /// <summary>
    /// Notes when a timer that keeps a clock for each player first saw each player standing in the room, and forgets
    /// those who no longer stand in it: those there as it first waits for a gap, its first wait behind it, count from
    /// before that wait, as they came into the room with it.
    /// </summary>
    private static void NoteSeen(ActivateRandomChildrenTimer timer) {
        var now = Time.time;
        var first = false;
        if (!PlayersSeen.TryGetValue(timer, out var seen)) {
            seen = new Dictionary<GameObject, float>();
            PlayersSeen[timer] = seen;
            first = true;
        }

        var players = PlayerTargetRegistry.GetTrackedPlayers();
        GoneFromSight.Clear();
        foreach (var player in seen.Keys) {
            if (!players.Contains(player)) {
                GoneFromSight.Add(player);
            }
        }

        foreach (var player in GoneFromSight) {
            seen.Remove(player);
        }

        foreach (var player in players) {
            if (!seen.ContainsKey(player)) {
                seen[player] = first ? now - timer.initialDelay : now;
            }
        }
    }

    /// <summary>
    /// Notes each frame whom each timer that keeps a clock for each player sees standing in the room (see
    /// <see cref="NoteSeen"/>), so that a player who comes in or gets up is noted as they do, while the timer waits a
    /// whole round for its next clock (review: noted only at the end of each round, they came to it up to a round late,
    /// and so their first clock too).
    /// </summary>
    private static void NoteSeenEveryFrame() {
        foreach (var timer in PlayersSeen.Keys) {
            NoteSeen(timer);
        }
    }

    /// <summary>
    /// How long a timer that keeps a clock for each player waits in the scene host's game before the next of them
    /// comes (see <see cref="SyncClocks"/>), given what the game rolled, which it waits with no player to keep a clock
    /// for.
    /// </summary>
    private static float UntilNextClock(ActivateRandomChildrenTimer timer, float rolled) {
        var clocks = SyncClocks(timer);
        return clocks.Count > 0 ? Mathf.Max(clocks.Values.Min() - Time.time, 0f) : rolled;
    }

    /// <summary>
    /// Puts the clocks of a timer that keeps a clock for each player right with whom it sees, in the scene host's game.
    /// A player seen standing in the room (see <see cref="NoteSeen"/>) gets a clock, which comes a gap after the
    /// timer's first wait from when they were seen, as the game has it for a player who comes into the room, or a gap
    /// from now for one who has that behind them, and loses it as they no longer stand in the room. A clock that came
    /// while its player was not in its range or had no place it may strike within its reach comes again after another
    /// gap, as the game waits for its player.
    /// </summary>
    /// <returns>The clocks, by player: when each comes.</returns>
    private static Dictionary<GameObject, float> SyncClocks(ActivateRandomChildrenTimer timer) {
        var now = Time.time;
        if (!PlayerClocks.TryGetValue(timer, out var clocks)) {
            clocks = new Dictionary<GameObject, float>();
            PlayerClocks[timer] = clocks;
        }

        var seen = PlayersSeen[timer];
        foreach (var player in clocks.Keys.Where(player => !seen.ContainsKey(player)).ToList()) {
            clocks.Remove(player);
        }

        foreach (var (player, seenAt) in seen) {
            if (clocks.ContainsKey(player)) {
                continue;
            }

            clocks[player] = Mathf.Max(seenAt + timer.initialDelay, now) + Roll(timer);
            Logger.Info(
                $"[Timed picks] '{ScenePath.Get(timer.transform)}' keeps a clock for {DescribePlayer(player)}, " +
                $"which comes in {clocks[player] - now:0.0} s"
            );
        }

        foreach (var (player, at) in clocks.ToList()) {
            if (at <= now && !CanStrikeBy(timer, player)) {
                clocks[player] = now + Roll(timer);
            }
        }

        return clocks;
    }

    /// <summary>
    /// Starts the clocks of a timer that keeps a clock for each player as this game, the scene host's, first picks for
    /// it with another player in the room, at the end of a gap of the game's own that it waited before the other came
    /// in or before this game ran the room: the clock of this game's own player, which that gap was for, comes now
    /// (review: with the clocks started only after it, that strike was dropped, and its player was struck at up to two
    /// gaps later).
    /// </summary>
    private static void StartClocks(ActivateRandomChildrenTimer timer) {
        var clocks = SyncClocks(timer);
        if (HeroController.SilentInstance is { } hero && clocks.ContainsKey(hero.gameObject)) {
            clocks[hero.gameObject] = Time.time;
        }
    }

    /// <summary>
    /// The player standing in the room whose clock came first of those that came for a timer that keeps a clock for
    /// each player, among the players it may strike by now; null for none.
    /// </summary>
    private static GameObject? DueClock(ActivateRandomChildrenTimer timer) {
        var clocks = PlayerClocks[timer];
        var now = Time.time;
        GameObject? due = null;
        var dueAt = float.MaxValue;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (clocks.TryGetValue(player, out var at) && at <= now && at < dueAt && CanStrikeBy(timer, player)) {
                due = player;
                dueAt = at;
            }
        }

        return due;
    }

    /// <summary>
    /// Begins again, as a timer that keeps a clock for each player struck in the scene host's game, the clock of the
    /// player it struck by and those of the other players standing in what each place it switched on hurts (see
    /// <see cref="HurtAreaOf"/>), each to come after a gap rolled as the game rolls one.
    /// </summary>
    /// <returns>Whose clocks began again and when they come, for the log.</returns>
    private static string BeginClocksAgain(ActivateRandomChildrenTimer timer, GameObject struckBy) {
        var now = Time.time;
        var clocks = PlayerClocks[timer];
        clocks[struckBy] = now + Roll(timer);
        var begun = $"{DescribePlayer(struckBy)}'s own, in {clocks[struckBy] - now:0.0} s";
        foreach (var index in PickedChildren) {
            var hurt = HurtAreaOf(timer.transform.GetChild(index));
            foreach (var player in clocks.Keys.Where(player => player != struckBy && IsInArea(player, hurt)).ToList()) {
                clocks[player] = now + Roll(timer);
                begun += $", {DescribePlayer(player)}'s in its blast, in {clocks[player] - now:0.0} s";
            }
        }

        return begun;
    }

    /// <summary>
    /// What a place of a timer hurts players in as it strikes: the box around the shapes under it that hurt players,
    /// not those that hurt creatures alone (DamageEnemies), by their points, as they are off until it strikes. That of
    /// the lightning of the ground is about 11.5 wide and 5.5 high (FsmScan --layout bay_island --region).
    /// </summary>
    private static Rect HurtAreaOf(Transform place) {
        var min = Vector2.positiveInfinity;
        var max = Vector2.negativeInfinity;
        foreach (var shape in place.GetComponentsInChildren<PolygonCollider2D>(true)) {
            if (shape.GetComponent<DamageEnemies>() != null) {
                continue;
            }

            for (var path = 0; path < shape.pathCount; path++) {
                foreach (var point in shape.GetPath(path)) {
                    var at = (Vector2) shape.transform.TransformPoint(point + shape.offset);
                    min = Vector2.Min(min, at);
                    max = Vector2.Max(max, at);
                }
            }
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    /// <summary>
    /// Whether a player stands in a part of the world: their body meets it, or their place is in it for a figure with
    /// its body off.
    /// </summary>
    private static bool IsInArea(GameObject player, Rect area) {
        if (GetBody(player) is not { } body) {
            return area.Contains(player.transform.position);
        }

        var bounds = body.bounds;
        return area.Overlaps(Rect.MinMaxRect(bounds.min.x, bounds.min.y, bounds.max.x, bounds.max.y));
    }

    /// <summary>
    /// A gap of a timer, rolled as the game rolls one.
    /// </summary>
    private static float Roll(ActivateRandomChildrenTimer timer) => timer.delayBetween.GetRandomValue();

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
    /// Whether a part is one of the room itself, which every game has in the same place: in a scene rather than kept
    /// across scenes, like those of the hero and the camera, and not taken from the pool, which each game takes for its
    /// own.
    /// </summary>
    private static bool IsOfTheRoom(Component thing) {
        var scene = thing.gameObject.scene;
        if (!scene.IsValid() || scene.name == "DontDestroyOnLoad") {
            return false;
        }

        for (var part = thing.transform; part != null; part = part.parent) {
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
    /// player in the room, which switches on what the scene host's game tells it (see <see cref="TakeTimedPick"/>); in
    /// the scene host's game, one that keeps a clock for each player only as one came for a player it may strike by,
    /// whom it then strikes by (see <see cref="DueClock"/>). One that looks at nobody and waited for a tick by the time
    /// of the room picks by the dice of that tick.
    /// </summary>
    private static bool StartsPick(ActivateRandomChildrenTimer timer) {
        PickedChildren.Clear();
        _struckBy = null;
        if (TicksWaited.Remove(timer, out var tick)) {
            _ownDice = Random.state;
            _dicedTimer = timer;
            Random.InitState(SeedOf(
                $"{PlaceOf(timer)} pick {tick.Window.ToString(CultureInfo.InvariantCulture)} " +
                tick.Number.ToString(CultureInfo.InvariantCulture)
            ));
            return true;
        }

        if (!LooksAtPlayers(timer) || !PlayerTargetRegistry.IsAnyoneElseHere) {
            return true;
        }

        var role = OwnCreatures.SceneRole?.Invoke();
        if (role == true && HasPlayerClocks(timer)) {
            if (!PlayerClocks.ContainsKey(timer)) {
                StartClocks(timer);
            }

            _struckBy = DueClock(timer);
            return _struckBy != null;
        }

        return role != false;
    }

    /// <summary>
    /// The place of the player a timer strikes by, given that of the game's own player: in the scene host's game, with
    /// another player in the room, that of the player whose clock came (see <see cref="StartsPick"/>) for one that
    /// keeps a clock for each player, and of any player it may strike at (see <see cref="PlayersToStrikeAt"/>) for one
    /// that strikes at one place alone; with none, a place where nothing is within its reach.
    /// </summary>
    private static Vector2 StrikesBy(Vector2 heroPlace, ActivateRandomChildrenTimer timer) {
        if (timer.heroRadius <= Mathf.Epsilon || !PicksForOthers(timer)) {
            return heroPlace;
        }

        if (_struckBy == null) {
            var players = PlayersToStrikeAt(timer);
            if (players.Count == 0) {
                return Vector2.positiveInfinity;
            }

            _struckBy = players[0];
        }

        return _struckBy.transform.position;
    }

    /// <summary>
    /// The players a timer that looks at players may strike at: those standing in the room (see
    /// PlayerTargetRegistry.GetTrackedPlayers) whom it may strike by (see <see cref="CanStrikeBy"/>).
    /// </summary>
    /// <returns>The players, in a list that is filled again next time.</returns>
    private static List<GameObject> PlayersToStrikeAt(ActivateRandomChildrenTimer timer) {
        StrikeCandidates.Clear();
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (CanStrikeBy(timer, player)) {
                StrikeCandidates.Add(player);
            }
        }

        return StrikeCandidates;
    }

    /// <summary>
    /// Whether a timer that looks at players may strike by a player: they are in its range if it has one, and within
    /// its reach of a place it may strike if it strikes by a player, as the game asks of its own player.
    /// </summary>
    private static bool CanStrikeBy(ActivateRandomChildrenTimer timer, GameObject player) {
        return (timer.heroTrigger == null || IsInTracker(timer.heroTrigger, player)) &&
               (timer.heroRadius <= Mathf.Epsilon || HasPlaceWithinReach(timer, player.transform.position));
    }

    /// <summary>
    /// Whether a player is in what a range that the game watches for its own player covers, such as that of a timer or
    /// of a trap bridge: the game's own player as the range has found them, another by their body, or by their place
    /// for a figure with its body off, as the range is switched on.
    /// </summary>
    private static bool IsInTracker(TrackTriggerObjects range, GameObject player) {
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
    /// looks at players, told to the members in the room; one that keeps a clock for each player begins clocks again
    /// (see <see cref="BeginClocksAgain"/>), the one that came even when it switched on nothing new.
    /// </summary>
    private static void EndPick(ActivateRandomChildrenTimer timer) {
        var diced = _dicedTimer == timer;
        if (diced) {
            Random.state = _ownDice;
            _dicedTimer = null;
        }

        if (!PlayerTargetRegistry.IsAnyoneElseHere) {
            return;
        }

        if (PicksForOthers(timer)) {
            var clocks = HasPlayerClocks(timer);
            var by = _struckBy == null ? ""
                : clocks ? $" by {DescribePlayer(_struckBy)}'s clock (clocks begun again: " +
                           $"{BeginClocksAgain(timer, _struckBy)})"
                : $" by {DescribePlayer(_struckBy)}";
            if (PickedChildren.Count > 0) {
                Logger.Info(
                    $"[Timed picks] '{ScenePath.Get(timer.transform)}' struck{by}: " +
                    $"{DescribePicked(timer.transform, PickedChildren)}, told to the room"
                );
                TellsTimedPick?.Invoke(timer.gameObject, [.. PickedChildren]);
            } else if (clocks) {
                Logger.Info($"[Timed picks] '{ScenePath.Get(timer.transform)}' struck{by} at a place still striking");
            }
        } else if (diced && PickedChildren.Count > 0) {
            Logger.Info(
                $"[Timed picks] '{ScenePath.Get(timer.transform)}' picked by the time of the room: " +
                DescribePicked(timer.transform, PickedChildren)
            );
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
