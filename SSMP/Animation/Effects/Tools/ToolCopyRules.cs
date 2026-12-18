using System.Collections.Generic;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Which things of the tools are copied for the partner, and which changes of their state machines only the thrower's
/// game can know of. A copy runs by itself whatever goes the same way on both screens - flying, bouncing off the walls
/// of the room, timers - and takes from the thrower's game what depends on anything else: an enemy it touched, an
/// attack that hit it, a limit of the thrower's that broke it. Those changes go from the thrower's game as they happen,
/// and a copy never makes them itself, but for breaking as it hurts the local player (see <see cref="GetBreakOnHurt"/>)
/// and for being taken by them (see <see cref="GetTakeRule"/>).
/// </summary>
internal static class ToolCopyRules {
    /// <summary>
    /// The tools whose thrown things are copied, by the name of the tool.
    /// </summary>
    public static readonly HashSet<string> ThrownTools = [
        "Straight Pin",
        "Sting Shard",
        "Curve Claws",
        "Curve Claws Upgraded",
        "Conch Drill",
        "Cogwork Saw",
        "Pimpilo",
        "Dustpilo",
        "Lightning Rod",
        "Shakra Ring",
        "Cogwork Flier"
    ];

    /// <summary>
    /// The things that the hero's own handling of their tools spawns, rather than throws, that are copied, by the name
    /// of their prefab: what those tools shoot, set down or leave behind, and the effects they make around the hero;
    /// and what the hero spawns with a tool on as they are hurt, the crystal that forms where they were hurt; and what
    /// the hero's tools throw themselves rather than the hero: the three pins, the tacks and the long pin; and the lure
    /// of the linecaster, which the others see (USER 12-16 "感觉饵可以看得到"). Not the
    /// white glow of a big moment ("White Flash R"), which a tool lets out as it fires: it is a light larger than the
    /// whole view, for the screen of the player who used it, and washed over the screen of whoever watched (USER 11-16
    /// "不是的，是很大一片闪光，没有只在角色身上", of the one of a bind).
    /// </summary>
    public static readonly HashSet<string> HeroToolSpawns = [
        "WebShot Bullet",
        "WebShot Bullet A",
        "WebShot Casing F",
        "WebShot Casing A",
        "WebShot Casing W",
        "Geo Small Projectile",
        "Tool Lightning Rod",
        "Silk Snare",
        "Silk Snare Poison",
        "Silk Snare Cartridge",
        "Silk Snare Set Effect",
        "Silk Snare Set Effect Poison Variant",
        "Weaver_snare_dive_effect",
        "Weaver_snare_dive_effect_poison",
        "Tool SyringeEmpty",
        "Drill Down Black Rock Hit",
        "Blue_Health_Overblue_burst",
        "Soft Land Effect",
        "Jump Effects",
        "Flint Effects",
        "Flint Effects Poison",
        "Revenge Crystal Hornet",
        "Tool TriPin",
        "Tool Tack",
        "Fisherpin",
        "Linecaster Lure"
    ];

    /// <summary>
    /// The things that a followed thing of a tool lets out, by the name of their prefab, which are followed too: what
    /// the lure of the linecaster reels in, and what that comes out as or drops as it is struck - the rosaries, the
    /// shell shards and the lava rock. What is caught is the catcher's: the others see it but can't pick it up, and see
    /// no glow on it (USER 12-16 "钓上来的东西可不可以搞成另一边看得到但是不能拾取，只能拾取自己的，在另一边也不用亮光了";
    /// the money and the items too: "跟鱼一样"). The stones and the lava rock come out in every game as the game has
    /// them ("至于钓上来其他的熔岩块石头之类的不是鱼的就正常放出来"): see <see cref="ReelbugState.GoesOwnWay"/> and
    /// <see cref="AsInTheGame"/>.
    /// </summary>
    public static readonly HashSet<string> LetOutByTracked = [
        "Reelbug Enemy",
        "Geo Small",
        "Geo Large",
        "Geo Large Smooth",
        "Shell Shard 01",
        "Shell Shard 02",
        "DF Lava Rock FromScenery"
    ];

    /// <summary>
    /// The things whose copies are as the game has the thing rather than only shown, by the name of their prefab: the
    /// copy hurts the local player as the thing does, is drawn as it is rather than faint, breaks as the game breaks
    /// it, and goes when it is done, by itself, rather than when the thrower's thing goes. Its hits on creatures still
    /// only show, as the thrower's game strikes with its own. The lava rock that a player fishes up flies at whoever is
    /// near in every game, and bursts in each as it lies there long enough or hits someone there.
    /// </summary>
    public static readonly HashSet<string> AsInTheGame = [
        "DF Lava Rock FromScenery"
    ];

    /// <summary>
    /// The things whose size, facing and depth are rolled by their state machine as it starts, by the name of their
    /// prefab: the copy comes out at those of the thrower's, which come with it, and its state machine leaves them be.
    /// Where a change of state turns the thing later, the copy takes the facing of the thrower's that comes with the
    /// change (see <see cref="ToolSnapshot.ApplyTo"/>).
    /// </summary>
    private static readonly HashSet<string> StartLookFromThrower = [
        "Tool Tack",
        "Reelbug Enemy"
    ];

    /// <summary>
    /// Whether the state machines of a copied thing leave the size, facing and depth that the copy comes out at as
    /// they start (see <see cref="StartLookFromThrower"/>).
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    public static bool KeepsStartLook(string prefabName) {
        return StartLookFromThrower.Contains(prefabName);
    }

    /// <summary>
    /// The things that stay with the hero while they last, by the name of their prefab, which the copy does with the
    /// character of the thrower.
    /// </summary>
    public static readonly HashSet<string> FollowsHero = [
        "Silk Snare Set Effect",
        "Silk Snare Set Effect Poison Variant",
        "Weaver_snare_dive_effect",
        "Weaver_snare_dive_effect_poison",
        "Blue_Health_Overblue_burst"
    ];

    /// <summary>
    /// The things that the game's own code spawns for what the hero wears, rather than their handling of their tools,
    /// that are copied, by the name of their prefab: the wisps that the lantern sends at the enemies near the hero, and
    /// the silk bundles that a blow of the reaper crest in its state flings out of an enemy (HealthManager.TakeDamage;
    /// only for a blow of the hero's own, as one replayed for another player makes no silk, see CoopHits). The others
    /// see the bundles (USER 12-17 "都加"), and any player can take one (see <see cref="TakenByAnyone"/>).
    /// </summary>
    public static readonly HashSet<string> WornSpawns = [
        "Hero Wisp Fireball",
        ReaperBundleName
    ];

    /// <summary>
    /// The name of the silk bundle of the reaper crest.
    /// </summary>
    public const string ReaperBundleName = "Reaper Silk Bundle";

    /// <summary>
    /// The events of the bombs that come from anything but the room: an enemy, the attacks that knock them about, or a
    /// boss or a hazard that blows them up or away.
    /// </summary>
    private static readonly HashSet<string> BombEvents = [
        "ENEMY",
        "INSTA EXPLODE",
        "TINK DOWN L",
        "TINK DOWN R",
        "TINK LEFT",
        "TINK RIGHT",
        "TINK UP",
        "TORNADO",
        "SWALLOW",
        "DISABLE"
    ];

    /// <summary>
    /// The events that only the thrower's game can know of, by the name of the prefab of the thing and the name of its
    /// state machine.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, HashSet<string>>> ThrowerEvents = new() {
        ["Tool Barb"] = new() {
            ["Control"] = [
                "SPRING",
                "TINK",
                "TINK DOWN",
                "BREAK",
                "PROJECTILE",
                "TORNADO",
                "LAVA",
                "BREAK HERO PROJECTILE"
            ]
        },
        ["Hero Conch Projectile"] = new() {
            ["Control"] = [
                "BREAK",
                "TORNADO",
                "BOUNCE TINKED DOWN",
                "BOUNCE TINKED UP",
                "BOUNCE TINKED LEFT",
                "BOUNCE TINKED RIGHT",
                "TINK UP",
                "TINK DOWN",
                "TINK LEFT",
                "TINK RIGHT"
            ]
        },
        ["Tool Wheel"] = new() {
            ["Control"] = ["BREAK", "TORNADO", "LAVA", "SPIKES"],
            ["Damage Slowdown"] = ["HIT LANDED"],
            ["Tink React"] = ["TINK DOWN", "TINK LEFT", "TINK RIGHT", "TINK UP"]
        },
        ["Tool Bomb"] = new() {
            ["Control"] = BombEvents
        },
        ["Tool Dust Bomb New"] = new() {
            ["Control"] = BombEvents
        },
        ["Tool Lightning Bola"] = new() {
            ["Control"] = ["DAMAGED ENEMY", "BREAK", "SWALLOW", "TORNADO"]
        },
        ["Tool Lightning Rod"] = new() {
            ["Control"] = ["NAIL STRIKE", "TORNADO", "LAVA"]
        },
        ["WebShot Bullet"] = new() {
            ["Break On Tink"] = ["DAMAGER TINKED"]
        },
        ["WebShot Bullet A"] = new() {
            ["Break On Tink"] = ["DAMAGER TINKED"]
        },
        // An enemy that it strikes, an attack or another tack that knocks it, another tack of the same player's that
        // struck, the thrower's limit, the thrower's game ending it, ants, the thrower's touch and a shake of the
        // thrower's screen, a wind, lava and a hazard
        ["Tool Tack"] = new() {
            ["Control"] = [
                "HIT ENEMY",
                "TINK",
                "TACK DEALT DAMAGE",
                "LIMITED",
                "END",
                "ANTS",
                "HERO TOUCH",
                "SHAKE",
                "TORNADO",
                "LAVA",
                "BREAK HERO PROJECTILE",
                "BREAK"
            ]
        },
        // An enemy that came near, the thrower's own attack, one crystal too many of the thrower's, and the thrower's
        // game clearing the effects away
        ["Revenge Crystal Hornet"] = new() {
            ["FSM"] = ["ATTACK", "NAIL HIT", "SPAWN DEQUEUED", "CLEAR EFFECTS"]
        },
        // The thrower's strikes on what they caught, and its heal when it has one; the rest of its state machines goes
        // by the thrower's game whole (see WhollyFromThrower)
        ["Reelbug Enemy"] = new() {
            ["Dmg Response"] = ["ATTACK", "HEAVY", "DIE", "HEAL"]
        }
    };

    /// <summary>
    /// The state machines of copied things that change state only as the thrower's do, by the name of the prefab of the
    /// thing: every change of theirs comes from the thrower's game. What is caught struggles, hops and lands by rolls,
    /// is reeled in by the thrower, and is picked up by them.
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> WhollyFromThrower = new() {
        ["Reelbug Enemy"] = ["Control", "Poison Effects"]
    };

    /// <summary>
    /// The changes of state that a copy waits for from the thrower's game, in one state only, as the state it changes
    /// to rolls what the copy must show the same, or as the thing stops at a place that only the thrower's game knows:
    /// by the name of the prefab of the thing, the name of its state machine, the state and the event. The crystal rolls
    /// its tilt as it starts to form, stays where the hurt hero was a moment later, and rolls its look as it shows. A
    /// tack goes on from the thrower's touch by how fast the thrower went, and rolls the hop it breaks with. A silk
    /// bundle is flung, gets ready to be taken and bounces off water by itself, as the thrower's does, so that a copy is
    /// ready to be taken even when a word on the way got lost; it is taken in the thrower's game, but for the local
    /// player's own take (see <see cref="TakenByAnyone"/>), and fades there when the time it rolled runs out: a copy
    /// whose own time ran out first holds its fade for the thrower's word, and goes by itself if the word got lost.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, HashSet<(string State, string Event)>>>
        ThrowerStateEvents = new() {
            ["Revenge Crystal Hornet"] = new() {
                ["FSM"] = [("Init Wait", "FINISHED"), ("Appear Antic 1", "FINISHED"), ("Appear Begin", "FINISHED")]
            },
            ["Tool Tack"] = new() {
                ["Control"] = [("Hero Touch", "FINISHED"), ("End Attack Antic", "FINISHED")]
            },
            [ReaperBundleName] = new() {
                ["Control"] = [("Collectable", "COLLECT"), ("Collectable", "REAP"), ("Collectable", "DISAPPEAR")]
            }
        };

    /// <summary>
    /// The events of each state machine that only the thrower's game can know of, as put together once.
    /// </summary>
    private static readonly Dictionary<(string Prefab, string Fsm), ThrowerEventSet?> EventSets = new();

    /// <summary>
    /// The state machines of things that take their place and facing from the hero who made them, by the global
    /// variable of the game's hero, by the name of the prefab of the thing: on a copy they take them from the character
    /// of the thrower. Elsewhere "the hero" can be whoever struck the thing, which on a copy is this player, like the
    /// spark of the rod that faces the attack that struck it, so only these do. The crystal forms on the hero who was
    /// hurt and faces their way.
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> TakesPlaceFromThrower = new() {
        ["Revenge Crystal Hornet"] = ["FSM"]
    };

    /// <summary>
    /// Whether a state machine of a copied thing takes its place and facing from the character of the thrower where
    /// the thing takes them from the hero (see <see cref="TakesPlaceFromThrower"/>).
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    /// <param name="fsmName">The name of the state machine.</param>
    public static bool TakesPlaceFromTheThrower(string prefabName, string fsmName) {
        return TakesPlaceFromThrower.TryGetValue(prefabName, out var fsms) && fsms.Contains(fsmName);
    }

    /// <summary>
    /// The things that break in every game as soon as one hurts a player, by the name of their prefab: the state machine
    /// and the event that the game breaks them with from whatever state they are in. A tack stays on the ground until
    /// it is spent, so with PvP on one that broke only on the screen of the one it hurt would stay on the others', and
    /// one that never broke would hurt whoever stepped on it again and again (USER 12-08 "扎到人就在所有人那边碎吧").
    /// </summary>
    private static readonly Dictionary<string, (string Fsm, string Event)> BreakOnHurt = new() {
        ["Tool Tack"] = ("Control", "BREAK HERO PROJECTILE")
    };

    /// <summary>
    /// The state machine and the event that break a thing in every game as soon as it hurts a player, or null for a
    /// thing that goes on as it was (see <see cref="BreakOnHurt"/>).
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    public static (string Fsm, string Event)? GetBreakOnHurt(string prefabName) {
        return BreakOnHurt.TryGetValue(prefabName, out var breaking) ? breaking : null;
    }

    /// <summary>
    /// The things of a player that any player can take, by the name of their prefab: the state machine that takes them,
    /// the state in which they wait to be taken, and the events that take them, by a touch and by a strike. A player
    /// takes one in their own game, with their hero or their own attack, and has it there at once, as the game has its
    /// own player take it; the thrower's game is told, and has its own taken by them if it still waits, which every
    /// other copy then shows (the first word that comes has it, as the first touch does: USER 12-08 "听第一个收到的").
    /// Every other game hears the word too, and its player can't take the copy from then on. Two who take the same one
    /// before the word of the other came both have it. The silk bundles of the reaper crest
    /// go to whoever touches or strikes one first, with its silk; one whose silk is full takes it and gains nothing, as
    /// the reaper does in the game (USER 12-18 "我觉得收割者纹章的丝团如果可以被队友捡到会更有意思", "按1").
    /// </summary>
    private static readonly Dictionary<string, (string Fsm, string State, string Touch, string Strike)> TakenByAnyone =
        new() {
            [ReaperBundleName] = ("Control", "Collectable", "COLLECT", "REAP")
        };

    /// <summary>
    /// The state machine, the state in which the thing waits to be taken and the events that take it, by a touch and by
    /// a strike, for a thing that any player can take, or null for a thing that only its thrower's game changes (see
    /// <see cref="TakenByAnyone"/>).
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    public static (string Fsm, string State, string Touch, string Strike)? GetTakeRule(string prefabName) {
        return TakenByAnyone.TryGetValue(prefabName, out var take) ? take : null;
    }

    /// <summary>
    /// The numbers, whole or not, and the switches, that a state machine of a thing had when it changed state for a
    /// reason that only the thrower's game knows of, which the copy decides by afterwards, by the name of the prefab of
    /// the thing and the name of the state machine. A copy never rolls these itself. The rod turns the way the
    /// thrower's attack struck it; the crystal has the tilt and the look that the thrower's rolled; a tack hops as the
    /// thrower's did when it is knocked, shaken or breaks; what is caught lands with the splash of lava if it came out
    /// of lava; a silk bundle that is struck turns to whoever struck it, as the thrower's game turned it, which is
    /// another player's character there when another player took it (see <see cref="TakenByAnyone"/>), and a copy
    /// works out no angle itself.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, string[]>> CarriedFloats = new() {
        ["Tool Lightning Rod"] = new() {
            ["Control"] = ["Hit Direction"]
        },
        ["Revenge Crystal Hornet"] = new() {
            ["FSM"] = ["Rotation", "Num"]
        },
        ["Tool Tack"] = new() {
            ["Control"] = ["Speed X", "Speed Y", "Angle", "Speed"]
        },
        // Whether what is caught came out of lava, which the lure tells it as it is caught
        ["Reelbug Enemy"] = new() {
            ["Control"] = ["From Lava"]
        },
        [ReaperBundleName] = new() {
            ["Control"] = ["Angle"]
        }
    };

    /// <summary>
    /// The things that are moved by their own code rather than by a state machine, by the name of their prefab, with
    /// the state that goes from the thrower's game whenever something that only it knows of changed them.
    /// </summary>
    private static readonly Dictionary<string, IToolState> States = new() {
        ["Curve Claw"] = ClawState.Instance,
        ["Curve Claw Upgraded"] = ClawState.Instance,
        ["Hero Shakra Ring"] = RingState.Instance,
        ["Clockwork Hatchling"] = FlierState.Instance,
        ["Hero Wisp Fireball"] = WispState.Instance,
        ["Geo Small Projectile"] = PelletState.Instance,
        ["Silk Snare"] = SnareState.Instance,
        ["Silk Snare Poison"] = SnareState.Instance,
        ["Flint Effects"] = FlintState.Instance,
        ["Flint Effects Poison"] = FlintState.Instance,
        ["Tool Pin"] = PinState.Instance,
        ["Tool TriPin"] = PinState.Instance,
        ["Fisherpin"] = PinState.Instance,
        ["Linecaster Lure"] = LureState.Instance,
        ["Reelbug Enemy"] = ReelbugState.Instance
    };

    /// <summary>
    /// The things whose state the thrower's game sends all the time rather than when it changes, by the name of their
    /// prefab, with the seconds between two sends.
    /// </summary>
    private static readonly Dictionary<string, float> StreamIntervals = new() {
        ["Clockwork Hatchling"] = 0.1f,
        ["Hero Wisp Fireball"] = 0.1f,
        ["Linecaster Lure"] = 0.1f,
        ["Reelbug Enemy"] = 0.1f
    };

    /// <summary>
    /// The seconds between two sends of the state of a thing whose state goes all the time, or 0 for a thing whose
    /// state goes when it changes.
    /// </summary>
    public static float GetStreamInterval(string prefabName) {
        return StreamIntervals.TryGetValue(prefabName, out var interval) ? interval : 0f;
    }

    /// <summary>
    /// The state of a copied thing that is moved by its own code, or null for a thing that is not.
    /// </summary>
    public static IToolState? GetState(string prefabName) {
        return States.TryGetValue(prefabName, out var state) ? state : null;
    }

    /// <summary>
    /// The events of a state machine of a copied thing that only the thrower's game can know of.
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    /// <param name="fsmName">The name of the state machine.</param>
    /// <returns>The events, or null if there are none.</returns>
    public static ThrowerEventSet? GetThrowerEvents(string prefabName, string fsmName) {
        if (EventSets.TryGetValue((prefabName, fsmName), out var set)) {
            return set;
        }

        var inAnyState = ThrowerEvents.TryGetValue(prefabName, out var fsms) &&
                         fsms.TryGetValue(fsmName, out var events)
            ? events
            : null;
        var inOneState = ThrowerStateEvents.TryGetValue(prefabName, out var stateFsms) &&
                         stateFsms.TryGetValue(fsmName, out var stateEvents)
            ? stateEvents
            : null;
        var all = WhollyFromThrower.TryGetValue(prefabName, out var whole) && whole.Contains(fsmName);
        set = inAnyState == null && inOneState == null && !all
            ? null
            : new ThrowerEventSet(inAnyState, inOneState, all);
        EventSets[(prefabName, fsmName)] = set;
        return set;
    }

    /// <summary>
    /// The names of the numbers, whole or not, and the switches, of a state machine of a copied thing that go with its
    /// changes of state from the thrower's game, in the order they are sent.
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    /// <param name="fsmName">The name of the state machine.</param>
    /// <returns>The names, or none.</returns>
    public static string[] GetCarriedFloats(string prefabName, string fsmName) {
        return CarriedFloats.TryGetValue(prefabName, out var fsms) && fsms.TryGetValue(fsmName, out var names)
            ? names
            : [];
    }
}

/// <summary>
/// The events of a state machine of a copied thing that only the thrower's game can know of: some in whatever state the
/// state machine is in, and some in one state only, or every event of it.
/// </summary>
internal sealed class ThrowerEventSet {
    /// <summary>
    /// Whether every event of the state machine is one that only the thrower's game can know of.
    /// </summary>
    private readonly bool _all;

    /// <summary>
    /// The events in whatever state.
    /// </summary>
    private readonly HashSet<string> _inAnyState;

    /// <summary>
    /// The events in one state only, with that state.
    /// </summary>
    private readonly HashSet<(string State, string Event)> _inOneState;

    public ThrowerEventSet(
        HashSet<string>? inAnyState,
        HashSet<(string State, string Event)>? inOneState,
        bool all
    ) {
        _inAnyState = inAnyState ?? [];
        _inOneState = inOneState ?? [];
        _all = all;
    }

    /// <summary>
    /// Whether an event that comes in the given state is one that only the thrower's game can know of.
    /// </summary>
    /// <param name="state">The name of the state the state machine is in.</param>
    /// <param name="eventName">The name of the event.</param>
    public bool Has(string? state, string eventName) {
        return _all || _inAnyState.Contains(eventName) || IsInOneStateOnly(state, eventName);
    }

    /// <summary>
    /// Whether an event that comes in the given state is one that only the thrower's game can know of in that state
    /// only: the thrower's game sends the change it makes there each time, rather than only when something happens.
    /// </summary>
    /// <param name="state">The name of the state the state machine is in.</param>
    /// <param name="eventName">The name of the event.</param>
    public bool IsInOneStateOnly(string? state, string eventName) {
        return !_all && _inOneState.Count > 0 && state != null && !_inAnyState.Contains(eventName) &&
               _inOneState.Contains((state, eventName));
    }
}
