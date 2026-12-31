using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.Events;
using CollisionEnter2DChildren = HutongGames.PlayMaker.Actions.CollisionEnter2DChildren;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// What of a room may feel the body of another player's character (see <see cref="FigureBody"/>): everything that hears
/// a touch of a player, as it hears the local player's, but for what is kept from the bodies (the user, 12-20). Kept is
/// what acts on the local player's own things - a door into the next room, a prompt, the camera, the music, a pickup, a
/// respawn point, their saved data - what moves, holds or stops the local player, and what the mod runs for every
/// player another way: the creatures and what is left of them, the arenas, the boss rooms, the lifts, the races, the
/// places that each player has to themselves, the zones that count every player, the traps that the setter's game tells
/// the others of, and the breaks that it follows. Before, only the mechanisms listed here did, and each one found later
/// was added as it came: the salt spores of the sea did not burst for a partner who walked up to them.
///
/// A script that hears the touches of a collider itself is judged by its class: kept if it or a class it comes from is
/// listed (see <see cref="Kept"/>), of no account if it does nothing to a body (see <see cref="Inert"/>), and a mechanism
/// otherwise. A state machine that hears them is judged by what its actions do, as they are written in it, without
/// loading them (see <see cref="MayHear"/>): a state machine whose actions are loaded before it starts throws on every
/// one of them. What passes a touch on - a tracker of who is in a place, a script that tells others of a touch, a proxy
/// of PlayMaker - is judged by what it tells: a tracker counts the bodies only if everything that reads it may feel
/// them (see <see cref="IsAllowedTracker"/>). A collider feels the bodies when something that hears its touches is a
/// mechanism and nothing that hears them is kept.
///
/// The first turn of this (12-20, never published) let the regions of the camera, the frost, the darkness and the music,
/// the trackers that pick up the items on the floor and the like count the partner's body, as kept classes that come
/// from the tracker went by the tracker's rule, and loaded the actions of state machines that had not started (review).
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
    /// The scripts of the game that are kept from the bodies, by the name of their class or of a class they come from:
    /// those that hear touches themselves, those that hear a script that tells of a touch, and those that pass a touch
    /// on to what may be any of them. From going through the 234 classes of the game that hear a touch, and every class
    /// that reads a tracker or hears a script that tells of a touch (12-20, 12-21).
    /// </summary>
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal) {
        // What changes what the local player sees, hears or feels: the camera, titles, music, sounds, atmosphere,
        // darkness, colours, masks, the map, the pad, the needolin's lines and loop, memories, characters that turn to
        // look at the local player
        "AdditiveLoreSceneController", "AreaTitleController", "AtmosRegion", "BlackThreadImpacter", "CameraLockArea",
        "CameraOffsetArea", "CameraShakeAnimator", "CameraShakeRegion", "CaravanMusicControl",
        "CurrencyCounterAppearRegion", "DarknessRegion", "DeepMemoryApproachEffect", "DeepSaltRegion", "FadeGroup",
        "FrostRegion", "GateSetAudio", "GradeTrigger", "HeroPerformanceSingReaction", "HeroTriggerFader",
        "HeroVibrationRegion", "HeroVibrationRegionBasic", "LookAnimNPC", "MapSceneRegion", "MusicRegion",
        "NeedolinTextOwner", "OverrideNeedolinLoop", "RainVibrationRegion", "RegionSetAudio", "Remasker",
        "SceneAppearanceRegion", "TipOverObject", "Unmasker", "WindCameraRegion", "WorldRumbleArea",

        // What moves, holds, carries, slows or stops the local player
        "ActiveRegion", "AutoNoClamberRegion", "ConveyorZone", "GrabTrigger", "HeroDetect", "HeroPlatformCollisionSplit",
        "HeroPlatformStick", "HeroTouchForce", "IgnoreHeroCollision", "NoClamberRegion", "NoWallClingRegion",
        "NoWaterInteractionRegion", "ObjectBounce", "PlayerCollisionEntryVelocity2D", "SilkPusher", "SlideSurface",
        "SwimSpeedDamper", "UmbrellaWindRegion", "VentRegion", "WalkArea", "WaterDetector", "WaterfallRegion",
        "WindRegion",

        // The local player's own parts and tools
        "HeroBox", "HeroController", "HeroDownAttack", "HeroWaterController", "SilkSnare", "SpellFluke",

        // Where the local player goes and comes back, and what loads for them: doors, ways to other rooms, the mist
        // maze, respawn points, rooms loaded ahead, the end of the game
        "EndBeta", "HazardRespawnTrigger", "RespawnTrigger", "SceneTransitionZoneBase", "ScenePreloader",
        "TransitionPoint",

        // What asks the local player something or gives them something: prompts, characters to talk to, boards,
        // orbs of memory, the items and the money on the floor, what heals, benches, their saved data
        "AntRegion", "BellBench", "CollectableItemPickup", "CurrencyObjectBase", "DreamPlant", "DreamPlantOrb",
        "DropCrystal", "GlobControl", "InteractableBase", "LifebloodGlob", "MemoryOrb", "SetPlayerDataBool",

        // What the mod runs for every player another way: the creatures' ranges, what wakes them and what attacks from
        // them, what is left of a creature that brings out more, arenas and the doors of boss rooms, lifts, trapdoors,
        // the falling cogs, the heat lamps, races and catching games, the bubbles to bounce off, the kelp's pushes, the
        // lava, the trip wires, the breaks that another player's game tells of, what kills creatures at once, the blows
        // of what hurts creatures
        "ActivateChildrenOnContact", "AlertRange", "BatchKillEvent", "BattleScene", "BossDoorCage",
        "BossDoorCompletionStates", "BossDoorTargetLock", "BossSequenceBindingsDoor", "BossSequenceDoor", "BossStatue", "BossStatueDreamToggle", "BossStatueExtraFlashEffect",
        "BossStatueFlashEffect", "BossStatueLever", "BounceBubble", "BreakableBreaker", "BreakableInfectedVine",
        "BreakableObject", "BreakablePoleTopLand", "BreakableTriggerBreak", "BridgeLever", "CatchingGameCatcher",
        "CorpseHatcher", "CorpseZomHive", "DamageEnemies", "EnemyWakeRegion", "GrimmEnemyRange", "GrimmballControl",
        "LavaBox", "LiftControl", "LiftPlatform", "RangeAttackGroup", "RangeAttacker",
        "SandRegionCollisionBreakable", "SpikeCogFall", "SprintRaceLapMarker", "SwimBumpResponse", "ToolRing",
        "Trapdoor", "TripWire", "WeaverHeatLamp", "WeaverLift", "WeaverLiftButton",

        // What passes a touch on to what may be any of the above, unknown here
        "DemoModeBehaviour", "DetectGameObjectEntry", "EventResponder", "SendEventToRegisterOnTriggerEnter",
        "SendEventToRegisterOnTriggerExit", "SendFSMEventOnEntry", "TimedEventCaller", "TrackTriggerEvent",
        "TrackTriggerResponder", "TriggerActivateComponent", "TriggerActivateGameObject", "TriggerEnterSendMessage",
        "TriggerEvent", "TriggerStaySubEvent"
    };

    /// <summary>
    /// The scripts of the game that hear touches but do nothing to a body: they act only on what has the hero's own
    /// parts (its controller, its light, what floats in water), on other layers or tags, or on nothing. They neither keep
    /// what is beside them from the bodies nor let the collider feel them by themselves.
    /// </summary>
    private static readonly HashSet<string> Inert = new(StringComparer.Ordinal) {
        "ActiveCorpse", "AirZone", "BreakOnHazard", "CoalBurn", "ConveyorBelt", "ConveyorSpeedZone", "CorpseCatcher",
        "CurrencyCatcher", "DamageHero", "EnemyBullet", "EnviroRegion", "GrassCut", "GrassWind", "HeroBouncer",
        "KillOnContact", "LavaCorpseSplash", "LechPusherWall", "ReelbugDestroyer", "RestBench", "Roof", "SandRegion",
        "SendEnemyMessageTrigger", "SilkAcidRegion", "SmashableTile", "SurfaceWaterFloat", "SurfaceWaterRegion",
        "SurfaceWaterSplasher", "SuspendedPlatform", "TransferVelocityOnCollide", "WalkSlope"
    };

    /// <summary>
    /// The calls of a platform that dips which take the local player along or read how fast they go: the ride of a
    /// lift, the speed panel of the weavers.
    /// </summary>
    private static readonly HashSet<string> KeptCalls = new(StringComparer.Ordinal) {
        "BeginTransport", "CancelTransport", "RecordSpeed"
    };

    /// <summary>
    /// What the name of an action of a state machine has in it that acts on the local player's own things, which keeps
    /// the state machine from the bodies (see <see cref="ActsOnLocalPlayer"/>). A shake of the camera is a mechanism's
    /// own: the chunks of snow, the gates of the coral.
    /// </summary>
    private static readonly string[] LocalPlayerWords = [
        "Hero", "PlayerData", "Camera", "CamLock", "SetCam", "Hud", "HUD", "Music", "Atmos", "Snapshot", "Prompt",
        "Dialogue", "Npc", "NPC", "Bench", "Respawn", "Vibration", "AreaTitle", "Darkness", "Journal", "Quest",
        "Collectable", "Inventory", "RelinquishControl", "RegainControl", "SceneTransition", "LoadScene", "BeginScene",
        "SaveGame", "Achievement", "Currency", "Silk", "Rosary", "Tool", "Crest", "Map", "SendEventToRegister",
        "Tutorial", "Reminder", "FadeAudio", "SetAudioVolume", "SetAudioClip", "Needolin", "Tension"
    ];

    /// <summary>
    /// What the name of the object of a state machine has in it that tells it is about the local player's own things:
    /// the hero, sounds and music, the camera and its shakes, tutorials and reminders, prompts. A region that shakes the
    /// camera while someone stands in it shook the local camera for a partner alone (review 12-21).
    /// </summary>
    private static readonly string[] LocalPlayerObjectWords = [
        "Hero", "Audio", "Music", "Camera", "Shake", "Tension", "Reminder", "Tutorial", "Prompt"
    ];

    /// <summary>
    /// What the name of a variable of a state machine has in it that holds the local player.
    /// </summary>
    private static readonly string[] LocalPlayerVariableWords = ["Hero", "hero", "Player", "player", "Hornet", "hornet"];

    /// <summary>
    /// The state machines checked as mechanisms of the room (12-20), which feel the bodies whatever their actions look
    /// like.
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

        // The hatch of the submarine, which opens for a player who comes to it, from outside or out of it, and closes
        // behind them: a partner came out through a hatch that stayed shut (the user, 12-22)
        new("Control", ["submersible_outer"]),

        // The baskets on wheels, which a player who stands on one brakes: struck by the partner, they stood still in
        // the game of the player on them and rolled off in the other (the user's log of 12-26)
        new("Behaviour", ["laundry_basket"]),

        // Platforms and parts of floors that only dip and come up again, the scaffolds among them: the kind that hears
        // its own collider, not the kind that hears those of its children and reads where the local player is, which
        // hears no body (see FigureBodyParts)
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
        new("Control", ["Weaver Sign"]),

        // The zones by which a room goes by where its player is with its creatures: the groups of them that a wide room
        // has out from when its player comes to their part of it, a swarm that wakes as its player walks under it, a
        // creature that is only out while its player is near, and a mark that tells the creatures of a fort whether its
        // player is above them. Each game had those creatures out by where its own player was, so one who went ahead
        // met creatures that stood still, as the same ones in the scene host's game were not out yet
        new("enemy_activator", ["Enemy Activator"]),
        new("Control", ["Gull Swarm"]),
        new("Control", ["Activation Region"], parent: "Masked Squid Control"),
        new("Control", ["Detector"], parent: "Message Controller")
    ];

    /// <summary>
    /// The state machines that each player sets off for themselves alone, though their actions look like a mechanism's:
    /// the gates of coral that shut behind whoever climbs past them, one after another. Shut by the body of a partner
    /// who was faster, they struck the player behind and shut the way up for good (the user, 12-31).
    /// </summary>
    private static readonly FsmRule[] OwnFsms = [new("BG Control", ["Battle Gate Coral"])];

    /// <summary>
    /// What a state machine of the room must be to be a checked mechanism: its name, how the name of its object starts,
    /// and, where those are not enough to tell it from others, how the name of the object's parent starts and an action
    /// that the state it waits in, Idle, must have, as it is written in it.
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
                WrittenActionsOf(idle).Any(action => action.Name == idleAction);
        }
    }

    /// <summary>
    /// What a script that hears touches is to a body.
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
    /// The data that each state of a state machine keeps its actions in until they are loaded, and what of it tells
    /// what they are and what they are given, all private: read as it is written, nothing is loaded.
    /// </summary>
    private static readonly FieldInfo? StateActionData =
        typeof(FsmState).GetField("actionData", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? ActionNames = ActionDataField("actionNames");
    private static readonly FieldInfo? ActionEnabled = ActionDataField("actionEnabled");
    private static readonly FieldInfo? UnityObjectParams = ActionDataField("unityObjectParams");
    private static readonly FieldInfo? FsmStringParams = ActionDataField("fsmStringParams");
    private static readonly FieldInfo? StringParams = ActionDataField("stringParams");
    private static readonly FieldInfo? FsmGameObjectParams = ActionDataField("fsmGameObjectParams");
    private static readonly FieldInfo? FsmOwnerDefaultParams = ActionDataField("fsmOwnerDefaultParams");
    private static readonly FieldInfo? FsmEventTargetParams = ActionDataField("fsmEventTargetParams");

    /// <summary>
    /// The scripts of the game that read a tracker of who is in a place through a field of theirs and are mechanisms of
    /// the room, by their class: plates, bridges, gates, bells and spikes that a player sets off by standing in them, the
    /// sparking grass, the salt spores, which burst at a player within their sight, and the little things that fly, sway
    /// or sing as a player comes near. From the fields of every class of the game that hold a tracker (12-21). A tracker
    /// read by a script of any other class, by one that reads it some other way, or by nothing found, counts no body.
    /// Neither does one of a thing that only takes a blow while its player is near (Breakable, Lever, Lever_tk2d,
    /// SuspendedPlatformCut): whether a blow counts goes by the player who strikes alone (D16, see
    /// Save.CoopHits.RangeCheckedTypes). They were among these at first, and a lever turned at a strike from outside of
    /// its range while the partner stood in it (0.5.35).
    /// </summary>
    private static readonly HashSet<string> TrackerReaders = new(StringComparer.Ordinal) {
        "ActivateRandomChildrenTimer", "BasicSpikes", "BlackThreadStrand", "DriftflyCloud", "FloorBells", "FlockFlyer",
        "Saltspore", "SilkGrubCocoon", "TempGate", "TrapBridge", "TrapPressurePlate", "ZapGrassCluster"
    };

    /// <summary>
    /// For each class of script, the fields that hold trackers, found once per class.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> TrackerFieldsByType = new();

    /// <summary>
    /// For each tracker of the rooms there are now, whether everything that reads it may feel the bodies, found once a
    /// room is there to look in (see <see cref="IsAllowedTracker"/>).
    /// </summary>
    private static readonly Dictionary<TrackTriggerObjects, bool> TrackersRead = new();

    /// <summary>
    /// The state machines that read a tracker and had not started as it was looked at, by the tracker, which is kept
    /// from the bodies until they have started and are judged.
    /// </summary>
    private static readonly Dictionary<TrackTriggerObjects, List<PlayMakerFSM>> TrackersWaiting = new();

    /// <summary>
    /// Whether <see cref="TrackersRead"/> was found for the rooms there are now.
    /// </summary>
    private static bool _trackersFound;

    /// <summary>
    /// Whether each state machine judged so far may hear the touches of the bodies (see <see cref="MayHear"/>), as rooms
    /// come and go. One that had not started is judged again when asked again.
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, bool> HeardBy = new();

    /// <summary>
    /// Whether a collider may feel the bodies of other players: Unity tells its touches to the scripts of its own object
    /// and of the object of the rigidbody it hangs on - those of a trigger's touches if it is a trigger, those of a
    /// solid collider's if it is solid - and at least one of those that hear them must be a mechanism of the room, and
    /// none of them kept from the bodies. A part of a creature or of a place that each player has to themselves is kept
    /// whole.
    /// </summary>
    /// <param name="collider">The collider.</param>
    /// <param name="listener">What decided it: the first thing that hears the collider's touches and is kept from the
    /// bodies, or else the first mechanism; null when nothing hears them.</param>
    /// <param name="settled">Whether it is so for good: not when a state machine that hears the touches had not started,
    /// which is asked again.</param>
    internal static bool MayFeel(Collider2D collider, out string? listener, out bool settled) {
        settled = true;
        var thing = collider.gameObject;
        if (IsCreaturePart(thing)) {
            listener = "a part of a creature";
            return false;
        }

        if (PersonalPlaces.Contains(thing)) {
            listener = "a place that each player has to themselves";
            return false;
        }

        var judge = new Judge(collider.isTrigger);
        judge.Look(thing);
        var rigidbody = collider.attachedRigidbody;
        if (rigidbody != null && rigidbody.gameObject != thing) {
            judge.Look(rigidbody.gameObject);
        }

        settled = !judge.Unsettled;
        listener = judge.Denied ?? judge.Allowed;
        return judge.Denied == null && judge.Allowed != null;
    }

    /// <summary>
    /// Whether a state machine feels the bodies of other players (see <see cref="MayHear"/>), and whether that is so for
    /// good: not while it has not started. FigureBodyParts lets such a machine hear a player go only as the last one does.
    /// </summary>
    internal static bool FeelsBodies(PlayMakerFSM machine, out bool settled) {
        var hears = MayHear(machine, out var started);
        settled = started;
        return hears;
    }

    /// <summary>
    /// Whether a tracker of who is in a place of the room counts the bodies in it: one of no class of its own, which only
    /// tells others who is in it, does if everything that reads it may feel them (see <see cref="TrackerReaders"/>,
    /// <see cref="MayHear"/>) and something does. One of a class of its own - the camera's, the music's, a creature's
    /// range - goes by that class (see <see cref="Kept"/>).
    /// </summary>
    internal static bool IsAllowedTracker(TrackTriggerObjects tracker) => TrackerVerdict(tracker, out _);

    /// <summary>
    /// Whether a tracker counts the bodies in it (see <see cref="IsAllowedTracker"/>), and whether that is so for good:
    /// not while a state machine that reads it has not started.
    /// </summary>
    private static bool TrackerVerdict(TrackTriggerObjects tracker, out bool settled) {
        settled = true;
        if (!IsPlainTracker(tracker)) {
            return JudgeByType(tracker.GetType()) == Verdict.Allowed;
        }

        if (!_trackersFound) {
            _trackersFound = true;
            FindTrackerReaders();
        }

        if (TrackersWaiting.TryGetValue(tracker, out var waiting)) {
            for (var i = waiting.Count - 1; i >= 0; i--) {
                var machine = waiting[i];
                if (machine == null) {
                    waiting.RemoveAt(i);
                    continue;
                }

                var hears = MayHear(machine, out var started);
                if (started) {
                    waiting.RemoveAt(i);
                    NoteReader(tracker, hears);
                }
            }

            if (waiting.Count > 0) {
                settled = false;
                return false;
            }

            TrackersWaiting.Remove(tracker);
        }

        return TrackersRead.TryGetValue(tracker, out var allowed) && allowed;
    }

    /// <summary>
    /// Forgets what was found of the rooms, as rooms come and go.
    /// </summary>
    internal static void Forget() {
        TrackersRead.Clear();
        TrackersWaiting.Clear();
        HeardBy.Clear();
        _trackersFound = false;
    }

    /// <summary>
    /// Whether an object is a part of a creature, which creature sync runs for every player (see OwnCreatures).
    /// </summary>
    private static bool IsCreaturePart(GameObject thing) {
        return Entity.OwnCreatures.Owning(thing) != null || thing.GetComponentInParent<HealthManager>(true) != null;
    }

    /// <summary>
    /// Whether a tracker only tells others who is in it, rather than doing something of its own with it.
    /// </summary>
    private static bool IsPlainTracker(TrackTriggerObjects tracker) {
        var type = tracker.GetType();
        return type == typeof(TrackTriggerObjects) || type == typeof(TrackTriggerObjectsLineOfSight);
    }

    /// <summary>
    /// Finds what reads each tracker in the rooms there are (see <see cref="TrackersRead"/>): the scripts that hold it,
    /// and the state machines whose actions are given it, as they are written.
    /// </summary>
    private static void FindTrackerReaders() {
        foreach (var behaviour in RoomParts.All<MonoBehaviour>()) {
            if (behaviour == null || behaviour is TrackTriggerObjects or PlayMakerFSM) {
                continue;
            }

            var type = behaviour.GetType();
            var fields = TrackerFieldsOf(type);
            if (fields.Length == 0) {
                continue;
            }

            var allowed = IsTrackerReader(type) && JudgeByType(type) != Verdict.Denied &&
                          !IsCreaturePart(behaviour.gameObject);
            foreach (var field in fields) {
                switch (field.GetValue(behaviour)) {
                    case TrackTriggerObjects tracker when tracker != null:
                        NoteReader(tracker, allowed);
                        break;
                    case TrackTriggerObjects[] trackers:
                        foreach (var each in trackers) {
                            if (each != null) {
                                NoteReader(each, allowed);
                            }
                        }

                        break;
                }
            }
        }

        // The actions of state machines that count or list who is in a tracker are given the object of the tracker,
        // their own or another
        var read = new HashSet<TrackTriggerObjects>();
        foreach (var machine in RoomParts.All<PlayMakerFSM>()) {
            if (machine.Fsm?.States is not { } states) {
                continue;
            }

            read.Clear();
            foreach (var state in states) {
                if (state == null || StateActionData?.GetValue(state) is not { } data ||
                    !WrittenActionsOf(state).Any(action => action.Name.Contains("TrackTrigger"))) {
                    continue;
                }

                if (FsmOwnerDefaultParams?.GetValue(data) is List<FsmOwnerDefault> owners) {
                    foreach (var owner in owners) {
                        AddTrackersOf(
                            owner == null ? null :
                            owner.OwnerOption == OwnerDefaultOption.UseOwner ? machine.gameObject :
                            owner.GameObject is { UseVariable: false } given ? given.Value : null,
                            read
                        );
                    }
                }

                if (FsmGameObjectParams?.GetValue(data) is List<FsmGameObject> objects) {
                    foreach (var given in objects) {
                        AddTrackersOf(given is { UseVariable: false } ? given.Value : null, read);
                    }
                }

                if (UnityObjectParams?.GetValue(data) is List<Object> things) {
                    foreach (var thing in things) {
                        if (thing is TrackTriggerObjects tracker && tracker != null) {
                            read.Add(tracker);
                        }
                    }
                }
            }

            if (read.Count == 0) {
                continue;
            }

            var hears = MayHear(machine, out var started);
            foreach (var tracker in read) {
                if (started) {
                    NoteReader(tracker, hears);
                } else {
                    if (!TrackersWaiting.TryGetValue(tracker, out var waiting)) {
                        waiting = [];
                        TrackersWaiting[tracker] = waiting;
                    }

                    waiting.Add(machine);
                }
            }
        }
    }

    /// <summary>
    /// Adds the trackers of an object to those that a state machine reads.
    /// </summary>
    private static void AddTrackersOf(GameObject? thing, HashSet<TrackTriggerObjects> read) {
        if (thing == null) {
            return;
        }

        foreach (var tracker in thing.GetComponents<TrackTriggerObjects>()) {
            if (tracker != null) {
                read.Add(tracker);
            }
        }
    }

    /// <summary>
    /// Whether a class of script, or a class it comes from, is one of the mechanisms that read a tracker (see
    /// <see cref="TrackerReaders"/>): the trap bridges are of classes that come from one.
    /// </summary>
    private static bool IsTrackerReader(Type type) {
        for (var current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType) {
            if (TrackerReaders.Contains(current.Name)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Notes something that reads a tracker, and whether it may feel the bodies.
    /// </summary>
    private static void NoteReader(TrackTriggerObjects tracker, bool allowed) {
        TrackersRead[tracker] = (!TrackersRead.TryGetValue(tracker, out var before) || before) && allowed;
    }

    /// <summary>
    /// The fields of a class of script that hold trackers, found once.
    /// </summary>
    private static FieldInfo[] TrackerFieldsOf(Type type) {
        if (TrackerFieldsByType.TryGetValue(type, out var fields)) {
            return fields;
        }

        var found = new List<FieldInfo>();
        for (var current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType) {
            foreach (var field in current.GetFields(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
                     )) {
                if (typeof(TrackTriggerObjects).IsAssignableFrom(field.FieldType) ||
                    typeof(TrackTriggerObjects[]).IsAssignableFrom(field.FieldType)) {
                    found.Add(field);
                }
            }
        }

        fields = found.ToArray();
        TrackerFieldsByType[type] = fields;
        return fields;
    }

    /// <summary>
    /// Whether a state machine may hear the touches of the bodies: a checked mechanism (see <see cref="Fsms"/>), or one
    /// that is not each player's own (see <see cref="OwnFsms"/>), has started, is no part of a creature, of a boss
    /// room, of an arena, of an NPC, of a place that each player has to themselves, of a zone that counts every player
    /// or of a trap that the setter's game tells the others of, and does nothing to the local player's own things as
    /// its actions are written, nor sends to a state machine that does (see <see cref="ActsOnLocalPlayer"/>). One that
    /// has not started is kept for now, and asked again later.
    /// </summary>
    /// <param name="machine">The state machine.</param>
    /// <param name="started">Whether it had started, or is a checked mechanism.</param>
    private static bool MayHear(PlayMakerFSM machine, out bool started) {
        started = true;
        if (HeardBy.TryGetValue(machine, out var hears)) {
            return hears;
        }

        if (Fsms.Any(rule => rule.Matches(machine))) {
            HeardBy[machine] = true;
            return true;
        }

        if (OwnFsms.Any(rule => rule.Matches(machine))) {
            HeardBy[machine] = false;
            return false;
        }

        if (machine.Fsm is not { Started: true } fsm) {
            started = false;
            return false;
        }

        var thing = machine.gameObject;
        var objectName = thing.name;
        hears = !LocalPlayerObjectWords.Any(objectName.Contains) && !IsCreaturePart(thing) &&
                BossRoomCoop.FindBossRoot(thing.transform) == null &&
                thing.GetComponentInParent<BattleScene>(true) == null && !GamePatcher.IsNpc(thing) &&
                !PersonalPlaces.Contains(thing) && !Save.CoopSave.IsWorldTrigger(machine) &&
                !ActsOnLocalPlayer(machine, true);
        HeardBy[machine] = hears;
        return hears;
    }

    /// <summary>
    /// Whether a state machine acts on the local player's own things anywhere in it, as its actions are written: an
    /// action of a kind whose name tells of the hero, their saved data, the camera, the music, a prompt, a talk, a
    /// bench or a respawn point, and the like (see <see cref="LocalPlayerWords"/>); one given a variable that holds the
    /// local player, or a text that names their controller, their data or their objects; or a variable of its own for
    /// the local player. With <paramref name="follow"/>, also one that sends an event to every state machine there is,
    /// or to one that acts so itself.
    /// </summary>
    private static bool ActsOnLocalPlayer(PlayMakerFSM machine, bool follow) {
        var fsm = machine.Fsm;
        if (fsm == null) {
            return false;
        }

        if (fsm.Variables?.GameObjectVariables is { } variables &&
            variables.Any(variable => variable != null && NamesLocalPlayer(variable.Name))) {
            return true;
        }

        foreach (var state in fsm.States) {
            if (state == null) {
                continue;
            }

            foreach (var (name, _) in WrittenActionsOf(state)) {
                var named = name.Replace("CameraShake", "");
                if (LocalPlayerWords.Any(word => named.Contains(word))) {
                    return true;
                }
            }

            if (StateActionData?.GetValue(state) is not { } data) {
                continue;
            }

            if (FsmStringParams?.GetValue(data) is List<FsmString> texts &&
                texts.Any(text => text != null && NamesLocalPlayerThings(text.Value)) ||
                StringParams?.GetValue(data) is List<string> words && words.Any(NamesLocalPlayerThings)) {
                return true;
            }

            if (FsmGameObjectParams?.GetValue(data) is List<FsmGameObject> objects &&
                objects.Any(given => given != null && ReachesKept(machine, given))) {
                return true;
            }

            if (FsmOwnerDefaultParams?.GetValue(data) is List<FsmOwnerDefault> owners &&
                owners.Any(owner => owner is { OwnerOption: OwnerDefaultOption.SpecifyGameObject, GameObject: { } given } &&
                                    ReachesKept(machine, given))) {
                return true;
            }

            if (FsmEventTargetParams?.GetValue(data) is List<FsmEventTarget> targets &&
                targets.Any(target => target != null && SendsToLocalPlayer(machine, target, follow))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object that an action of a state machine is given is the local player or a part of a creature, which
    /// creature sync runs for every player: given by a variable whose name tells of the local player, or held by its
    /// variable now; while the variable holds nothing yet, a creature under the state machine's object counts. A trigger
    /// beside a creature that set the creature's own values as anyone came in and went out changed the creature in the
    /// local game for a partner alone (review 12-21).
    /// </summary>
    private static bool ReachesKept(PlayMakerFSM machine, FsmGameObject given) {
        if (!given.UseVariable) {
            return given.Value != null && IsKeptObject(given.Value);
        }

        if (NamesLocalPlayer(given.Name)) {
            return true;
        }

        return VariableValue(machine, given.Name) is { } now
            ? IsKeptObject(now)
            : machine.GetComponentInChildren<HealthManager>(true) != null;
    }

    /// <summary>
    /// Whether an object is the local hero or a part of a creature.
    /// </summary>
    private static bool IsKeptObject(GameObject thing) {
        return HeroController.SilentInstance is { } hero && thing == hero.gameObject || IsCreaturePart(thing);
    }

    /// <summary>
    /// What a variable of a state machine that holds an object holds now, if anything.
    /// </summary>
    private static GameObject? VariableValue(PlayMakerFSM machine, string? name) {
        return string.IsNullOrEmpty(name) ? null : machine.Fsm?.Variables?.FindFsmGameObject(name)?.Value;
    }

    /// <summary>
    /// Whether an event that a state machine sends reaches what acts on the local player's own things or on a creature:
    /// every state machine there is, the hero's among them; one given by a variable that holds the local player; the
    /// local hero or a part of a creature; and, with <paramref name="follow"/>, a state machine that acts so itself, of
    /// its own object or another. A target found as it goes, like its parent or a child, that its variable holds nothing
    /// of yet, is taken for what is about it: the state machines of its parent and those under its own object. A
    /// tutorial's reminder that the partner's body ended through its parent was the local player's (review 12-21).
    /// </summary>
    private static bool SendsToLocalPlayer(PlayMakerFSM machine, FsmEventTarget target, bool follow) {
        switch (target.target) {
            case FsmEventTarget.EventTarget.BroadcastAll:
                return true;
            case FsmEventTarget.EventTarget.FSMComponent:
                return target.fsmComponent != null && target.fsmComponent != machine &&
                       (IsKeptObject(target.fsmComponent.gameObject) ||
                        follow && ActsOnLocalPlayer(target.fsmComponent, false));
            case FsmEventTarget.EventTarget.GameObject:
            case FsmEventTarget.EventTarget.GameObjectFSM:
                if (target.gameObject is not { } owner) {
                    return false;
                }

                GameObject? receiver;
                if (owner.OwnerOption == OwnerDefaultOption.UseOwner) {
                    receiver = machine.gameObject;
                } else if (owner.GameObject is { } given) {
                    if (!given.UseVariable) {
                        receiver = given.Value;
                    } else if (NamesLocalPlayer(given.Name)) {
                        return true;
                    } else if ((receiver = VariableValue(machine, given.Name)) == null) {
                        return follow && RelativesActOnKept(machine);
                    }
                } else {
                    return false;
                }

                if (receiver == null) {
                    return false;
                }

                if (IsKeptObject(receiver)) {
                    return true;
                }

                if (!follow) {
                    return false;
                }

                var receivers = target.sendToChildren?.Value == true
                    ? receiver.GetComponentsInChildren<PlayMakerFSM>(true)
                    : receiver.GetComponents<PlayMakerFSM>();
                return receivers.Any(other => other != null && other != machine && ActsOnLocalPlayer(other, false));
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether what is about a state machine acts on the local player's own things or is a creature: a state machine of
    /// its parent's object or under its own object that acts so, or a creature under its own object.
    /// </summary>
    private static bool RelativesActOnKept(PlayMakerFSM machine) {
        if (machine.GetComponentInChildren<HealthManager>(true) != null) {
            return true;
        }

        var parent = machine.transform.parent;
        var relatives = parent != null
            ? parent.GetComponents<PlayMakerFSM>().Concat(machine.GetComponentsInChildren<PlayMakerFSM>(true))
            : machine.GetComponentsInChildren<PlayMakerFSM>(true);
        return relatives.Any(other => other != null && other != machine && ActsOnLocalPlayer(other, false));
    }

    /// <summary>
    /// Whether the name of a variable tells that it holds the local player.
    /// </summary>
    private static bool NamesLocalPlayer(string? name) {
        return !string.IsNullOrEmpty(name) && LocalPlayerVariableWords.Any(name!.Contains);
    }

    /// <summary>
    /// Whether a text names the local player's controller, their saved data or their objects.
    /// </summary>
    private static bool NamesLocalPlayerThings(string? text) {
        return !string.IsNullOrEmpty(text) &&
               (text!.Contains("HeroController") || text.Contains("PlayerData") ||
                text.StartsWith("Hero_", StringComparison.Ordinal) || text == "Knight");
    }

    /// <summary>
    /// The actions of a state as they are written in it, by the name of their kind and whether they are on, read
    /// without loading them.
    /// </summary>
    private static IEnumerable<(string Name, bool Enabled)> WrittenActionsOf(FsmState state) {
        if (StateActionData?.GetValue(state) is not { } data || ActionNames?.GetValue(data) is not List<string> names) {
            yield break;
        }

        var enabled = ActionEnabled?.GetValue(data) as List<bool>;
        for (var i = 0; i < names.Count; i++) {
            var full = names[i] ?? "";
            var dot = full.LastIndexOf('.');
            yield return (dot >= 0 ? full[(dot + 1)..] : full, enabled == null || i >= enabled.Count || enabled[i]);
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
        /// The first thing found that hears touches and is kept from the bodies, if any.
        /// </summary>
        public string? Denied;

        /// <summary>
        /// Whether a state machine that hears the touches had not started, which keeps the collider from the bodies
        /// only for now.
        /// </summary>
        public bool Unsettled;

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

                        Note(JudgeCalls(
                            (trigger ? ProxyTriggerCallbacks : ProxyCollisionCallbacks)?.GetValue(proxy) as Delegate,
                            this
                        ), proxy.GetType().Name);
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
                            Note(JudgeCalls(field?.GetValue(unity2D) as Delegate, this), nameof(PlayMakerUnity2DProxy));
                        }

                        continue;
                }

                var type = behaviour.GetType();
                if (type.Assembly == OwnAssembly || !HearsTouches(type, trigger)) {
                    continue;
                }

                Note(JudgeByWiring(behaviour, this) ?? JudgeByType(type), type.Name);
            }
        }

        /// <summary>
        /// Notes what a script that hears touches is to a body.
        /// </summary>
        private void Note(Verdict verdict, string name) {
            switch (verdict) {
                case Verdict.Allowed:
                    Allowed ??= name;
                    break;
                case Verdict.Denied:
                    Denied ??= name;
                    break;
            }
        }

        /// <summary>
        /// Judges a state machine that hears the collider's touches.
        /// </summary>
        private void JudgeFsm(PlayMakerFSM? fsm) {
            if (fsm == null || !_fsms.Add(fsm)) {
                return;
            }

            Note(JudgeMachine(fsm, this), $"'{fsm.gameObject.name}' {fsm.FsmName}");
        }
    }

    /// <summary>
    /// What a state machine that hears a touch, or is told of one, is to a body; one that has not started makes the
    /// judge ask again later.
    /// </summary>
    private static Verdict JudgeMachine(PlayMakerFSM machine, Judge judge) {
        if (MayHear(machine, out var started)) {
            return Verdict.Allowed;
        }

        if (!started) {
            judge.Unsettled = true;
        }

        return Verdict.Denied;
    }

    /// <summary>
    /// What a script is to a body by what it is wired to, for the scripts that tell others of touches or are the eyes
    /// of others, or null for one that is judged by its class alone.
    /// </summary>
    private static Verdict? JudgeByWiring(MonoBehaviour behaviour, Judge judge) {
        switch (behaviour) {
            case TrackTriggerObjects tracker when IsPlainTracker(tracker):
                var counts = TrackerVerdict(tracker, out var settled);
                if (!settled) {
                    judge.Unsettled = true;
                }

                return counts ? Verdict.Allowed : Verdict.Denied;
            case PlayParticleEffects effects:
                return effects.useCollider ? Verdict.Denied : Verdict.Inert;
            case ActivationRange range:
                // Of the 13 of the game only the three of the coral tower have creatures under them, which are out in
                // every game while any player is in it (D121, see FigureBodyParts); the others hold sounds, the mark of
                // the music and the triggers that tell the creatures that walk through them where to go
                return !range.reverseActivation && range.GetComponentInChildren<HealthManager>(true) != null
                    ? Verdict.Allowed
                    : Verdict.Denied;
            case CollisionDepress depress:
                // A platform that dips: a lift's takes the local player along on its ride, and a speed panel's
                // measures how fast the local player goes
                return CallsKept(depress.onDepress, judge) || CallsKept(depress.onRise, judge)
                    ? Verdict.Denied
                    : Verdict.Allowed;
            case CollisionEnterEvent enter:
                // An ant's platform that bobs is a lift's, whose bob shakes the local player's pad
                return JudgeWired(enter, CollisionEnterEventCalls, judge);
        }

        // Only that class itself: those that come from it go through a door or set something of the local player,
        // and are kept by their classes
        if (behaviour.GetType() != typeof(TriggerEnterEvent)) {
            return null;
        }

        var tells = (TriggerEnterEvent) behaviour;
        var told = tells.fsmTarget != null ? JudgeMachine(tells.fsmTarget, judge) : Verdict.Inert;
        if (told == Verdict.Denied) {
            return Verdict.Denied;
        }

        var received = JudgeCalls(ReceivedEventCalls?.GetValue(tells) as Delegate, judge);
        if (received == Verdict.Denied) {
            return Verdict.Denied;
        }

        var wired = JudgeWired(tells, TriggerEnterEventCalls, judge);
        return wired == Verdict.Inert && (received == Verdict.Allowed || told == Verdict.Allowed)
            ? Verdict.Allowed
            : wired;
    }

    /// <summary>
    /// What a script is to a body by its class: kept from the bodies if it, or a class it comes from, is (see
    /// <see cref="Kept"/>), of no account if it does nothing to a body (see <see cref="Inert"/>), and a mechanism
    /// otherwise.
    /// </summary>
    private static Verdict JudgeByType(Type type) {
        for (var current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType) {
            if (Kept.Contains(current.Name)) {
                return Verdict.Denied;
            }
        }

        return Inert.Contains(type.Name) ? Verdict.Inert : Verdict.Allowed;
    }

    /// <summary>
    /// What a script that tells others of touches is to a body: kept from the bodies when anything that it tells is,
    /// a mechanism when something that it tells is one, and of no account when it tells nothing.
    /// </summary>
    private static Verdict JudgeWired(MonoBehaviour behaviour, FieldInfo?[] calls, Judge judge) {
        var verdict = Verdict.Inert;
        foreach (var field in calls) {
            if (field == null) {
                return Verdict.Denied;
            }

            var judged = field.GetValue(behaviour) switch {
                Delegate callbacks => JudgeCalls(callbacks, judge),
                UnityEventBase unityEvent => JudgeUnityEvent(unityEvent, judge),
                _ => Verdict.Inert
            };
            if (judged == Verdict.Denied) {
                return Verdict.Denied;
            }

            if (judged == Verdict.Allowed) {
                verdict = Verdict.Allowed;
            }
        }

        return verdict;
    }

    /// <summary>
    /// What the calls of an event of Unity are to a body: kept when one of them goes to what is kept or to a part of a
    /// creature, a mechanism when one of them goes to a mechanism.
    /// </summary>
    private static Verdict JudgeUnityEvent(UnityEventBase unityEvent, Judge judge) {
        var verdict = Verdict.Inert;
        for (var i = 0; i < unityEvent.GetPersistentEventCount(); i++) {
            // What is gone hears nothing
            var target = unityEvent.GetPersistentTarget(i);
            if (target == null) {
                continue;
            }

            var judged = target switch {
                PlayMakerFSM fsm => JudgeMachine(fsm, judge),
                Component component when IsCreaturePart(component.gameObject) => Verdict.Denied,
                _ => JudgeByType(target.GetType())
            };
            if (judged == Verdict.Denied) {
                return Verdict.Denied;
            }

            if (judged == Verdict.Allowed) {
                verdict = Verdict.Allowed;
            }
        }

        return verdict;
    }

    /// <summary>
    /// What the calls of a delegate are to a body: kept when one of them goes to what is kept or to a part of a
    /// creature, a mechanism when one of them goes to a mechanism.
    /// </summary>
    private static Verdict JudgeCalls(Delegate? callbacks, Judge judge) {
        if (callbacks == null) {
            return Verdict.Inert;
        }

        var verdict = Verdict.Inert;
        foreach (var callback in callbacks.GetInvocationList()) {
            // What is gone hears nothing
            if (callback.Target is Object gone && gone == null) {
                continue;
            }

            Verdict judged;
            if (callback.Target is CollisionEnter2DChildren) {
                judged = Verdict.Inert;
            } else if (callback.Target is FsmStateAction { Fsm.FsmComponent: { } fsm }) {
                judged = JudgeMachine(fsm, judge);
            } else if (callback.Target is Component component && IsCreaturePart(component.gameObject)) {
                judged = Verdict.Denied;
            } else if (CallerType(callback) is { } type) {
                judged = JudgeByType(type);
            } else {
                judged = Verdict.Denied;
            }

            if (judged == Verdict.Denied) {
                return Verdict.Denied;
            }

            if (judged == Verdict.Allowed) {
                verdict = Verdict.Allowed;
            }
        }

        return verdict;
    }

    /// <summary>
    /// The class of script that a call goes to: the class of its object, or for a call made by the compiler of a class,
    /// like a lambda, the class that it is written in.
    /// </summary>
    private static Type? CallerType(Delegate callback) {
        var type = callback.Target?.GetType() ?? callback.Method.DeclaringType;
        while (type is { DeclaringType: { } outer } && type.Name.Contains('<')) {
            type = outer;
        }

        return type;
    }

    /// <summary>
    /// Whether an event of Unity calls anything that takes the local player along or reads how they go (see
    /// <see cref="KeptCalls"/>), or anything kept from the bodies.
    /// </summary>
    private static bool CallsKept(UnityEventBase? unityEvent, Judge judge) {
        if (unityEvent == null) {
            return false;
        }

        for (var i = 0; i < unityEvent.GetPersistentEventCount(); i++) {
            if (KeptCalls.Contains(unityEvent.GetPersistentMethodName(i))) {
                return true;
            }
        }

        return JudgeUnityEvent(unityEvent, judge) == Verdict.Denied;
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

    private static FieldInfo? ActionDataField(string name) =>
        typeof(ActionData).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static FieldInfo?[] Unity2DFields(params string[] names) => Fields(typeof(PlayMakerUnity2DProxy), names);

    private static FieldInfo?[] Fields(Type type, params string[] names) => names
        .Select(name => type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        .ToArray();
}
