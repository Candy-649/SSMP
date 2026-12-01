using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using OpCodes = Mono.Cecil.Cil.OpCodes;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// The creatures that every game runs by itself (see Entity.OwnCreatures) and that the game runs by plain code, with no
/// state machine: the flyers of the flocks (FlockFlyer), which fly off as a player comes near, and the larvae of one
/// room (RangeAttacker with health), which are out while no player is near. Their ranges lie on a layer that meets the
/// player of their game and never the partner's figure. Every player counts in them in every game, by where that game
/// has them, as in the zones of NPCs (see GamePatcher.NpcZones), so that none of it needs telling, and a flyer flies
/// off from the player nearest to it. How the flyers look, which of them are there, which of the larvae come out and
/// how long after the start of a song they come out to sing, every game rolls alike, under the visit of the room (see
/// Save.CoopSave.RoomVisits). Their health and their deaths go as those of every creature that every game runs by
/// itself.
///
/// The larvae roll anew each time, as the game has them, and so under the round that they are at too: how many times a
/// player came into their range with nobody else in it, as the scene host's game counts them and tells the members
/// (USER 11-30 "如果已经定了房主了，房主就发过来那是那个种子的第几轮骰子"; see <see cref="LarvaRange.Round"/>). Counted by each
/// game, which sees another player step into the range for a moment or not, the rounds would part, and the games would
/// have other larvae out. They rolled under the visit alone, the same each time in it, until then (ad5f84b; USER 12-01
/// "为啥幼虫只抽一次(").
///
/// Before, the games that did not run the room showed copies of the scene host's, which went by the scene host's player
/// alone (USER 12-01 "不同步的怪为啥还要保持复制品的形式"); for a moment, 662a9ba, they were each game's own with nothing
/// shared, which was never asked of them ("什么会飞走的成群小飞虫，幼虫，为啥改回单机").
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The range in which a flyer of a flock notices the player.
    /// </summary>
    private static readonly FieldInfo? FlyerRangeField =
        typeof(FlockFlyer).GetField("heroTrigger", InstanceNonPublicFlags);

    /// <summary>
    /// Whether a flyer of a flock is on its way off.
    /// </summary>
    private static readonly FieldInfo? FlyerFleesField =
        typeof(FlockFlyer).GetField("isFleeing", InstanceNonPublicFlags);

    /// <summary>
    /// The range whose player has a larva go in.
    /// </summary>
    private static readonly FieldInfo? LarvaRangeField =
        typeof(RangeAttacker).GetField("trigger", InstanceNonPublicFlags);

    /// <summary>
    /// What tells a larva whether there is a player in its range.
    /// </summary>
    private static readonly MethodInfo? LarvaInsideMethod =
        typeof(RangeAttacker).GetMethod("OnInsideStateChanged", InstanceNonPublicFlags, null, [typeof(bool)], null);

    /// <summary>
    /// Whether a larva is to be out.
    /// </summary>
    private static readonly FieldInfo? LarvaIsToBeOutField =
        typeof(RangeAttacker).GetField("isTargetTrigger", InstanceNonPublicFlags);

    /// <summary>
    /// The flyers of the flocks that are out, with the colliders of the range of each.
    /// </summary>
    private static readonly Dictionary<FlockFlyer, Collider2D[]> Flyers = new();

    /// <summary>
    /// The flyers that are no longer out, to be let go of.
    /// </summary>
    private static readonly List<FlockFlyer> FlyersGone = [];

    /// <summary>
    /// The ranges whose players have the larvae of the room go in.
    /// </summary>
    private static readonly Dictionary<TrackTriggerObjects, LarvaRange> LarvaRanges = new();

    /// <summary>
    /// The ranges that went with their room, to be let go of.
    /// </summary>
    private static readonly List<TrackTriggerObjects> LarvaRangesGone = [];

    /// <summary>
    /// Tells the members in the room which round the larvae of a range are at in this game, the scene host's, and
    /// whether a player is in it; set by the CoopSave.
    /// </summary>
    internal static Action<GameObject, int, bool>? TellsLarvaRound { get; set; }

    /// <summary>
    /// The ranges of the larvae of the room where a round began, with the round that their larvae are at and whether a
    /// player is in them.
    /// </summary>
    internal static IEnumerable<(GameObject Range, int Round, bool Holds)> LarvaRounds =>
        LarvaRanges.Values.Where(range => range.Trigger != null && range.Round > 0)
            .Select(range => (range.Trigger.gameObject, range.Round, range.Holds));

    /// <summary>
    /// The other players in the room (see <see cref="OnPlainCreaturesUpdate"/>).
    /// </summary>
    private static readonly List<GameObject> OthersThere = [];

    /// <summary>
    /// The hooks on the creatures that the game runs by plain code.
    /// </summary>
    private readonly List<IDisposable> _plainCreatureHooks = [];

    /// <summary>
    /// Registers the hooks on the creatures that the game runs by plain code.
    /// </summary>
    private void RegisterPlainCreatureHooks() {
        AddPlainCreatureHook(TryCreateHook(typeof(FlockFlyer), "Awake", OnFlyerAwake));
        AddPlainCreatureHook(TryCreateHook(typeof(FlockFlyer), "OnEnable", OnFlyerEnable));
        AddPlainCreatureHook(CreateRoutineHook(typeof(FlockFlyer), "FlyAway", ILFlyAway));
        AddPlainCreatureHook(
            TryCreateHook(
                typeof(RangeAttacker), "OnInsideStateChanged", OnLarvaInside,
                InstancePublicFlags | InstanceNonPublicFlags, typeof(bool)
            )
        );
        AddPlainCreatureHook(
            TryCreateHook(typeof(RangeAttacker), "OnHeroStartedPerforming", OnLarvaHearsSong)
        );
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnPlainCreaturesUpdate;
    }

    /// <summary>
    /// Disposes the hooks on the creatures that the game runs by plain code.
    /// </summary>
    private void DisposePlainCreatureHooks() {
        foreach (var hook in _plainCreatureHooks) {
            hook.Dispose();
        }

        _plainCreatureHooks.Clear();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnPlainCreaturesUpdate;
        Flyers.Clear();
        LarvaRanges.Clear();
    }

    private void AddPlainCreatureHook(IDisposable? hook) {
        if (hook != null) {
            _plainCreatureHooks.Add(hook);
        }
    }

    /// <summary>
    /// Whether a flyer of a flock is not there for a member who comes in: it flew off, is on its way off, or never was
    /// there in this visit of the room. They have theirs as the room loads it, where the scene host's has flown off
    /// (see CoopSave.OwnCreatures), or goes on flying off for 5 s from a player who is past it already (review of
    /// ad5f84b).
    /// </summary>
    internal static bool IsFlyerGone(GameObject creature) {
        return creature.TryGetComponent<FlockFlyer>(out var flyer) &&
               (!creature.activeSelf || FlyerFleesField?.GetValue(flyer) is true);
    }

    /// <summary>
    /// Has a flyer roll how it looks, and with it how high it sits, as every other game does.
    /// </summary>
    private static void OnFlyerAwake(Action<FlockFlyer> orig, FlockFlyer self) {
        RollAlike(self.gameObject, "Awake", () => orig(self));
    }

    /// <summary>
    /// Has a flyer roll whether it is there at all, which way it faces and how big it is as every other game does, as
    /// it comes out.
    /// </summary>
    private static void OnFlyerEnable(Action<FlockFlyer> orig, FlockFlyer self) {
        RollAlike(self.gameObject, "OnEnable", () => orig(self));
        if (self.isActiveAndEnabled && FlyerRangeField?.GetValue(self) is TriggerEnterEvent range && range != null) {
            Flyers[self] = range.GetComponents<Collider2D>();
        }
    }

    /// <summary>
    /// Has a flyer fly off from the player nearest to it rather than from the player of this game.
    /// </summary>
    private static void ILFlyAway(ILContext il, Type routine) {
        var c = new ILCursor(il);
        var flyer = -1;
        var hero = -1;
        if (!c.TryGotoNext(
                i => i.MatchLdfld(out var field) && field.DeclaringType.Name == routine.Name &&
                     field.Name == "<>4__this",
                i => i.MatchStloc(out flyer)
            ) || !c.TryGotoNext(
                i => i.MatchCall(typeof(HeroController), "get_instance"),
                i => i.MatchStloc(out hero)
            ) || !c.TryGotoNext(
                MoveType.After,
                i => i.MatchLdloc(hero),
                i => i.MatchCallvirt(typeof(Component), "get_transform")
            )) {
            Logger.Error("Could not find where a flyer of a flock looks at the hero; it flies off from this one alone");
            return;
        }

        c.Emit(OpCodes.Ldloc, il.Body.Variables[flyer]);
        c.EmitDelegate<Func<Transform, FlockFlyer, Transform>>(
            (self, fleeing) => PlayerTargetRegistry.GetNearestPlayer(fleeing.gameObject) is { } nearest
                ? nearest.transform
                : self
        );
    }

    /// <summary>
    /// Tells a larva whether there is a player in its range, any player, as it is told that the player of this game
    /// came in or left, and has it roll whether it comes out once nobody is in it as every other game does.
    /// </summary>
    private static void OnLarvaInside(Action<RangeAttacker, bool> orig, RangeAttacker self, bool isInside) {
        // The others of the kind, with no health, strike each player in that player's own game
        if (LarvaRangeOf(self) is not { } range) {
            orig(self, isInside);
            return;
        }

        range.Larvae.Add(self);
        var holds = isInside || range.HoldsOthers;
        SetHolds(range, holds);
        RollAlike(self.gameObject, "OnInsideStateChanged", () => orig(self, holds), range.Round);
    }

    /// <summary>
    /// The range of a larva, or null for the others of the kind, which have no health.
    /// </summary>
    private static LarvaRange? LarvaRangeOf(RangeAttacker attacker) {
        return attacker.TryGetComponent<HealthManager>(out _) &&
               LarvaRangeField?.GetValue(attacker) is TrackTriggerObjects trigger && trigger != null
            ? LarvaRangeOf(trigger)
            : null;
    }

    private static LarvaRange LarvaRangeOf(TrackTriggerObjects trigger) {
        if (!LarvaRanges.TryGetValue(trigger, out var range)) {
            LarvaRanges[trigger] = range = new LarvaRange(trigger);
        }

        return range;
    }

    /// <summary>
    /// Notes that a range holds a player, or that nobody is in it any more. As a player comes into it with nobody else
    /// in it, a new round of its larvae begins in the scene host's game, which tells the members in the room of it, and
    /// tells them again as the larvae roll for it there.
    /// </summary>
    private static void SetHolds(LarvaRange range, bool holds) {
        if (range.Holds == holds) {
            return;
        }

        range.Holds = holds;
        var leads = OwnCreatures.SceneRole?.Invoke() == true;
        if (!holds) {
            range.Rolled = range.Round;
        } else if (leads) {
            range.Round++;
        }

        Logger.Info(
            $"[Larvae] {(holds ? "A player is" : "Nobody is")} in '{range.Trigger.name}' " +
            $"{(holds ? "and its larvae go in" : "any more and its larvae roll")}, round {range.Round}"
        );
        if (leads) {
            TellsLarvaRound?.Invoke(range.Trigger.gameObject, range.Round, holds);
        }
    }

    /// <summary>
    /// Takes the round that the larvae of a range are at in the scene host's game, which the larvae here roll for as
    /// the last player leaves it here. Once they have rolled for it there, with nobody in the range here, they roll for
    /// it here too: a player was in it there who was not in it here, who had left again here before the word that the
    /// round began came, or who was in it before the player of this game came into the room.
    /// </summary>
    /// <param name="trigger">The range.</param>
    /// <param name="round">The round.</param>
    /// <param name="holds">Whether a player is in the range there, so that the larvae have not rolled for it.</param>
    internal static void TakeLarvaRound(TrackTriggerObjects trigger, int round, bool holds) {
        var range = LarvaRangeOf(trigger);
        if (round < range.Round) {
            return;
        }

        range.Round = round;
        if (holds || range.Holds || range.Rolled == round) {
            return;
        }

        Logger.Info($"[Larvae] Nobody is in '{trigger.name}' and its larvae roll as told, round {round}");
        range.Rolled = round;
        foreach (var larva in range.Larvae) {
            LarvaIsToBeOutField?.SetValue(larva, false);
        }

        TellLarvae(range);
    }

    /// <summary>
    /// Tells the larvae of a range anew whether there is a player in it, where the player of this game is not.
    /// </summary>
    private static void TellLarvae(LarvaRange range) {
        foreach (var larva in range.Larvae) {
            if (larva != null && larva.isActiveAndEnabled) {
                LarvaInsideMethod?.Invoke(larva, [false]);
            }
        }
    }

    /// <summary>
    /// Has a larva that hears a song of this game's player come out after as long as in every other game (see
    /// <see cref="RollSongAlike"/>).
    /// </summary>
    private static void OnLarvaHearsSong(Action<RangeAttacker> orig, RangeAttacker self) {
        RollSongAlike(self, () => orig(self));
    }

    /// <summary>
    /// Has a larva roll how long after the start of a song that it hears, whose ever it is, it comes out to sing as
    /// every other game does. The others of the kind, with no health, roll as the game has them.
    /// </summary>
    private static void RollSongAlike(RangeAttacker attacker, Action hear) {
        if (LarvaRangeOf(attacker) is { } range) {
            RollAlike(attacker.gameObject, "OnHeroStartedPerforming", hear, range.Round);
        } else {
            hear();
        }
    }

    /// <summary>
    /// Has the flyers of the flocks that another player comes near fly off, and tells the larvae of the other players
    /// who come into their range or leave it.
    /// </summary>
    private static void OnPlainCreaturesUpdate() {
        if (Flyers.Count == 0 && LarvaRanges.Count == 0 ||
            global::GameManager.instance is { } gameManager && gameManager.IsInSceneTransition) {
            return;
        }

        OthersThere.Clear();
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (!IsLocalHero(player)) {
                OthersThere.Add(player);
            }
        }

        FlyersGone.Clear();
        foreach (var (flyer, range) in Flyers) {
            if (flyer == null || !flyer.isActiveAndEnabled) {
                FlyersGone.Add(flyer!);
            } else if (HoldsOther(range)) {
                flyer.Flee();
            }
        }

        foreach (var flyer in FlyersGone) {
            Flyers.Remove(flyer);
        }

        LarvaRangesGone.Clear();
        foreach (var (trigger, range) in LarvaRanges) {
            if (trigger == null) {
                LarvaRangesGone.Add(trigger!);
                continue;
            }

            var holds = HoldsOther(range.Colliders);
            if (range.HoldsOthers == holds) {
                continue;
            }

            range.HoldsOthers = holds;
            if (!trigger.IsInside) {
                TellLarvae(range);
            }
        }

        foreach (var trigger in LarvaRangesGone) {
            LarvaRanges.Remove(trigger);
        }
    }

    /// <summary>
    /// Whether the body of another player in the room is in a range.
    /// </summary>
    private static bool HoldsOther(Collider2D[] range) {
        foreach (var other in OthersThere) {
            foreach (var body in PlayerTargetRegistry.GetPlayerColliders(other)) {
                if (!body.enabled) {
                    continue;
                }

                foreach (var part in range) {
                    if (part != null && part.isActiveAndEnabled && part.Distance(body).isOverlapped) {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Does what rolls by dice that every game has alike, those of what rolls, what it rolls, the visit of its room
    /// and, for a larva, its round, and gives the game its own dice back after. It goes by its name, which no other of
    /// its kind in the room has.
    /// </summary>
    private static void RollAlike(GameObject thing, string what, Action roll, int round = 0) {
        var own = Random.state;
        var visit = OwnCreatures.VisitOf?.Invoke(thing).ToString(CultureInfo.InvariantCulture);
        var name = $"{thing.scene.name}/{thing.name} {what} {visit} {round.ToString(CultureInfo.InvariantCulture)}";
        Random.InitState(unchecked((int) StableHash.Of(name)));
        try {
            roll();
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// A range whose players have the larvae of the room go in.
    /// </summary>
    /// <param name="trigger">The range.</param>
    private sealed class LarvaRange(TrackTriggerObjects trigger) {
        /// <summary>
        /// The range.
        /// </summary>
        public TrackTriggerObjects Trigger { get; } = trigger;

        /// <summary>
        /// The colliders of the range.
        /// </summary>
        public Collider2D[] Colliders { get; } = trigger.GetComponents<Collider2D>();

        /// <summary>
        /// The larvae that go in for the players in the range.
        /// </summary>
        public HashSet<RangeAttacker> Larvae { get; } = [];

        /// <summary>
        /// Whether another player is in the range.
        /// </summary>
        public bool HoldsOthers { get; set; }

        /// <summary>
        /// Whether a player is in the range, any player.
        /// </summary>
        public bool Holds { get; set; }

        /// <summary>
        /// The round that its larvae are at, which the scene host's game counts: how many times a player came into it
        /// with nobody else in it. It goes up as a player comes in rather than as they leave, so that the word of it is
        /// here before the larvae roll.
        /// </summary>
        public int Round { get; set; }

        /// <summary>
        /// The round that its larvae rolled for last.
        /// </summary>
        public int Rolled { get; set; }
    }
}
