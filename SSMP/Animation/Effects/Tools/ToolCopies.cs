using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using GlobalSettings;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.Tools;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Keeps each thrown tool with the player who threw it. The partner's tools are shown here as copies that only look
/// the part: the thrower's game does the hits, and sends what the copy can't work out by itself. For that, a copy has
/// to stay out of this game in every other way too - it must not freeze or shake this player's screen, count against
/// this player's own tools or spend them, read this player's equipment, write this player's data, or spawn anything
/// that hits as this player's own. The noise that creatures hear it makes here, as the thrower's own makes it in their
/// game (USER 12-05 "复制品也是一个大黄蜂"; see GamePatcher.OnNoiseCreated). And in the game, only the player who threw a tool
/// can set it off with an attack; here that holds both ways, for the partner's copies and the attacks of this player,
/// and for this player's own tools and the copies of the partner's attacks. A thing that any player can take, though,
/// this player takes in their own game, as their own (see ToolCopyRules.GetTakeRule).
/// </summary>
internal static class ToolCopies {
    /// <summary>
    /// The layer of the attacks of a player, which is how a tool that waits to be set off tells an attack.
    /// </summary>
    private const int HeroAttackLayer = (int) GlobalEnums.PhysLayers.HERO_ATTACK;

    /// <summary>
    /// The binding flags of the instance members that are looked up.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// The binding flags of the static members that are looked up.
    /// </summary>
    private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// The prefixes of the names of the FSM actions that a copy must not run: they shake or flash the screen or the
    /// controller of this player, or freeze this game for a moment.
    /// </summary>
    private static readonly string[] QuietActionPrefixes = [
        "FreezeMoment",
        "DoCameraShake",
        "SendCameraShake",
        "ScreenFlash",
        "PlayVibration"
    ];

    /// <summary>
    /// The tool that the hero is about to throw.
    /// </summary>
    private static readonly FieldInfo? WillThrowToolField =
        typeof(HeroController).GetField("willThrowTool", InstanceFlags);

    /// <summary>
    /// The tool that a limiter counts, which it counts against the local player's own number of them.
    /// </summary>
    private static readonly FieldInfo? LimiterToolField =
        typeof(ToolItemLimiter).GetField("representingTool", InstanceFlags);

    /// <summary>
    /// What a damager calls when a hit of it lands on an enemy, which is what its thing reacts to.
    /// </summary>
    private static readonly FieldInfo? DamagedEnemyField =
        typeof(DamageEnemies).GetField("DamagedEnemy", InstanceFlags);

    /// <summary>
    /// The two states of a tool that can be switched between, each with a thing of its own to throw.
    /// </summary>
    private static readonly FieldInfo?[] ToggleStateFields = [
        typeof(ToolItemToggleState).GetField("offState", InstanceFlags),
        typeof(ToolItemToggleState).GetField("onState", InstanceFlags)
    ];

    /// <summary>
    /// The events that checks of the equipment had before a copy was made to answer them the thrower's way.
    /// </summary>
    private static readonly ConditionalWeakTable<CheckIfToolEquipped, FsmEvent[]> CheckEvents = new();

    /// <summary>
    /// Private copies of the things that the partner's tools spawn, by the thing they copy, or null for a thing that
    /// needs none. A copy of the partner's tool spawns these instead, so that nothing it makes shares a pool with the
    /// things that this player's own tools make.
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject?> Twins = new();

    /// <summary>
    /// The copies that the partner's thrown tools are made from, by the prefab that the game throws.
    /// </summary>
    private static readonly Dictionary<GameObject, GameObject> CopyPrefabs = new();

    /// <summary>
    /// The state machines of the things of the local player's tools that are followed, with the thing, the index of the
    /// state machine in it and the events of it that only this game can know of.
    /// </summary>
    private static readonly Dictionary<Fsm, (TrackedTool Tool, byte Index, ThrowerEventSet Events)> LocalFsms = new();

    /// <summary>
    /// The state machines of the things of the local player's tools whose state goes all the time, with the thing: a
    /// change of state of one goes at once rather than with the next send, as what the thing shows changes with it. The
    /// wisp of a lantern that bursts on an enemy would otherwise fly on past it on the other screen until then.
    /// </summary>
    private static readonly Dictionary<Fsm, TrackedTool> StreamFsms = new();

    /// <summary>
    /// The damagers of the things of the local player's tools that are watched for landed hits, which the pool keeps
    /// and hands out again.
    /// </summary>
    private static readonly ConditionalWeakTable<DamageEnemies, object> WatchedDamagers = new();

    /// <summary>
    /// The state machines of the copies of the partner's things, with the events that only come from the thrower.
    /// </summary>
    private static readonly Dictionary<Fsm, ThrowerEventSet> CopyFsms = new();

    /// <summary>
    /// The state machines of copies that hold a change of state that only the thrower's game can know of in one state,
    /// until the thrower's change comes: the state, the change and when the hold began. A change that got lost on the
    /// way never comes, and the copy would stay where it was until it went; it goes on by itself after
    /// <see cref="LongestHold"/> (see <see cref="WatchHolds"/>).
    /// </summary>
    private static readonly Dictionary<Fsm, (string State, FsmTransition Transition, float Since)> Holds = new();

    /// <summary>
    /// The holds that are over this frame, kept so that they are not made every frame.
    /// </summary>
    private static readonly List<Fsm> HoldsOver = [];

    /// <summary>
    /// For how long a copy holds a change for the thrower's game before it goes on by itself, in seconds: much longer
    /// than the way there takes, which the thrower's thing spends in the same state too.
    /// </summary>
    private const float LongestHold = 1.5f;

    /// <summary>
    /// Whether <see cref="WatchHolds"/> runs every frame now.
    /// </summary>
    private static bool _watchingHolds;

    /// <summary>
    /// The state machine of a copy whose held change goes through now, as it goes on by itself.
    /// </summary>
    private static Fsm? _letThrough;

    /// <summary>
    /// The actions of the state machines of copies that roll a number or work out an angle that comes from the
    /// thrower's game, which are switched off (see <see cref="LeaveRollsToThrower"/>), for a copy that goes on by itself
    /// to roll for itself, and for a copy that the local player takes to work out for itself.
    /// </summary>
    private static readonly Dictionary<Fsm, List<FsmStateAction>> LeftRolls = new();

    /// <summary>
    /// The actions of the state machines of copies of things that any player can take, which the copy switched off as
    /// they act on this player - on their hero, their screen, what their own things hear or their data - and which act
    /// on them once they take the thing, as the game has its own player take it (see <see cref="TakeAsOwn"/>).
    /// </summary>
    private static readonly Dictionary<Fsm, List<FsmStateAction>> TakerActions = new();

    /// <summary>
    /// The actions of the state machines of the local player's things that another player took in their game, which
    /// were switched off, or turned to the taker's character, for the thing to be taken here as it was there, each with
    /// what it was turned to before: they are put back as the thing goes, as the pool hands it out again (see
    /// <see cref="GiveTo"/>).
    /// </summary>
    private static readonly Dictionary<Fsm, List<(FsmStateAction Action, FsmGameObject? Target)>> GivenAway = new();

    /// <summary>
    /// The actions of copies that go by the character of the thrower in place of the hero (see
    /// <see cref="ThrowerOr"/>), which a copy taken from the pool again points at its thrower then.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, object> ThrowerActions = new();

    /// <summary>
    /// What <see cref="ThrowerActions"/> holds for each action, which only matters by being there.
    /// </summary>
    private static readonly object ThrowerMark = new();

    /// <summary>
    /// Gives <see cref="ThrowerMark"/> to an action that <see cref="ThrowerActions"/> does not hold yet.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, object>.CreateValueCallback MarkThrowerAction =
        _ => ThrowerMark;

    /// <summary>
    /// The field of what the hero spawns as they are hurt, each with the tool that has to be on for it.
    /// </summary>
    private static readonly FieldInfo? HurtSpawnsField = typeof(HeroDamageSpawn).GetField("spawns", InstanceFlags);

    /// <summary>
    /// The wisp that the lantern a hero wears sends at the enemies near them.
    /// </summary>
    private static readonly FieldInfo? WispPrefabField = typeof(HeroWispLantern).GetField("wispPrefab", InstanceFlags);

    /// <summary>
    /// The copied things that the local hero spawns as they are hurt with a tool on, read from <see cref="_hurtSpawnsOf"/>.
    /// </summary>
    private static readonly HashSet<GameObject> HurtSpawns = [];

    /// <summary>
    /// The hero that <see cref="HurtSpawns"/> were read from, or null before they were read.
    /// </summary>
    private static HeroController? _hurtSpawnsOf;

    /// <summary>
    /// The hooks, which stay for as long as the game runs.
    /// </summary>
    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// The prefabs of the copied things, by their name, or null until they are needed.
    /// </summary>
    private static Dictionary<string, GameObject>? _prefabs;

    /// <summary>
    /// The names of the prefabs that were looked for and are not there, so that they are not looked for again.
    /// </summary>
    private static readonly HashSet<string> MissingPrefabs = [];

    /// <summary>
    /// The prefabs of the things that followed things let out, by their name, once found (see
    /// <see cref="FindLetOutPrefab"/>).
    /// </summary>
    private static readonly Dictionary<string, GameObject> LetOutPrefabs = new();

    /// <summary>
    /// Whether the hooks are in place.
    /// </summary>
    private static bool _installed;

    /// <summary>
    /// An object that is never switched on, which holds the prefabs of the copies so that nothing in them runs.
    /// </summary>
    private static GameObject? _holder;

    /// <summary>
    /// The prefab that the hero throws right now, or null.
    /// </summary>
    private static GameObject? _throwPrefab;

    /// <summary>
    /// The thing that the hero threw right now, or null.
    /// </summary>
    private static GameObject? _thrown;

    /// <summary>
    /// The number of the last thing that was followed.
    /// </summary>
    private static byte _lastId;

    /// <summary>
    /// The numbers of the things of the local player's tools that are out, which no new thing may take: the partner
    /// knows a thing by its number, and some things stay out long after hundreds of others came and went.
    /// </summary>
    private static readonly HashSet<byte> LiveIds = [];

    /// <summary>
    /// The seconds between two lists of what of the local player's tools is out and which element the needle has. The
    /// messages about the things are not sure to arrive, and the list puts right on the other screens what a lost one
    /// left there: a copy of a thing that is gone here, or the look of an element that the needle lost.
    /// </summary>
    private const float LiveListInterval = 1f;

    /// <summary>
    /// The seconds until the next list of what is out.
    /// </summary>
    private static float _liveListTimer;

    /// <summary>
    /// Whether the glow of the local hero's lantern shows, as the lantern last switched it.
    /// </summary>
    private static bool _lanternShown;

    /// <summary>
    /// Whether the poison pouch counts as equipped while a copy of the partner's thing checks for it, which is the
    /// thrower's pouch rather than the local player's; null outside such a check.
    /// </summary>
    private static bool? _pouchOverride;

    /// <summary>
    /// Called with each message about a thing of the local player's tools, for the partner, and with the word that a
    /// thing of the partner's hurt the local player, for theirs to break (see <see cref="TellHurt"/>).
    /// </summary>
    public static event Action<byte[]>? MessageReady;

    /// <summary>
    /// Puts the hooks in place, once.
    /// </summary>
    public static void Install() {
        if (_installed) {
            return;
        }

        _installed = true;

        AddHook(
            typeof(HeroController).GetMethod("ThrowTool", InstanceFlags, null, [typeof(bool)], null),
            new Action<Action<HeroController, bool>, HeroController, bool>(OnThrowTool)
        );
        AddHook(
            typeof(ObjectPool).GetMethod(
                "Spawn",
                StaticFlags,
                null,
                [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)],
                null
            ),
            new Func<SpawnMethod, GameObject, Transform, Vector3, Quaternion, bool, GameObject>(OnSpawn)
        );
        AddHook(
            typeof(Fsm).GetMethod("DoTransition", InstanceFlags, null, [typeof(FsmTransition), typeof(bool)], null),
            new Func<Func<Fsm, FsmTransition, bool, bool>, Fsm, FsmTransition, bool, bool>(OnDoTransition)
        );
        AddHook(
            typeof(ToolBoomerang).GetMethod("Hit", InstanceFlags, null, [typeof(HitInstance)], null),
            new Func<Func<ToolBoomerang, HitInstance, IHitResponder.HitResponse>, ToolBoomerang, HitInstance,
                IHitResponder.HitResponse>(OnClawsHit)
        );
        AddHook(
            typeof(ToolBoomerang).GetMethod("Tinked", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolBoomerang>, ToolBoomerang>(OnClawsTinked)
        );
        AddHook(
            typeof(ToolBoomerang).GetMethod("Break", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolBoomerang>, ToolBoomerang>(OnClawsBreak)
        );
        AddHook(
            typeof(ToolRing).GetMethod("OnCollisionEnter2D", InstanceFlags, null, [typeof(Collision2D)], null),
            new Action<Action<ToolRing, Collision2D>, ToolRing, Collision2D>(OnRingCollision)
        );
        AddHook(
            typeof(ToolRing).GetMethod("OnDamagedEnemy", InstanceFlags, null, [typeof(GameObject)], null),
            new Action<Action<ToolRing, GameObject>, ToolRing, GameObject>(OnRingDamagedEnemy)
        );
        AddHook(
            typeof(ToolRing).GetMethod("TinkBounce", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolRing>, ToolRing>(OnRingTinkBounce)
        );
        AddHook(
            typeof(ToolRing).GetMethod("Break", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolRing>, ToolRing>(OnRingBreak)
        );
        AddHook(
            typeof(SimpleProjectile).GetMethod("DidHit", InstanceFlags, null, [typeof(Collision2D)], null),
            new Action<Action<SimpleProjectile, Collision2D>, SimpleProjectile, Collision2D>(OnPelletHit)
        );
        AddHook(
            typeof(SilkSnare).GetMethod("Blast", InstanceFlags, null, Type.EmptyTypes, null),
            new Func<Func<SilkSnare, IEnumerator>, SilkSnare, IEnumerator>(OnSnareBurst)
        );
        AddHook(
            typeof(SilkSnare).GetMethod("End", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<SilkSnare>, SilkSnare>(OnSnareFade)
        );
        AddHook(
            typeof(ToolItem).GetMethod("get_IsEquipped", InstanceFlags, null, Type.EmptyTypes, null),
            new Func<Func<ToolItem, bool>, ToolItem, bool>(OnIsEquipped)
        );
        AddHook(
            typeof(ToolPin).GetMethod("ReportEnded", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinEnded)
        );
        AddHook(
            typeof(ToolPin).GetMethod("CheckPoison", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinCheckPoison)
        );
        AddHook(
            typeof(ToolPin).GetMethod("Tinked", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinTinked)
        );
        AddHook(
            typeof(ToolPin).GetMethod("TornadoEffect", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinBlownAway)
        );
        AddHook(
            typeof(ToolPin).GetMethod("Deflect", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinDeflected)
        );
        AddHook(
            typeof(ToolPin).GetMethod("Rebound", InstanceFlags, null, [typeof(GameObject)], null),
            new Func<Func<ToolPin, GameObject, IEnumerator>, ToolPin, GameObject, IEnumerator>(OnPinStruckBack)
        );
        AddHook(
            typeof(ToolPin).GetMethod("OnTriggerEnter2D", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<ToolPin, Collider2D>, ToolPin, Collider2D>(OnPinTrigger)
        );
        AddHook(
            typeof(ToolPin).GetMethod("Thunk", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinStuck)
        );
        AddHook(
            typeof(ToolPin).GetMethod("HitEnemy", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinStrikes)
        );
        AddHook(
            typeof(ToolPin).GetMethod("Break", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolPin>, ToolPin>(OnPinBreak)
        );
        AddHook(
            typeof(ToolBoomerang).GetMethod("CheckPoison", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolBoomerang>, ToolBoomerang>(OnClawsCheckPoison)
        );
        AddHook(
            typeof(ToolRing).GetMethod("CheckPoison", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<ToolRing>, ToolRing>(OnRingCheckPoison)
        );
        AddHook(
            typeof(FlintUseEffects).GetMethod("SetPt2", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<FlintUseEffects>, FlintUseEffects>(OnFlintFlareUp)
        );
        AddHook(
            typeof(FlintUseEffects).GetMethod("SetEnd", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<FlintUseEffects>, FlintUseEffects>(OnFlintDieDown)
        );
        AddHook(
            typeof(HeroNailImbuement).GetMethod(
                "SetElement", InstanceFlags, null, [typeof(NailElements), typeof(bool)], null
            ),
            new Action<Action<HeroNailImbuement, NailElements, bool>, HeroNailImbuement, NailElements, bool>(OnImbue)
        );
        AddHook(
            typeof(HeroNailImbuementEffect).GetMethod("OnEnable", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroNailImbuementEffect>, HeroNailImbuementEffect>(ImbuedNail.OnEffectEnable)
        );
        AddHook(
            typeof(HeroExtraNailSlash).GetMethod("OnEnable", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<HeroExtraNailSlash>, HeroExtraNailSlash>(ImbuedNail.OnExtraSlashEnable)
        );
        AddHook(
            typeof(Fsm).GetMethod("OnTriggerEnter2D", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<Fsm, Collider2D>, Fsm, Collider2D>(OnFsmTrigger)
        );
        AddHook(
            typeof(Fsm).GetMethod("OnTriggerStay2D", InstanceFlags, null, [typeof(Collider2D)], null),
            new Action<Action<Fsm, Collider2D>, Fsm, Collider2D>(OnFsmTrigger)
        );
        AddHook(
            typeof(PlayMakerProxyBase).GetMethod(
                "DoTrigger2DEventCallback", InstanceFlags, null, [typeof(Collider2D)], null
            ),
            new Action<Action<PlayMakerProxyBase, Collider2D>, PlayMakerProxyBase, Collider2D>(OnProxyTrigger)
        );
        AddHook(
            typeof(CustomPlayMakerTriggerStay2D).GetMethod(
                "OnTriggerStay2D", InstanceFlags, null, [typeof(Collider2D)], null
            ),
            new Action<Action<CustomPlayMakerTriggerStay2D, Collider2D>, CustomPlayMakerTriggerStay2D, Collider2D>(
                OnCustomStayTrigger
            )
        );
        AddHook(
            typeof(HeroWispLantern).GetMethod("ToggleLanternEffects", InstanceFlags, null, [typeof(bool)], null),
            new Action<Action<HeroWispLantern, bool>, HeroWispLantern, bool>(OnLanternEffects)
        );
    }

    /// <summary>
    /// The spawn method of the pool that all others end in.
    /// </summary>
    private delegate GameObject SpawnMethod(
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    );

    /// <summary>
    /// Creates a hook, logging instead of throwing when the method is missing.
    /// </summary>
    private static void AddHook(MethodInfo? method, Delegate detour) {
        if (method == null) {
            Logger.Error($"Could not find the method for {detour.Method.Name}; the tool hook was not registered");
            return;
        }

        try {
            Hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook the method for {detour.Method.Name}:\n{e}");
        }
    }

    #region The local player's tools

    /// <summary>
    /// Catches the thing that the hero throws, for the tools in <see cref="ToolCopyRules.ThrownTools"/>.
    /// </summary>
    private static void OnThrowTool(Action<HeroController, bool> orig, HeroController self, bool isAutoThrow) {
        var tool = WillThrowToolField?.GetValue(self) as ToolItem;
        var prefab = tool != null && ToolCopyRules.ThrownTools.Contains(tool.name) ? tool.Usage.ThrowPrefab : null;
        _throwPrefab = prefab;
        _thrown = null;
        try {
            orig(self, isAutoThrow);
        } finally {
            _throwPrefab = null;
        }

        var thrown = _thrown;
        _thrown = null;
        if (thrown == null || prefab == null) {
            return;
        }

        thrown.AddComponentIfNotPresent<LocalToolComponent>();
        Track(thrown, prefab.name);
    }

    /// <summary>
    /// Starts following a thing of a tool of the local player: gives it a number, tells the partner of it once it is on
    /// its way, and from then on sends what the partner's copy can't work out by itself.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="prefabName">The name of its prefab.</param>
    private static void Track(GameObject thing, string prefabName) {
        var tracked = thing.AddComponentIfNotPresent<TrackedTool>();

        // The pool can hand out a thing that is still out, when there are too many of it
        tracked.End();
        tracked.Send = message => MessageReady?.Invoke(message);
        tracked.WriteSpawn = () => WriteSpawn(tracked);
        tracked.Ended = Forget;
        tracked.Begin(NextId(), prefabName);
        LiveIds.Add(tracked.Id);

        var fsms = thing.GetComponentsInChildren<PlayMakerFSM>(true);
        var streamed = ToolCopyRules.GetStreamInterval(prefabName) > 0f;
        for (var i = 0; i < fsms.Length; i++) {
            if (streamed && fsms[i].Fsm != null) {
                StreamFsms[fsms[i].Fsm] = tracked;
            }

            var events = ToolCopyRules.GetThrowerEvents(prefabName, fsms[i].FsmName);
            if (events != null && fsms[i].Fsm != null) {
                LocalFsms[fsms[i].Fsm] = (tracked, (byte) i, events);
            }
        }

        foreach (var damager in tracked.Damagers) {
            if (WatchedDamagers.TryGetValue(damager, out _)) {
                continue;
            }

            WatchedDamagers.Add(damager, damager);
            damager.DamagedEnemy += () => OnLocalDamagedEnemy(damager);
        }

        MonoBehaviourUtil.Instance.StartCoroutine(Announce(tracked, tracked.Id));
    }

    /// <summary>
    /// The next number that no thing of the local player's tools that is out has.
    /// </summary>
    private static byte NextId() {
        for (var i = 0; i < 256; i++) {
            if (!LiveIds.Contains(++_lastId)) {
                return _lastId;
            }
        }

        return ++_lastId;
    }

    /// <summary>
    /// Tells the partner of a thing once it is on its way. Waiting for the next frame lets the thing start first, which
    /// some of them do with a random push or spin of their own, or with the speed that the hero's tool gives them after
    /// spawning them, so the copy takes all of it over as it is.
    /// </summary>
    private static IEnumerator Announce(TrackedTool tracked, byte id) {
        yield return null;

        if (tracked == null || !tracked.Live || tracked.Id != id) {
            yield break;
        }

        try {
            tracked.Announce(WriteSpawn(tracked));

            // A thing that sets itself up on its first physics step may not have had one yet; its state goes as soon
            // as it has, before the copy sets itself up its own way
            var state = ToolCopyRules.GetState(tracked.PrefabName);
            if (state != null && !state.IsSettled(tracked.gameObject)) {
                tracked.QueueMotion();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not send the '{tracked.PrefabName}' of the local player to the partner: {e.Message}");
        }

        // What the thing is drawn with on the screen of the one who threw it, as its copy is said on the other screen:
        // the one poisoned spike ball of an evening stayed red there rather than turning purple (USER 11-01, of the
        // partner's recording: "确实就那一个带毒，但是确实没有紫色的贴图"). Not for a thing whose state goes all the
        // time (see ThrownTool.SaysPictures)
        var pictures = ThrownTool.SaysPictures(tracked.PrefabName);
        Logger.Info(
            $"[Tools] This player's '{tracked.PrefabName}' ({id}) is out, poisoned: " +
            $"{Gameplay.PoisonPouchTool.IsEquipped}" +
            (pictures ? $"; {ThrownTool.DescribePictures(tracked.gameObject)}" : "")
        );
        if (pictures) {
            ThrownTool.SayPicturesLater(tracked.gameObject, $"This player's '{tracked.PrefabName}' ({id})");
        }
    }

    /// <summary>
    /// Writes the message that tells the partner of a thing as it is now. A thing that its own code moves goes with its
    /// state once it has set itself up, and otherwise sets itself up for the partner too. A thing that stays with the
    /// hero goes with where it is from them.
    /// </summary>
    private static byte[] WriteSpawn(TrackedTool tracked) {
        var thing = tracked.gameObject;
        var transform = thing.transform;
        var state = ToolCopyRules.GetState(tracked.PrefabName);
        var hero = ToolCopyRules.FollowsHero.Contains(tracked.PrefabName) ? HeroController.SilentInstance : null;
        return ToolMessages.WriteSpawn(tracked.Id, new ToolSpawn {
            PrefabName = tracked.PrefabName,
            Poisoned = Gameplay.PoisonPouchTool.IsEquipped,
            Scale = transform.lossyScale,
            Z = transform.position.z,
            Snapshot = ToolSnapshot.Of(thing),
            Extra = state != null && state.IsSettled(thing) ? state.Write(thing) : [],
            Follows = hero != null,
            Offset = hero != null ? (Vector2) (transform.position - hero.transform.position) : Vector2.zero
        });
    }

    /// <summary>
    /// Stops following a thing that is gone.
    /// </summary>
    private static void Forget(TrackedTool tracked) {
        LiveIds.Remove(tracked.Id);

        List<Fsm>? gone = null;
        foreach (var pair in LocalFsms) {
            if (pair.Value.Tool == tracked) {
                (gone ??= []).Add(pair.Key);
            }
        }

        foreach (var pair in StreamFsms) {
            if (pair.Value == tracked) {
                (gone ??= []).Add(pair.Key);
            }
        }

        if (gone == null) {
            return;
        }

        foreach (var fsm in gone) {
            LocalFsms.Remove(fsm);
            StreamFsms.Remove(fsm);
            PutBack(fsm);
        }
    }

    /// <summary>
    /// Sends the list of what of the local player's tools is out, the element of the needle, whether the lantern glows
    /// and whether they carry the white flower, every so often.
    /// </summary>
    public static void Tick() {
        _liveListTimer -= Time.unscaledDeltaTime;
        if (_liveListTimer > 0f) {
            return;
        }

        _liveListTimer = LiveListInterval;
        var hero = HeroController.SilentInstance;
        var element = hero != null ? hero.NailImbuement.GetCurrentElement(true) : NailElements.None;
        MessageReady?.Invoke(
            ToolMessages.WriteLiveList(element, _lanternShown, LiveIds, PlayerData.instance.HasWhiteFlower)
        );
    }

    /// <summary>
    /// Sends that a damager of a followed thing landed a hit on an enemy.
    /// </summary>
    private static void OnLocalDamagedEnemy(DamageEnemies damager) {
        if (damager == null) {
            return;
        }

        var tracked = damager.GetComponentInParent<TrackedTool>();
        if (tracked == null || !tracked.Live) {
            return;
        }

        var index = Array.IndexOf(tracked.Damagers, damager);
        if (index >= 0) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Hit, tracked.Id, (byte) index));
        }
    }

    /// <summary>
    /// Makes a change of state. A change of a followed thing for a reason that only this game knows of goes to the
    /// partner, and the same change of a copy of the partner's thing is left to the thrower's game, which sends it, but
    /// for the change by which the local player takes a thing that any player can take, which is theirs from then on.
    /// </summary>
    private static bool OnDoTransition(
        Func<Fsm, FsmTransition, bool, bool> orig,
        Fsm self,
        FsmTransition transition,
        bool isGlobal
    ) {
        var eventName = transition?.FsmEvent?.Name;
        var from = self.ActiveStateName;
        if (eventName != null && self != _letThrough && CopyFsms.TryGetValue(self, out var copyEvents) &&
            copyEvents.Has(from, eventName)) {
            if (TakeOf(self, from, eventName) is { } take) {
                TakeAsOwn(take.Copy, take.Struck);
            } else {
                if (copyEvents.IsInOneStateOnly(from, eventName) &&
                    (!Holds.TryGetValue(self, out var held) || held.State != from)) {
                    Holds[self] = (from, transition!, Time.time);
                    if (!_watchingHolds) {
                        _watchingHolds = true;
                        MonoBehaviourUtil.Instance.OnUpdateEvent += WatchHolds;
                    }
                }

                return false;
            }
        }

        var changed = orig(self, transition!, isGlobal);
        if (changed && StreamFsms.TryGetValue(self, out var streamed)) {
            streamed.QueueMotion();
        }

        if (changed && eventName != null && LocalFsms.TryGetValue(self, out var local) &&
            local.Events.Has(from, eventName)) {
            local.Tool.QueueStateChange(local.Index, transition!.ToState, self);
            if (ReelbugState.IsCatch(local.Tool.PrefabName, self.Name, transition.ToState)) {
                var ownWay = ReelbugState.GoesOwnWay(
                    local.Tool.gameObject, local.Tool.PrefabName, self.Name, transition.ToState
                );
                ReelbugState.SayCaught(local.Tool.gameObject, local.Tool.Id, ownWay);
                if (ownWay) {
                    local.Tool.GoesOwnWayAfterChanges();
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// Watches the copies that hold a change for the thrower's game, every frame while there are any: a copy whose
    /// state changed meanwhile got the thrower's change, or is gone; one that held it for <see cref="LongestHold"/>
    /// makes it by itself, as the thrower's change got lost on the way, and rolls for itself what the state it goes
    /// to rolls, where it would have taken what the thrower's rolled.
    /// </summary>
    private static void WatchHolds() {
        var now = Time.time;
        foreach (var hold in Holds) {
            if (hold.Key.ActiveStateName != hold.Value.State || !CopyFsms.ContainsKey(hold.Key) ||
                now - hold.Value.Since >= LongestHold) {
                HoldsOver.Add(hold.Key);
            }
        }

        // A copy that goes on may end, and another one's hold with it
        foreach (var fsm in HoldsOver) {
            if (!Holds.TryGetValue(fsm, out var hold)) {
                continue;
            }

            Holds.Remove(fsm);
            if (fsm.ActiveStateName == hold.State && CopyFsms.ContainsKey(fsm)) {
                GoOnWithoutThrower(fsm, hold.State, hold.Transition, now - hold.Since);
            }
        }

        HoldsOver.Clear();
        if (Holds.Count == 0) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= WatchHolds;
            _watchingHolds = false;
        }
    }

    /// <summary>
    /// Has the state machine of a copy go on by its own changes of state while something runs, as the game's own steps
    /// would take it: what is caught that the local player saw nothing of takes its look so (see ReelbugState).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="run">What runs.</param>
    public static void LetThrough(Fsm fsm, Action run) {
        var outer = _letThrough;
        _letThrough = fsm;
        try {
            run();
        } finally {
            _letThrough = outer;
        }
    }

    /// <summary>
    /// Makes the change of state of a copy that it held for the thrower's game, whose change never came.
    /// </summary>
    private static void GoOnWithoutThrower(Fsm fsm, string state, FsmTransition transition, float held) {
        var rolled = RollForCopy(fsm, transition.ToState);
        Logger.Info(
            $"[Tools] A copy of the partner's thing held '{state}' of '{fsm.Name}' for {held:0.0} s for the partner's " +
            $"change of state, which never came (lost on the way), and goes to '{transition.ToState}' by itself" +
            (rolled.Length > 0 ? $", rolling {rolled} itself" : "")
        );

        _letThrough = fsm;
        try {
            fsm.Event(transition.FsmEvent);
        } finally {
            _letThrough = null;
        }
    }

    /// <summary>
    /// Rolls for a copy the numbers that a state rolls as it is entered and that the copy otherwise takes from the
    /// thrower's game, the way the switched-off actions roll them, for a copy that goes to that state by itself.
    /// </summary>
    /// <returns>The names and numbers rolled, or nothing.</returns>
    private static string RollForCopy(Fsm fsm, string toState) {
        if (!LeftRolls.TryGetValue(fsm, out var rolls)) {
            return "";
        }

        var rolled = "";
        foreach (var action in rolls) {
            if (action.State?.Name != toState) {
                continue;
            }

            switch (action) {
                case RandomInt { storeResult: { } whole } roll:
                    whole.Value = roll.inclusiveMax
                        ? UnityEngine.Random.Range(roll.min.Value, roll.max.Value + 1)
                        : UnityEngine.Random.Range(roll.min.Value, roll.max.Value);
                    rolled += $"{(rolled.Length > 0 ? ", " : "")}{whole.Name} {whole.Value}";
                    break;
                case RandomFloat { storeResult: { } number } roll:
                    number.Value = UnityEngine.Random.Range(roll.min.Value, roll.max.Value);
                    rolled += $"{(rolled.Length > 0 ? ", " : "")}{number.Name} {number.Value:0.##}";
                    break;
            }
        }

        return rolled;
    }

    /// <summary>
    /// Reads the numbers, whole or not, and the switches, of a state machine of a followed thing that go with its
    /// changes of state, a switch as 1 when it is on.
    /// </summary>
    internal static float[] ReadCarriedFloats(Fsm fsm, TrackedTool tracked) {
        var names = ToolCopyRules.GetCarriedFloats(tracked.PrefabName, fsm.Name);
        var floats = new float[names.Length];
        for (var i = 0; i < names.Length; i++) {
            floats[i] = fsm.Variables.FindFsmFloat(names[i]) is { } number ? number.Value
                : fsm.Variables.FindFsmInt(names[i]) is { } whole ? whole.Value
                : fsm.Variables.FindFsmBool(names[i]) is { Value: true } ? 1f
                : 0f;
        }

        return floats;
    }

    /// <summary>
    /// Answers whether a tool is equipped, with the thrower's pouch while a copy of the partner's thing checks for it.
    /// </summary>
    private static bool OnIsEquipped(Func<ToolItem, bool> orig, ToolItem self) {
        if (_pouchOverride is { } poisoned && self == Gameplay.PoisonPouchTool) {
            return poisoned;
        }

        return orig(self);
    }

    /// <summary>
    /// Tells the room that a pin stopped, as one that sticks in a wall or breaks does, for the local player's pins only.
    /// A contest of throwing pins at targets counts every pin that stops without a hit as a miss of the player who is
    /// taking part, and it counted the copies of the partner's pins too, which fly wherever the partner throws them.
    /// </summary>
    private static void OnPinEnded(Action<ToolPin> orig, ToolPin self) {
        if (RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Has a pin take the look of the pouch that poisons it, like <see cref="OnClawsCheckPoison"/>.
    /// </summary>
    private static void OnPinCheckPoison(Action<ToolPin> orig, ToolPin self) {
        CheckPoisonAs(self.gameObject, () => orig(self));
    }

    /// <summary>
    /// Turns a pin away at a tink, or at an enemy that blocks it (see <see cref="TurnPin"/>).
    /// </summary>
    private static void OnPinTinked(Action<ToolPin> orig, ToolPin self) {
        // A piercer - the long pin - goes on through a tink: the game's own turn does nothing to it, and nothing turned
        // was sent and written down (review of e344a47)
        if (self.piercer) {
            orig(self);
            return;
        }

        TurnPin(() => orig(self), self, "is turned away");
    }

    /// <summary>
    /// Blows a pin away in a wind (see <see cref="TurnPin"/>).
    /// </summary>
    private static void OnPinBlownAway(Action<ToolPin> orig, ToolPin self) {
        TurnPin(() => orig(self), self, "is blown away");
    }

    /// <summary>
    /// Deflects a pin off something that deflects it (see <see cref="TurnPin"/>).
    /// </summary>
    private static void OnPinDeflected(Action<ToolPin> orig, ToolPin self) {
        TurnPin(() => orig(self), self, "is deflected");
    }

    /// <summary>
    /// Turns a pin: the local player's pin, which then sends its flight, and never a copy of the partner's pin by
    /// itself, which takes the turn from the flight that the thrower's game sends. Each turn rolls where the pin goes,
    /// and what turns it - a tink of the room, an enemy, a wind - is the thrower's game's to know of. A pin that strikes
    /// the wall of a tink waits there for the tink to turn it, and so does the copy, until the thrower's flight comes.
    /// </summary>
    private static void TurnPin(Action turn, ToolPin pin, string how) {
        if (IsThrowerCopy(pin.gameObject)) {
            return;
        }

        turn();
        SendPinFlight(pin, how);
    }

    /// <summary>
    /// Sends the flight of the local player's pin after a change of it, with a line in the log.
    /// </summary>
    private static void SendPinFlight(ToolPin pin, string how) {
        if (!pin.TryGetComponent<TrackedTool>(out var tracked)) {
            return;
        }

        tracked.QueueMotion();
        var place = pin.transform.position;
        Logger.Info(
            $"[Tools] This player's '{tracked.PrefabName}' ({tracked.Id}) {how} at ({place.x:0.00}, {place.y:0.00}), " +
            "as the partner is told"
        );
    }

    /// <summary>
    /// Sends the flight of the local player's pin that their attack struck back, once it is on its way, and again as the
    /// game turns it the way it flies a moment later (see <see cref="FlightAfterEachStep"/>).
    /// </summary>
    private static IEnumerator OnPinStruckBack(
        Func<ToolPin, GameObject, IEnumerator> orig,
        ToolPin self,
        GameObject attack
    ) {
        return FlightAfterEachStep(orig(self, attack), self);
    }

    /// <summary>
    /// Runs the steps of a strike back of the local player's pin, and sends its flight after each: the first sets it
    /// flying, and the game turns it the way it flies only after a hundredth of a second. Sent only after the first, the
    /// copy flew on turned the way the pin tumbled before (review of e344a47).
    /// </summary>
    private static IEnumerator FlightAfterEachStep(IEnumerator steps, ToolPin pin) {
        var how = "is struck back";
        while (steps.MoveNext()) {
            SendPinFlight(pin, how);
            how = "flies on, struck back";
            yield return steps.Current;
        }

        SendPinFlight(pin, how);
    }

    /// <summary>
    /// Lets a pin run into what deflects it, breaks it or strikes it back: the local player's pin, and never a copy of
    /// the partner's, whose deflectors, hazards and attacks are the thrower's game's.
    /// </summary>
    private static void OnPinTrigger(Action<ToolPin, Collider2D> orig, ToolPin self, Collider2D collision) {
        // Nor the local player's pin by the copy of the partner's attack, which in the game could never strike it back
        // (D08; review of e344a47)
        if (IsThrowerCopy(self.gameObject) || IsForeignAttack(self.gameObject, collision)) {
            return;
        }

        orig(self, collision);
    }

    /// <summary>
    /// Sticks a pin in a wall: the local player's pin, which then sends where it stuck, and a copy of the partner's pin
    /// that gets to the wall first, which then never breaks by itself: how long a stuck pin stays is rolled, and the
    /// break of the thrower's pin comes from their game.
    /// </summary>
    private static void OnPinStuck(Action<ToolPin> orig, ToolPin self) {
        orig(self);
        if (IsThrowerCopy(self.gameObject)) {
            self.breakTimer = 0f;
            return;
        }

        SendPinFlight(self, "sticks in the wall");
    }

    /// <summary>
    /// Has a pin strike an enemy: the local player's pin, which then sends that it struck, and never a copy of the
    /// partner's pin by itself, which strikes as the thrower's did once that comes. The enemies are the thrower's
    /// game's to know of.
    /// </summary>
    private static void OnPinStrikes(Action<ToolPin> orig, ToolPin self) {
        if (IsThrowerCopy(self.gameObject) && !PinState.IsApplying) {
            return;
        }

        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, PinState.Strikes));
            Logger.Info($"[Tools] This player's '{tracked.PrefabName}' ({tracked.Id}) strikes an enemy");
        }
    }

    /// <summary>
    /// Sends that the local player's pin broke, once.
    /// </summary>
    private static void OnPinBreak(Action<ToolPin> orig, ToolPin self) {
        var broken = self.isBroken;
        orig(self);
        if (!broken && self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, PinState.Shatters));
            Logger.Info($"[Tools] This player's '{tracked.PrefabName}' ({tracked.Id}) breaks");
        }
    }

    /// <summary>
    /// Has claws take the look of the pouch that poisons them: the local player's pouch for their own claws, and the
    /// thrower's for a copy of the partner's.
    /// </summary>
    private static void OnClawsCheckPoison(Action<ToolBoomerang> orig, ToolBoomerang self) {
        CheckPoisonAs(self.gameObject, () => orig(self));
    }

    /// <summary>
    /// Has a ring take the look of the pouch that poisons it, like <see cref="OnClawsCheckPoison"/>.
    /// </summary>
    private static void OnRingCheckPoison(Action<ToolRing> orig, ToolRing self) {
        CheckPoisonAs(self.gameObject, () => orig(self));
    }

    /// <summary>
    /// Runs a check of a thing for the poison pouch, as the thrower if the thing is a copy of the partner's.
    /// </summary>
    private static void CheckPoisonAs(GameObject thing, Action check) {
        var copy = thing.GetComponentInParent<RemoteToolCopy>(true);
        if (copy == null || !copy.FromThrower) {
            check();
            return;
        }

        _pouchOverride = copy.Poisoned;
        try {
            check();
        } finally {
            _pouchOverride = null;
        }
    }

    /// <summary>
    /// Sends the flight of the local player's claws after a hit on them sent them off another way.
    /// </summary>
    private static IHitResponder.HitResponse OnClawsHit(
        Func<ToolBoomerang, HitInstance, IHitResponder.HitResponse> orig,
        ToolBoomerang self,
        HitInstance hit
    ) {
        var response = orig(self, hit);
        if (response.response != IHitResponder.Response.None && self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }

        return response;
    }

    /// <summary>
    /// Knocks claws back off a blocking enemy: the local player's claws, which then send their flight, and never a
    /// copy of the partner's claws, which takes it from the thrower's game.
    /// </summary>
    private static void OnClawsTinked(Action<ToolBoomerang> orig, ToolBoomerang self) {
        if (IsThrowerCopy(self.gameObject)) {
            return;
        }

        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }
    }

    /// <summary>
    /// Sends that the local player's claws broke, which they may do because they left the local player's view.
    /// </summary>
    private static void OnClawsBreak(Action<ToolBoomerang> orig, ToolBoomerang self) {
        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id));
        }
    }

    /// <summary>
    /// Bounces a ring off a wall: the local player's ring, which then sends where it goes, and never a copy of the
    /// partner's ring, which takes every bounce from the thrower's game and meanwhile stops at the wall.
    /// </summary>
    private static void OnRingCollision(Action<ToolRing, Collision2D> orig, ToolRing self, Collision2D collision) {
        if (IsThrowerCopy(self.gameObject)) {
            return;
        }

        orig(self, collision);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }
    }

    /// <summary>
    /// Bounces a ring off an enemy it hit, like <see cref="OnRingCollision"/>.
    /// </summary>
    private static void OnRingDamagedEnemy(Action<ToolRing, GameObject> orig, ToolRing self, GameObject enemy) {
        if (IsThrowerCopy(self.gameObject)) {
            return;
        }

        orig(self, enemy);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }
    }

    /// <summary>
    /// Bounces a ring back off something that turned it away, like <see cref="OnRingCollision"/>.
    /// </summary>
    private static void OnRingTinkBounce(Action<ToolRing> orig, ToolRing self) {
        if (IsThrowerCopy(self.gameObject)) {
            return;
        }

        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }
    }

    /// <summary>
    /// Sends that the local player's ring broke.
    /// </summary>
    private static void OnRingBreak(Action<ToolRing> orig, ToolRing self) {
        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id));
        }
    }

    /// <summary>
    /// Has a pellet take a hit: a pellet of the local player, which then sends the way its chances went, and never a
    /// copy of the partner's pellet by itself, which goes the way the thrower's went.
    /// </summary>
    private static void OnPelletHit(
        Action<SimpleProjectile, Collision2D> orig,
        SimpleProjectile self,
        Collision2D collision
    ) {
        if (IsThrowerCopy(self.gameObject) && !PelletState.IsApplying) {
            return;
        }

        orig(self, collision);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.QueueMotion();
        }
    }

    /// <summary>
    /// Sends that the local player's snare bursts, which an enemy that walked into it set off.
    /// </summary>
    private static IEnumerator OnSnareBurst(Func<SilkSnare, IEnumerator> orig, SilkSnare self) {
        var burst = orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, SnareState.Burst));
        }

        return burst;
    }

    /// <summary>
    /// Sends that the sparks of the local hero's flint flare up.
    /// </summary>
    private static void OnFlintFlareUp(Action<FlintUseEffects> orig, FlintUseEffects self) {
        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, FlintState.FlareUp));
        }
    }

    /// <summary>
    /// Sends that the sparks of the local hero's flint die down.
    /// </summary>
    private static void OnFlintDieDown(Action<FlintUseEffects> orig, FlintUseEffects self) {
        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, FlintState.DieDown));
        }
    }

    /// <summary>
    /// Sends that the local hero's needle took on an element or lost it, which only the local hero has: the element
    /// that the needle shows then, which a tool worn can give it for good, by itself and with the element of another.
    /// The game calls this from within once more for the look of such a tool, with the element of the other left as it
    /// is, which is part of the same change.
    /// </summary>
    private static void OnImbue(
        Action<HeroNailImbuement, NailElements, bool> orig,
        HeroNailImbuement self,
        NailElements element,
        bool setPrimary
    ) {
        orig(self, element, setPrimary);
        if (setPrimary) {
            MessageReady?.Invoke(ImbuedNail.Write(self.GetCurrentElement(true)));
        }
    }

    /// <summary>
    /// Sends that the glow of the local hero's lantern goes on or off, which only the local hero has: as the lantern is
    /// worn or taken off, as the hero comes into a room, and as the game clears the effects around the hero away and
    /// brings them back.
    /// </summary>
    private static void OnLanternEffects(Action<HeroWispLantern, bool> orig, HeroWispLantern self, bool on) {
        orig(self, on);
        _lanternShown = on;
        MessageReady?.Invoke(WispLantern.Write(on));
        Logger.Info($"[Tools] This player's wisp lantern glow goes {(on ? "on" : "off")}");
    }

    /// <summary>
    /// Fades a snare: the local player's snare, which then sends it, and never a copy of the partner's snare by itself,
    /// which fades when the thrower's does rather than when this player rests or sets a snare next to it.
    /// </summary>
    private static void OnSnareFade(Action<SilkSnare> orig, SilkSnare self) {
        if (IsThrowerCopy(self.gameObject) && !SnareState.IsApplying) {
            return;
        }

        orig(self);
        if (self.TryGetComponent<TrackedTool>(out var tracked)) {
            tracked.Post(ToolMessages.WriteSimple(ToolMessageKind.Break, tracked.Id, SnareState.Fade));
        }
    }

    /// <summary>
    /// Whether something is part of a copy of a thing of the partner's that the thrower's game keeps up to date.
    /// </summary>
    public static bool IsThrowerCopy(GameObject gameObject) {
        var copy = gameObject.GetComponentInParent<RemoteToolCopy>(true);
        return copy != null && copy.FromThrower;
    }

    /// <summary>
    /// Whether something is a part of a copy of another player's thing that is as the game has the thing (see
    /// ToolCopyRules.AsInTheGame).
    /// </summary>
    public static bool IsAsInTheGame(GameObject gameObject) {
        var copy = gameObject.GetComponentInParent<RemoteToolCopy>(true);
        return copy != null && ToolCopyRules.AsInTheGame.Contains(copy.PrefabName);
    }

    /// <summary>
    /// Whether something is a part of a copy of another player's thing that the local player may take, as any player
    /// may take the thing, while the thrower's game keeps it up to date (see ToolCopyRules.GetTakeRule).
    /// </summary>
    private static bool IsTakeableCopy(GameObject gameObject) {
        var copy = gameObject.GetComponentInParent<RemoteToolCopy>(true);
        return copy != null && copy.FromThrower && ToolCopyRules.GetTakeRule(copy.PrefabName) != null;
    }

    #endregion

    #region Spawning

    /// <summary>
    /// Catches what the hero throws, marks what the local player's tools spawn as theirs and follows what the hero's
    /// handling of their tools spawns, and has the copies of the partner's tools spawn their own private copies of
    /// things. Other copies of the partner's attacks are left to spawn as they always have.
    /// </summary>
    private static GameObject OnSpawn(
        SpawnMethod orig,
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    ) {
        var owner = prefab != null ? FsmExecutionStack.ExecutingFsm?.GameObject : null;
        var copy = owner != null ? owner.GetComponentInParent<RemoteToolCopy>(true) : null;

        // What a copy that the local player took spawns is theirs, as the game spawns it for its own player's
        if (copy is { TakenHere: true }) {
            copy = null;
        }

        var twinned = false;
        if (copy != null && !IsCopyPrefab(prefab!) && GetTwin(prefab!) is { } twin) {
            prefab = twin;
            twinned = true;
        }

        var spawned = orig(prefab!, parent, position, rotation, stealActiveSpawned);
        if (spawned == null) {
            return spawned!;
        }

        try {
            if (_throwPrefab != null && prefab == _throwPrefab && _thrown == null) {
                _thrown = spawned;
            } else if (twinned) {
                // What it spawns in turn comes from its own private copies as well
                var poisoned = copy!.Poisoned;
                var marker = spawned.AddComponentIfNotPresent<RemoteToolCopy>();
                marker.Poisoned = poisoned;
                marker.Thrower = copy.Thrower;
                PrepareCopy(spawned, prefab!.name, poisoned, copy.Thrower);
                TeammateEffects.Faint(
                    spawned,
                    spawned.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic
                );
                var place = spawned.transform.position;
                Logger.Info(
                    $"[Tools] The copy of the partner's '{copy.PrefabName}' lets out its own '{prefab!.name}' at " +
                    $"({place.x:0.00}, {place.y:0.00}, z {place.z:0.000}), turned " +
                    $"{spawned.transform.eulerAngles.z:0}; {ThrownTool.DescribePictures(spawned)}"
                );
                ThrownTool.SayPicturesLater(
                    spawned, $"The partner's '{prefab.name}' let out by the copy of their '{copy.PrefabName}'"
                );
            } else if (copy != null) {
                // A puff or a spark of the game's, which comes out for this player's own tools as well
                TeammateEffects.Faint(spawned, false);
            } else if (ToolCopyRules.WornSpawns.Contains(prefab!.name)) {
                // The wisps that the lantern the hero wears sends and the silk bundles of the reaper crest, which the
                // game's own code spawns rather than the state machine that uses their tools; the wisps' blows are
                // counted already, as the hero's. They are the local player's, which the copies of another player's
                // swing shown here do not touch: those reaped this player's bundles for them. Another player takes a
                // bundle in their own game (see GiveTo)
                spawned.AddComponentIfNotPresent<LocalToolComponent>();
                Track(spawned, prefab.name);
            } else if (IsHurtSpawn(prefab!)) {
                // What the hero spawns with a tool on as they are hurt is theirs, as the hero's own code spawns it
                // rather than the state machine that uses their tools
                spawned.AddComponentIfNotPresent<LocalToolComponent>();
                Track(spawned, prefab!.name);
            } else if (owner != null) {
                // Only something that can be touched can be set off; a sound or a puff of dust is left unmarked
                if (spawned.GetComponentInChildren<Collider2D>(true) != null && IsLocalToolSpawner(owner)) {
                    var mark = spawned.AddComponentIfNotPresent<LocalToolComponent>();
                    if (!IsHeroToolsFsm()) {
                        ThrownTool.SayIfItStays(spawned, prefab!.name, mark);
                    }
                }

                if (IsHeroToolsFsm() && ToolCopyRules.HeroToolSpawns.Contains(prefab!.name)) {
                    Track(spawned, prefab.name);
                } else if (owner.TryGetComponent<TrackedTool>(out var letOutBy) && letOutBy.Live &&
                           ToolCopyRules.LetOutByTracked.Contains(prefab!.name)) {
                    Track(spawned, prefab.name);
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not sort out whose '{spawned.name}' was spawned: {e.Message}");
        }

        return spawned;
    }

    /// <summary>
    /// Whether an FSM that spawns something belongs to a tool of the local player, or is the one of the hero that
    /// uses their tools.
    /// </summary>
    private static bool IsLocalToolSpawner(GameObject owner) {
        return LocalToolComponent.IsLocalTool(owner) || IsHeroToolsFsm();
    }

    /// <summary>
    /// Whether a prefab is one of the copied things that the local hero spawns as they are hurt with a tool on.
    /// </summary>
    private static bool IsHurtSpawn(GameObject prefab) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return false;
        }

        ReadHurtSpawns(hero);
        return HurtSpawns.Contains(prefab);
    }

    /// <summary>
    /// Reads which copied things the hero spawns as they are hurt with a tool on, once for each hero.
    /// </summary>
    private static void ReadHurtSpawns(HeroController hero) {
        if (_hurtSpawnsOf == hero) {
            return;
        }

        _hurtSpawnsOf = hero;
        HurtSpawns.Clear();
        if (!hero.TryGetComponent<HeroDamageSpawn>(out var spawner) ||
            HurtSpawnsField?.GetValue(spawner) is not Array spawns) {
            Logger.Warn("[Tools] The hero has no list of what it spawns as it is hurt; none of it shows to the partner");
            return;
        }

        foreach (var spawn in spawns) {
            var prefab = spawn?.GetType().GetField("Prefab", InstanceFlags)?.GetValue(spawn) as GameObject;
            if (prefab != null && ToolCopyRules.HeroToolSpawns.Contains(prefab.name)) {
                HurtSpawns.Add(prefab);
            }
        }

        var names = "";
        foreach (var prefab in HurtSpawns) {
            names += $"{(names.Length > 0 ? ", " : "")}'{prefab.name}'";
        }

        Logger.Info(
            $"[Tools] Of what the hero spawns as it is hurt with a tool on, {spawns.Length} in all, these show to " +
            $"the partner: {(names.Length > 0 ? names : "none")}"
        );
    }

    /// <summary>
    /// Whether the FSM that runs now is the one of the local hero that uses their tools.
    /// </summary>
    private static bool IsHeroToolsFsm() {
        var hero = HeroController.SilentInstance;
        return hero != null && hero.toolsFSM != null && FsmExecutionStack.ExecutingFsm == hero.toolsFSM.Fsm;
    }

    /// <summary>
    /// Whether a prefab is one of the copies made here. The pool spawns a prefab it has no pool for by making the pool
    /// and spawning the prefab again, and when that prefab is a private copy, the second spawn must not copy it once
    /// more: each copy would be new and poolless in turn, and the spawns would nest until the stack ran out.
    /// </summary>
    private static bool IsCopyPrefab(GameObject prefab) {
        return _holder != null && prefab.transform.parent == _holder.transform;
    }

    /// <summary>
    /// Gets the private copy of a thing that the partner's tools spawn, making it the first time, or null for a thing
    /// that can't hit, set anything off or run anything of its own, like a puff of dust or a sound.
    /// </summary>
    private static GameObject? GetTwin(GameObject prefab) {
        if (Twins.TryGetValue(prefab, out var twin)) {
            return twin;
        }

        if (prefab.GetComponentInChildren<DamageEnemies>(true) == null &&
            prefab.GetComponentInChildren<DamageHero>(true) == null &&
            prefab.GetComponentInChildren<PlayMakerFSM>(true) == null) {
            Twins[prefab] = null;
            return null;
        }

        twin = MakeCopyPrefab(prefab);
        Twins[prefab] = twin;
        return twin;
    }

    /// <summary>
    /// The prefab of a copied thing by its name, from the things that the copied tools throw and that the hero's
    /// handling of their tools spawns.
    /// </summary>
    /// <param name="name">The name of the prefab.</param>
    /// <returns>The prefab, or null if there is no copied thing of that name.</returns>
    public static GameObject? FindPrefab(string name) {
        if (_prefabs == null || !_prefabs.ContainsKey(name) && MissingPrefabs.Add(name)) {
            _prefabs = FindPrefabs();

            // What the hero spawns as it is hurt is only known with a hero: looked for again once there is one
            if (!_prefabs.ContainsKey(name) && HeroController.SilentInstance == null) {
                MissingPrefabs.Remove(name);
            }
        }

        return _prefabs.TryGetValue(name, out var prefab) ? prefab : null;
    }

    /// <summary>
    /// The prefab of a thing that a followed thing lets out (see ToolCopyRules.LetOutByTracked) by its name, from what
    /// the game has loaded: they come from what is caught, which is no part of the hero. One that is not loaded yet is
    /// looked for again the next time, as a room loads what its waters hold.
    /// </summary>
    /// <param name="name">The name of the prefab.</param>
    /// <returns>The prefab, or null if it is not loaded.</returns>
    public static GameObject? FindLetOutPrefab(string name) {
        if (LetOutPrefabs.TryGetValue(name, out var prefab) && prefab != null) {
            return prefab;
        }

        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (candidate.name == name && !candidate.scene.IsValid() && candidate.transform.parent == null) {
                LetOutPrefabs[name] = candidate;
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The prefabs of every copied thing (see <see cref="FindPrefabs"/>), found again, as what the hero spawns as it is
    /// hurt is only known with a hero.
    /// </summary>
    public static ICollection<GameObject> AllPrefabs() {
        _prefabs = FindPrefabs();
        return _prefabs.Values;
    }

    /// <summary>
    /// Finds the prefabs of the copied things: what each copied tool throws, in either of its states for a tool that
    /// can be switched between two, what the hero's handling of their tools spawns, what the hero spawns as they are
    /// hurt with a tool on, and the wisps of the lantern.
    /// </summary>
    private static Dictionary<string, GameObject> FindPrefabs() {
        var prefabs = new Dictionary<string, GameObject>();
        foreach (var tool in ToolItemManager.GetAllTools()) {
            if (tool == null || !ToolCopyRules.ThrownTools.Contains(tool.name)) {
                continue;
            }

            AddPrefab(prefabs, tool.Usage.ThrowPrefab);
            if (tool is not ToolItemToggleState) {
                continue;
            }

            foreach (var stateField in ToggleStateFields) {
                var state = stateField?.GetValue(tool);
                var usage = state?.GetType().GetField("Usage", InstanceFlags)?.GetValue(state);
                var throwPrefab = usage?.GetType().GetField("ThrowPrefab", InstanceFlags)?.GetValue(usage);
                AddPrefab(prefabs, throwPrefab as GameObject);
            }
        }

        AddHeroToolPrefabs(prefabs);
        if (HeroController.SilentInstance is { } hero) {
            ReadHurtSpawns(hero);
            foreach (var prefab in HurtSpawns) {
                AddPrefab(prefabs, prefab);
            }

            // From the lantern under the local hero, which every hero has, whether they wear it or not
            var lantern = hero.GetComponentInChildren<HeroWispLantern>(true);
            AddPrefab(prefabs, lantern != null ? WispPrefabField?.GetValue(lantern) as GameObject : null);
        }

        AddPrefab(prefabs, Gameplay.ReaperBundlePrefab);

        return prefabs;
    }

    /// <summary>
    /// Adds the prefabs of the copied things that the hero's handling of their tools spawns, which its actions name
    /// outright; a variable of it may hold something that was spawned from one, which is never a prefab.
    /// </summary>
    private static void AddHeroToolPrefabs(Dictionary<string, GameObject> prefabs) {
        var hero = HeroController.SilentInstance;
        var states = hero != null && hero.toolsFSM != null ? hero.toolsFSM.Fsm?.States : null;
        if (states == null) {
            return;
        }

        foreach (var state in states) {
            if (state?.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (action == null) {
                    continue;
                }

                foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                    var prefab = field.GetValue(action) switch {
                        FsmGameObject { UseVariable: false } named => named.Value,
                        GameObject gameObject => gameObject,
                        _ => null
                    };
                    if (prefab != null && ToolCopyRules.HeroToolSpawns.Contains(prefab.name)) {
                        AddPrefab(prefabs, prefab);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Adds a prefab by its name, if there is one.
    /// </summary>
    private static void AddPrefab(Dictionary<string, GameObject> prefabs, GameObject? prefab) {
        if (prefab != null) {
            prefabs[prefab.name] = prefab;
        }
    }

    /// <summary>
    /// Gets what the copies of a thrown thing are made from, making it the first time. It stays switched off, so every
    /// copy made from it starts switched off and can be set up before anything in it runs.
    /// </summary>
    /// <param name="prefab">The prefab of the thing.</param>
    public static GameObject GetCopyPrefab(GameObject prefab) {
        if (CopyPrefabs.TryGetValue(prefab, out var copyPrefab) && copyPrefab != null) {
            return copyPrefab;
        }

        copyPrefab = MakeCopyPrefab(prefab);
        copyPrefab.SetActive(false);
        ToolCopyRules.GetState(prefab.name)?.PrepareCopyPrefab(copyPrefab);
        CopyPrefabs[prefab] = copyPrefab;
        return copyPrefab;
    }

    /// <summary>
    /// Makes a copy of a prefab that belongs to the partner: it is marked as theirs, counts against none of the local
    /// player's tools and can't hurt the local player, but for the pins and tacks with PvP on, whose hurt ThrownTool
    /// gives them (ThrownTool.PvpDamageOf), and what is as the game has it (ToolCopyRules.AsInTheGame). Taken out of it
    /// is what would reach into this game: what breaks it by this player's view, spends this player's tools, deals its
    /// damage by any other way than a hit, ends the local player's own dust clouds, lets this player's attacks knock it
    /// about, or lets this player pick it up. Switched off rather than taken out is what shakes the screen, since the
    /// animation events that call it still find it.
    /// </summary>
    private static GameObject MakeCopyPrefab(GameObject prefab) {
        if (_holder == null) {
            _holder = new GameObject("Partner Tool Copies");
            _holder.SetActive(false);
            Object.DontDestroyOnLoad(_holder);
        }

        // Under the holder nothing in it wakes up, while the copies made from it are free of it
        var copyPrefab = Object.Instantiate(prefab, _holder.transform);
        copyPrefab.name = prefab.name;
        copyPrefab.AddComponentIfNotPresent<RemoteAttackComponent>();

        // A limiter without a tool counts nothing, and can still break its own thing when told to
        foreach (var limiter in copyPrefab.GetComponentsInChildren<ToolItemLimiter>(true)) {
            LimiterToolField?.SetValue(limiter, null);
        }

        if (!ToolCopyRules.AsInTheGame.Contains(prefab.name)) {
            RemoveAll<DamageHero>(copyPrefab);
        }

        // Only the player whose it is picks it up: a copy of their rosaries or shards never goes into this player's
        RemoveAll<CurrencyObjectBase>(copyPrefab);
        RemoveAll<FreezeMomentOnEnable>(copyPrefab);
        RemoveAll<ToolBreakRangeHandler>(copyPrefab);
        RemoveAll<ToolUsageCounter>(copyPrefab);
        RemoveAll<TagDamager>(copyPrefab);
        RemoveAll<DustpiloExplosion>(copyPrefab);
        RemoveAll<TinkEffect>(copyPrefab);

        foreach (var shaker in copyPrefab.GetComponentsInChildren<CameraControlAnimationEvents>(true)) {
            shaker.enabled = false;
        }

        foreach (var shaker in copyPrefab.GetComponentsInChildren<CameraShakeOnEnable>(true)) {
            shaker.enabled = false;
        }

        foreach (var vibration in copyPrefab.GetComponentsInChildren<VibrationPlayer>(true)) {
            vibration.enabled = false;
        }

        return copyPrefab;
    }

    /// <summary>
    /// Takes every component of a type out of an object and its children.
    /// </summary>
    private static void RemoveAll<T>(GameObject gameObject) where T : Component {
        foreach (var component in gameObject.GetComponentsInChildren<T>(true)) {
            Object.DestroyImmediate(component);
        }
    }

    /// <summary>
    /// Sets up a copy of something of the partner's once it is switched on: the thrower's equipment instead of this
    /// player's, and nothing that freezes or shakes this player's screen, writes this player's data or hurts them.
    /// One that pulls creatures pulls this game's, as the thrower's own pulls those of theirs.
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="prefabName">The name of the prefab of the thing it copies.</param>
    /// <param name="poisoned">Whether the thrower has the pouch that poisons their tools.</param>
    /// <param name="thrower">The character of the thrower, or null if it is not known.</param>
    public static void PrepareCopy(GameObject copy, string prefabName, bool poisoned, GameObject? thrower) {
        ThrownTool.MarkRemote(copy);

        foreach (var tint in copy.GetComponentsInChildren<PoisonTintBase>(true)) {
            tint.SetPoisoned(poisoned);
        }

        var take = ToolCopyRules.GetTakeRule(prefabName);
        foreach (var fsm in copy.GetComponentsInChildren<PlayMakerFSM>(true)) {
            QuietFsm(
                fsm, poisoned, thrower, ToolCopyRules.TakesPlaceFromTheThrower(prefabName, fsm.FsmName),
                ToolCopyRules.KeepsStartLook(prefabName),
                take is { } rule && rule.Fsm == fsm.FsmName ? rule.State : null
            );
        }
    }

    /// <summary>
    /// Leaves the changes of state of a copy that only the thrower's game can know of to the thrower's game.
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="prefabName">The name of the prefab of the thing it copies.</param>
    /// <param name="marker">The marker of the copy, which keeps what is left to the thrower until it is gone.</param>
    public static void LeaveToThrower(GameObject copy, string prefabName, RemoteToolCopy marker) {
        foreach (var fsm in copy.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var events = ToolCopyRules.GetThrowerEvents(prefabName, fsm.FsmName);
            if (events == null || fsm.Fsm == null) {
                continue;
            }

            CopyFsms[fsm.Fsm] = events;
            marker.Fsms.Add(fsm.Fsm);
            LeaveRollsToThrower(fsm.Fsm, ToolCopyRules.GetCarriedFloats(prefabName, fsm.FsmName));
        }
    }

    /// <summary>
    /// Switches off the actions of a state machine of a copy that roll a number, or work out the angle to something,
    /// that comes with the thrower's changes of state, so that the copy shows what the thrower's thing rolled or turned
    /// to: the thrower's game works it out, and the other games take what came out.
    /// </summary>
    private static void LeaveRollsToThrower(Fsm fsm, string[] carried) {
        if (carried.Length == 0 || fsm.States == null) {
            return;
        }

        if (!LeftRolls.TryGetValue(fsm, out var left)) {
            LeftRolls[fsm] = left = [];
        }

        foreach (var state in fsm.States) {
            if (state?.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                var rolled = action switch {
                    RandomFloat roll => roll.storeResult?.Name,
                    RandomInt roll => roll.storeResult?.Name,
                    GetAngleToTarget2D aim => aim.storeAngle?.Name,
                    _ => null
                };
                if (rolled != null && Array.IndexOf(carried, rolled) >= 0) {
                    action.Enabled = false;
                    if (!left.Contains(action)) {
                        left.Add(action);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Forgets the state machines of a copy that is gone.
    /// </summary>
    public static void ForgetCopy(RemoteToolCopy marker) {
        foreach (var fsm in marker.Fsms) {
            CopyFsms.Remove(fsm);
            LeftRolls.Remove(fsm);
            TakerActions.Remove(fsm);
            Holds.Remove(fsm);
        }

        marker.Fsms.Clear();
    }

    /// <summary>
    /// Has a damager of a copy react to a hit that the thrower's thing landed, as the thing reacts to it: the thing
    /// may slow down, bounce or break.
    /// </summary>
    public static void LandHit(DamageEnemies damager) {
        (DamagedEnemyField?.GetValue(damager) as Action)?.Invoke();
    }

    /// <summary>
    /// Breaks the copy of another player's thing that just hurt the local player, by the game's own event that breaks
    /// the thing from whatever state it is in: a change that the copy makes at once for what only this game knows of,
    /// the local player that it hurt (see ToolCopyRules.GetBreakOnHurt). The thrower's game breaks theirs as it hears
    /// of it, and so every other copy (see <see cref="TellHurt"/> and <see cref="BreakHurting"/>).
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="breaking">The state machine and the event that break it.</param>
    public static void BreakCopy(RemoteToolCopy copy, (string Fsm, string Event) breaking) {
        var fsm = copy.Fsms.Find(machine => machine.Name == breaking.Fsm);
        _letThrough = fsm;
        try {
            fsm.Event(breaking.Event);
        } finally {
            _letThrough = null;
        }
    }

    /// <summary>
    /// Tells the game of the player who threw a thing that it hurt the local player and broke here, for theirs to break
    /// (see <see cref="BreakHurting"/>).
    /// </summary>
    /// <param name="id">The number the thrower gave the thing.</param>
    /// <param name="thrower">The number of the thrower.</param>
    public static void TellHurt(byte id, ushort thrower) {
        MessageReady?.Invoke(ToolMessages.WriteHurtBy(id, thrower));
    }

    /// <summary>
    /// Breaks a thing of the local player that hurt another player in their game, where its copy broke as it did, by
    /// the game's own event that breaks it from whatever state it is in: the change of state goes to every other copy as
    /// any other that only this game knows of (USER 12-08 "扎到人就在所有人那边碎吧"). One already in the state that the
    /// event takes it to is left as it is, as a thing can hurt two players at once.
    /// </summary>
    /// <param name="id">The number of the thing.</param>
    public static void BreakHurting(byte id) {
        foreach (var pair in LocalFsms) {
            var tool = pair.Value.Tool;
            if (tool.Id != id || !tool.Live || ToolCopyRules.GetBreakOnHurt(tool.PrefabName) is not { } breaking ||
                pair.Key.Name != breaking.Fsm) {
                continue;
            }

            var fsm = pair.Key;
            var breaksTo = Array.Find(
                fsm.GlobalTransitions ?? [],
                transition => transition.EventName == breaking.Event
            )?.ToState;
            if (fsm.ActiveStateName == breaksTo) {
                Logger.Info(
                    $"[Tools] This player's '{tool.PrefabName}' ({id}) hurt another player in their game, and is " +
                    $"already in '{breaksTo}'"
                );
                return;
            }

            Logger.Info(
                $"[Tools] This player's '{tool.PrefabName}' ({id}) hurt another player in their game and broke there, " +
                $"so it breaks here from '{fsm.ActiveStateName}', and in every game"
            );
            fsm.Event(breaking.Event);
            return;
        }

        Logger.Info($"[Tools] A thing of this player's ({id}) hurt another player in their game, but is not out here");
    }

    /// <summary>
    /// The copy, and whether it is struck rather than touched, for a change of state of a copy by which the local player
    /// takes a thing that any player can take: the change that takes it from the state in which it waits to be taken,
    /// which only this player's hero or their own attack sets off here (see <see cref="IsForeignToolHit"/>). Null for
    /// any other change (see ToolCopyRules.GetTakeRule), and for a thing that is gone from that state as far as this
    /// game knows: another player's word that they took it came first (see ThrownTool.TakenElsewhere), or it holds a
    /// change out of that state for the thrower's word, as its time to fade ran out here.
    /// </summary>
    private static (RemoteToolCopy Copy, bool Struck)? TakeOf(Fsm fsm, string? from, string eventName) {
        var copy = fsm.GameObject.GetComponentInParent<RemoteToolCopy>(true);
        if (copy == null || ToolCopyRules.GetTakeRule(copy.PrefabName) is not { } take || fsm.Name != take.Fsm ||
            from != take.State || eventName != take.Touch && eventName != take.Strike || copy.TakenElsewhere ||
            Holds.TryGetValue(fsm, out var held) && held.State == from) {
            return null;
        }

        return (copy, eventName == take.Strike);
    }

    /// <summary>
    /// Makes the copy of another player's thing that the local player takes theirs, as the game has its own player take
    /// the thing: what the copy kept from acting on this player acts on them, and what it took from the thrower's game
    /// it works out itself; it goes on by itself rather than by the thrower's game, what it spawns is this player's own,
    /// and it is drawn as the game draws it. The thrower's game is told (see ThrownTool.Taken and <see cref="GiveTo"/>).
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="struck">Whether this player struck it rather than touched it.</param>
    private static void TakeAsOwn(RemoteToolCopy copy, bool struck) {
        ThrownTool.Taken(copy, struck);
        foreach (var fsm in copy.Fsms) {
            if (TakerActions.TryGetValue(fsm, out var actions)) {
                foreach (var action in actions) {
                    action.Enabled = true;
                }
            }

            if (LeftRolls.TryGetValue(fsm, out var worksOut)) {
                foreach (var action in worksOut) {
                    action.Enabled = true;
                }
            }
        }

        copy.FromThrower = false;
        copy.TakenHere = true;
        ForgetCopy(copy);
        if (copy.TryGetComponent<FaintLook>(out var faint)) {
            faint.enabled = false;
        }
    }

    /// <summary>
    /// Tells the game of the player who threw a thing that the local player took it here, for theirs to be taken by
    /// this player there too (see <see cref="GiveTo"/>).
    /// </summary>
    /// <param name="id">The number the thrower gave the thing.</param>
    /// <param name="thrower">The number of the thrower.</param>
    /// <param name="struck">Whether this player struck it rather than touched it.</param>
    public static void TellTaken(byte id, ushort thrower, bool struck) {
        MessageReady?.Invoke(ToolMessages.WriteTakenBy(id, thrower, struck));
    }

    /// <summary>
    /// Has a thing of the local player that another player took in their game taken here by them, as it was there, if
    /// it still waits to be taken: what the take does to the hero and the screen is the taker's and goes to neither of
    /// this player's, and what turns to the hero turns to the taker's character. The change of state goes to every
    /// other copy as any other. One that this player took first, or that faded, stays as it is: the taker had theirs
    /// all the same (see ToolCopyRules.GetTakeRule).
    /// </summary>
    /// <param name="id">The number of the thing.</param>
    /// <param name="taker">The character of the player who took it.</param>
    /// <param name="struck">Whether they struck it rather than touched it.</param>
    public static void GiveTo(byte id, GameObject taker, bool struck) {
        var how = struck ? "strike" : "touch";
        foreach (var pair in LocalFsms) {
            var tool = pair.Value.Tool;
            if (tool.Id != id || !tool.Live || ToolCopyRules.GetTakeRule(tool.PrefabName) is not { } take ||
                pair.Key.Name != take.Fsm) {
                continue;
            }

            var fsm = pair.Key;
            if (fsm.ActiveStateName != take.State) {
                Logger.Info(
                    $"[Tools] Another player took this player's '{tool.PrefabName}' ({id}) by a {how} in their game, " +
                    $"and here it is in '{fsm.ActiveStateName}' already, so it stays as it is"
                );
                return;
            }

            GiveAway(fsm, take.State, taker);
            var place = tool.transform.position;
            Logger.Info(
                $"[Tools] Another player took this player's '{tool.PrefabName}' ({id}) by a {how} in their game, so " +
                $"it is taken by them here as well, at ({place.x:0.00}, {place.y:0.00}), and in every game"
            );
            fsm.Event(struck ? take.Strike : take.Touch);
            return;
        }

        Logger.Info($"[Tools] Another player took a thing of this player's ({id}) in their game, but it is not out here");
    }

    /// <summary>
    /// Switches off what a state machine of a thing of the local player would do to this player as another player takes
    /// the thing - to their hero, their screen, what their own things hear or their data - and turns what turns to the
    /// hero to the taker's character, until the thing goes (see <see cref="PutBack"/>). The state in which the thing
    /// waits to be taken is left as it is, as it is in it already.
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="waits">The state in which the thing waits to be taken.</param>
    /// <param name="taker">The character of the player who takes it.</param>
    private static void GiveAway(Fsm fsm, string waits, GameObject taker) {
        var given = new List<(FsmStateAction Action, FsmGameObject? Target)>();
        foreach (var state in fsm.States) {
            if (state.Name == waits) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (!action.Enabled) {
                    continue;
                }

                if (action is GetAngleToTarget2D aim && aim.target is { UseVariable: true, Name: "Hero" }) {
                    given.Add((aim, aim.target));
                    aim.target = new FsmGameObject { Value = taker };
                } else if (ActsOnThisPlayer(action)) {
                    given.Add((action, null));
                    action.Enabled = false;
                }
            }
        }

        GivenAway[fsm] = given;
    }

    /// <summary>
    /// Puts back what <see cref="GiveAway"/> switched off or turned in a state machine of a thing of the local player,
    /// which goes.
    /// </summary>
    private static void PutBack(Fsm fsm) {
        if (!GivenAway.TryGetValue(fsm, out var given)) {
            return;
        }

        GivenAway.Remove(fsm);
        foreach (var (action, target) in given) {
            if (target != null && action is GetAngleToTarget2D aim) {
                aim.target = target;
            } else {
                action.Enabled = true;
            }
        }
    }

    /// <summary>
    /// Whether an FSM action acts on the player of this game rather than on its thing: it calls on their hero, tells
    /// what their own things hear by the register, shakes, flashes or freezes their screen or shakes their controller,
    /// or writes their data.
    /// </summary>
    private static bool ActsOnThisPlayer(FsmStateAction action) {
        return action switch {
            CallMethodProper call => TargetOf(call.gameObject) is { UseVariable: true, Name: "Hero" },
            SendEventToRegister or SendEventToRegisterV2 => true,
            SendEventByName send => send.sendEvent?.Value?.Contains("Shake") == true,
            _ => IsQuieted(action) || WritesPlayerData(action)
        };
    }

    /// <summary>
    /// Switches off what an FSM of a copy would do to this player rather than show, answers its checks of the equipment
    /// the way of the thrower, and, for an FSM that a rule says so of, has it take the place and facing that it takes
    /// from the hero from the character of the thrower (see ToolCopyRules.TakesPlaceFromTheThrower). For the FSM that
    /// takes a thing that any player can take, what acts on this player is kept for when they take it (see
    /// <see cref="TakerActions"/>), and what it does to the hero while the thing waits to be taken it does to this
    /// player's, as to every player who may take it: a silk bundle keeps the parts of silk that the hero gathered for
    /// as long as it waits.
    /// </summary>
    /// <param name="fsm">The FSM of the copy.</param>
    /// <param name="poisoned">Whether the thrower has the pouch that poisons their tools.</param>
    /// <param name="thrower">The character of the thrower, or null if it is not known.</param>
    /// <param name="takesPlace">Whether the FSM takes its place and facing from the thrower.</param>
    /// <param name="keepsLook">Whether the FSM leaves the size, facing and depth that the copy comes out at as it
    /// starts (see ToolCopyRules.KeepsStartLook).</param>
    /// <param name="waits">The state in which the thing waits to be taken, for the FSM that takes a thing that any
    /// player can take, or null.</param>
    private static void QuietFsm(
        PlayMakerFSM fsm,
        bool poisoned,
        GameObject? thrower,
        bool takesPlace,
        bool keepsLook,
        string? waits
    ) {
        var inner = fsm.Fsm;
        if (inner?.States == null) {
            return;
        }

        var forTaker = waits != null ? new List<FsmStateAction>() : null;
        var startState = inner.StartState;
        foreach (var state in inner.States) {
            if (state?.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                switch (action) {
                    case null:
                        break;
                    case DamageHeroDirectly:
                    case SetDamageHeroAmount:
                    case ToolItemStatesLiquidReportBottleBroken:
                        action.Enabled = false;
                        break;
                    case SendEventByName send when send.sendEvent?.Value?.Contains("Shake") == true:
                        Quiet(action);
                        break;
                    // An explosion in water reports a kill of the creatures in it to the journal of the local player
                    case CallMethodProper call when call.behaviour?.Value == "MaggotRegion":
                        action.Enabled = false;
                        break;
                    case CheckIfToolEquipped check when check.Tool?.Value == Gameplay.PoisonPouchTool:
                        AnswerCheck(check, poisoned);
                        break;
                    // The push or spin a thing gives itself as it starts is in the motion that the thrower sent
                    case AddForce2d or AddTorque2d when state.Name == startState:
                        action.Enabled = false;
                        break;
                    // The size, facing and depth that a tack rolls as it starts are those of the thrower's, which the
                    // copy came out at
                    case SetScale or SetPosition when keepsLook && state.Name == startState:
                        action.Enabled = false;
                        break;
                    // What a thing tells by the register reaches this player's own things: a tack that is about to
                    // strike holds the others back, this player's own as well, and a silk bundle that is picked up
                    // says so, which nothing of the game listens for
                    case SendEventToRegisterV2:
                    case SendEventToRegister:
                        Quiet(action);
                        break;
                    // What a thing calls on the hero is this player's own hero: a silk bundle that is picked up gives
                    // its silk to the hero, and as it waits to be picked up, keeps the parts of silk that the hero has
                    case CallMethodProper call when TargetOf(call.gameObject) is { UseVariable: true, Name: "Hero" }:
                        if (state.Name != waits) {
                            Quiet(action);
                        }

                        break;
                    // A queue of things lets only so many of them be out, and the oldest goes when one more comes: a
                    // copy in this player's own queue would send one of theirs off
                    case AddSpawnedToQueueGroup:
                        action.Enabled = false;
                        break;
                    // The crystal forms on the hero who was hurt and faces their way
                    case SetPositionToObject2D place when takesPlace && GoesByTheHero(action, place.targetObject):
                        place.targetObject = ThrowerOr(thrower, action);
                        break;
                    case SetPositionToObject2DV2 place when takesPlace && GoesByTheHero(action, place.targetObject):
                        place.targetObject = ThrowerOr(thrower, action);
                        break;
                    case MatchScaleSign match when takesPlace && GoesByTheHero(action, match.MatchTo):
                        match.MatchTo = ThrowerOr(thrower, action);
                        break;
                    case MatchScaleSignV2 match when takesPlace && GoesByTheHero(action, TargetOf(match.MatchTo)):
                        match.MatchTo = new FsmOwnerDefault {
                            OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                            GameObject = ThrowerOr(thrower, action)
                        };
                        break;
                    default:
                        if (IsQuieted(action) || WritesPlayerData(action)) {
                            Quiet(action);
                        }

                        break;
                }
            }
        }

        if (forTaker != null) {
            TakerActions[inner] = forTaker;
        }

        // Switches off an action that acts on this player, which acts on them if they take the thing
        void Quiet(FsmStateAction action) {
            action.Enabled = false;
            forTaker?.Add(action);
        }
    }

    /// <summary>
    /// Whether an action of a copy goes by the hero of this game, by the game's global variable, or went by it before
    /// it was pointed at the thrower of an earlier use of the copy from the pool (see <see cref="ThrowerActions"/>).
    /// </summary>
    private static bool GoesByTheHero(FsmStateAction action, FsmGameObject? target) {
        return target is { UseVariable: true, Name: "Hero" } || ThrowerActions.TryGetValue(action, out _);
    }

    /// <summary>
    /// The object that an action goes by when it names one, rather than going by the owner of its FSM.
    /// </summary>
    private static FsmGameObject? TargetOf(FsmOwnerDefault? owner) {
        return owner is { OwnerOption: OwnerDefaultOption.SpecifyGameObject } ? owner.GameObject : null;
    }

    /// <summary>
    /// The character of the thrower for an action of a copy that goes by the hero, or, when it is not known, nothing,
    /// with the action switched off until it is known: a copy never goes by this player.
    /// </summary>
    private static FsmGameObject ThrowerOr(GameObject? thrower, FsmStateAction action) {
        ThrowerActions.GetValue(action, MarkThrowerAction);
        action.Enabled = thrower != null;
        return thrower != null ? new FsmGameObject { Value = thrower } : new FsmGameObject();
    }

    /// <summary>
    /// Whether an FSM action shakes or flashes something of this player or freezes this game.
    /// </summary>
    internal static bool IsQuieted(FsmStateAction action) {
        var name = action.GetType().Name;
        foreach (var prefix in QuietActionPrefixes) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Makes a check of the equipment go the way it went for the thrower, whatever this player has on.
    /// </summary>
    private static void AnswerCheck(CheckIfToolEquipped check, bool equipped) {
        if (!CheckEvents.TryGetValue(check, out var events)) {
            events = [check.trueEvent, check.falseEvent];
            CheckEvents.Add(check, events);
        }

        check.trueEvent = equipped ? events[0] : events[1];
        check.falseEvent = equipped ? events[0] : events[1];
    }

    /// <summary>
    /// Whether an FSM action writes the data of the local player.
    /// </summary>
    private static bool WritesPlayerData(FsmStateAction action) {
        var name = action.GetType().Name;
        return name.StartsWith("SetPlayerData", StringComparison.Ordinal) ||
               name.StartsWith("IncrementPlayerData", StringComparison.Ordinal) ||
               name.StartsWith("DecrementPlayerData", StringComparison.Ordinal) ||
               name.StartsWith("AddPlayerData", StringComparison.Ordinal);
    }

    #endregion

    #region Setting tools off

    /// <summary>
    /// Whether an attack that touches something set by a tool comes from the other player than the one who threw it,
    /// which in the game could never set it off.
    /// </summary>
    /// <param name="owner">What the attack touches.</param>
    /// <param name="other">The attack.</param>
    public static bool IsForeignAttack(GameObject? owner, Collider2D? other) {
        if (other == null || owner == null || other.gameObject.layer != HeroAttackLayer) {
            return false;
        }

        return IsForeignToolHit(owner, other.gameObject);
    }

    /// <summary>
    /// Whether something that a hit reaches is a tool of one player while the hit comes from the other, or a copy that
    /// takes whatever hits it from the thrower's game.
    /// </summary>
    /// <param name="struck">What the hit reaches.</param>
    /// <param name="attacker">What the hit comes from.</param>
    public static bool IsForeignToolHit(GameObject struck, GameObject attacker) {
        // A copy that is as the game has the thing is struck as the thing is, by whoever strikes it here: this player
        // knocks away the lava rock that another player fished up as in the game (review of 4c45edd5)
        if (IsAsInTheGame(struck)) {
            return false;
        }

        // A thing that any player can take is taken by each player in their own game: this player's own attacks strike
        // it here, and the copies of other players' attacks never do (see ToolCopyRules.GetTakeRule)
        if (IsTakeableCopy(struck)) {
            return RemoteAttackComponent.IsRemoteAttack(attacker);
        }

        if (IsThrowerCopy(struck)) {
            return true;
        }

        var struckIsCopy = RemoteAttackComponent.IsRemoteAttack(struck);
        if (!struckIsCopy && !LocalToolComponent.IsLocalTool(struck)) {
            return false;
        }

        return struckIsCopy != RemoteAttackComponent.IsRemoteAttack(attacker);
    }

    private static void OnFsmTrigger(Action<Fsm, Collider2D> orig, Fsm self, Collider2D other) {
        if (IsForeignAttack(self.GameObject, other)) {
            return;
        }

        orig(self, other);
    }

    private static void OnProxyTrigger(
        Action<PlayMakerProxyBase, Collider2D> orig,
        PlayMakerProxyBase self,
        Collider2D other
    ) {
        if (IsForeignAttack(self.gameObject, other)) {
            return;
        }

        orig(self, other);
    }

    private static void OnCustomStayTrigger(
        Action<CustomPlayMakerTriggerStay2D, Collider2D> orig,
        CustomPlayMakerTriggerStay2D self,
        Collider2D other
    ) {
        if (IsForeignAttack(self.gameObject, other)) {
            return;
        }

        orig(self, other);
    }

    #endregion
}

/// <summary>
/// Marks a copy of a thing of the partner's, with what it needs from the thrower's game.
/// </summary>
internal class RemoteToolCopy : MonoBehaviour {
    /// <summary>
    /// Whether the thrower has the pouch that poisons their tools.
    /// </summary>
    public bool Poisoned { get; set; }

    /// <summary>
    /// The character of the thrower, or null if it is not known.
    /// </summary>
    public GameObject? Thrower { get; set; }

    /// <summary>
    /// Whether the copy is of a thing that the thrower's game keeps up to date, rather than of something that such a
    /// copy spawned, or one that the local player took, which run by themselves.
    /// </summary>
    public bool FromThrower { get; set; }

    /// <summary>
    /// Whether the local player took the thing, which is theirs from then on (see ToolCopyRules.GetTakeRule).
    /// </summary>
    public bool TakenHere { get; set; }

    /// <summary>
    /// Whether another player's word that they took the thing came here, before the local player took it, so that the
    /// local player can no longer take it (see ThrownTool.TakenElsewhere).
    /// </summary>
    public bool TakenElsewhere { get; set; }

    /// <summary>
    /// The number the thrower gave the thing, for a copy that the thrower's game keeps up to date.
    /// </summary>
    public byte Id { get; set; }

    /// <summary>
    /// The name of the prefab of the thing that the copy is of.
    /// </summary>
    public string PrefabName { get; set; } = "";

    /// <summary>
    /// When the copy was made, in the time of this game.
    /// </summary>
    public float SpawnTime { get; set; }

    /// <summary>
    /// The state machines of the copy whose changes for reasons that only the thrower's game knows of come from there.
    /// </summary>
    public List<Fsm> Fsms { get; } = [];

    /// <summary>
    /// Called when the copy is gone.
    /// </summary>
    [NonSerialized]
    public Action<RemoteToolCopy>? Destroyed;

    private void OnDestroy() {
        ToolCopies.ForgetCopy(this);
        Destroyed?.Invoke(this);
    }
}
