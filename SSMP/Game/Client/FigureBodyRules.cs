using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// What of a room may feel the body of another player's character (see <see cref="FigureBody"/>): the mechanisms of the
/// room, which answer any player's touch by changing only the room - a plate going down, a floor giving way, grass
/// swaying - in every game alike. A collider may feel a body when the scripts that hear its touches are such mechanisms,
/// or hear them without doing anything to a body, and nothing else: what hears a touch to change the local player's own
/// things, or anything not listed here, keeps the whole collider from the bodies, and stays as it is without them.
///
/// The lists come from going through every script and state machine of the game that hears a touch of the hero's layer
/// (12-20): what each does with a touch, whether it reads or moves the local player, and whether it bears two players
/// on it at once (see FigureBodyParts for those that keep only one).
/// </summary>
internal static class FigureBodyRules {
    /// <summary>
    /// The names of the methods by which Unity tells a script of a touch of a trigger.
    /// </summary>
    private static readonly string[] TriggerMethods = ["OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D"];

    /// <summary>
    /// The names of the methods by which Unity tells a script of a touch of a solid collider.
    /// </summary>
    private static readonly string[] CollisionMethods = ["OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D"];

    /// <summary>
    /// The scripts of the game that are mechanisms of the room, by the name of their class.
    /// </summary>
    private static readonly HashSet<string> Scripts = new(StringComparer.Ordinal) {
        // Plates that go down under a player and open, call or set off what they are wired to
        "PersistentPressurePlate", "TempPressurePlate",

        // Floors and platforms that dip, tilt, sag, sink or creak under a player
        "BoneSegment", "DustyPlatform", "FloatingPlatform", "MossClump", "SplineDepress", "TiltPlat", "VinePlatform",

        // What glows, sways, rolls away or bursts at a touch (the last two by the dice, rolled alike: FigureBodyParts)
        "GlowResponse", "GlowResponseCoal", "GrassBehaviour", "PushableRubble", "TouchBreak"
    };

    /// <summary>
    /// The scripts of the game that hear touches but do nothing to a body: they act only on what has the hero's own
    /// parts (its controller, its light, what floats in water), on other layers or tags, or on nothing. They keep no
    /// mechanism beside them from the bodies, and let none feel them alone.
    /// </summary>
    private static readonly HashSet<string> Inert = new(StringComparer.Ordinal) {
        "ActiveCorpse", "AirZone", "BreakOnHazard", "CoalBurn", "ConveyorBelt", "ConveyorSpeedZone", "CorpseCatcher",
        "CurrencyCatcher", "DamageHero", "EnemyBullet", "EnviroRegion", "GrassCut", "GrassWind", "HeroBouncer",
        "KillOnContact", "LavaCorpseSplash", "LechPusherWall", "ReelbugDestroyer", "RestBench", "Roof", "SandRegion",
        "SendEnemyMessageTrigger", "SilkAcidRegion", "SmashableTile", "SurfaceWaterFloat", "SurfaceWaterRegion",
        "SurfaceWaterSplasher", "SuspendedPlatform", "TransferVelocityOnCollide", "WalkSlope", "ZapGrassCluster"
    };

    /// <summary>
    /// The scripts that a plate or a dipping platform may play when it goes down and comes up: sounds alone.
    /// </summary>
    private static readonly HashSet<string> SoundScripts = new(StringComparer.Ordinal) {
        nameof(AudioSource), "AudioSourcePitchRandomizer", "PlayRandomAudioEvent"
    };

    /// <summary>
    /// The state machines that are mechanisms of the room.
    /// </summary>
    private static readonly FsmRule[] Fsms = [
        // Cages and nets hung up that sway as a player lands on them, and some that drop and stay down
        new("Detect Landing", ["Plat Collider"]),

        // The pans of the scales, which tip the scales to the side that a player lands on
        new("Detect Landing", ["Plat L", "Plat R"], parent: "Arm"),

        // Floors that give way under a player, for good
        new("Control", ["Collapser Small", "Pipe_Vent_Hatch Broken"]),

        // A platform hung on a chain that gives way and falls, and a chunk of a pillar that breaks off and falls
        new("Control", ["Chain Drop Platform", "drop pillar_chunk"]),

        // Spikes that a step brings out of the floor, a plate that sets off what it is wired to, a boat that fires a
        // volley of flares, once each
        new("Control", ["Dust Trap Spike Plate", "Hunter Trap Plate", "Pirate_Flare_Volley"]),

        // Platforms and parts of floors that only dip and come up again, the scaffolds among them: the kind that hears
        // its own collider, not the kind that hears those of its children and reads where the local player is
        new("depress_plat", ["terrain collider"], idleAction: "Collision2dEventLayer"),
        new("tilt_plat", ["terrain collider"], idleAction: "Collision2dEventLayer"),
        new("FSM", ["terrain collider"], parent: "shop_sign", idleAction: "Collision2dEventLayer"),
        new("FSM", ["Collider"], parent: "Slab Big Ruined Lift", idleAction: "Collision2dEventLayer"),
        new("Land", ["Hero Land"]),
        new("FSM", ["Plate"], parent: "Weaver_super_jump_pad"),
        new("Control", ["Song Golem Floor"]),
        new("Control", ["pivot"], parent: "song_tower_right_gate"),

        // Little things of memory that run off as a player comes near, water that drips as a player wades out of it,
        // and a sign that lights up as a player passes it
        new("Control", ["Memory Weaver Scuttle", "Memory Weaver Hang", "Memory Spider Scuttle", "Memory Spider Hang"]),
        new("Control", ["Ankle Drip Region"]),
        new("Control", ["Weaver Sign"])
    ];

    /// <summary>
    /// What a state machine of the room must be to be a mechanism: its name, how the name of its object starts, and,
    /// where those are not enough to tell it from others, how the name of the object's parent starts and an action that
    /// the state it waits in, Idle, must have.
    /// </summary>
    private sealed class FsmRule(string fsm, string[] objects, string? parent = null, string? idleAction = null) {
        /// <summary>
        /// Whether a state machine is this mechanism.
        /// </summary>
        public bool Matches(PlayMakerFSM machine) {
            var objectName = machine.gameObject.name;
            if (machine.FsmName != fsm || !objects.Any(start => objectName.StartsWith(start, StringComparison.Ordinal))) {
                return false;
            }

            if (parent != null && (machine.transform.parent is not { } above ||
                                   !above.name.StartsWith(parent, StringComparison.Ordinal))) {
                return false;
            }

            return idleAction == null || machine.Fsm?.GetState("Idle") is { } idle &&
                idle.Actions.Any(action => action != null && action.GetType().Name == idleAction);
        }
    }

    /// <summary>
    /// What a script that hears touches is to a body, worked out from what it is wired to.
    /// </summary>
    private enum Verdict {
        Allowed,
        Inert,
        Denied
    }

    /// <summary>
    /// Whether each class of script hears touches of triggers, and of solid colliders, worked out once per class.
    /// </summary>
    private static readonly Dictionary<(Type, bool), bool> HearsTouchesByType = new();

    /// <summary>
    /// The assembly of this mod, whose own scripts are on the objects of the game for its own ends and decide nothing.
    /// </summary>
    private static readonly Assembly OwnAssembly = typeof(FigureBodyRules).Assembly;

    /// <summary>
    /// The fields of a proxy of PlayMaker that hold what other objects' state machines asked to hear of the touches of
    /// its object, of triggers and of solid colliders.
    /// </summary>
    private static readonly FieldInfo? ProxyTriggerCallbacks =
        typeof(PlayMakerProxyBase).GetField("Trigger2DEventCallback", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? ProxyCollisionCallbacks =
        typeof(PlayMakerProxyBase).GetField("Collision2DEventCallback", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The fields of the older proxy of PlayMaker for 2D that hold what state machines asked to hear of the touches of
    /// its object, of triggers and of solid colliders.
    /// </summary>
    private static readonly FieldInfo?[] Unity2DTriggerCallbacks = Unity2DFields(
        "OnTriggerEnter2dDelegates", "OnTriggerStay2dDelegates", "OnTriggerExit2dDelegates"
    );

    private static readonly FieldInfo?[] Unity2DCollisionCallbacks = Unity2DFields(
        "OnCollisionEnter2dDelegates", "OnCollisionStay2dDelegates", "OnCollisionExit2dDelegates"
    );

    /// <summary>
    /// The fields of a script that tells others of the touches of a solid collider: what it calls as it is touched and
    /// let go of.
    /// </summary>
    private static readonly FieldInfo?[] CollisionEnterEventCalls = Fields(
        typeof(CollisionEnterEvent),
        "CollisionEnteredDirectional", "CollisionEntered", "CollisionExited", "OnCollisionEntered", "OnCollisionExited"
    );

    /// <summary>
    /// The fields of a script that tells others of the touches of a trigger: what it calls as it is touched, touched
    /// still and let go of.
    /// </summary>
    private static readonly FieldInfo?[] TriggerEnterEventCalls = Fields(
        typeof(TriggerEnterEvent), "OnTriggerEntered", "OnTriggerExited", "_OnTriggerStayed"
    );

    /// <summary>
    /// What else such a script tells of a touch, as anything that tells of something does.
    /// </summary>
    private static readonly FieldInfo? ReceivedEventCalls = Fields(typeof(EventBase), "ReceivedEvent")[0];

    /// <summary>
    /// The trackers of who is in a place of the room that are the eyes of a mechanism (see
    /// <see cref="IsAllowedTracker"/>), found once a room is there to look in.
    /// </summary>
    private static readonly HashSet<TrackTriggerObjects> AllowedTrackers = [];

    /// <summary>
    /// Whether <see cref="AllowedTrackers"/> were found for the rooms there are now.
    /// </summary>
    private static bool _trackersFound;

    /// <summary>
    /// Whether a collider may feel the bodies of other players: Unity tells its touches to the scripts of its own object
    /// and of the object of the rigidbody it hangs on - those of a trigger's touches if it is a trigger, those of a
    /// solid collider's if it is solid - and at least one of those that hear them must be a mechanism of the room, and
    /// none of them anything but a mechanism or what does nothing to a body.
    /// </summary>
    /// <param name="collider">The collider.</param>
    /// <param name="listener">What decided it: the mechanism that may feel the body, or the first thing that hears
    /// the collider's touches and is no mechanism; null when nothing hears them.</param>
    internal static bool MayFeel(Collider2D collider, out string? listener) {
        var judge = new Judge(collider.isTrigger);
        judge.Look(collider.gameObject);
        var rigidbody = collider.attachedRigidbody;
        if (rigidbody != null && rigidbody.gameObject != collider.gameObject) {
            judge.Look(rigidbody.gameObject);
        }

        listener = judge.Denied ?? judge.Allowed;
        return judge.Denied == null && judge.Allowed != null;
    }

    /// <summary>
    /// Whether a state machine is one of the mechanisms of the room that bodies may feel, which rolls the same dice in
    /// every game as any player sets it off (see CoopSave.RoomVisits).
    /// </summary>
    internal static bool IsBodyMechanism(PlayMakerFSM machine) => Fsms.Any(rule => rule.Matches(machine));

    /// <summary>
    /// Whether a tracker of who is in a place of the room is the eyes of a mechanism of the room, which counts the
    /// bodies in it: a trap plate's, a bridge's that stays open while someone is on it, the sparking grass's, a door's
    /// that stays open while someone is in it, the floor bells', and the sight of a salt spore, which bursts as a player
    /// comes near it. Every other tracker, like the camera's, an enemy's or the music's, is about the local player and
    /// never counts a body.
    /// </summary>
    internal static bool IsAllowedTracker(TrackTriggerObjects tracker) {
        if (!_trackersFound) {
            _trackersFound = true;
            FindTrackers();
        }

        return AllowedTrackers.Contains(tracker);
    }

    /// <summary>
    /// Forgets the trackers found, as rooms come and go.
    /// </summary>
    internal static void Forget() {
        AllowedTrackers.Clear();
        _trackersFound = false;
    }

    /// <summary>
    /// Finds the trackers that are the eyes of mechanisms (see <see cref="IsAllowedTracker"/>) in the rooms there are.
    /// </summary>
    private static void FindTrackers() {
        foreach (var plate in FindAll<TrapPressurePlate>()) {
            AddTracker(plate.tracker);
        }

        foreach (var bridge in FindAll<TrapBridge>()) {
            AddTracker(bridge.insideTracker);
        }

        foreach (var grass in FindAll<ZapGrassCluster>()) {
            AddTracker(grass.collisionTracker);
        }

        foreach (var gate in FindAll<TempGate>()) {
            AddTracker(gate.keepOpenRange);
        }

        foreach (var bells in FindAll<FloorBells>()) {
            AddTracker(bells.tracker);
        }

        // The salt spores of the sea, which burst a moment after a player comes within their sight and grow back a few
        // seconds later. Seeing only the local player, they burst in the game of the player who walked up to them and
        // waited in every other: the user did not see one go off as Luminary walked up to it (USER 12-20 "这个人走进会爆
        // 炸的怪我朋友走进我这边看不会爆炸"). Their sight looks for a clear line to what is in it, which a body has as
        // the character does. Each game rolls its own wind-up, 0.75 to 0.95 s after a wait of 0.05 to 0.1 s
        foreach (var spore in FindAll<Saltspore>()) {
            AddTracker(spore.heroTrigger);
        }
    }

    private static T[] FindAll<T>() where T : Object =>
        Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);

    private static void AddTracker(TrackTriggerObjects? tracker) {
        if (tracker != null) {
            AllowedTrackers.Add(tracker);
        }
    }

    /// <summary>
    /// Goes through what hears the touches of a collider.
    /// </summary>
    private sealed class Judge(bool trigger) {
        /// <summary>
        /// The first mechanism found, if any.
        /// </summary>
        public string? Allowed;

        /// <summary>
        /// The first thing found that hears touches and is no mechanism, if any.
        /// </summary>
        public string? Denied;

        /// <summary>
        /// The state machines judged already, which several proxies may lead to.
        /// </summary>
        private readonly HashSet<PlayMakerFSM> _fsms = [];

        /// <summary>
        /// Goes through the scripts of an object that Unity tells of the collider's touches.
        /// </summary>
        public void Look(GameObject receiver) {
            foreach (var behaviour in receiver.GetComponents<MonoBehaviour>()) {
                if (Denied != null) {
                    return;
                }

                switch (behaviour) {
                    case null:
                        continue;
                    case PlayMakerFSM fsm:
                        if (fsm.Fsm != null && HearsTouches(fsm.Fsm, trigger)) {
                            JudgeFsm(fsm);
                        }

                        continue;
                    case PlayMakerProxyBase proxy:
                        // A proxy of trigger touches hears nothing of a solid collider, and the other way round
                        if (KindOf(proxy) != trigger) {
                            continue;
                        }

                        foreach (var target in proxy.TargetFSMs ?? []) {
                            if (target != null && target.gameObject != receiver) {
                                JudgeFsm(target);
                            }
                        }

                        JudgeCallbacks((trigger ? ProxyTriggerCallbacks : ProxyCollisionCallbacks)?.GetValue(proxy) as Delegate);
                        continue;
                    case PlayMakerUnity2DProxy unity2D:
                        // It sends its touches to every state machine of its object as events, which any of them may
                        // go on
                        var handles = trigger
                            ? unity2D.HandleTriggerEnter2D || unity2D.HandleTriggerStay2D || unity2D.HandleTriggerExit2D
                            : unity2D.HandleCollisionEnter2D || unity2D.HandleCollisionStay2D ||
                              unity2D.HandleCollisionExit2D;
                        if (handles) {
                            foreach (var fsm in receiver.GetComponents<PlayMakerFSM>()) {
                                JudgeFsm(fsm);
                            }
                        }

                        foreach (var field in trigger ? Unity2DTriggerCallbacks : Unity2DCollisionCallbacks) {
                            JudgeCallbacks(field?.GetValue(unity2D) as Delegate);
                        }

                        continue;
                }

                var type = behaviour.GetType();
                if (type.Assembly == OwnAssembly || !HearsTouches(type, trigger)) {
                    continue;
                }

                switch (JudgeByWiring(behaviour) ?? JudgeByName(type.Name)) {
                    case Verdict.Allowed:
                        Allowed ??= type.Name;
                        break;
                    case Verdict.Denied:
                        Denied = type.Name;
                        break;
                }
            }
        }

        /// <summary>
        /// Judges a state machine that hears the collider's touches.
        /// </summary>
        private void JudgeFsm(PlayMakerFSM? fsm) {
            if (fsm == null || !_fsms.Add(fsm)) {
                return;
            }

            var name = $"'{fsm.gameObject.name}' {fsm.FsmName}";
            if (IsBodyMechanism(fsm)) {
                Allowed ??= name;
            } else {
                Denied ??= name;
            }
        }

        /// <summary>
        /// Judges the state machines that asked a proxy to tell them of its object's touches. Anything else that asked
        /// is no mechanism that is known.
        /// </summary>
        private void JudgeCallbacks(Delegate? callbacks) {
            if (callbacks == null) {
                return;
            }

            foreach (var callback in callbacks.GetInvocationList()) {
                if (callback.Target is FsmStateAction { Fsm.FsmComponent: { } fsm }) {
                    JudgeFsm(fsm);
                } else {
                    Denied ??= callback.Method.DeclaringType?.Name ?? callback.Method.Name;
                }
            }
        }
    }

    /// <summary>
    /// What a script is to a body by what it is wired to, for the scripts that tell others of touches or are the eyes
    /// of others, or null for one that is judged by its name alone.
    /// </summary>
    private static Verdict? JudgeByWiring(MonoBehaviour behaviour) {
        switch (behaviour) {
            case TrackTriggerObjects tracker:
                return IsAllowedTracker(tracker) ? Verdict.Allowed : Verdict.Denied;
            case PlayParticleEffects effects:
                return effects.useCollider ? Verdict.Denied : Verdict.Inert;
            case CollisionDepress depress:
                // A platform that dips: a lift's is the lift's (its ride), a speed panel's measures the local player
                return PlaysSoundsOnly(depress.onDepress) && PlaysSoundsOnly(depress.onRise)
                    ? Verdict.Allowed
                    : Verdict.Denied;
            case CollisionEnterEvent enter:
                // The cog platforms of a cog that turns while a player stands on it; an ant's platform that bobs is
                // a lift's, whose bob shakes the local player's pad
                return JudgeWired(enter, CollisionEnterEventCalls, nameof(CogPlat));
        }

        // Only that class itself: those that come from it go through a door, set something of the local player or
        // make it walk
        if (behaviour.GetType() == typeof(TriggerEnterEvent)) {
            var tells = (TriggerEnterEvent) behaviour;
            if (tells.fsmTarget != null ||
                ReceivedEventCalls?.GetValue(tells) is Delegate received && received.GetInvocationList().Length > 0) {
                return Verdict.Denied;
            }

            // The plates of the docks, which feel a step through a trigger of their own
            return JudgeWired(tells, TriggerEnterEventCalls, nameof(PressurePlateBase));
        }

        return null;
    }

    /// <summary>
    /// What a script is to a body by what its name is listed as.
    /// </summary>
    private static Verdict JudgeByName(string name) {
        if (Scripts.Contains(name)) {
            return Verdict.Allowed;
        }

        return Inert.Contains(name) ? Verdict.Inert : Verdict.Denied;
    }

    /// <summary>
    /// What a script that tells others of touches is to a body: a mechanism when all that it tells is the kind of
    /// mechanism that it may tell, nothing when it tells nothing, and kept from the bodies when it tells anything else.
    /// </summary>
    private static Verdict JudgeWired(MonoBehaviour behaviour, FieldInfo?[] calls, string mechanism) {
        var any = false;
        foreach (var field in calls) {
            if (field == null) {
                return Verdict.Denied;
            }

            foreach (var target in TargetsOf(field.GetValue(behaviour))) {
                if (target == null || !IsOrComesFrom(target.GetType(), mechanism)) {
                    return Verdict.Denied;
                }

                any = true;
            }
        }

        return any ? Verdict.Allowed : Verdict.Inert;
    }

    /// <summary>
    /// What a delegate or an event of Unity calls: the objects it calls methods of, null for a static method.
    /// </summary>
    private static IEnumerable<object?> TargetsOf(object? calls) {
        switch (calls) {
            case Delegate callbacks:
                foreach (var callback in callbacks.GetInvocationList()) {
                    yield return callback.Target;
                }

                break;
            case UnityEventBase unityEvent:
                for (var i = 0; i < unityEvent.GetPersistentEventCount(); i++) {
                    yield return unityEvent.GetPersistentTarget(i);
                }

                break;
        }
    }

    /// <summary>
    /// Whether an event of Unity plays sounds alone, or nothing.
    /// </summary>
    private static bool PlaysSoundsOnly(UnityEventBase? unityEvent) {
        return TargetsOf(unityEvent).All(target => target is Object found && SoundScripts.Contains(found.GetType().Name));
    }

    /// <summary>
    /// Whether a class is the class of that name or comes from it.
    /// </summary>
    private static bool IsOrComesFrom(Type type, string name) {
        for (var current = type; current != null; current = current.BaseType) {
            if (current.Name == name) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a proxy of PlayMaker tells of the touches of triggers, rather than of solid colliders. One that tells of
    /// neither in 2D hears nothing of a body, and is taken as one of the other kind than the collider's.
    /// </summary>
    private static bool? KindOf(PlayMakerProxyBase proxy) {
        var name = proxy.GetType().Name;
        if (!name.EndsWith("2D", StringComparison.Ordinal)) {
            return null;
        }

        return name.Contains("Trigger") ? true : name.Contains("Collision") ? false : null;
    }

    /// <summary>
    /// Whether a state machine hears touches of triggers, or of solid colliders.
    /// </summary>
    private static bool HearsTouches(HutongGames.PlayMaker.Fsm fsm, bool trigger) => trigger
        ? fsm.HandleTriggerEnter2D || fsm.HandleTriggerStay2D || fsm.HandleTriggerExit2D
        : fsm.HandleCollisionEnter2D || fsm.HandleCollisionStay2D || fsm.HandleCollisionExit2D;

    /// <summary>
    /// Whether a class of script hears touches of triggers, or of solid colliders: has, or takes from a class it comes
    /// from, a method by which Unity tells of one.
    /// </summary>
    private static bool HearsTouches(Type type, bool trigger) {
        if (HearsTouchesByType.TryGetValue((type, trigger), out var hears)) {
            return hears;
        }

        const BindingFlags flags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var methods = trigger ? TriggerMethods : CollisionMethods;
        for (var current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType) {
            if (current.GetMethods(flags).Any(method => methods.Contains(method.Name))) {
                hears = true;
                break;
            }
        }

        HearsTouchesByType[(type, trigger)] = hears;
        return hears;
    }

    private static FieldInfo?[] Unity2DFields(params string[] names) => Fields(typeof(PlayMakerUnity2DProxy), names);

    private static FieldInfo?[] Fields(Type type, params string[] names) => names
        .Select(name => type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        .ToArray();
}
