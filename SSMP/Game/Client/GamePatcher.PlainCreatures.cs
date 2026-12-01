using System;
using System.Collections.Generic;
using System.Globalization;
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
/// has them, as in the zones of NPCs (see GamePatcher.NpcZones), so that nothing of it needs telling, and a flyer flies
/// off from the player nearest to it. How the flyers look, which of them are there, which of the larvae come out and
/// how long after the start of a song they come out to sing, every game rolls alike, under the visit of the room (see
/// Save.CoopSave.RoomVisits). Their health and their deaths go as those of every creature that every game runs by
/// itself.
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
    /// The flyers of the flocks that are out, with the colliders of the range of each.
    /// </summary>
    private static readonly Dictionary<FlockFlyer, Collider2D[]> Flyers = new();

    /// <summary>
    /// The flyers that are no longer out, to be let go of.
    /// </summary>
    private static readonly List<FlockFlyer> FlyersGone = [];

    /// <summary>
    /// The larvae of the room.
    /// </summary>
    private static readonly Dictionary<RangeAttacker, Larva> Larvae = new();

    /// <summary>
    /// The larvae that went with their room, to be let go of.
    /// </summary>
    private static readonly List<RangeAttacker> LarvaeGone = [];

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
        Larvae.Clear();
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
    /// came in or left, and has it roll whether it comes out once nobody is in it as every other game does: the same
    /// each time in a visit of the room, which a member who comes in later rolls too.
    /// </summary>
    private static void OnLarvaInside(Action<RangeAttacker, bool> orig, RangeAttacker self, bool isInside) {
        // The others of the kind, with no health, strike each player in that player's own game
        if (!self.TryGetComponent<HealthManager>(out _) ||
            LarvaRangeField?.GetValue(self) is not TrackTriggerObjects range || range == null) {
            orig(self, isInside);
            return;
        }

        if (!Larvae.TryGetValue(self, out var larva)) {
            Larvae[self] = larva = new Larva(range);
        }

        RollAlike(self.gameObject, "OnInsideStateChanged", () => orig(self, isInside || larva.HoldsOthers));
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
        if (attacker.TryGetComponent<HealthManager>(out _)) {
            RollAlike(attacker.gameObject, "OnHeroStartedPerforming", hear);
        } else {
            hear();
        }
    }

    /// <summary>
    /// Has the flyers of the flocks that another player comes near fly off, and tells the larvae of the other players
    /// who come into their range or leave it.
    /// </summary>
    private static void OnPlainCreaturesUpdate() {
        if (Flyers.Count == 0 && Larvae.Count == 0 ||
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

        LarvaeGone.Clear();
        foreach (var (attacker, larva) in Larvae) {
            if (attacker == null) {
                LarvaeGone.Add(attacker!);
                continue;
            }

            var holds = HoldsOther(larva.Colliders);
            if (larva.HoldsOthers == holds) {
                continue;
            }

            larva.HoldsOthers = holds;
            if (!larva.Range.IsInside) {
                LarvaInsideMethod?.Invoke(attacker, [false]);
            }
        }

        foreach (var attacker in LarvaeGone) {
            Larvae.Remove(attacker);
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
    /// Does what rolls by dice that every game has alike, those of what rolls, what it rolls and the visit of its room,
    /// and gives the game its own dice back after. It goes by its name, which no other of its kind in the room has.
    /// </summary>
    private static void RollAlike(GameObject thing, string what, Action roll) {
        var own = Random.state;
        var visit = OwnCreatures.VisitOf?.Invoke(thing).ToString(CultureInfo.InvariantCulture);
        Random.InitState(unchecked((int) StableHash.Of($"{thing.scene.name}/{thing.name} {what} {visit}")));
        try {
            roll();
        } finally {
            Random.state = own;
        }
    }

    /// <summary>
    /// A larva of the room, with the range whose players have it go in.
    /// </summary>
    /// <param name="range">The range.</param>
    private sealed class Larva(TrackTriggerObjects range) {
        /// <summary>
        /// The range.
        /// </summary>
        public TrackTriggerObjects Range { get; } = range;

        /// <summary>
        /// The colliders of the range.
        /// </summary>
        public Collider2D[] Colliders { get; } = range.GetComponents<Collider2D>();

        /// <summary>
        /// Whether another player is in the range.
        /// </summary>
        public bool HoldsOthers { get; set; }
    }
}
