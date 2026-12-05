using System;
using System.Collections.Generic;
using System.Globalization;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things that creatures throw, under the same name in every game: a ball that bursts into caltrops, a javelin
/// that sticks in a wall, a bell that a player can knock away. Each game made its own of what a creature threw, from
/// the same throw, and after that each went its own way: it burst on that game's own player, scattered with that game's
/// own dice and was knocked away by that game's own player, and by the copies of the partner's swing as well. So the
/// caltrops lay in other places in the two games, and a player walked over them unharmed in the other's game and was
/// hurt by ones that the other could not see (USER 10-12).
///
/// A thing gets its name, its key, as it comes out of the pool, before it is switched on, the same in every game with
/// no word between them: what a creature that every game runs by itself throws is named after the creature, the action
/// that throws it and how many times that threw (see SharedDice.NextOwnThrowKey), and what it throws on a clock while
/// its state lasts after the run, in the order it is thrown (see <see cref="Series"/>); what a machine of the room
/// throws in a round of the scene host's is named after the round (see <see cref="RoundThrows"/>); and what a named
/// thing throws in turn is named after it, by what it is and how many of those it threw before. With the name the
/// games share
/// - the dice: everything that a named thing rolls - where it scatters what it bursts into, how long it lies, how high
///   it bounces - comes from its name, rather than from each game's own dice (see SharedDice and CoopHits), so every
///   game rolls the same;
/// - the player it goes after: the one the creature that threw it went after, and from then on whoever touched it last,
///   but for the player of a game whom a part of it holds in a catch there (see <see cref="TurnTo"/>);
/// - what the players do to it: a player who strikes it, touches it or is hurt by it plays that in their own game at
///   once and sends it under its name, and the other game does the same to its own where that one is (CoopHits). The
///   partner's swing as it is shown here does not touch it;
/// - its catches: the game of the player that it caught plays the catch to its end and tells the others, which play it
///   on the figure of that player (CoopHits.ThrownCatches).
/// A thing thrown before a player came into the room has no twin in that player's game.
///
/// That it happened is shared, not where: put where it was in the game of the player it burst on, the twin jumped there
/// first, a word on the network late (USER 12-01 "很多不一定要精准到一定要挪到当时房主的角度之类的程度，比如说受击，比如说怪扔出去的东西砸
/// 到人之类的"; "着重于演出的，就并不需要卡的这么死").
/// </summary>
internal static class ThrownThings {
    /// <summary>
    /// What a throw says of the player it goes after when that is the player of the game that threw it.
    /// </summary>
    public const ushort ThrowersPlayer = ushort.MaxValue;

    /// <summary>
    /// What a throw says of the player it goes after when it goes after no one.
    /// </summary>
    public const ushort NoPlayer = ushort.MaxValue - 1;

    /// <summary>
    /// What starts a path that names a thrown thing rather than an object of a scene (see
    /// <see cref="PathOf(GameObject)"/>).
    /// </summary>
    private const char PathStart = '#';

    /// <summary>
    /// What stands between the key of a thrown thing and the path of one of its parts under it.
    /// </summary>
    private const char PartStart = '|';

    /// <summary>
    /// The thrown things with a name, by their keys.
    /// </summary>
    private static readonly Dictionary<string, ThrownMark> ByKey = new();

    /// <summary>
    /// The names that the next things coming out of the pool are given, or null.
    /// </summary>
    private static Pending? _pending;

    /// <summary>
    /// The named things that were switched off in the frame that they were named in, which keep their names if they are
    /// on again in it (see <see cref="OnSwitchedOff"/>).
    /// </summary>
    private static readonly List<ThrownMark> SwitchedOff = [];

    /// <summary>
    /// What a throw says of the player a thing goes after: the player's own number, <see cref="ThrowersPlayer"/> or
    /// <see cref="NoPlayer"/> (set by CoopHits).
    /// </summary>
    public static Func<GameObject?, ushort>? CodeOf { get; set; }

    /// <summary>
    /// The figure of the player that a throw says a thing goes after, by what it says and who threw it, or null for no
    /// one (set by CoopHits).
    /// </summary>
    public static Func<ushort, ushort, GameObject?>? FigureOf { get; set; }

    /// <summary>
    /// The round of the scene host's that a machine of the room with a state machine is in, as every game has it,
    /// whose throws are named after it (set by CoopSave, see CoopSave.PacedMachines); null for a machine in no such
    /// round.
    /// </summary>
    public static Func<HutongGames.PlayMaker.Fsm, RoundThrows?>? RoundOf { get; set; }

    /// <summary>
    /// Told of a thing as its name is taken off, as it goes back into the pool or is gone (see <see cref="Forget"/>;
    /// set by CoopHits, which lets this game's player back into a catch of another player that it played).
    /// </summary>
    public static Action<ThrownMark>? Forgetting { get; set; }

    /// <summary>
    /// How many thrown things have a name now.
    /// </summary>
    public static int Count => ByKey.Count;

    /// <summary>
    /// Whether a prefab is something that is named when it is thrown: something that can be touched, which a sound or a
    /// puff of dust cannot, and not a creature.
    /// </summary>
    public static bool CanBeThrown(GameObject prefab) {
        return prefab.GetComponentInChildren<Collider2D>(true) != null &&
               prefab.GetComponentInChildren<HealthManager>(true) == null;
    }

    /// <summary>
    /// The mark of the named thrown thing that an object is, or is a part of.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="mark">The mark.</param>
    /// <returns>Whether the object is, or is a part of, a named thrown thing.</returns>
    public static bool TryGetMark(GameObject? gameObject, out ThrownMark mark) {
        mark = null!;
        if (ByKey.Count == 0 || gameObject == null) {
            return false;
        }

        var found = gameObject.GetComponentInParent<ThrownMark>(true);
        if (found == null || found.Key == null) {
            return false;
        }

        mark = found;
        return true;
    }

    /// <summary>
    /// Whether an object is, or is a part of, a named thrown thing.
    /// </summary>
    public static bool IsThrown(GameObject? gameObject) {
        return TryGetMark(gameObject, out _);
    }

    /// <summary>
    /// Whether a path names a thrown thing (see <see cref="PathOf(GameObject)"/>).
    /// </summary>
    public static bool IsPath(string path) {
        return path.Length > 0 && path[0] == PathStart;
    }

    /// <summary>
    /// The path that names an object of a thrown thing in every game.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <returns>The path, or null if the object is not a part of a named thrown thing.</returns>
    public static string? PathOf(GameObject gameObject) {
        return TryGetMark(gameObject, out var mark) ? PathOf(mark.Key!, mark, gameObject) : null;
    }

    /// <summary>
    /// The path that names an object of a thrown thing in every game: the key of the thing and the path of the object
    /// under it. Taken apart again by <see cref="Find"/>.
    /// </summary>
    /// <param name="key">The key of the thing, as it was when the player did what the path goes with.</param>
    /// <param name="mark">The mark of the thing.</param>
    /// <param name="part">The object of the thing.</param>
    public static string PathOf(string key, ThrownMark mark, GameObject part) {
        return $"{PathStart}{key}{PartStart}{ScenePath.GetUnder(mark.transform, part.transform)}";
    }

    /// <summary>
    /// The part of a path that names a thrown thing, without the object under it (see
    /// <see cref="PathOf(string, ThrownMark, GameObject)"/>).
    /// </summary>
    public static string ThingOf(string path) {
        var partStart = path.IndexOf(PartStart);
        return partStart < 0 ? path : path.Substring(0, partStart);
    }

    /// <summary>
    /// Finds the object of a thrown thing that a path names (see <see cref="PathOf(string, ThrownMark, GameObject)"/>).
    /// </summary>
    /// <returns>The object, or null if no thrown thing here has that name.</returns>
    public static GameObject? Find(string path) {
        var partStart = path.IndexOf(PartStart);
        if (!IsPath(path) || partStart < 0 || !ByKey.TryGetValue(path.Substring(1, partStart - 1), out var mark) ||
            mark == null) {
            return null;
        }

        var part = path.Substring(partStart + 1);
        if (part.Length == 0) {
            return mark.gameObject;
        }

        var found = mark.transform.Find(part);
        return found == null ? null : found.gameObject;
    }

    /// <summary>
    /// Has a thrown thing go after a player from now on, in what it does now as well: the player who struck it,
    /// touched it or was hurt by it, or whom the scene host's game picked for it (CoopHits.Chasers).
    ///
    /// Not away from this game's player while a part of it holds them in a catch (see <see cref="HoldsLocalPlayer"/>),
    /// whoever touches or strikes it in another game meanwhile: what it does to the player it caught works on them, as
    /// in the game's own, whomever it went after before (USER 12-05 "螺抓住我，它都不是怪身上的东西了凭啥跟着怪的目标走",
    /// "而且螺本身并没有追谁这一说吧"). The big drilling shell, turned to the partner's figure by a touch and a strike of
    /// theirs that came as it drilled this game's player, went and drilled that figure in both games, gone from the
    /// player it hurt at once (USER 12-05 "那个螺钻到我，按照之前的感觉来说螺似乎没有那么快消失"; the user's log,
    /// 20:47:41.323, and Luminary's, 20:47:41.819).
    /// </summary>
    /// <param name="mark">The mark of the thing.</param>
    /// <param name="player">The player, or null for no one.</param>
    public static void TurnTo(ThrownMark mark, GameObject? player) {
        // Not to a player whom nothing goes after now, like one who lies down (see GamePatcher.MayTurnTo)
        if (player != null && !GamePatcher.MayTurnTo(mark.gameObject, player)) {
            return;
        }

        if (HoldsLocalPlayer(mark, out var hero) && player != hero) {
            Logger.Info(
                $"[Thrown] Kept '{mark.name}' on the local player, whom it holds in a catch, rather than turned to " +
                $"{(player == null ? "no one" : $"'{player.name}'")}"
            );
            return;
        }

        mark.Target = player;
        GamePatcher.AimThrownAt(mark.Owners, player);
        GamePatcher.PointThrownNow(mark.gameObject);
    }

    /// <summary>
    /// Whether a part of a thrown thing holds this game's player in a catch (see CoopSave.CatcherOf).
    /// </summary>
    /// <param name="mark">The mark of the thing.</param>
    /// <param name="hero">The object of this game's player, or null if there is none.</param>
    private static bool HoldsLocalPlayer(ThrownMark mark, out GameObject? hero) {
        hero = null;
        if (HeroController.SilentInstance is not { } controller || controller == null) {
            return false;
        }

        hero = controller.gameObject;
        return CoopSave.CatcherOf(controller) is { } catcher && catcher.transform.IsChildOf(mark.transform);
    }

    /// <summary>
    /// Has what an action of a creature that every game runs by itself throws as it starts named alike in every game,
    /// each game naming its own throw, with no word between them (see SharedDice.NextOwnThrowKey): a player that one
    /// of them hurts or strikes is told to the others by the name.
    /// </summary>
    /// <param name="key">The name of the thing (see SharedDice.NextOwnThrowKey).</param>
    /// <param name="prefab">What it throws.</param>
    /// <param name="target">The player the creature goes after.</param>
    /// <returns>What stops the naming once the thing is out.</returns>
    public static IDisposable ExpectOwnThrow(string key, GameObject prefab, GameObject? target) {
        var named = false;
        return Begin(new Pending(prefab, target, () => {
            if (named) {
                return null;
            }

            named = true;
            return $"{key}/{prefab.name}";
        }));
    }

    /// <summary>
    /// Has what a named thrown thing throws in turn named after it, which every game does alike.
    /// </summary>
    /// <param name="parent">The mark of the thing that throws.</param>
    /// <param name="prefab">What it throws.</param>
    /// <returns>What stops the naming once the throw is over.</returns>
    public static IDisposable ExpectChild(ThrownMark parent, GameObject prefab) {
        return Begin(new Pending(prefab, parent.Target, () => parent.NextChildKey(prefab.name)));
    }

    /// <summary>
    /// Has what a machine of the room throws in a round of the scene host's named after the round, which every game
    /// does alike: the fireballs of a room lantern. It goes after no one in particular until the scene host's game
    /// picks a player for it (CoopHits.Chasers).
    /// </summary>
    /// <param name="round">The round.</param>
    /// <param name="prefab">What it throws.</param>
    /// <returns>What stops the naming once the throw is over.</returns>
    public static IDisposable ExpectRoundThrow(RoundThrows round, GameObject prefab) {
        return Begin(new Pending(prefab, null, () => round.NextKey(prefab.name)));
    }

    /// <summary>
    /// Has the next thing of a prefab that comes out of the pool named with the next name of a run.
    /// </summary>
    /// <param name="series">The names of the run.</param>
    /// <param name="prefab">What the run throws.</param>
    /// <returns>What stops the naming once the thing is out.</returns>
    public static IDisposable ExpectSeries(Series series, GameObject prefab) {
        return Begin(new Pending(prefab, series.Target, series.NextKey));
    }

    /// <summary>
    /// Gives a thing that is coming out of the pool the name waiting for it, before it is switched on and its state
    /// machines begin - and roll.
    /// </summary>
    /// <param name="gameObject">The thing.</param>
    public static void OnActivating(GameObject gameObject) {
        // One that went back into the pool in the frame that it was named in, and comes out again in it
        if (SwitchedOff.Count > 0 && gameObject != null && gameObject.TryGetComponent<ThrownMark>(out var back) &&
            SwitchedOff.Remove(back)) {
            Forget(back);
        }

        if (_pending is not { } pending || gameObject == null || !pending.Matches(gameObject) ||
            pending.NextKey() is not { } key) {
            return;
        }

        var mark = gameObject.GetComponent<ThrownMark>();
        if (mark == null) {
            mark = gameObject.AddComponent<ThrownMark>();
        } else if (mark.Key != null) {
            Forget(mark);
        }

        if (ByKey.TryGetValue(key, out var other) && other != null && other != mark) {
            Forget(other);
        }

        mark.Begin(key, pending.Target, OwnCreatures.TargetSeen?.Place);
        ByKey[key] = mark;
        GamePatcher.AimThrownAt(mark.Owners, pending.Target);
        if (mark.LooksWhere != null) {
            _lookedWhereIn = Time.frameCount;
        }
    }

    /// <summary>
    /// How many frames after a thing is thrown its first looks at the player come, as its state machines start: in the
    /// frame that it is thrown in, or in the next one, where they wait a frame first.
    /// </summary>
    private const int FirstLookFrames = 2;

    /// <summary>
    /// The frame in which a thing was last thrown that looks where another game had the player (see
    /// <see cref="LookOf"/>), or a frame before the first one.
    /// </summary>
    private static int _lookedWhereIn = int.MinValue / 2;

    /// <summary>
    /// The stand-in for the player that a thrown thing looks at (see <see cref="LookOf"/>), made once.
    /// </summary>
    private static GameObject? _lookThere;

    /// <summary>
    /// The stand-in for the player that a thrown thing goes after, where another game had them as it took the step that
    /// the creature threw the thing in (see OwnCreatures.TargetThere), for the first looks of the thing itself at where
    /// they are, or null for anything else. The sickles that the white stag calls up round the player keep as far from
    /// them, as they come up, as they found that they were as they started: the stag put them round where the player
    /// was in the scene host's game, and they found that they were otherwise away from where this game had them by then
    /// (USER 12-01 "第7个boss召唤的轮环和我这边的位置不一样，似乎差的有点大").
    /// </summary>
    /// <param name="looker">The object that looks.</param>
    public static GameObject? LookOf(GameObject looker) {
        if (Time.frameCount - _lookedWhereIn > FirstLookFrames || !TryGetMark(looker, out var mark) ||
            mark.LooksWhere is not { } place || Time.frameCount - mark.NamedIn > FirstLookFrames) {
            return null;
        }

        if (_lookThere == null) {
            _lookThere = new GameObject("Where another game had the player for a thing thrown");
            UnityEngine.Object.DontDestroyOnLoad(_lookThere);
        }

        _lookThere.transform.position = place;
        return _lookThere;
    }

    /// <summary>
    /// Takes the name off a thing that is switched off, as it is when it goes back into the pool, but for one that is
    /// on again in the frame that it was named in: the flyer of the coral tower that throws from afar switches what it
    /// throws off and on again as it throws it, to start its state machine with how fast it goes, and what it threw had
    /// no name from then on. Struck back at the flyer by the user, it hurt the flyer in the user's game alone (both
    /// logs of 11-29, 19:58:23.648).
    /// </summary>
    /// <param name="mark">The mark of the thing.</param>
    public static void OnSwitchedOff(ThrownMark mark) {
        if (mark.Key != null && mark.NamedIn == Time.frameCount) {
            SwitchedOff.Add(mark);
        } else {
            Forget(mark);
        }
    }

    /// <summary>
    /// Takes the names off the things that were switched off in the frame that they were named in, and are off still.
    /// </summary>
    public static void ForgetSwitchedOff() {
        foreach (var mark in SwitchedOff) {
            if (mark != null && !mark.gameObject.activeInHierarchy) {
                Forget(mark);
            }
        }

        SwitchedOff.Clear();
    }

    /// <summary>
    /// Takes the name off a thing that goes back into the pool or is gone.
    /// </summary>
    /// <param name="mark">The mark of the thing.</param>
    public static void Forget(ThrownMark mark) {
        if (mark.Key is not { } key) {
            return;
        }

        Forgetting?.Invoke(mark);
        if (ByKey.TryGetValue(key, out var named) && named == mark) {
            ByKey.Remove(key);
        }

        mark.End();
        if (mark != null) {
            GamePatcher.AimThrownAt(mark.Owners, null);
        }
    }

    /// <summary>
    /// Does something with the dice of a named thing, and hands the game back its own.
    /// </summary>
    /// <param name="seed">The dice of the thing for this roll.</param>
    /// <param name="action">What rolls.</param>
    public static void Rolling(int seed, Action action) {
        var own = Random.state;
        Random.InitState(seed);
        try {
            action();
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// The dice for a roll of a thrown thing: from its key, what rolls and how many times it rolled before (32-bit
    /// FNV-1a, which is the same in every game).
    /// </summary>
    public static int Seed(string key, int roller, int times) {
        unchecked {
            var hash = StableHash.Add(StableHash.Start, key);
            hash = StableHash.Add(hash, (uint) roller);
            hash = StableHash.Add(hash, (uint) times);
            return (int) hash;
        }
    }

    /// <summary>
    /// Has names wait for the next things that come out of the pool, until what is returned is disposed of.
    /// </summary>
    private static IDisposable Begin(Pending pending) {
        var last = _pending;
        _pending = pending;
        return new Ending(() => _pending = last);
    }

    /// <summary>
    /// The names of what an action of a creature throws on a clock in a run of its state: a spray of spit, a cloud of
    /// bubbles, bombs along a charge. Each game names the things in the order the action throws them, which the dice
    /// that the games share for the run keep the same (see <see cref="TimedThrows"/>).
    /// </summary>
    /// <param name="name">The name of the run, the same in every game.</param>
    /// <param name="target">The player here that the things go after, or null for no one.</param>
    public sealed class Series(string name, GameObject? target) {
        public readonly GameObject? Target = target;

        /// <summary>
        /// How many things the run named so far.
        /// </summary>
        private int _count;

        /// <summary>
        /// The name of the next thing the run throws.
        /// </summary>
        public string NextKey() {
            return name + "." + (_count++).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The names of what a machine of the room throws in one round of the scene host's (see
    /// <see cref="ExpectRoundThrow"/>): the number of the host's word for the round, then what it is and how many of
    /// those it threw before in the round. With no '|' in them, which starts the path of a part (see
    /// <see cref="Find"/>).
    /// </summary>
    /// <param name="sequence">The number of the scene host's word for the round.</param>
    public sealed class RoundThrows(ulong sequence) {
        private readonly string _keyStart = "m." + sequence.ToString("x", CultureInfo.InvariantCulture);

        /// <summary>
        /// How many of each kind of thing it threw in the round, by name.
        /// </summary>
        private readonly Dictionary<string, int> _thrown = new();

        /// <summary>
        /// The name of the next thing of a kind that the machine throws in the round.
        /// </summary>
        public string NextKey(string prefabName) {
            _thrown.TryGetValue(prefabName, out var times);
            _thrown[prefabName] = times + 1;
            return $"{_keyStart}/{prefabName}#{times}";
        }
    }

    /// <summary>
    /// Names that wait for the things of one prefab that come out of the pool next.
    /// </summary>
    private sealed class Pending(GameObject prefab, GameObject? target, Func<string?> nextKey) {
        private readonly string _prefabName = prefab.name;
        public readonly GameObject? Target = target;

        /// <summary>
        /// Whether a thing coming out of the pool is one of the prefab, rather than something else that comes out of it
        /// meanwhile. The pool makes its things as copies of the prefab, named after it.
        /// </summary>
        public bool Matches(GameObject gameObject) {
            var name = gameObject.name;
            return name == _prefabName || name.StartsWith(_prefabName + "(Clone)", StringComparison.Ordinal);
        }

        /// <summary>
        /// The next name, or null if there are no more.
        /// </summary>
        public string? NextKey() {
            return nextKey();
        }
    }

    /// <summary>
    /// Does something once it is disposed of.
    /// </summary>
    private sealed class Ending(Action end) : IDisposable {
        private Action? _end = end;

        public void Dispose() {
            _end?.Invoke();
            _end = null;
        }
    }
}

/// <summary>
/// The name of a thrown thing (see <see cref="ThrownThings"/>), on the thing, with how many times it threw something in
/// turn and rolled, which the dice of its next throw and roll go by. A thing of the pool keeps its mark when it goes
/// back, and has its name taken off as it is switched off (see ThrownThings.OnSwitchedOff).
/// </summary>
internal sealed class ThrownMark : MonoBehaviour {
    /// <summary>
    /// What a bounce of the thing is counted under among its rolls.
    /// </summary>
    public const int BounceRoller = 0x0b0c0e;

    /// <summary>
    /// The key of the thing, or null while it has none.
    /// </summary>
    public string? Key { get; private set; }

    /// <summary>
    /// The frame in which the thing got its name.
    /// </summary>
    public int NamedIn { get; private set; }

    /// <summary>
    /// The player the thing goes after, or null for no one.
    /// </summary>
    public GameObject? Target { get; set; }

    /// <summary>
    /// Where the first looks of the thing have that player, thrown in a step that another game took (see
    /// ThrownThings.LookOf), or null for where they are here.
    /// </summary>
    public Vector3? LooksWhere { get; private set; }

    /// <summary>
    /// Whether the thing goes after a player by itself, as it was seen to start its chase (CoopHits.Chasers): its
    /// ranges then ask about the player it goes after alone.
    /// </summary>
    public bool Chasing { get; set; }

    /// <summary>
    /// Whether the scene host's game told this game of the thing's chase (CoopHits.Chasers): its steps then wait here
    /// for the host's word.
    /// </summary>
    public bool ToldChase { get; set; }

    /// <summary>
    /// The state that the thing waits here to go into for the scene host's word (CoopHits.Chasers), or null: it stays
    /// in the state it is in until the word comes, or until this game runs the room.
    /// </summary>
    public string? HeldStep { get; set; }

    /// <summary>
    /// How many of each kind of thing it threw in turn, by name.
    /// </summary>
    private readonly Dictionary<string, int> _thrown = new();

    /// <summary>
    /// How many times each of its actions rolled, by what the action is (see SharedDice).
    /// </summary>
    private readonly Dictionary<int, int> _rolls = new();

    /// <summary>
    /// The parts of the thing that are asked whom they go after, found once: a thing of the pool keeps its parts.
    /// </summary>
    private int[]? _owners;

    /// <summary>
    /// The parts of the thing that are asked whom they go after, by instance ID (see GamePatcher.AimThrownAt).
    /// </summary>
    public int[] Owners => _owners ??= GamePatcher.ThrownTargetOwners(gameObject);

    /// <summary>
    /// Gives the thing a name.
    /// </summary>
    public void Begin(string key, GameObject? target, Vector3? looksWhere) {
        Key = key;
        NamedIn = Time.frameCount;
        Target = target;
        LooksWhere = looksWhere;
        Chasing = false;
        ToldChase = false;
        HeldStep = null;
        _thrown.Clear();
        _rolls.Clear();
    }

    /// <summary>
    /// Takes the name off the thing.
    /// </summary>
    public void End() {
        Key = null;
        Target = null;
        Chasing = false;
        ToldChase = false;
        HeldStep = null;
    }

    /// <summary>
    /// The name of the next thing of a kind that this thing throws.
    /// </summary>
    public string NextChildKey(string prefabName) {
        _thrown.TryGetValue(prefabName, out var times);
        _thrown[prefabName] = times + 1;
        return $"{Key}/{prefabName}#{times}";
    }

    /// <summary>
    /// The dice for the next roll of something of the thing.
    /// </summary>
    /// <param name="roller">What rolls, the same in every game.</param>
    public int NextRoll(int roller) {
        _rolls.TryGetValue(roller, out var times);
        _rolls[roller] = times + 1;
        return ThrownThings.Seed(Key ?? "", roller, times);
    }

    /// <summary>
    /// The dice for the next bounce of the thing.
    /// </summary>
    public int NextBounce() {
        return NextRoll(BounceRoller);
    }

    private void OnDisable() {
        ThrownThings.OnSwitchedOff(this);
    }

    private void OnDestroy() {
        ThrownThings.Forget(this);
    }
}
