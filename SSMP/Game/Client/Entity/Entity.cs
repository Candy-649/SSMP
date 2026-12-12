using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Collection;
using SSMP.Fsm;
using SSMP.Game.Client.Entity.Action;
using SSMP.Game.Client.Entity.Component;
using SSMP.Game.Client.Save;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Math_Vector2 = SSMP.Math.Vector2;
using Math_Vector3 = SSMP.Math.Vector3;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS8604 // Possible null reference argument.
#pragma warning disable CS8602 // Dereference of a possibly null reference.
#pragma warning disable CS0618 // Type or member is obsolete
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
#pragma warning disable CS0414 // Field is assigned but its value is never used

namespace SSMP.Game.Client.Entity;

/// <summary>
/// A networked entity that is either sending behaviour updates to the server or is entirely controlled by
/// updates from the server.
/// </summary>
internal partial class Entity {
    /// <summary>
    /// The net client for networking.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// MonoMod hook for tk2dSpriteAnimator.Play, one for all entities (see <see cref="OnAnyAnimationPlayed"/>).
    /// </summary>
    private static Hook? _spriteAnimatorPlayHook;

    /// <summary>
    /// MonoMod hook for ObjectPool.Recycle, one for all entities (see <see cref="OnAnyObjectRecycled"/>).
    /// </summary>
    private static Hook? _objectPoolRecycleHook;

    /// <summary>
    /// MonoMod hook for ActivateGameObject.OnEnter, one for all entities (see <see cref="OnAnyActivateGameObject"/>).
    /// </summary>
    private static Hook? _activateGameObjectHook;

    /// <summary>
    /// MonoMod hooks for the checks of where an object stands (see <see cref="OnAnyPositionCheck"/>), and for putting an
    /// object where another stands (see <see cref="OnAnyPutAtObject"/>), one for all entities.
    /// </summary>
    private static List<Hook>? _positionCheckHooks;

    /// <summary>
    /// The entity of the animator of each creature and of its copy, for the hook on tk2dSpriteAnimator.Play that all
    /// entities share. Each entity used to put hooks of its own on these three methods of the game and take them off as
    /// it went. MonoMod builds and compiles a hook anew each time, and goes over every hook already on the method as
    /// one is put on or taken off, so the time that the entities of a room took to make grew faster than their number;
    /// and every clip that any animator played went through one hook of each creature.
    /// </summary>
    private static readonly Dictionary<tk2dSpriteAnimator, Entity> EntitiesByAnimator = new();

    /// <summary>
    /// Whether the room's switching of the room object on and off is still kept from it (see
    /// <see cref="OnDoActivateGameObject"/>), as it is until the entity is initialized as the scene host's.
    /// </summary>
    private bool _watchesActivation = true;

    /// <summary>
    /// Whether the entity has a parent entity.
    /// </summary>
    private readonly bool _hasParent;

    /// <summary>
    /// How many packets' worth of the scene host's positions have been put aside while a knockback of the local
    /// player moves this entity, so that the first position taken afterwards is known to cover more than one tick of
    /// theirs.
    ///
    /// Counted in packets rather than in positions, because the positions lost on the way were never here to be
    /// counted and they cover ground just the same.
    /// </summary>
    private int _positionsHeldBack;

    /// <summary>
    /// The shortest time between two lines about the room's own copy of this entity switching itself back on, in
    /// seconds, so that one that does it every frame cannot fill the log.
    /// </summary>
    private const float HostActiveLogInterval = 2f;

    /// <summary>
    /// When this entity may next say that the room's own copy of it switched itself back on.
    /// </summary>
    private float _nextHostActiveLogTime;

    /// <summary>
    /// Whether the scene host last said that this entity is switched on, as the copy then is too.
    /// </summary>
    private bool _sceneHostHasItOn;

    /// <summary>
    /// How many times the scene host has said whether this entity is on.
    /// </summary>
    private int _timesToldIfOn;

    /// <summary>
    /// When the scene host last said whether this entity is on, in unscaled time.
    /// </summary>
    private float _lastToldIfOn;

    /// <summary>
    /// How long, in seconds, a copy has to stay off while the scene host has it on before that is said: longer than a
    /// copy that something here switches off stays off before the scene host's own word that it is off arrives.
    /// </summary>
    private const float CopyOffGrace = 2f;

    /// <summary>
    /// Since when, in unscaled time, the copy has been off here although the scene host has it on, or a negative number
    /// while it is not (see <see cref="SayWhyTheCopyIsOff"/>).
    /// </summary>
    private float _copyOffSince = -1f;

    /// <summary>
    /// Whether this entity has said that its copy is off although the scene host has it on (see
    /// <see cref="SayWhyTheCopyIsOff"/>), which is said once for each time the scene host says it is on.
    /// </summary>
    private bool _saidTheCopyIsOff;

    /// <summary>
    /// Whether something other than the interpolation was moving the copy on the last frame - something the local
    /// player did to this entity, but a knockback, still waiting to come back from the scene host, the copy moving by
    /// itself (<see cref="OwnMotionComponent"/>) or a pull of the local player's own moving it - which says when that has
    /// just stopped and the interpolation is about to take the entity over again.
    /// </summary>
    private bool _wasMovedHere;

    /// <summary>
    /// Until when a pull of the local player's own moves the copy, in game time (see <see cref="NotePulledHere"/>).
    /// </summary>
    private float _pulledHereUntil;

    /// <summary>
    /// The number the next thing the local player does to this entity before telling the scene host goes under.
    /// Zero is kept for "nothing", so it is skipped when the count comes round.
    /// </summary>
    private byte _nextAnticipation;

    /// <summary>
    /// The number of the last thing the local player did to this entity that the scene host has not said it has
    /// taken in yet, or zero when there is nothing to wait for.
    /// </summary>
    private byte _outstandingAnticipation;

    /// <summary>
    /// When the wait for <see cref="_outstandingAnticipation"/> is given up on, whatever the scene host has said.
    /// </summary>
    private float _outstandingExpiry;

    /// <summary>
    /// Whether the local game waits on a knockback that it played first (see <see cref="BeginKnockbackAnticipation"/>).
    /// </summary>
    private bool _knockbackWaits;

    /// <summary>
    /// The number of the knockback that the local game waits on (see <see cref="_knockbackWaits"/>), which the scene
    /// host says where it lands under. Something the local player did after it that nothing runs here to move the copy
    /// for waits beside it under a number of its own (Entity.PlayHere), the latest in
    /// <see cref="_outstandingAnticipation"/>.
    /// </summary>
    private byte _knockbackNumber;

    /// <summary>
    /// The number of the knockback of the local player's whose landing in the scene host's game the copy was last sent
    /// to, in the wait on a knockback, or zero (see <see cref="TakeWhileKnockedBack"/>).
    /// </summary>
    private byte _landedFor;

    /// <summary>
    /// Whether the copy's own knockback, of the latest knockback of the local player's in the wait, still plays here
    /// (see <see cref="BeginKnockbackAnticipation"/>). What the scene host says meanwhile waits until it is over.
    /// </summary>
    private bool _knockedHere;

    /// <summary>
    /// Where the scene host said the latest knockback of the local player's lands, and when that was heard, in game
    /// time, heard while the copy's own knockback still played; or null (see <see cref="KnockedHereOver"/>).
    /// </summary>
    private (Vector3 At, float HeardAt)? _landingDue;

    /// <summary>
    /// The last position of the scene host's that had the whole of what the local player did in it, heard while the
    /// copy's own knockback still played; or null. The wait is over once that knockback is (see
    /// <see cref="KnockedHereOver"/>).
    /// </summary>
    private Vector3? _wholeDue;

    /// <summary>
    /// How the last wait on a knockback that the local game played first ended, for the [Knock] lines (CoopHits): when,
    /// in game time, and what ended it.
    /// </summary>
    public (float At, string How)? LastKnockbackWait { get; private set; }

    /// <summary>
    /// When the copy was last sent to where the scene host's game said a knockback of the local player's lands, in
    /// game time, how far that was from where the copy was drawn, and when it was heard, for the [Knock] lines
    /// (CoopHits): before it was sent there when the copy's own knockback still played.
    /// </summary>
    public (float At, Vector2 Moved, float HeardAt)? LastLanding { get; private set; }

    /// <summary>
    /// When the copy last went back to following the scene host's positions after the local game had moved it, in game
    /// time, and how far it then had to slide to get to them, for the [Knock] lines (CoopHits).
    /// </summary>
    public (float At, Vector2 Slide)? LastHandOver { get; private set; }

    /// <summary>
    /// The state that the FSM of the copy runs in here, or null while none runs here (see <see cref="PlayHere"/>).
    /// </summary>
    public string? RunsHereIn => _runHere != null ? _runHere.Fsm.ActiveStateName : null;

    /// <summary>
    /// What the scene host has been told of the things scene clients did to this entity, one for each game that told
    /// it, by the tag that game puts on what it asks (see <see cref="RequestTag"/>). Every position goes to everyone in
    /// the room, and each game takes only what is under its own tag: with more than one other player there, one game
    /// took the scene host's answer to another as its own, and let go of its wait before its own hit was in.
    /// </summary>
    private readonly List<AnticipationStamp> _stamps = [];

    /// <summary>
    /// The tag this game puts on what it asks the scene host to do to an entity, which comes back on the scene host's
    /// answers (see <see cref="BeginAnticipation"/>). Picked at random once, since a game is not told its own number on
    /// the server; two games picking the same one is one chance in tens of thousands.
    /// </summary>
    internal static readonly ushort RequestTag = PickRequestTag();

    /// <summary>
    /// Gets the figure of a player in the room that creatures go after, by their ID, or null if they have none here,
    /// like one who left or is down.
    /// </summary>
    internal static Func<ushort, GameObject?>? FigureOf { get; set; }

    /// <summary>
    /// Which positions of this entity are newer than the one it is standing at.
    /// </summary>
    private readonly PositionSequence _positionSequence;

    /// <summary>
    /// How long the positions of the scene host are held back while something the local player did to this entity is
    /// still on its way there and back, at the very most.
    ///
    /// Only reached when the scene host never says anything about it at all, which takes it leaving or the room
    /// changing under it: everything that can really happen comes back inside a round trip and however long it takes
    /// to happen over there, answered or refused. It is this long because a bound tight enough to cut that short
    /// would throw the wait away on exactly the connections it was written for, and because nothing worse than an
    /// entity standing still for a moment is on the other side of it. It has to be longer than a round trip plus
    /// <see cref="AnticipationSettleCap"/>, which is the longest anything answered can take.
    /// </summary>
    private const float AnticipationHoldTime = 1.5f;

    /// <summary>
    /// How long, in seconds of game time, a copy goes on being moved by a pull of this game after the last step of
    /// physics that pulled it: a few steps, so that the pull holds it from one step to the next and lets it go soon
    /// after it ends.
    /// </summary>
    private const float PulledHereHoldTime = 0.1f;

    /// <summary>
    /// The longest the scene host waits for something a scene client did to finish happening before saying it has
    /// it, in seconds.
    ///
    /// Long enough for the longest knockback in the game, which is what this waits out in practice. It is a cap and
    /// not a wait: what is really waited for is the thing itself ending, and this only keeps one that never ends -
    /// an enemy held in place, a component that went away underneath it - from keeping the other player waiting on
    /// an answer that is never coming.
    /// </summary>
    private const float AnticipationSettleCap = 0.5f;

    /// <summary>
    /// How many positions of an entity are sent whether it has moved or not once the scene host has taken in
    /// something a scene client did to it.
    ///
    /// One would do if nothing were ever lost. Positions travel by the way that drops what it cannot deliver, and
    /// an enemy that the scene host held still - against a wall, or one that is knocked back by standing still -
    /// sends nothing else of its own afterwards, so a single lost one costs the other player the whole of their
    /// wait. A handful of them is a few dozen bytes.
    /// </summary>
    private const int AnticipationForcedSends = 5;

    /// <summary>
    /// How long what the scene host has taken in is sent beside the positions of an entity, in seconds.
    ///
    /// Longer than <see cref="AnticipationHoldTime"/>, so that nobody can still be waiting on it when it stops, and
    /// not forever, so that a fight does not leave every enemy in the room carrying a byte that says something
    /// nobody is listening for any more.
    /// </summary>
    private const float AnticipationStampTime = 2.5f;

    /// <summary>
    /// When, in seconds after it last changed, the scene host sends again which way an entity faces and the place it
    /// came to stand in.
    ///
    /// Each of these goes once, when it changes, by the way that drops what it cannot deliver, and nothing comes after
    /// it until the next change. A creature that turned to charge and then flew straight sent its turn once, and a copy
    /// that missed it flew the whole charge rear first (USER 10-10, "飞天怪用屁股撞"). The player's own facing had been
    /// lost the same way and was walked backwards (ClientManager). Sent again a few times at growing gaps, a short break
    /// in the line is covered for a few bytes each; a copy that already has it changes nothing. Not the clip it starts,
    /// which goes the reliable way (ReliableEntityUpdate.AnimationId): sent again, it started over on a copy that had
    /// played it to its end.
    /// </summary>
    private static readonly float[] SentAgainAfter = [0.1f, 0.3f, 0.7f];

    /// <summary>
    /// The ID of the entity.
    /// </summary>
    public ushort Id { get; }

    /// <summary>
    /// The type of the entity.
    /// </summary>
    public EntityType Type { get; }

    /// <summary>
    /// Host-client pair for the game objects.
    /// </summary>
    public HostClientPair<GameObject> Object { get; }

    /// <summary>
    /// Gets the list of PlayMaker FSMs on the host game object.
    /// </summary>
    public List<PlayMakerFSM> HostFsms => _fsms.Host;

    /// <summary>
    /// Gets the list of PlayMaker FSMs on the client game object.
    /// </summary>
    public List<PlayMakerFSM> ClientFsms => _fsms.Client;

    /// <summary>
    /// Host-client pair for the sprite animators.
    /// </summary>
    private readonly HostClientPair<tk2dSpriteAnimator> _animator;

    /// <summary>
    /// Bi-directional lookup for animation clip names to IDs.
    /// </summary>
    private readonly BiLookup<string, byte> _animationClipNameIds;

    /// <summary>
    /// Host-client pair for the lists of FSMs on the entity.
    /// </summary>
    private readonly HostClientPair<List<PlayMakerFSM>> _fsms;

    /// <summary>
    /// The actions of the FSMs that the copy runs by itself that read how the copy moves, or null for none (see
    /// <see cref="ReadyToRunOnTheCopy"/>).
    /// </summary>
    private HashSet<FsmStateAction>? _motionReadsOfTheCopy;

    /// <summary>
    /// Dictionary mapping data types to entity components. Made with the entity, as what its constructor does before
    /// the components are handled asks about them: the saves of the copy ask whether it was told dead (CopyIsGone),
    /// which threw for a creature with a number in the save whose copy does not run here, every time the game that
    /// expected to run its room came in (a creature in a fossil, 10-23 logs), and left the rest of the room's
    /// creatures unmade.
    /// </summary>
    private readonly Dictionary<EntityComponentType, EntityComponent> _components = new();

    /// <summary>
    /// Unique list of components that require periodic update calls on the host.
    /// </summary>
    private readonly List<EntityComponent> _updatableComponents = [];

    /// <summary>
    /// Whether the constructor got to its end. The updates of each frame are hooked half way through it, and one that
    /// threw after that left them running every frame for an entity that was never finished, failing every time.
    /// </summary>
    private readonly bool _made;

    /// <summary>
    /// Dictionary mapping FSM actions to their entity action data instances.
    /// </summary>
    private readonly Dictionary<FsmStateAction, HookedEntityAction> _hookedActions;

    /// <summary>
    /// The actions of the room's own creature that only change how it or its parts look, which go to the other games
    /// with the step of the FSM they are in as it goes into its state, not each by itself (see <see cref="AddToStep"/>,
    /// EntityFsmActions.StepEffectTypes).
    /// </summary>
    private readonly Dictionary<FsmStateAction, HookedEntityAction> _stepEffectOf = new();

    /// <summary>
    /// The state that the step being put together is of, or null while there is none (see <see cref="AddToStep"/>).
    /// </summary>
    private FsmState? _stepState;

    /// <summary>
    /// The effects of the step being put together, each with what it says, in the order they were done.
    /// </summary>
    private readonly List<(HookedEntityAction Effect, byte[] Said)> _stepSaid = [];

    /// <summary>
    /// The entities that are putting a step together, until its state is through going into its actions (see
    /// <see cref="OnActivateActions"/>).
    /// </summary>
    private static readonly List<Entity> Stepping = [];

    /// <summary>
    /// The hook on a state going into its actions (see <see cref="OnActivateActions"/>), put in place with the first
    /// action that goes with a step.
    /// </summary>
    private static Hook? _activateActionsHook;

    /// <summary>
    /// What one effect of a step says, written as it is done (see <see cref="AddToStep"/>).
    /// </summary>
    private static readonly EntityNetworkData StepPart = new();

    /// <summary>
    /// The entity that each action of the room's own creatures that throws or tells something is sent for, whose throws
    /// are named for the other game to know them by (see ThrownThings), and so are the parts of the room it tells (see
    /// ToldParts).
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, Entity> ThrowingActions = new();

    /// <summary>
    /// Whether an action throws or tells something for a creature that this game runs, and sends it to the other game.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="thrower">The room's own creature that throws or tells.</param>
    public static bool TryGetThrower(FsmStateAction action, out GameObject thrower) {
        thrower = null!;
        if (!ThrowingActions.TryGetValue(action, out var entity) || entity._isControlled ||
            entity.Object.Host == null) {
            return false;
        }

        thrower = entity.Object.Host;
        return true;
    }

    /// <summary>
    /// Whether this game sends an action to the other games, for a creature that it runs: the copies of the creature
    /// there do it too.
    /// </summary>
    /// <param name="action">The action.</param>
    internal bool Sends(FsmStateAction action) =>
        !_isControlled && (_hookedActions.ContainsKey(action) || _stepEffectOf.ContainsKey(action));

    /// <summary>
    /// The entity that each action of the room's own creatures that works on objects held in variables is sent for
    /// (see <see cref="NoteRoomSubjects"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, Entity> SubjectActions = new();

    /// <summary>
    /// Names the parts of the room that an action about to run works on, if it is one of a creature that this game runs
    /// and sends to the other game (see <see cref="EntityFsmActions.NoteRoomSubjects"/>).
    /// </summary>
    /// <param name="action">The action, about to run.</param>
    /// <returns>Whether anything was named, to be forgotten once the action has run.</returns>
    internal static bool NoteRoomSubjects(FsmStateAction action) {
        if (!SubjectActions.TryGetValue(action, out var entity) || entity._isControlled) {
            return false;
        }

        // Done before the game's own action, which nothing here may keep from running
        try {
            return EntityFsmActions.NoteRoomSubjects(action);
        } catch (Exception e) {
            if (!_saidNotingFailed) {
                _saidNotingFailed = true;
                var owner = action.Fsm?.GameObject;
                SSMP.Logging.Logger.Warn(
                    $"Could not name what '{(owner == null ? "?" : owner.name)}'s {action.GetType().Name} works on " +
                    $"before it ran, so it is named after it ran (said once): {e.Message}"
                );
            }

            return false;
        }
    }

    /// <summary>
    /// Whether <see cref="NoteRoomSubjects"/> has said in the log that it failed.
    /// </summary>
    private static bool _saidNotingFailed;

    /// <summary>
    /// Set of FSM action types that have been hooked to prevent duplicate hooks.
    /// </summary>
    private readonly HashSet<Type> _hookedTypes;

    /// <summary>
    /// Whether the unity game object for the host entity was originally active.
    /// </summary>
    private bool _originalIsActive;

    /// <summary>
    /// Whether the entity is controlled, i.e. in control by updates from the server.
    /// </summary>
    private bool _isControlled;

    /// <summary>
    /// Whether the scene host is determined, or alternatively whether the entity has been determined to be a host or client entity.
    /// </summary>
    private bool _isSceneHostDetermined;

    /// <summary>
    /// Whether the host object was left running when the entity was made, because the local client runs the scene or
    /// expects to, and the scene host has not been determined since. It is not deactivated until then like it would
    /// otherwise be, because activating it again makes PlayMaker start its FSMs over.
    /// </summary>
    private bool _keepsRunning;

    /// <summary>
    /// The last position of the entity.
    /// </summary>
    private Vector3 _lastPosition;

    /// <summary>
    /// Whether the entity was moving by itself in the scene host's game at the last update (see
    /// <see cref="HostMovesByItself"/>).
    /// </summary>
    private bool _hostMovedByItself;

    /// <summary>
    /// The last scale of the entity.
    /// </summary>
    private Vector3 _lastScale;

    /// <summary>
    /// When the place and the scale of this game's creature were last changed and sent, in unscaled seconds, and how
    /// many times each has been sent again since (see <see cref="SentAgainAfter"/>). Counted as all sent until the
    /// first change.
    /// </summary>
    private float _positionChangedAt, _scaleChangedAt;

    /// <inheritdoc cref="_positionChangedAt"/>
    private int _positionSentAgain = SentAgainAfter.Length, _scaleSentAgain = SentAgainAfter.Length;

    /// <summary>
    /// The axes of the scale that changed since it was last sent other than again, which are what is sent again.
    /// </summary>
    private bool _scaleAgainX, _scaleAgainY, _scaleAgainZ;

    /// <summary>
    /// The packet order of the scales the copy took, so that an older one arriving after a newer one is thrown away, as
    /// for positions (see <see cref="UpdatePosition"/>).
    /// </summary>
    private readonly PositionSequence _scaleSequence;

    /// <summary>
    /// The packet order of the angles the copy took as the creature turned, so that an older one arriving after a newer
    /// one is thrown away, as for positions (see <see cref="UpdateRotation"/>).
    /// </summary>
    private readonly PositionSequence _rotationSequence;

    /// <summary>
    /// Which way the game that runs this creature last said its copy faces (the sign of its x scale), and when, for the
    /// log of what hurt the player (CoopSave.Hurts); 0 until it has said.
    /// </summary>
    private float _toldFacing, _toldFacingAt;

    /// <summary>
    /// Whether the game object for the entity was last active.
    /// </summary>
    private bool _lastIsActive;

    /// <summary>
    /// Whether to allow the client entity to animate itself.
    /// </summary>
    private bool _allowClientAnimation;

    /// <summary>
    /// List of snapshots for each FSM of a host entity that contain latest values for state and FSM variables.
    /// Used to check whether state/variables change and to update the server accordingly.
    /// </summary>
    private readonly List<FsmSnapshot> _fsmSnapshots;

    /// <summary>
    /// Whether the host FSMs still have to be put back where they were before this game took the room in.
    /// </summary>
    private bool _putFsmsBackWhereTheyWere;

    /// <summary>
    /// Where each host FSM was standing the last time this mod switched the object off, or null for one that had not
    /// started yet. It is kept apart from the FSM snapshots, which on a scene client hold what the other game says its
    /// own copy is doing and must not be written over with what this room's sleeping copy was doing.
    /// </summary>
    private string?[]? _statesWhenWeSwitchedOff;

    public Entity(
        NetClient netClient,
        ushort id,
        EntityType type,
        GameObject hostObject,
        bool keepsRunning,
        GameObject clientObject = null,
        params EntityComponentType[] types
    ) {
        _netClient = netClient;
        Id = id;

        Type = type;

        _positionSequence = new PositionSequence($"entity {id} ({type})");
        _scaleSequence = new PositionSequence($"the facing of entity {id} ({type})");
        _rotationSequence = new PositionSequence($"the turn of entity {id} ({type})");

        _isControlled = true;
        _keepsRunning = keepsRunning;

        if (clientObject == null) {
            Object = new HostClientPair<GameObject> {
                Host = hostObject,
                Client = UnityEngine.Object.Instantiate(
                    hostObject,
                    hostObject.transform.position,
                    hostObject.transform.rotation
                )
            };

            // The shell that a creature lets out as it dies is made as the creature first wakes, and a copy made while
            // the creature was asleep made its own later, after the creatures in it were taken out of the copy: a
            // jellyfish that bursts into small ones let out five more of its own in the game of the copy, besides the
            // copies of the scene host's five (USER 10-31 "生成的小水母没有同步"). It is made now, and what in it is a
            // creature of its own goes with the rest below
            MakeShellsNow(Object.Client);
            var takenOut = new List<string>();
            DestroyManagedChildren(Object.Client, takenOut);
            if (takenOut.Count > 0) {
                SSMP.Logging.Logger.Info(
                    $"[Copies] The copy of '{hostObject.name}' ({id}, {type}) holds none of the creatures in it, which " +
                    $"are copied by themselves: {string.Join(", ", takenOut)}"
                );
            }

            _hasParent = false;
        } else {
            Object = new HostClientPair<GameObject> {
                Host = hostObject,
                Client = clientObject
            };

            _hasParent = true;
        }

        _madeWithCopy = Object.Client.GetComponentsInChildren<Transform>(true);

        Object.Client.transform.localScale = _lastScale = _hasParent
            ? Object.Host.transform.localScale
            : Object.Host.transform.lossyScale;

        // Store whether the host object was active, and unless it keeps running, set it not active until we know if we
        // are scene host
        _originalIsActive = Object.Host.activeSelf;

        _lastIsActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;

        // Add a position interpolation component to the enemy so we can smooth out position updates. A part of another
        // entity goes without: the parent's copy carries it (UpdatePosition)
        if (!_hasParent) {
            Object.Client.AddComponent<PredictiveInterpolation>();
        }

        // Register an update event to send position updates and check for certain value changes
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += OnLateUpdate;

        _animator = new HostClientPair<tk2dSpriteAnimator> {
            Host = Object.Host.GetComponent<tk2dSpriteAnimator>(),
            Client = Object.Client.GetComponent<tk2dSpriteAnimator>()
        };
        if (_animator.Host != null) {
            _animationClipNameIds = new BiLookup<string, byte>();

            var index = 0;
            foreach (var animationClip in _animator.Host.Library.clips) {
                if (_animationClipNameIds.ContainsFirst(animationClip.name)) {
                    continue;
                }

                _animationClipNameIds.Add(animationClip.name, (byte) index++);

                if (index > byte.MaxValue) {
                    break;
                }
            }

            EntitiesByAnimator[_animator.Host] = this;
            if (_animator.Client != null) {
                EntitiesByAnimator[_animator.Client] = this;
            }

            _spriteAnimatorPlayHook ??= new Hook(
                typeof(tk2dSpriteAnimator).GetMethod(
                    nameof(tk2dSpriteAnimator.Play),
                    [typeof(tk2dSpriteAnimationClip), typeof(float), typeof(float)]
                ),
                OnAnyAnimationPlayed
            );
        }

        // Always disallow the client object from being recycled, because it will simply be destroyed
        _objectPoolRecycleHook ??= new Hook(
            typeof(ObjectPool).GetMethod(
                nameof(ObjectPool.Recycle),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
                null,
                [typeof(GameObject)],
                null
            ),
            OnAnyObjectRecycled
        );

        // Register a hook for the ActivateGameObject action to update the active state of the host game object
        // before scene host is determined
        _activateGameObjectHook ??= new Hook(
            typeof(ActivateGameObject).GetMethod(
                nameof(ActivateGameObject.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnAnyActivateGameObject
        );

        _positionCheckHooks ??= [
            HookPositionCheck<CheckYPosition>(action => action.gameObject),
            HookPositionCheck<CheckYPositionV2>(action => action.gameObject),
            HookPositionCheck<CheckXPosition>(action => action.gameObject),
            new Hook(
                typeof(SetPositionToObject2D).GetMethod(
                    "DoSetPosition", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                )!,
                new Action<Action<SetPositionToObject2D>, SetPositionToObject2D>(OnAnyPutAtObject)
            )
        ];

        _fsms = new HostClientPair<List<PlayMakerFSM>> {
            Host = Object.Host.GetComponents<PlayMakerFSM>().ToList(),
            Client = Object.Client.GetComponents<PlayMakerFSM>().ToList()
        };

        EntitiesByCopy[Object.Client] = this;
        EntitiesByRoomObject[Object.Host] = this;

        // Bounds that hold the creature in the space of what it sits under in the room hold the copy, which sits under
        // nothing, through that same object (OnConstrainLateUpdate)
        // (The game's own LateUpdate is private, which the referenced library does not show.)
        if (!_hasParent && !_constrainHookTried && Object.Host.transform.parent != null &&
            Object.Client.GetComponents<ConstrainPosition>().Any(constrain => constrain.localSpace)) {
            _constrainHookTried = true;
            var lateUpdate = typeof(ConstrainPosition).GetMethod(
                "LateUpdate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                System.Type.EmptyTypes, null
            );
            if (lateUpdate != null) {
                _constrainHook = new Hook(lateUpdate, OnConstrainLateUpdate);
            } else {
                SSMP.Logging.Logger.Warn(
                    "Could not find how the game holds a creature within its bounds, so copies held in the space of " +
                    "what they sit under are held in the world instead"
                );
            }
        }

        // A wave of an arena takes the wish items off the corpses of the creatures in it as the room loads
        // (BattleWave.UpdateChildInfo), but only off the room's own objects. The copy, made from one of them and sitting
        // under no wave, kept them, so the game that follows the room dropped wish items that the game that runs it
        // never did.
        if (Object.Host.transform.parent is { } roomParent && roomParent.GetComponent<BattleWave>() != null) {
            foreach (var variant in Object.Client.GetComponentsInChildren<SpecialQuestItemVariant>(true)) {
                variant.SetInactive();
            }

            var deathEffects = Object.Client.GetComponent<EnemyDeathEffects>();
            if (deathEffects != null) {
                deathEffects.DisableSpecialQuestDrops();
            }
        }

        _broadcastHook ??= new Hook(
            typeof(HutongGames.PlayMaker.Fsm).GetMethod(
                nameof(HutongGames.PlayMaker.Fsm.BroadcastEventToGameObject),
                [typeof(GameObject), typeof(FsmEvent), typeof(FsmEventData), typeof(bool), typeof(bool)]
            ),
            OnBroadcastToObject
        );
        if (!_sendToFsmHookTried) {
            _sendToFsmHookTried = true;
            var sendToFsm = typeof(HutongGames.PlayMaker.Fsm).GetMethod(
                "SendEventToFsmOnGameObject", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                [typeof(GameObject), typeof(string), typeof(FsmEvent)], null
            );
            if (sendToFsm != null) {
                _sendToFsmHook = new Hook(sendToFsm, OnSendToFsmOnObject);
            } else {
                SSMP.Logging.Logger.Warn("Could not find how an FSM tells another FSM by name, so catches of the " +
                                         "local player's things by the parts of copies go unheard");
            }

            _triggerEnterHook = new Hook(
                typeof(HutongGames.PlayMaker.Fsm).GetMethod(
                    nameof(HutongGames.PlayMaker.Fsm.OnTriggerEnter2D), [typeof(Collider2D)]
                )!,
                OnFsmTriggerEnter2D
            );
            HookTalks();
        }

        _hookedActions = new Dictionary<FsmStateAction, HookedEntityAction>();
        _hookedTypes = [];
        _fsmSnapshots = [];
        foreach (var fsm in _fsms.Host) {
            ProcessHostFsm(fsm);
        }

        // Remove all components that (re-)activate FSMs
        foreach (var fsmActivator in Object.Client.GetComponents<FSMActivator>()) {
            fsmActivator.StopAllCoroutines();
            UnityEngine.Object.Destroy(fsmActivator);
        }

        foreach (var fsm in _fsms.Client) {
            ProcessClientFsm(fsm);
        }

        KeepSavesOfTheCopy();

        HandleComponents(types);

        GiveFurmItsCorpse(Object.Client, _fsms.Client);

        foreach (var component in _components.Values) {
            if (component == null) {
                continue;
            }

            // What the parts send goes through the entity, which holds it back with its replays (SendEntityData)
            component.SendThrough = SendEntityData;
            if (component is RotationComponent rotation) {
                rotation.TurnsOnTheCopy = CopyTurnsItself;
            }
            if (component is not HealthManagerComponent && !_updatableComponents.Contains(component)) {
                _updatableComponents.Add(component);
            }
        }

        if (!_keepsRunning) {
            RememberWhereTheHostFsmsAre();
            Object.Host.SetActive(false);
        }

        Object.Client.SetActive(false);
        _made = true;
    }

    /// <summary>
    /// Destroy the children of the given game object that are registered entities in the system themselves.
    /// Recursively go through the non-registered children as well.
    /// </summary>
    /// <param name="root">The root game object to start searching for children.</param>
    /// <param name="takenOut">The names of the children destroyed, for the log.</param>
    private static void DestroyManagedChildren(GameObject root, List<string> takenOut) {
        foreach (var child in root.GetChildren()) {
            if (EntityRegistry.TryGetEntry(child, out _)) {
                takenOut.Add(child.name);
                UnityEngine.Object.Destroy(child);
            } else {
                DestroyManagedChildren(child, takenOut);
            }
        }
    }

    /// <summary>
    /// Makes the shells that a copy lets out as it dies, as the game makes them when the creature first wakes, unless
    /// they are made already (see EntityManager.ExpandDeathEffects). Those that come from the pool of the room can't be
    /// made this early, and are made by the game as it lets them out.
    /// </summary>
    private static void MakeShellsNow(GameObject copy) {
        foreach (var deathEffects in copy.GetComponentsInChildren<EnemyDeathEffects>(true)) {
            try {
                deathEffects.PreInstantiate();
            } catch (Exception) {
                // A shell from the pool of the room, which holds nothing until it is let out
            }
        }
    }

    /// <summary>
    /// Processes the given FSM for the host entity by hooking supported FSM actions.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM to process.</param>
    private void ProcessHostFsm(PlayMakerFSM fsm) {
        // One made from a template is made only when its object is first switched on (in its Awake), and what this
        // hooks until then is a stand-in that never runs (see HookFsmMadeLater). Whether it has been made yet
        // can't be told from the FSM: the room loading it already marks the stand-in set up. An object switched off
        // after its Awake ran only leaves an entry here that never comes due, cleared with the entity (Destroy).
        if (fsm.FsmTemplate != null && !fsm.gameObject.activeInHierarchy) {
            WaitForTheFsmToBeMade(fsm);
        }

        EntityInitializer.CheckPreProcessFsm(fsm);

        // Nothing of what an FSM that each game runs by itself does is sent (see IsRunByEachGame), and it takes no
        // wound of the partner's, whose game played it already
        if (!IsRunByEachGame(fsm)) {
            HookActions(fsm);
            NoteTheWaysOf(fsm);
        }

        _fsmSnapshots.Add(TakeSnapshot(fsm));
    }

    /// <summary>
    /// Hooks the supported actions of an FSM of the room's own creature, so that what they do is sent to the other game.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM to hook the actions of.</param>
    private void HookActions(PlayMakerFSM fsm) {
        for (var i = 0; i < fsm.FsmStates.Length; i++) {
            var state = fsm.FsmStates[i];

            for (var j = 0; j < state.Actions.Length; j++) {
                var action = state.Actions[j];
                if (!action.Enabled) {
                    continue;
                }

                if (!EntityFsmActions.SupportedActionTypes.Contains(action.GetType())) {
                    continue;
                }

                if (action.Fsm == null) {
                    continue;
                }

                var hooked = new HookedEntityAction {
                    Action = action,
                    FsmIndex = _fsms.Host.IndexOf(fsm),
                    StateIndex = i,
                    ActionIndex = j
                };

                // One that only changes how the creature looks goes with the step it is in (AddToStep)
                if (EntityFsmActions.StepEffectTypes.Contains(action.GetType())) {
                    _stepEffectOf[action] = hooked;
                    _activateActionsHook ??= new Hook(
                        typeof(FsmState).GetMethod(
                            "ActivateActions", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                        )!,
                        new Func<Func<FsmState, int, bool>, FsmState, int, bool>(OnActivateActions)
                    );
                } else {
                    _hookedActions[action] = hooked;
                }

                if (action is SpawnObjectFromGlobalPool or FlingObjectsFromGlobalPool
                    or FlingObjectsFromGlobalPoolVel or SpawnRandomObjectsRadialV2 or FlingObjectsFromGlobalPoolTime
                    or FlingObjectsFromGlobalPoolVelTime or SpawnObjectFromGlobalPoolOverTime
                    or SpawnObjectFromGlobalPoolOverTimeV2 or SendEventByName or SendEventByNameV2
                    or SendEventByNameOnExit or SendEventToRegister or SendEventToRegisterV2) {
                    ThrowingActions.AddOrUpdate(action, this);
                }

                if (EntityFsmActions.HasSubjectVariables(action)) {
                    SubjectActions.AddOrUpdate(action, this);
                }

                if (_hookedTypes.Add(action.GetType())) {
                    FsmActionHooks.RegisterFsmStateActionType(action.GetType(), OnActionEntered);
                }
            }
        }
    }

    /// <summary>
    /// What an FSM of the room's own creature is in now, which what it does from here on is told against.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM.</param>
    private static FsmSnapshot TakeSnapshot(PlayMakerFSM fsm) {
        return new FsmSnapshot {
            CurrentState = fsm.ActiveStateName,
            Floats = fsm.FsmVariables.FloatVariables.Select(f => f.Value).ToArray(),
            Ints = fsm.FsmVariables.IntVariables.Select(i => i.Value).ToArray(),
            Bools = fsm.FsmVariables.BoolVariables.Select(b => b.Value).ToArray(),
            Strings = fsm.FsmVariables.StringVariables.Select(s => s.Value).ToArray(),
            Vector2s = fsm.FsmVariables.Vector2Variables.Select(v => v.Value).ToArray(),
            Vector3s = fsm.FsmVariables.Vector3Variables.Select(v => v.Value).ToArray()
        };
    }

    /// <summary>
    /// The FSMs of the room's own creatures that are made from a template and are not made yet, each with the entity it
    /// belongs to (see <see cref="HookFsmMadeLater"/>).
    /// </summary>
    private static readonly Dictionary<PlayMakerFSM, Entity> FsmsMadeLater = new();

    /// <summary>
    /// The hook that hears an FSM being made, put in place with the first FSM that is waited for.
    /// </summary>
    private static Hook? _fsmInitHook;

    /// <summary>
    /// Whether <see cref="_fsmInitHook"/> was looked for, so that a game without the method says so only once.
    /// </summary>
    private static bool _fsmInitHookTried;

    /// <summary>
    /// Waits for an FSM of the room's own creature to be made from its template, which happens the first time its
    /// object is switched on (PlayMakerFSM.Init).
    /// </summary>
    /// <param name="fsm">The Playmaker FSM.</param>
    private void WaitForTheFsmToBeMade(PlayMakerFSM fsm) {
        FsmsMadeLater[fsm] = this;

        if (_fsmInitHookTried) {
            return;
        }

        _fsmInitHookTried = true;

        var init = typeof(PlayMakerFSM).GetMethod(
            "Init",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            System.Type.EmptyTypes,
            null
        );
        if (init == null) {
            SSMP.Logging.Logger.Warn(
                "Could not find how an FSM is made from its template, so what a creature that is switched on late " +
                "does stays in the game of the scene host"
            );
            return;
        }

        _fsmInitHook = new Hook(init, OnFsmInit);
    }

    /// <summary>
    /// Callback for an FSM having been made, which hooks it if it is one that was waited for.
    /// </summary>
    private static void OnFsmInit(Action<PlayMakerFSM> orig, PlayMakerFSM self) {
        orig(self);

        if (FsmsMadeLater.Count == 0 || !FsmsMadeLater.Remove(self, out var entity)) {
            return;
        }

        entity.HookFsmMadeLater(self);
    }

    /// <summary>
    /// Hooks an FSM of the room's own creature that the game has just made from its template.
    ///
    /// The game makes such an FSM afresh the first time its object is switched on, with actions of its own, so for a
    /// creature that is switched off when its room loads it was the actions of a stand-in that got hooked, and those
    /// never run: nothing the creature's own FSM did reached the other game. What it summoned was made in the game of
    /// the scene host alone, and the creatures that march into one room only once it has loaded call others in this way.
    /// Hooked at first only for an FSM that summons, the rest still sent nothing: the larvae that a boss's waves call
    /// out of their eggs, whose fight the room switches on only after it has loaded, broke out of them in the scene
    /// host's game alone, and in the other game flew about as eggs for the first waves, while the larvae the boss lays
    /// later, which come with no egg, looked right (USER 11-07 "前几波幼虫在我这里看是个石头").
    /// </summary>
    /// <param name="fsm">The Playmaker FSM, just made.</param>
    private void HookFsmMadeLater(PlayMakerFSM fsm) {
        var fsmIndex = _fsms.Host.IndexOf(fsm);
        if (fsmIndex < 0 || fsmIndex >= _fsmSnapshots.Count || IsRunByEachGame(fsm)) {
            return;
        }

        HookActions(fsm);
        _fsmSnapshots[fsmIndex] = TakeSnapshot(fsm);

        SSMP.Logging.Logger.Info(
            $"'{Object.Host.name}' ({Id}, {Type}) made its '{fsm.FsmName}' only on being switched on, so what it " +
            "does is now kept in step"
        );
    }

    /// <summary>
    /// Processes the given FSM for the client entity by disabling it, unless it is one that each game runs by itself
    /// (see <see cref="IsRunByEachGame"/>), which the copy runs.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM to process.</param>
    private void ProcessClientFsm(PlayMakerFSM fsm) {
        if (IsRunByEachGame(fsm)) {
            ReadyToRunOnTheCopy(fsm);
            return;
        }

        EntityInitializer.InitializeFsm(fsm);
        fsm.enabled = false;
    }

    /// <summary>
    /// Whether an FSM is one that each game runs by itself, as the registry entry of the entity says (see
    /// <see cref="EntityRegistryEntry.EachGameFsms"/> and <see cref="EntityRegistryEntry.HitterGameFsms"/>).
    /// </summary>
    private bool IsRunByEachGame(PlayMakerFSM fsm) {
        return EntityRegistry.IsRunByEachGame(Type, fsm.FsmName);
    }

    /// <summary>
    /// Readies an FSM that the copy runs by itself to find out about the copy what the room's own creature finds out
    /// about itself. The copy stands on its own at the top of the scene and is carried to wherever the scene host says
    /// the creature is. Asked for its parent, it found none, so a flea read how tired its game had made the player -
    /// which makes each knock harder - from nothing at all. Asked how it moved, its own body said it stood still, so a
    /// flea knocked the player to either side at random rather than the way it flew. Its parent and grandparent are
    /// now those of the room's own creature, and it moves as it is seen to move.
    /// </summary>
    /// <param name="fsm">The FSM of the copy.</param>
    private void ReadyToRunOnTheCopy(PlayMakerFSM fsm) {
        EntityInitializer.CheckPreProcessFsm(fsm);

        var parent = Object.Host.transform.parent;
        var grandparent = parent == null ? null : parent.parent;
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                switch (action) {
                    case GetParent { gameObject.OwnerOption: OwnerDefaultOption.UseOwner } getParent:
                        getParent.Enabled = false;
                        getParent.storeResult.Value = parent == null ? null : parent.gameObject;
                        break;
                    case GetGrandparent { gameObject.OwnerOption: OwnerDefaultOption.UseOwner } getGrandparent:
                        getGrandparent.Enabled = false;
                        getGrandparent.storeResult.Value = grandparent == null ? null : grandparent.gameObject;
                        break;
                    case GetVelocity2d { gameObject.OwnerOption: OwnerDefaultOption.UseOwner } getVelocity:
                        if (_motionReadsOfTheCopy == null) {
                            _motionReadsOfTheCopy = [];
                            FsmActionHooks.RegisterFsmStateActionType(typeof(GetVelocity2d), OnMotionRead);
                        }

                        _motionReadsOfTheCopy.Add(getVelocity);
                        break;
                    // Whether the copy is there at all is the scene host's to say. A creature that the save of this
                    // game calls dead switches itself off as it starts, while the save of the scene host's player may
                    // call it alive: the copy was gone for this player while the other went on fighting it
                    case ActivateGameObject { gameObject.OwnerOption: OwnerDefaultOption.UseOwner } switchOff
                        when !switchOff.activate.UsesVariable && !switchOff.activate.Value:
                        switchOff.Enabled = false;
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Callback for an action having read how its object moves, which tells one of the FSMs that the copy runs by
    /// itself how the copy is seen to move (see <see cref="ReadyToRunOnTheCopy"/>).
    /// </summary>
    /// <param name="action">The action.</param>
    private void OnMotionRead(FsmStateAction action) {
        if (action is not GetVelocity2d read || _motionReadsOfTheCopy?.Contains(read) != true ||
            !Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
            return;
        }

        Vector2 velocity = interpolation.Velocity;
        if (read.space == Space.Self) {
            velocity = Object.Client.transform.InverseTransformDirection(velocity);
        }

        read.vector.Value = velocity;
        read.x.Value = velocity.x;
        read.y.Value = velocity.y;
    }

    /// <summary>
    /// Check the host and client objects for components that are supported for networking.
    /// </summary>
    private void HandleComponents(EntityComponentType[] types) {
        var hostHealthManager = Object.Host.GetComponent<HealthManager>();
        var clientHealthManager = Object.Client.GetComponent<HealthManager>();
        if (hostHealthManager != null && clientHealthManager != null) {
            var healthManager = new HostClientPair<HealthManager> {
                Host = hostHealthManager,
                Client = clientHealthManager
            };

            var hmComponent = new HealthManagerComponent(
                _netClient,
                Id,
                Object,
                healthManager,
                Type
            ) {
                CarriedByParent = _hasParent
            };
            _components[EntityComponentType.Death] = hmComponent;
            _components[EntityComponentType.Health] = hmComponent;
            _components[EntityComponentType.Invincibility] = hmComponent;
            hmComponent.CopyDeathChanged += RecordCopyDeath;

            // Where it died is where the copy is from then on, rather than where a knockback of the local player's
            // carried it, or where it would have landed over there
            hmComponent.CopyPutWhereItDied += () => EndKnockbackWait("it died somewhere else in the scene host's game");

            // Check if the object from the health manager is in any of the colosseum trial scenes and remove the
            // geo drops from them if so
            var goScene = hostHealthManager.gameObject.scene.name;
            if (goScene is "Room_Colosseum_Bronze" or "Room_Colosseum_Silver" or "Room_Colosseum_Gold") {
                clientHealthManager.SetGeoSmall(0);
                clientHealthManager.SetGeoMedium(0);
                clientHealthManager.SetGeoLarge(0);
            }
        }

        var climber = Object.Client.GetComponent<Climber>();
        if (climber != null) {
            _components[EntityComponentType.Climber] = new ClimberComponent(
                _netClient,
                Id,
                Object,
                climber
            );
            _components[EntityComponentType.Rotation] = new RotationComponent(
                _netClient,
                Id,
                Object
            );
        }

        // Whether the creature can be touched goes with whether its collider is on and with the layer it is on, and so
        // for one that has no collider yet as the room loads: a creature drawn by tk2d gets the collider of the picture
        // it shows, the first time it shows a picture that has one (see ColliderComponent, LayerComponent)
        _components[EntityComponentType.Collider] = new ColliderComponent(_netClient, Id, Object);
        _components[EntityComponentType.Layer] = new LayerComponent(_netClient, Id, Object);

        // How blows knock it back, which the copy goes by for the local player's own blows (see RecoilComponent)
        var hostRecoil = Object.Host.GetComponent<Recoil>();
        var clientRecoil = Object.Client.GetComponent<Recoil>();
        if (hostRecoil != null && clientRecoil != null) {
            _components[EntityComponentType.Recoil] = new RecoilComponent(
                _netClient,
                Id,
                Object,
                new HostClientPair<Recoil> {
                    Host = hostRecoil,
                    Client = clientRecoil
                }
            );
        }

        var hostBody = Object.Host.GetComponent<Rigidbody2D>();
        if (hostBody != null) {
            _components[EntityComponentType.BodyType] = new BodyTypeComponent(
                _netClient,
                Id,
                Object,
                hostBody
            );
        }

        var hostDamageHeroes = Object.Host.GetComponentsInChildren<DamageHero>(true);
        var clientDamageHeroes = Object.Client.GetComponentsInChildren<DamageHero>(true);
        if (hostDamageHeroes.Length > 0 && clientDamageHeroes.Length > 0) {
            _components[EntityComponentType.DamageHero] = new DamageHeroComponent(
                _netClient,
                Id,
                Object,
                hostDamageHeroes,
                clientDamageHeroes
            );
        }

        var hostMeshRenderer = Object.Host.GetComponent<MeshRenderer>();
        var clientMeshRenderer = Object.Client.GetComponent<MeshRenderer>();
        if (hostMeshRenderer != null && clientMeshRenderer != null) {
            var meshRenderer = new HostClientPair<MeshRenderer> {
                Host = hostMeshRenderer,
                Client = clientMeshRenderer
            };

            _components[EntityComponentType.MeshRenderer] = new MeshRendererComponent(
                _netClient,
                Id,
                Object,
                meshRenderer
            );
        }

        EntityInitializer.RemoveClientTypes(Object.Client);

        // Instantiate all types defined in the entity registry, which are passed to the constructor
        foreach (var type in types) {
            var component = ComponentFactory.InstantiateByType(type, _netClient, Id, Object);
            if (component != null) {
                _components[type] = component;
            }
        }

        // The parts that the creature's own FSMs dress it in, which a player walking in later and a game taking the
        // creature over would otherwise not know about. An FSM that each game runs by itself dresses each game's
        // creature by itself.
        var partPaths = PartsComponent.FindParts(Object.Host, _fsms.Host.Where(fsm => !IsRunByEachGame(fsm)));
        if (partPaths.Count > 0) {
            _components[EntityComponentType.Parts] = new PartsComponent(_netClient, Id, Object, partPaths);
            SSMP.Logging.Logger.Info(
                $"'{Object.Host.name}' ({Id}, {Type}) has parts that its FSMs switch: {string.Join(", ", partPaths)}"
            );
        }

        // The sprites that the FSMs on the creature colour, where the copy may not have followed them
        var spritePaths = TintComponent.FindSprites(Object.Host, _fsms.Host.Where(fsm => !IsRunByEachGame(fsm)));
        if (spritePaths.Count > 0) {
            _components[EntityComponentType.Tint] = new TintComponent(_netClient, Id, Object, spritePaths);
        }

        // What the third act does to the creature, which the game rolls (see BlackThreadComponent)
        var hostBlackThread = Object.Host.GetComponent<BlackThreadState>();
        var clientBlackThread = Object.Client.GetComponent<BlackThreadState>();
        if (hostBlackThread != null && clientBlackThread != null) {
            _components[EntityComponentType.BlackThread] = new BlackThreadComponent(
                _netClient,
                Id,
                Object,
                new HostClientPair<BlackThreadState> {
                    Host = hostBlackThread,
                    Client = clientBlackThread
                }
            );
        }
    }

    /// <summary>
    /// The replays of the creature that the scene host holds back until the end of the frame, in the order they came,
    /// from one that switches on the drawing of the creature (see <see cref="DrawsItselfOn"/>); null while none are.
    /// They go out after where the creature is by then (see <see cref="SendHeldOncePlaced"/>). Sent at once, the copy
    /// was drawn where the creature had been: where the creature's FSM put it, before or after it showed it, only went
    /// out with the next look at the entity, often in the packet after. A wave of creatures that rested out of sight
    /// until called showed up at its resting place, and only then came flying in from where its wave starts it (USER
    /// 10-21: 出怪的时候我这边怪会先闪一下，然后再出来).
    /// So are they from one that puts the creature itself somewhere at once (see <see cref="PutsItselfSomewhere"/>),
    /// like a creature that teleports: the copy was put at the new place by the replay, and the place that came with
    /// it, taken before the FSM moved the creature, pulled it straight back to where it had been - for one that rested
    /// in the background until its wave called it, out of sight there - until the next place came.
    /// </summary>
    private List<EntityNetworkData>? _heldUntilPlaced;

    /// <summary>
    /// The frame in which <see cref="_heldUntilPlaced"/> began.
    /// </summary>
    private int _heldSince;

    /// <summary>
    /// Callback method for entering a hooked FSM action.
    /// </summary>
    /// <param name="self">The FSM action instance that was entered.</param>
    private void OnActionEntered(FsmStateAction self) {
        if (_isControlled) {
            // Left running while it is still being settled who runs the room, the creature sends nothing yet. What it
            // spawns meanwhile is still looked at where the data of the spawning action is made
            // (EntityManager.OnGameObjectSpawned), so the data is made and goes nowhere. A creature is made an entity
            // as it is spawned or never, and the server hears of it once this game turns out to run the room. Missed,
            // it stayed in this game alone: a nest makes its first creatures in the first frames of its room, and the
            // other player watched the player of this game swing at nothing.
            if (_keepsRunning && _hookedActions.ContainsKey(self)) {
                EntityFsmActions.GetNetworkDataFromAction(new EntityNetworkData(), self);
            }

            return;
        }

        // What only changes how the creature looks goes with the step it is in
        if (_stepEffectOf.TryGetValue(self, out var effect)) {
            AddToStep(effect);
            return;
        }

        if (!_hookedActions.TryGetValue(self, out var hookedEntityAction)) {
            return;
        }

        // Whatever the FSM does may change how the entity moves, which the other game is then told
        if (_components.TryGetValue(EntityComponentType.OwnMotion, out var component) &&
            component is OwnMotionComponent ownMotion) {
            ownMotion.MarkChanged();
        }

        // The state goes out with the actions that entering it runs, in the same update. Left to the next look at the
        // FSMs it could go in the update after them, and the other game, which takes the states of an update before
        // its actions, could not tell the action of a state it is yet to hear of from one of a state that was over
        // before the update was even sent.
        SendStateChange(hookedEntityAction.FsmIndex);

        var networkData = new EntityNetworkData {
            Type = EntityComponentType.Fsm
        };

        if (_fsms.Host.Count > 1) {
            networkData.Packet.Write((byte) hookedEntityAction.FsmIndex);
        }

        networkData.Packet.Write((byte) hookedEntityAction.StateIndex);
        networkData.Packet.Write((byte) hookedEntityAction.ActionIndex);

        // Which of its parts the action worked on, when a variable holds it (read back before the action's own data)
        EntityFsmActions.WriteSubject(networkData, self);

        // Only if the GetNetworkDataFromAction method returns true do we add the entity data
        // for sending
        var sent = EntityFsmActions.GetNetworkDataFromAction(networkData, self);
        if (sent) {
            if (_heldUntilPlaced == null && DrawsItselfOn(self)) {
                _heldUntilPlaced = [];
                _heldSince = Time.frameCount;
            } else if (_heldUntilPlaced == null && PutsItselfSomewhere(self)) {
                _heldUntilPlaced = [];
                _heldSince = Time.frameCount;
                SSMP.Logging.Logger.Info(
                    $"'{Object.Host.name}' ({Id}, {Type}) puts itself somewhere through '{self.State?.Name}' of " +
                    $"'{self.Fsm?.Name}', so what it does goes out after where it is at the end of the frame"
                );
            }

            SendEntityData(networkData);
            NoteReplayed(hookedEntityAction);
        }

        if (IsDazeRingSpawn(self)) {
            NoteDazeRingSpawn(sent ? "went to the other game" : "did not go to the other game");
        }
    }

    /// <summary>
    /// Adds an action of the room's own creature that only changes how it looks, just done, to the step that its FSM
    /// takes into its state, with the parts it works on as they are now and what it says (see <see cref="FlushStep"/>):
    /// the copy in the other games does it itself as it goes into the state with the step (see <see cref="TakeStep"/>).
    /// </summary>
    /// <param name="effect">The action.</param>
    private void AddToStep(HookedEntityAction effect) {
        StepPart.Packet.Clear();
        EntityFsmActions.WriteSubject(StepPart, effect.Action);
        if (!EntityFsmActions.GetNetworkDataFromAction(StepPart, effect.Action)) {
            return;
        }

        if (_stepState != effect.Action.State) {
            FlushStep();

            // The state goes out as the step into it begins, as it does with an action sent by itself: another FSM can
            // take this one on into its next state before the step goes (review of 33779f7)
            SendStateChange(effect.FsmIndex);
            _stepState = effect.Action.State;
            Stepping.Add(this);
        }

        _stepSaid.Add((effect, StepPart.Packet.ToArray()));
        NoteReplayed(effect);
    }

    /// <summary>
    /// Hook for a state going into its actions from one of them on, as an FSM goes into it, or on through the rest of a
    /// state that goes into them one after another; it stops after one that sent the FSM on (FsmState.ActivateActions,
    /// read in its IL). The step that a room's own creature was putting together for the state goes out as it is
    /// through (see <see cref="FlushStep"/>).
    /// </summary>
    private static bool OnActivateActions(Func<FsmState, int, bool> orig, FsmState self, int startIndex) {
        try {
            return orig(self, startIndex);
        } finally {
            for (var i = Stepping.Count - 1; i >= 0; i--) {
                if (i < Stepping.Count && Stepping[i]._stepState == self) {
                    Stepping[i].FlushStep();
                }
            }
        }
    }

    /// <summary>
    /// Sends the step that is being put together (see <see cref="AddToStep"/>): the state it is of, ahead of it as
    /// ahead of any action sent by itself, and its effects, each with what it said. Sent also before anything else of
    /// the creature goes out in the middle of it, which then goes after what was done before it.
    /// </summary>
    private void FlushStep() {
        if (_stepState == null) {
            return;
        }

        _stepState = null;
        Stepping.Remove(this);

        if (_components.TryGetValue(EntityComponentType.OwnMotion, out var component) &&
            component is OwnMotionComponent ownMotion) {
            ownMotion.MarkChanged();
        }

        var first = _stepSaid[0].Effect;
        SendStateChange(first.FsmIndex);

        var step = new EntityNetworkData { Type = EntityComponentType.Fsm };
        if (_fsms.Host.Count > 1) {
            step.Packet.Write((byte) first.FsmIndex);
        }

        step.Packet.Write((byte) first.StateIndex);
        step.Packet.Write(EntityFsmActions.StepMarker);
        step.Packet.Write((byte) _stepSaid.Count);
        foreach (var (effect, said) in _stepSaid) {
            step.Packet.Write((byte) effect.ActionIndex);
            step.Packet.Write((ushort) said.Length);
            step.Packet.Write(said);

            // What draws the creature itself goes out after where it is at the end of the frame (_heldUntilPlaced)
            if (_heldUntilPlaced == null && DrawsItselfOn(effect.Action)) {
                _heldUntilPlaced = [];
                _heldSince = Time.frameCount;
            }
        }

        _stepSaid.Clear();
        SendEntityData(step);
    }

    /// <summary>
    /// The states of a creature's stun control from the blow that stuns it to the end of the stun. The first two go on
    /// at once, and the other game, which hears only the latest state of an FSM in each update, hears of the stun as
    /// "Stunned".
    /// </summary>
    private static readonly HashSet<string> StunnedStates = ["Stun", "Dazed Effect", "Stunned", "Quick End"];

    /// <summary>
    /// Says in the log that the creature was stunned - its stun control went into the stun from outside it - in this
    /// game, which runs it, or in the scene host's, which the copy here follows: of a boss that the players saw never
    /// stunned in a whole fight it could not be told whether it was stunned in the scene host's game only, or nowhere
    /// (USER 10-19). In this game, with how much of a beating it had taken, where that is read in "Stun", before that
    /// state clears it.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="fromState">The state it was in.</param>
    /// <param name="toState">The state it went to.</param>
    /// <param name="here">Whether this game runs the creature.</param>
    private void SayStunned(PlayMakerFSM fsm, string fromState, string toState, bool here) {
        if (fsm.FsmName != "Stun Control" || !StunnedStates.Contains(toState) || StunnedStates.Contains(fromState)) {
            return;
        }

        SayWhereTheDazeRingIsSoon(here ? fsm : CopyOf(fsm), here);

        if (!here) {
            SSMP.Logging.Logger.Info(
                $"[Stun] '{Object.Host.name}' ({Id}) is stunned in the scene host's game, which its copy here follows"
            );
            return;
        }

        if (toState != "Stun") {
            SSMP.Logging.Logger.Info(
                $"[Stun] '{Object.Host.name}' ({Id}) is stunned in this game, which runs it, seen first in " +
                $"'{toState}', after the stun had cleared how much of a beating it had taken"
            );
            return;
        }

        var hits = fsm.FsmVariables.FindFsmFloat("Hits Total");
        var combo = fsm.FsmVariables.FindFsmFloat("Combo Counter");
        SSMP.Logging.Logger.Info(
            $"[Stun] '{Object.Host.name}' ({Id}) is stunned in this game, which runs it, after " +
            $"{(hits == null ? "?" : hits.Value.ToString("0.#"))} of the beating that stuns it, " +
            $"{(combo == null ? "?" : combo.Value.ToString("0.#"))} of it in a row"
        );
    }

    /// <summary>
    /// How long into a stun <see cref="SayWhereTheDazeRingIsSoon"/> looks at the ring over the creature's head.
    /// </summary>
    private const float DazeRingLookTime = 0.5f;

    /// <summary>
    /// What became of the last spawn of the ring that a stun puts over the creature's head, in this game, and when (see
    /// <see cref="NoteDazeRingSpawn"/>).
    /// </summary>
    private string _dazeRingSpawnNote = "";

    /// <inheritdoc cref="_dazeRingSpawnNote"/>
    private float _dazeRingSpawnAt = float.NegativeInfinity;

    /// <summary>
    /// Whether an action spawns the ring that a stun puts over a creature's head: the stun control's spawn that keeps
    /// what it spawns in "DazedEffect".
    /// </summary>
    /// <param name="action">The action.</param>
    private static bool IsDazeRingSpawn(FsmStateAction action) {
        return action is SpawnObjectFromGlobalPool { storeObject.Name: "DazedEffect" };
    }

    /// <summary>
    /// Notes what became of a spawn of the ring that a stun puts over the creature's head, for the line of
    /// <see cref="SayWhereTheDazeRingIsSoon"/>: in the game that runs the creature whether it went to the other game,
    /// in the other one whether it came and what it made. The copy of a boss had no ring 0.5 s into each of its stuns,
    /// and nothing said whether the spawn of it ever came (USER 2026-10-21: "晕倒光圈没有在日志里有什么线索吗").
    /// </summary>
    /// <param name="note">What became of it.</param>
    private void NoteDazeRingSpawn(string note) {
        _dazeRingSpawnNote = note;
        _dazeRingSpawnAt = Time.unscaledTime;
    }

    /// <summary>
    /// Notes what the spawn of the ring that the scene host sent made here, and whether it was kept in the variable
    /// that the stun control reads it from.
    /// </summary>
    /// <param name="spawn">The copy's own spawn action, which the scene host's was played on.</param>
    private void NoteDazeRingSpawnMade(SpawnObjectFromGlobalPool spawn) {
        var made = spawn.storeObject?.Value;
        if (made == null) {
            NoteDazeRingSpawn("came from the scene host and made nothing here");
            return;
        }

        var read = spawn.Fsm?.Variables?.FindFsmGameObject("DazedEffect");
        NoteDazeRingSpawn(
            $"came from the scene host and made '{made.name}' here, kept where the stun control reads it: " +
            $"{ReferenceEquals(read, spawn.storeObject)}"
        );
    }

    /// <summary>
    /// Says for the log what became of the last spawn of the ring in this game (see <see cref="NoteDazeRingSpawn"/>).
    /// </summary>
    private string DescribeDazeRingSpawn() {
        return float.IsNegativeInfinity(_dazeRingSpawnAt)
            ? "no spawn of the ring was seen in this game yet"
            : $"the last spawn of the ring {_dazeRingSpawnNote}, {Time.unscaledTime - _dazeRingSpawnAt:0.00} s before";
    }

    /// <summary>
    /// Says in the log, a moment into a stun, how the ring that the stun puts over the creature's head stands in this
    /// game: whether there is one, whether it is on and drawn, what it hangs on and where, and how far its own FSM has
    /// got, which shows it only once it has settled - at a depth near nought, or under something that does not fall.
    /// A player saw no ring over a boss that the other game ran, stunned nine times, and nothing in either log could
    /// tell where it went missing (USER 2026-10-20: "我看不到…眩晕的那个头上的特效").
    /// </summary>
    /// <param name="stunControl">The stun control of the creature that this game shows, or null.</param>
    /// <param name="here">Whether this game runs the creature.</param>
    private void SayWhereTheDazeRingIsSoon(PlayMakerFSM? stunControl, bool here) {
        if (stunControl == null || stunControl.FsmVariables.FindFsmGameObject("DazedEffect") is not { } ringVariable) {
            return;
        }

        var creature = Object.Host.name;
        var where = here ? "in this game, which runs it" : "on its copy here";
        MonoBehaviourUtil.Instance.StartCoroutine(LookLater());

        System.Collections.IEnumerator LookLater() {
            yield return new WaitForSeconds(DazeRingLookTime);

            // Gone with its room
            if (stunControl == null) {
                yield break;
            }

            var stunState = here ? stunControl.ActiveStateName : EntityFsmActions.HostStateOf(stunControl.Fsm);
            var ring = ringVariable.Value;
            if (ring == null) {
                SSMP.Logging.Logger.Info(
                    $"[Stun] '{creature}' ({Id}) has no ring over its head {where} {DazeRingLookTime} s into the " +
                    $"stun, with its stun control in '{stunState}'; {DescribeDazeRingSpawn()}"
                );
                yield break;
            }

            var ringFsm = ring.GetComponent<PlayMakerFSM>();
            var parent = ring.transform.parent;
            var offset = ring.transform.position - stunControl.transform.position;
            var renderer = ring.GetComponent<Renderer>();
            var sparkling = ring.GetComponentsInChildren<ParticleSystem>().Count(particles => particles.isPlaying);
            var ringFsmName = ringFsm == null ? "-" : ringFsm.FsmName;
            var ringState = ringFsm == null ? "-" : ringFsm.ActiveStateName;
            var readParent = ringFsm == null ? null : ringFsm.FsmVariables.FindFsmGameObject("Parent")?.Value;
            var readGravity = ringFsm == null ? null : ringFsm.FsmVariables.FindFsmFloat("Parent Gravity");
            SSMP.Logging.Logger.Info(
                $"[Stun] '{creature}' ({Id})'s ring over its head {where}, {DazeRingLookTime} s into the stun with " +
                $"its stun control in '{stunState}': '{ring.name}', on: {ring.activeInHierarchy}, drawn: " +
                $"{(renderer == null ? "-" : renderer.enabled.ToString())}, {sparkling} part(s) sparkling, under " +
                $"'{(parent == null ? "nothing" : parent.name)}', {offset.x:0.00}, {offset.y:0.00} from the creature " +
                $"at depth {ring.transform.position.z:0.0000}; its own FSM '{ringFsmName}' in '{ringState}', " +
                $"having read what it hangs on as '{(readParent == null ? "nothing" : readParent.name)}', whose " +
                $"gravity it took as {(readGravity == null ? "-" : readGravity.Value.ToString("0.##"))}; " +
                DescribeDazeRingSpawn()
            );
        }
    }

    /// <summary>
    /// The FSM of the copy that stands for an FSM of the room's own creature, or null.
    /// </summary>
    /// <param name="fsm">The FSM of the room's own creature.</param>
    private PlayMakerFSM? CopyOf(PlayMakerFSM fsm) {
        var index = _fsms.Host.IndexOf(fsm);
        return _fsms.Client != null && index >= 0 && index < _fsms.Client.Count ? _fsms.Client[index] : null;
    }

    /// <summary>
    /// Sends the state that an FSM of the host is in, if it is not the one sent last, and what the FSM holds by now
    /// that changed.
    /// </summary>
    /// <param name="fsmIndex">The index of the FSM.</param>
    private void SendStateChange(int fsmIndex) {
        SendHeldFromAnEarlierFrame();

        var fsm = _fsms.Host[fsmIndex];
        var snapshot = _fsmSnapshots[fsmIndex];
        // An action that works as its state is left (FsmActionHooks) runs while the FSM is in no state at all
        if (fsm.Fsm.ActiveState == null) {
            return;
        }

        EntityHostFsmData? data = null;
        if (fsm.ActiveStateName != snapshot.CurrentState) {
            // The boss fell into the part of its FSM that each game runs by itself, in this game that runs it
            if (EntityRegistry.TryGetEachGameFrom(Type, fsm.FsmName, out var eachGameFrom) &&
                eachGameFrom == fsm.ActiveStateName) {
                EachGamePartBegan?.Invoke();
            }

            data = ObjectPool<EntityHostFsmData>.Get();
            SayStunned(fsm, snapshot.CurrentState, fsm.ActiveStateName, true);
            snapshot.CurrentState = fsm.ActiveStateName;
            data.Types.Add(EntityHostFsmData.Type.State);
            data.CurrentState = (byte) Array.IndexOf(fsm.FsmStates, fsm.Fsm.ActiveState);
            data.StateStep = StepOf(fsm);

            // A move that the copy in the other game plays by itself starts there from where the creature is as it
            // goes into it (RunMoveHere), and from what the FSM holds (below). Sent with the next look at the entity,
            // in the update after, the place went behind the state: a boss that the lava had moved to the floor it
            // would come up through showed it, in the other game, by the floor where it had gone in (USER 2026-10-20:
            // "怪物从岩浆里面出来的先行特效和真实出来的位置不一致").
            if (IsInAMoveTheCopyPlays(fsm)) {
                SendPositionWithTheMove();
            }
        }

        // This is called as each action whose replay goes to the other game is entered, and what the FSM holds goes
        // ahead of the replay, which the other game takes after it (see AddVariableChanges): all that changed up to
        // here, which the states before and the actions before it in this one worked out. Sent after it, a number
        // that an action before it set came in after the replay, and the copy's action, which reads its numbers again
        // every frame, was given back the older one that had come with the state (EntityFsmActions.PutBackNewer).
        // What the rest of going into the state sets goes with the next look at the FSMs, and so does what going
        // again into the state it was in sets, which sends no state.
        data = AddVariableChanges(fsm, snapshot, true, data);
        snapshot.VariablesOwed = true;
        if (data == null) {
            return;
        }

        _netClient.UpdateManager.AddEntityHostFsmData(Id, (byte) fsmIndex, data);
        ObjectPool<EntityHostFsmData>.Return(data);
    }

    /// <summary>
    /// Whether the state an FSM of the host is in now belongs to a move that the copy in the other game plays by
    /// itself (see <see cref="EntityRegistryEntry.RunsHere"/>).
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    private bool IsInAMoveTheCopyPlays(PlayMakerFSM fsm) {
        if (!EntityRegistry.TryGetRunsHere(Type, fsm.FsmName, out var moves)) {
            return false;
        }

        var stateName = fsm.ActiveStateName;
        foreach (var move in moves.Values) {
            if (move.Contains(stateName)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Sends where the creature is and the way it faces, as a state of its FSM goes that a move the copy plays by
    /// itself is in (see <see cref="SendStateChange"/>), or before what showed the creature again (see
    /// <see cref="SendHeldOncePlaced"/>), the same as the next look at the entity would (see <see cref="OnUpdate"/>),
    /// which then finds nothing new to send. Not for a part of another entity, while the
    /// entity moves by itself or while what the other player did to it is being answered: then the next look sends it
    /// with all else that it takes.
    /// </summary>
    private void SendPositionWithTheMove() {
        if (_hasParent || _stamps.Count > 0 || HostMovesByItself() || Object.Host == null) {
            return;
        }

        var transform = Object.Host.transform;
        var newPosition = transform.position;
        if (newPosition == _lastPosition) {
            return;
        }

        _positionChangedAt = Time.unscaledTime;
        _positionSentAgain = 0;
        _lastPosition = newPosition;
        _netClient.UpdateManager.UpdateEntityPosition(
            Id,
            new Math_Vector3(newPosition.x, newPosition.y, newPosition.z)
        );

        var newScale = transform.lossyScale;
        _netClient.UpdateManager.UpdateEntityScale(
            Id,
            new EntityUpdate.ScaleData {
                origin = true,
                x = true,
                y = true,
                xFlipped = true,
                yFlipped = true,
                xScale = newScale.x,
                yScale = newScale.y
            }
        );
    }

    /// <summary>
    /// Puts the room's own copy of this entity back to sleep if something has switched it on while the other game is
    /// the one running it.
    ///
    /// That copy never moves - nothing runs it - so it stands exactly where the room left it, which is where the
    /// creature was when the room loaded. Switched on for even one frame, what a player sees is the creature
    /// appearing at the place it started from and vanishing again. Two players have reported that on a long list of
    /// creatures with nothing in common, which is what it looks like: it has nothing to do with the creature.
    ///
    /// Called both in the ordinary update and in the late one. The ordinary one is not enough on its own: whatever
    /// switches it on can run after that and still have the whole rest of the frame to be drawn in. Nothing runs
    /// after the late one.
    /// </summary>
    private void HideTheRoomsOwnCopy() {
        if (_keepsRunning || Object.Host == null || !Object.Host.activeSelf) {
            return;
        }

        if (!_isSceneHostDetermined) {
            _originalIsActive = true;
        }

        // Said out loud, throttled, because nothing else can tell afterwards whether a creature that appeared where
        // it started was this or something else entirely
        if (Time.unscaledTime >= _nextHostActiveLogTime) {
            _nextHostActiveLogTime = Time.unscaledTime + HostActiveLogInterval;

            SSMP.Logging.Logger.Info(
                $"The room's own '{Object.Host.name}' switched itself back on while the other game is running " +
                $"it{(_isSceneHostDetermined ? "" : ", before it was settled who runs the room")}, putting it back " +
                "to sleep"
            );
        }

        RememberWhereTheHostFsmsAre();
        AskTheRoomsOwnCopyToSayWhoWakesIt();
        Object.Host.SetActive(false);
    }

    /// <summary>
    /// Puts a listener on the room's own copy that says, once, what switched it back on.
    ///
    /// The action PlayMaker uses to switch an object on is already turned away while the other game runs a creature,
    /// so whatever is doing this reaches the object another way, and by the time this mod notices it the frame is
    /// over and there is nothing left to look at. A listener on the object itself runs inside the call that wakes it,
    /// so the one place that can name the caller is there.
    /// </summary>
    private void AskTheRoomsOwnCopyToSayWhoWakesIt() {
        if (Object.Host.GetComponent<SaysWhoWakesIt>() != null) {
            return;
        }

        // Adding it wakes it up in the sense Unity means, so it is armed only afterwards: the one line it is
        // allowed should be about whoever wakes the creature, not about this
        Object.Host.AddComponent<SaysWhoWakesIt>().Armed = true;
    }

    /// <summary>
    /// Says once, from inside the call that does it, what switched this object back on.
    /// </summary>
    private sealed class SaysWhoWakesIt : MonoBehaviour {
        /// <summary>
        /// Whether this has anything to say yet. False until the object it was put on has finished being added to.
        /// </summary>
        public bool Armed;

        private void OnEnable() {
            if (!Armed) {
                return;
            }

            Armed = false;

            SSMP.Logging.Logger.Info(
                $"The room's own '{name}' was switched back on by:\n{new System.Diagnostics.StackTrace(1, true)}"
            );
        }
    }

    /// <summary>
    /// Says that the copy is off here although the scene host has the creature on, and what switched it off.
    ///
    /// Only the scene host's word switches a copy on or off, so nothing ever switches one back on that was switched
    /// off here some other way while the creature went on in the other game: its player saw it and this one did not,
    /// for the rest of the visit. Nothing else can tell afterwards what did it; a creature that dies here is left out,
    /// since its death is played out here and the scene host's word follows. Said once for each time the scene host
    /// says the creature is on, and only for a copy that stays off longer than <see cref="CopyOffGrace"/>.
    /// </summary>
    private void SayWhyTheCopyIsOff() {
        if (!_sceneHostHasItOn || _saidTheCopyIsOff || Object.Client == null) {
            return;
        }

        // A part of another entity is on when it is switched on itself, as the scene host tells it (OnUpdate)
        if (_hasParent ? Object.Client.activeSelf : Object.Client.activeInHierarchy) {
            _copyOffSince = -1f;
            return;
        }

        var healthManager = Object.Client.GetComponent<HealthManager>();
        if (healthManager != null && healthManager.GetIsDead()) {
            _copyOffSince = -1f;
            return;
        }

        var now = Time.unscaledTime;
        if (_copyOffSince < 0f) {
            _copyOffSince = now;
            return;
        }

        if (now - _copyOffSince < CopyOffGrace) {
            return;
        }

        _saidTheCopyIsOff = true;

        var parent = Object.Client.transform.parent;
        var caller = Object.Client.TryGetComponent<SaysWhoSwitchesTheCopyOff>(out var says) ? says.Caller : null;
        SSMP.Logging.Logger.Info(
            $"The copy of '{Object.Client.name}' is off here although the other game has it on" + (
                Object.Client.activeSelf && parent != null ? $": '{parent.name}', which it was put under, is off"
                : caller != null ? $", switched off by:\n{caller}"
                : ""
            )
        );
    }

    /// <summary>
    /// Says what the scene host last told this game about whether the creature is on, and what last switched the copy
    /// off here while the scene host had it on, for a state check that finds the copy off here and the creature on in
    /// the other game. The two tell apart a word that never came, or came in the wrong order, from something here.
    /// </summary>
    public string SayWhatItWasToldAboutBeingOn() {
        var ago = (Time.unscaledTime - _lastToldIfOn).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var told = _timesToldIfOn == 0
            ? "the other game never said here whether it is on"
            : $"the other game last said it is {(_sceneHostHasItOn ? "on" : "off")}, {ago} s ago ({_timesToldIfOn} in all)";
        var caller = Object.Client != null && Object.Client.TryGetComponent<SaysWhoSwitchesTheCopyOff>(out var says)
            ? says.Caller
            : null;
        return caller == null ? told : $"{told}; last switched off here while it was on by:\n{caller}";
    }

    /// <summary>
    /// Remembers what switched a copy off while the scene host had it on (see <see cref="SayWhyTheCopyIsOff"/>), from
    /// inside the call that does it, which is the one place that can name the caller.
    /// </summary>
    private sealed class SaysWhoSwitchesTheCopyOff : MonoBehaviour {
        /// <summary>
        /// The entity whose copy this is on.
        /// </summary>
        public Entity? Entity;

        /// <summary>
        /// The calls that switched the copy off, the last time it happened while the scene host had it on, since the
        /// scene host last said whether it is on.
        /// </summary>
        public string? Caller;

        private void OnDisable() {
            if (Entity is { _sceneHostHasItOn: true, _isControlled: true, _saidTheCopyIsOff: false }) {
                Caller = new System.Diagnostics.StackTrace(1, false).ToString();
            }
        }
    }

    /// <summary>
    /// Writes down where each host FSM is standing, just before this mod switches the object off.
    /// PlayMaker starts an FSM over from the beginning when its object comes back on, and an FSM's variables survive
    /// that while its place does not. A creature that decided once and for all what it was - hiding itself and putting
    /// the answer in a variable so that it would not decide twice - reads that answer again after being started over,
    /// takes the other road this time, and walks off with the body it had already put away and that nothing else will
    /// ever give back.
    /// </summary>
    private void RememberWhereTheHostFsmsAre() {
        if (_fsms.Host.Count == 0) {
            return;
        }

        _statesWhenWeSwitchedOff ??= new string?[_fsms.Host.Count];

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count && fsmIndex < _statesWhenWeSwitchedOff.Length; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            if (fsm == null || !fsm.Fsm.Started || string.IsNullOrEmpty(fsm.ActiveStateName)) {
                continue;
            }

            _statesWhenWeSwitchedOff[fsmIndex] = fsm.ActiveStateName;
        }
    }

    /// <summary>
    /// Callback method for the last thing that happens before a frame is drawn.
    /// </summary>
    private void OnLateUpdate() {
        if (!_made) {
            return;
        }

        if (_isControlled) {
            HideTheRoomsOwnCopy();

            // Nothing of the scene host's goes out from a game that no longer runs the room
            _heldUntilPlaced = null;
            return;
        }

        SendHeldOncePlaced();
    }

    /// <summary>
    /// Whether an action of the creature's FSM switches on the drawing of the creature, or of a part of it that goes
    /// where it goes. Not for a part of another entity, whose place goes nowhere: the copy of that carries it.
    /// </summary>
    private bool DrawsItselfOn(FsmStateAction action) {
        return !_hasParent && Object.Host != null && action is SetMeshRenderer { active.Value: true } draw &&
               draw.Fsm.GetOwnerDefaultTarget(draw.gameObject) is var drawn && drawn != null &&
               drawn.transform.IsChildOf(Object.Host.transform);
    }

    /// <summary>
    /// Whether an action of the creature's FSM puts the creature itself somewhere at once: a place set once, not one
    /// set every frame, which moves it along and goes with the positions. Not for a part of another entity, whose
    /// place goes nowhere: the copy of that carries it.
    /// </summary>
    private bool PutsItselfSomewhere(FsmStateAction action) {
        var (target, everyFrame) = action switch {
            SetPosition set => (set.gameObject, set.everyFrame || set.lateUpdate),
            SetPosition2d set => (set.gameObject, set.everyFrame || set.lateUpdate),
            SetPosition2D set => (set.GameObject, set.EveryFrame),
            _ => ((FsmOwnerDefault?) null, true)
        };
        return !everyFrame && !_hasParent && Object.Host != null &&
               action.Fsm.GetOwnerDefaultTarget(target) == Object.Host;
    }

    /// <summary>
    /// Sends data of the entity in this update: a replay, an echo, or what one of its parts sends. While replays are
    /// held back (see <see cref="_heldUntilPlaced"/>) it goes behind them, in the order it came: an echo that went
    /// ahead of the replays of the input it answers had the other game play its reaction a second time, and a death
    /// ahead of the replay of the death that its FSM plays left the body where it fell.
    /// </summary>
    private void SendEntityData(EntityNetworkData data) {
        // After what was done of a step before it (FlushStep)
        FlushStep();

        if (_heldUntilPlaced != null) {
            _heldUntilPlaced.Add(data);
            return;
        }

        _netClient.UpdateManager.AddEntityData(Id, data);
    }

    /// <summary>
    /// Sends what was held back in an earlier frame (see <see cref="_heldUntilPlaced"/>) before anything of this one.
    /// A state entered after the entity's look at the end of a frame, as some are when an animation ends, holds what
    /// it shows into the next frame, where a state the FSM went on to would otherwise go out ahead of it, and the
    /// other game end what it began at once.
    /// </summary>
    private void SendHeldFromAnEarlierFrame() {
        if (_heldUntilPlaced != null && _heldSince != Time.frameCount) {
            SendHeldOncePlaced();
        }
    }

    /// <summary>
    /// Sends the replays of the creature held back this frame (see <see cref="_heldUntilPlaced"/>), after where the
    /// creature is now. The other game takes the place in a packet before what came with it, and the place goes no
    /// later than them, so the copy is there before it is drawn.
    /// </summary>
    private void SendHeldOncePlaced() {
        if (_heldUntilPlaced is not { } held) {
            return;
        }

        _heldUntilPlaced = null;
        SendPositionWithTheMove();
        foreach (var data in held) {
            _netClient.UpdateManager.AddEntityData(Id, data);
        }
    }

    /// <summary>
    /// Callback method for handling updates.
    /// </summary>
    [SuppressMessage("ReSharper", "CompareOfFloatsByEqualityOperator")]
    private void OnUpdate() {
        if (!_made) {
            return;
        }

        if (_putFsmsBackWhereTheyWere) {
            _putFsmsBackWhereTheyWere = false;
            PutHostFsmsBackWhereTheyWere();
        }

        if (Object.Host == null) {
            if (_lastIsActive) {
                // If the host object was active, but now it null (or destroyed in Unity), we can send
                // to the server that the entity can be regarded as inactive

                _lastIsActive = false;

                _netClient.UpdateManager.UpdateEntityIsActive(
                    Id,
                    false
                );
            }

            return;
        }

        if (_isControlled) {
            HideTheRoomsOwnCopy();
            SayWhyTheCopyIsOff();
            UpdateRunHere();
            PlayOnWhatCameSince();
            PlayAllOfItFaster();
            CheckWokenByLocalPlayer();
            CheckCaughtByCopy();
            SetThePartAgain();

            if (Object.Client != null &&
                Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
                interpolation.AdaptToRTT(_netClient.UpdateManager.AverageRtt);

                // What the local game does is what moves the copy, and the interpolation stays out of the way, while
                // the copy moves by itself from how the entity set off (OwnMotionComponent), while what runs here of
                // an FSM of its for something the local player did can move it (PlayHere, RunHereMovesTheCopy), or
                // while a pull of the local player's own moves it (NotePulledHere). Not for the wait alone for the
                // scene host to answer what the local player did: a boss that nothing moved here stood still for it at
                // every blow, and then shot across to where it had got to (USER 11-07). Nor for a knockback that the
                // local game played first, which the interpolation draws on top of where the positions put the copy,
                // and then sends to where the scene host's knockback lands (BeginKnockbackAnticipation)
                var movedHere = MovesByItself() || RunHereMovesTheCopy || Time.time < _pulledHereUntil;
                if (_wasMovedHere && !movedHere) {
                    // The interpolation did not write this object while that was going on, so it carried on
                    // predicting from where the entity stood before any of it. Picking that up again would put it back
                    // there in a single frame, which is the whole of what the wait was for, so where it is standing now
                    // is handed over as what it should go on looking like.
                    interpolation.KeepVisualPosition();
                    LastHandOver = (Time.time, -(Vector2) interpolation.VisualOffset);
                }

                _wasMovedHere = movedHere;
                if (!movedHere) {
                    interpolation.ManualUpdate(Time.deltaTime);
                }
            }

            return;
        }

        SendHeldFromAnEarlierFrame();
        UpdateLeads();
        LetThePlayerBackIn(false);
        SayIfTheCopyIsOnHere();

        foreach (var entityComponent in _updatableComponents) {
            entityComponent.OnUpdate();
        }

        // Something a scene client did to this entity has now finished happening here, so from here on what is sent
        // has the whole of it in it and may say so.
        //
        // Both halves of that wait are needed, and the second one is the one that was missing. A step of physics is
        // the least that anything set in motion needs, since almost nothing in this game moves outside one and the
        // frame that starts a knockback leaves the enemy standing exactly where it was hit. But a knockback is not a
        // shove either: the game sweeps the enemy along at a steady speed over tens of steps, and one step in it has
        // gone a twentieth of the way. Saying "I have this" there hands the other player a position from the very
        // start of a knockback that their own game finished a round trip ago, so their enemy slides most of a
        // knockback back towards them, and then out again as the rest of the sweep arrives behind it. That is the
        // darting about, and it is why this waits for the end of what was done rather than the beginning of it.
        var anticipationTaken = false;
        var stampTime = Time.unscaledTime;
        for (var i = _stamps.Count - 1; i >= 0; i--) {
            var stamp = _stamps[i];
            if (stamp.Pending != 0 && MonoBehaviourUtil.FixedStep > stamp.PendingSinceStep &&
                stampTime >= stamp.PendingSettledAt) {
                stamp.Incorporated = stamp.Pending;
                stamp.Pending = 0;
                stamp.SendsLeft = AnticipationForcedSends;
                stamp.StampUntil = stampTime + AnticipationStampTime;

                // The knockback that went on is over by now, and what is sent from here on has the whole of it in it
                stamp.Knocking = 0;
            }

            // Nobody can be waiting on it any more
            if (stamp.Pending == 0 && stampTime >= stamp.StampUntil) {
                _stamps.RemoveAt(i);
                continue;
            }

            // Sent more than once, because a position travels by the way that drops what it cannot deliver and an
            // enemy that is standing still gives no second chance of its own: one forced position, lost, and the
            // player waiting on it waits out their whole timeout instead. Several in a row cost a few dozen bytes.
            anticipationTaken |= stamp.SendsLeft > 0;
        }

        var transform = Object.Host.transform;

        // A body that stops moving by itself does not always move its transform as it stops: one that the physics puts
        // to sleep where it lies is left alone, and the place it came to rest was never sent
        var movesByItself = HostMovesByItself();
        var stoppedMovingByItself = _hostMovedByItself && !movesByItself;
        _hostMovedByItself = movesByItself;

        // What changed a moment ago goes again in case it was lost (SentAgainAfter); the place not while the entity
        // moves by itself, when none is sent at all
        var positionAgain = !_hasParent && !movesByItself && IsDueAgain(_positionChangedAt, ref _positionSentAgain);
        var scaleAgain = !_hasParent && IsDueAgain(_scaleChangedAt, ref _scaleSentAgain);

        // Unity already tracks transform mutations; avoid re-reading and comparing position/scale on quiet frames. A
        // part of another entity sends neither: the copy of its parent carries it and moves it the way it moves here.
        if (!_hasParent && (transform.hasChanged || anticipationTaken || stoppedMovingByItself || positionAgain ||
                            scaleAgain)) {
            var newPosition = transform.position;
            var newScale = transform.lossyScale;

            // A position is sent even when the entity has not moved, for as long as there are forced ones left,
            // because the player waiting on it has nothing else to wait for. It is also the whole of the answer
            // when the scene host did nothing with what they sent - the knockback went nowhere, and this is where
            // the enemy really is and always was.
            //
            // None is sent while the entity moves by itself from how it set off: the other game moves the copy the
            // same way, and was told where it set off from (OwnMotionComponent).
            if ((newPosition != _lastPosition || anticipationTaken || positionAgain) && !movesByItself) {
                foreach (var stamp in _stamps) {
                    if (stamp.SendsLeft > 0) {
                        stamp.SendsLeft--;
                    }
                }

                if (newPosition != _lastPosition) {
                    _positionChangedAt = Time.unscaledTime;
                    _positionSentAgain = 0;
                }

                _lastPosition = newPosition;

                _netClient.UpdateManager.UpdateEntityPosition(
                    Id,
                    new Math_Vector3(newPosition.x, newPosition.y, newPosition.z)
                );

                // Which way the entity faces rides along with every position, as the player's own does
                // (ClientManager). Sent on its own only on the frame it changed, a lost turn left the copy facing the
                // old way for as long as the entity kept going. Only the sign of each axis, a byte, and added to a
                // change of size the packet may already carry rather than put in its place (ScaleData.TakeNewer).
                _netClient.UpdateManager.UpdateEntityScale(
                    Id,
                    new EntityUpdate.ScaleData {
                        origin = true,
                        x = true,
                        y = true,
                        xFlipped = true,
                        yFlipped = true,
                        xScale = newScale.x,
                        yScale = newScale.y
                    }
                );

                // Beside every position for a while rather than only the once, for the same reason as above, and
                // then not at all: nobody can still be waiting on it by then, since waiting gives up long before.
                // Also, from the moment a knockback of a player's starts here, where it lands, beside every position
                // while it goes on: what is sent meanwhile has some of its push in it, and the copy of that player's
                // game goes to the landing as soon as its own knockback has played out, rather than waiting this one out
                // (TakeWhileKnockedBack)
                if (_stamps.Count > 0) {
                    var reports = new List<AnticipationReport>(_stamps.Count);
                    foreach (var stamp in _stamps) {
                        var number = stamp.Incorporated != 0 && Time.unscaledTime < stamp.StampUntil
                            ? stamp.Incorporated
                            : (byte) 0;
                        if (number != 0 || stamp.Knocking != 0) {
                            var landing = stamp.KnocksTo;
                            reports.Add(new AnticipationReport(stamp.Tag, number, stamp.Knocking, landing.x, landing.y));
                        }
                    }

                    if (reports.Count > 0) {
                        _netClient.UpdateManager.UpdateEntityAnticipation(Id, reports);
                    }
                }
            }

            const float epsilon = 0.0001f;

            if (newScale != _lastScale) {
                var scaleData = new EntityUpdate.ScaleData {
                    origin = true
                };

                if (newScale.x != _lastScale.x) {
                    scaleData.x = true;
                    scaleData.xScale = newScale.x;

                    if (System.Math.Abs(newScale.x - _lastScale.x * -1) < epsilon) {
                        scaleData.xFlipped = true;
                    }
                }

                if (newScale.y != _lastScale.y) {
                    scaleData.y = true;
                    scaleData.yScale = newScale.y;

                    if (System.Math.Abs(newScale.y - _lastScale.y * -1) < epsilon) {
                        scaleData.yFlipped = true;
                    }
                }

                if (newScale.z != _lastScale.z) {
                    scaleData.z = true;
                    scaleData.zScale = newScale.z;

                    if (System.Math.Abs(newScale.z - _lastScale.z * -1) < epsilon) {
                        scaleData.zFlipped = true;
                    }

                    // The way a scale is written has no way to say z without x and y (ScaleData.WriteData)
                    if (!scaleData.x) {
                        scaleData.x = true;
                        scaleData.xScale = newScale.x;
                    }

                    if (!scaleData.y) {
                        scaleData.y = true;
                        scaleData.yScale = newScale.y;
                    }
                }

                _netClient.UpdateManager.UpdateEntityScale(Id, scaleData);

                // Sent again a few times in case it was lost (SentAgainAfter), with every axis that changed since it
                // was last sent other than again: a turn and a change of size a moment apart are both in it
                if (_scaleSentAgain >= SentAgainAfter.Length) {
                    _scaleAgainX = _scaleAgainY = _scaleAgainZ = false;
                }

                _scaleAgainX |= scaleData.x;
                _scaleAgainY |= scaleData.y;
                _scaleAgainZ |= scaleData.z;
                _scaleChangedAt = Time.unscaledTime;
                _scaleSentAgain = 0;

                _lastScale = newScale;
            } else if (scaleAgain) {
                SendScaleAgain(newScale);
            }

            transform.hasChanged = false;
        }

        var newActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;
        if (newActive != _lastIsActive) {
            _lastIsActive = newActive;

            _netClient.UpdateManager.UpdateEntityIsActive(
                Id,
                newActive
            );
        }

        // The states of the host FSMs, each with what the FSM holds as it goes into it, and in between only what the
        // other game reads every frame (see AddVariableChanges)
        for (byte fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            if (IsRunByEachGame(fsm)) {
                continue;
            }

            var snapshot = _fsmSnapshots[fsmIndex];
            var hasStateChange = fsm.ActiveStateName != snapshot.CurrentState;
            var all = hasStateChange || snapshot.VariablesOwed;
            snapshot.VariablesOwed = false;

            EntityHostFsmData? data = null;
            if (hasStateChange) {
                SayStunned(fsm, snapshot.CurrentState, fsm.ActiveStateName, true);
                snapshot.CurrentState = fsm.ActiveStateName;
                data = ObjectPool<EntityHostFsmData>.Get();
                data.Types.Add(EntityHostFsmData.Type.State);
                data.CurrentState = (byte) Array.IndexOf(fsm.FsmStates, fsm.Fsm.ActiveState);
                data.StateStep = StepOf(fsm);
            }

            data = AddVariableChanges(fsm, snapshot, all, data);
            if (data == null) {
                continue;
            }

            _netClient.UpdateManager.AddEntityHostFsmData(Id, fsmIndex, data);
            ObjectPool<EntityHostFsmData>.Return(data);
        }
    }

    /// <summary>
    /// The hook on tk2dSpriteAnimator.Play that all entities share: a clip that the animator of a creature or of its
    /// copy plays goes to its entity (see <see cref="OnAnimationPlayed"/>), and any other plays as it would.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The sprite animator instance.</param>
    /// <param name="clip">The animation clip that was played.</param>
    /// <param name="clipStartTime">The start time of the animation clip.</param>
    /// <param name="overrideFps">The FPS override for the clip.</param>
    private static void OnAnyAnimationPlayed(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        if (EntitiesByAnimator.TryGetValue(self, out var entity)) {
            entity.OnAnimationPlayed(orig, self, clip, clipStartTime, overrideFps);
        } else {
            orig(self, clip, clipStartTime, overrideFps);
        }
    }

    /// <summary>
    /// Callback method for when the sprite animator plays an animation.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The sprite animator instance.</param>
    /// <param name="clip">The animation clip that was played.</param>
    /// <param name="clipStartTime">The start time of the animation clip.</param>
    /// <param name="overrideFps">The FPS override for the clip.</param>
    private void OnAnimationPlayed(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        if (self == _animator.Client) {
            // The copy's own FSM plays its animations while it runs here (PlayHere)
            if (_allowClientAnimation || _runHere != null) {
                orig(self, clip, clipStartTime, overrideFps);
                NotePose(clip, _copyPosePacket);

                _allowClientAnimation = false;
                _copyPosePacket = 0;
            }

            return;
        }

        orig(self, clip, clipStartTime, overrideFps);

        if (self != _animator.Host) {
            return;
        }

        if (_isControlled) {
            return;
        }

        NotePose(clip, 0);

        // A clip that the creature's animations do not have, which its FSM asks for all the same, is played as nothing
        // by the game, which goes on with the rest of the state ('Fall' of the creature that hides in coral asks for
        // "Fall"). Read here, it threw out of the FSM's action, and the rest of the state never ran: in the game that
        // ran it, the creature never had its weight back nor broke its coral, and hung where it had hidden, curled up,
        // until it was killed (USER 11-14, "也就是它从头到尾都没有走到要下来那一步")
        if (clip == null || !_animationClipNameIds.TryGetValue(clip.name, out var animationId)) {
            return;
        }

        // Once, as it starts, the way that delivers everything once and in order (ReliableEntityUpdate.AnimationId)
        _netClient.UpdateManager.UpdateEntityAnimation(
            Id,
            animationId,
            (byte) clip.wrapMode
        );
    }

    /// <summary>
    /// Whether something that was sent once when it changed is due to be sent again (see <see cref="SentAgainAfter"/>),
    /// counting it if so. Past more than one of the times at once, after a long frame, it goes only the once.
    /// </summary>
    /// <param name="changedAt">When it changed and was sent, in unscaled seconds.</param>
    /// <param name="sentAgain">How many times it was sent again since.</param>
    private static bool IsDueAgain(float changedAt, ref int sentAgain) {
        if (sentAgain >= SentAgainAfter.Length || Time.unscaledTime - changedAt < SentAgainAfter[sentAgain]) {
            return false;
        }

        while (sentAgain < SentAgainAfter.Length && Time.unscaledTime - changedAt >= SentAgainAfter[sentAgain]) {
            sentAgain++;
        }

        return true;
    }

    /// <summary>
    /// Sends again the axes of this game's creature's scale that changed a moment ago (see
    /// <see cref="SentAgainAfter"/>), whole, so a copy that missed a turn or a change of size has it.
    /// </summary>
    /// <param name="scale">The scale of this game's creature now.</param>
    private void SendScaleAgain(Vector3 scale) {
        // The way a scale is written has no way to say z without x and y (ScaleData.WriteData)
        var all = _scaleAgainZ;
        if (!_scaleAgainX && !_scaleAgainY && !all) {
            return;
        }

        _netClient.UpdateManager.UpdateEntityScale(
            Id,
            new EntityUpdate.ScaleData {
                origin = true,
                x = _scaleAgainX || all,
                y = _scaleAgainY || all,
                z = all,
                xScale = scale.x,
                yScale = scale.y,
                zScale = scale.z
            }
        );
    }

    /// <summary>
    /// The hook on ObjectPool.Recycle that all entities share. Used to prevent client objects from being recycled,
    /// which shouldn't happen because they are instantiated manually instead of from a pool.
    /// </summary>
    private static void OnAnyObjectRecycled(Action<GameObject> orig, GameObject obj) {
        if (obj is not null && EntitiesByCopy.ContainsKey(obj)) {
            return;
        }

        orig(obj);
    }

    /// <summary>
    /// Hooks how an action that checks where an object stands compares it (DoCompare, read in its IL), for
    /// <see cref="OnAnyPositionCheck"/>.
    /// </summary>
    /// <param name="objectOf">The object that the action checks.</param>
    private static Hook HookPositionCheck<TAction>(Func<TAction, FsmOwnerDefault> objectOf)
        where TAction : FsmStateAction {
        return new Hook(
            typeof(TAction).GetMethod("DoCompare", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!,
            new Action<Action<TAction>, TAction>((orig, self) => OnAnyPositionCheck(orig, self, objectOf(self)))
        );
    }

    /// <summary>
    /// Answers a check of the room's of where a creature stands that sleeps in this game, as another game runs it, with
    /// where its copy stands. The room's own scripts go on here: a room that shoots its boss down into the arena waits
    /// for it to land before it tells it that its fight starts, and asked of the sleeping one, which stood where the
    /// room had put it, it never landed. This game's room stood there for good, with its player held still and out of
    /// harm's way, and never got to the fight that the scene host's room waited at for this player (USER 11-07 "卡住了",
    /// "我动不了"). The sleeping one is put where the copy is only for the check: what it is set up with as this game
    /// takes the creature over is done where the room has it (InitializeHost).
    /// </summary>
    /// <param name="check">The check.</param>
    /// <param name="action">The action that checks.</param>
    /// <param name="checkedObject">What it checks.</param>
    private static void OnAnyPositionCheck<TAction>(Action<TAction> check, TAction action, FsmOwnerDefault checkedObject)
        where TAction : FsmStateAction {
        if (!PutAtItsCopy(action.Fsm.GetOwnerDefaultTarget(checkedObject), out var roomsOwn, out var where)) {
            check(action);
            return;
        }

        try {
            check(action);
        } finally {
            roomsOwn.localPosition = where;
        }
    }

    /// <summary>
    /// Puts an object of the room where a creature stands that sleeps in this game, as another game runs it, where its
    /// copy stands, as a check of where it stands is answered (see <see cref="OnAnyPositionCheck"/>). A part of the
    /// room that runs in each game puts things at the creature: the key that a guard of a room leaves came up where the
    /// sleeping one had stood since the room loaded, not where the creature fell (census of the registry rule, D95).
    /// </summary>
    /// <param name="put">How the action puts it.</param>
    /// <param name="action">The action.</param>
    private static void OnAnyPutAtObject(Action<SetPositionToObject2D> put, SetPositionToObject2D action) {
        if (action.targetObject == null || action.targetObject.IsNone ||
            !PutAtItsCopy(action.targetObject.Value, out var roomsOwn, out var where)) {
            put(action);
            return;
        }

        try {
            put(action);
        } finally {
            roomsOwn.localPosition = where;
        }
    }

    /// <summary>
    /// Puts a creature that sleeps in this game, as another game runs it, where its copy stands, for the moment that
    /// something of the room asks where it is; the caller puts it back as it was to the bit, by its local position, from
    /// which the world position of one in a parent is worked out again.
    /// </summary>
    /// <param name="target">What is asked of.</param>
    /// <param name="roomsOwn">The room's creature, which was moved.</param>
    /// <param name="where">Where it was, as its local position.</param>
    /// <returns>Whether it was a creature that sleeps here, and was moved.</returns>
    private static bool PutAtItsCopy(GameObject? target, out Transform roomsOwn, out Vector3 where) {
        roomsOwn = null!;
        where = default;
        if (EntitiesByRoomObject.Count == 0 || target == null ||
            !EntitiesByRoomObject.TryGetValue(target, out var entity) || !entity.SleepsHere ||
            entity.Object.Client == null) {
            return false;
        }

        roomsOwn = target.transform;
        where = roomsOwn.localPosition;
        roomsOwn.position = entity.Object.Client.transform.position;
        return true;
    }

    /// <summary>
    /// The hook on ActivateGameObject.OnEnter that all entities share: an action that switches the room object of an
    /// entity on or off goes to it while it keeps that from it (see <see cref="OnDoActivateGameObject"/>), and any
    /// other does what it does - what a creature that this game runs switches on of the room for a catch of another
    /// player keeping off this game's player (see EntityFsmActions.BeforeSwitchingOn).
    /// </summary>
    private static void OnAnyActivateGameObject(Action<ActivateGameObject> orig, ActivateGameObject self) {
        var target = self.Fsm.GetOwnerDefaultTarget(self.gameObject);
        if (target is not null && EntitiesByRoomObject.TryGetValue(target, out var entity) &&
            entity._watchesActivation) {
            entity.OnDoActivateGameObject(orig, self);
            return;
        }

        // For a catch of another player, which this game's player is kept out of, as a copy plays it here or a creature
        // that every game runs by itself
        var forAnother = self.activate.Value &&
                         (CatchOf(self.Fsm, self.State) == CatchKind.Another ||
                          OwnCreatures.KeepsLocalPlayerOut?.Invoke(self.Fsm, self.State) == true);
        var kept = target != null ? EntityFsmActions.BeforeSwitchingOn(target, self.Fsm.GameObject, forAnother) : null;
        orig(self);
        if (kept != null) {
            EntityFsmActions.AfterSwitchingOn(target!, kept);
        }
    }

    /// <summary>
    /// Callback method for when the 'active' of the host game object is changed. Used to update whether the host
    /// game object should return to what active state after the scene host is determined.
    /// </summary>
    private void OnDoActivateGameObject(
        Action<ActivateGameObject> orig,
        ActivateGameObject self
    ) {
        // If the game object in the action is not our host game object, we skip it
        if (self.Fsm.GetOwnerDefaultTarget(self.gameObject) != Object.Host || Object.Host == null) {
            orig(self);
            return;
        }

        // In the game that runs this creature, or expects to, the room switches it on and off as it always does.
        //
        // While the other game is running this creature, the room's own copy of it is held asleep every frame, and
        // anything that switches it back on only makes it flash on screen for the frame in between. It cannot be its
        // own doing - a sleeping object runs nothing - so it is something else in the room reaching over, and that is
        // turned away here rather than fought frame by frame.
        if (_keepsRunning || _isSceneHostDetermined && !_isControlled) {
            orig(self);
            return;
        }

        // Update the original active value to whatever this action will set
        // Also, we do not let this action execute any further since we do not want it to modify our host object
        // before the scene host is determined
        _originalIsActive = self.activate.Value;

        // For its FSM the action is still over, as it is once it has done what it does. Left unfinished, the state it
        // is in never ends: a room that calls a helper into its fight and then waits for the player stood calling
        // them for good, and the fight never came.
        if (!self.everyFrame) {
            self.Finish();
        }
    }

    /// <summary>
    /// Initializes the entity when the client user is the scene host.
    /// </summary>
    public void InitializeHost(uint sceneHostEpoch = 0) {
        // Nothing said under the numbering of a game that is no longer the one answering means anything here
        ResetAnticipation();

        // A room's own object that was left running needs none of this: it is where it is, doing what it does - and it
        // may even be gone by now, since some take themselves away the moment they start.
        if (_keepsRunning) {
            _keepsRunning = false;
        } else {
            // Switching the object back on makes PlayMaker start its FSMs over there and then, so anything they
            // had already done is done again. Where that moves the creature is undone at once, since in a game
            // where nobody switched it off it never moved: one that moves itself out of the room to wait for its
            // wave had moved out as far again, so its wave brought it back only half the way and the battle
            // waited on it for good.
            var position = Object.Host.transform.localPosition;
            Object.Host.SetActive(_originalIsActive);
            Object.Host.transform.localPosition = position;

            // Where the FSMs had got to is put back on the next turn (PutHostFsmsBackWhereTheyWere)
            _putFsmsBackWhereTheyWere = true;
        }

        // Also update the last active variable to account for this potential change
        // Otherwise we might trigger the update sending of activity twice
        _lastIsActive = Object.Host != null && (_hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy);

        _netClient.UpdateManager.UpdateEntityIsActive(Id, _lastIsActive);

        _isControlled = false;
        _isSceneHostDetermined = true;
        SaveWhereItRuns(copyRuns: false);

        foreach (var component in _components.Values) {
            component.IsControlled = false;
            component.InitializeHost(sceneHostEpoch);
        }

        // The room switches the host object on and off from now on (OnAnyActivateGameObject)
        _watchesActivation = false;
    }

    /// <summary>
    /// Sends the clip that the room's own creature shows now, for the other game's copy and for whoever walks in later.
    /// A clip played before this game was settled to run the room was never sent: the sprite animator only says what it
    /// plays at the moment it plays it, and nothing goes out before then. One that lies in wait plays its waiting clip
    /// once as the room loads and holds it until it is woken, so the other game's copy showed the picture the room was
    /// saved with instead: a creature that should have been hidden in the ground stood out in the open in the middle
    /// of an attack (USER 10-09). It is sent once when the room is settled to be run here, like whether the creature is
    /// on - not for one that is taken in later, whose clips all come after, and which may be an old one from a pool
    /// still showing the clip it ended its last life with.
    /// </summary>
    internal void SendShownClip() {
        if (_animator.Host == null || _animator.Host.CurrentClip is not { } clip ||
            !_animationClipNameIds.TryGetValue(clip.name, out var animationId)) {
            return;
        }

        _netClient.UpdateManager.UpdateEntityAnimation(Id, animationId, (byte) clip.wrapMode);
    }

    /// <summary>
    /// Tells a copy that came after the room's other creatures the count of who runs the room, which it was not set up
    /// with (EntityProcessor): its health is told in it (HealthManagerComponent).
    /// </summary>
    internal void SetSceneHostEpoch(uint sceneHostEpoch) {
        if (_components.TryGetValue(EntityComponentType.Health, out var component) &&
            component is HealthManagerComponent health) {
            health.SetSceneHostEpoch(sceneHostEpoch);
        }
    }

    /// <summary>
    /// Initializes the entity when the client user is a scene client. Only sets a variable to indicate the scene
    /// host has been determined.
    /// </summary>
    public void InitializeClient(uint sceneHostEpoch = 0) {
        ResetAnticipation();
        ForgetPosePackets();

        // This game expected to run the room and left the room's own object running, but the other game runs it
        // after all: it is put to sleep now, as it would have been from the start, with what it let go of meanwhile
        if (_keepsRunning) {
            _keepsRunning = false;
            if (Object.Host != null) {
                RememberWhereTheHostFsmsAre();
                TakeBackWhatItLetGo();
                Object.Host.SetActive(false);
            }
        }

        _isSceneHostDetermined = true;
        SaveWhereItRuns(copyRuns: true);

        // The hook stays while the other game runs this creature: it is what keeps the room's own copy from being
        // switched on behind our back and flashing on screen. It goes when this game takes the creature over.
        foreach (var component in _components.Values) {
            component.InitializeClient(sceneHostEpoch);
        }
    }

    /// <summary>
    /// Puts the host FSMs back where they were when this game took the entity in, for the ones that had already
    /// moved on by then.
    /// This mod switches every entity off while a room settles which game runs it, and switching a GameObject back
    /// on makes PlayMaker start its FSMs over from the beginning. For an FSM that had not done anything yet that
    /// costs nothing. For one that had, it costs everything: a creature that lies in wait puts its own look, its
    /// own collider and its own weight away first, and the only state that gives them back is the one it reaches by
    /// coming out. Started over, it never passes that state again, and spends the rest of the room walking around
    /// as something no player can see, touch or kill - while still being counted.
    /// Only the states that were left behind are put back, and as in a handover, only the actions that are meant to
    /// run again are run.
    /// </summary>
    private void PutHostFsmsBackWhereTheyWere() {
        if (Object.Host == null || !Object.Host.activeInHierarchy) {
            return;
        }

        // Only a creature whose body was put away and left that way is put back. One that can still be seen and hit
        // is none of this mod's business, however far its FSM was started over: it can go on living its own life.
        var seen = Object.Host.GetComponent<Renderer>();
        var touched = Object.Host.GetComponent<Collider2D>();
        if ((seen == null || seen.enabled) && (touched == null || touched.enabled)) {
            return;
        }

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count && fsmIndex < _fsmSnapshots.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            if (fsm == null) {
                continue;
            }

            // Where it stood when we switched it off comes first: the snapshot is taken as the room is taken in,
            // which for a creature whose FSMs had not started yet says nothing at all
            var wanted = _statesWhenWeSwitchedOff != null && fsmIndex < _statesWhenWeSwitchedOff.Length
                ? _statesWhenWeSwitchedOff[fsmIndex] ?? _fsmSnapshots[fsmIndex].CurrentState
                : _fsmSnapshots[fsmIndex].CurrentState;

            if (string.IsNullOrEmpty(wanted) || wanted == fsm.ActiveStateName || wanted == fsm.Fsm.StartState) {
                continue;
            }

            var state = fsm.GetStateOrNull(wanted);
            if (state == null) {
                continue;
            }

            SSMP.Logging.Logger.Info(
                $"'{Object.Host.name}' had its FSM '{fsm.FsmName}' at '{wanted}' before this game took the room in, " +
                $"and starting it over left it at '{fsm.ActiveStateName}'; putting it back"
            );

            ResumeState(fsm, state);
        }
    }

    /// <summary>
    /// The index in the actions of a state that runs them one after another of the one that runs now, which PlayMaker
    /// keeps to itself.
    /// </summary>
    private static readonly FieldInfo? ActiveActionIndexField =
        typeof(FsmState).GetField("activeActionIndex", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Puts an FSM of the room's own creature in a state that the creature was in, as the other game's creature goes on
    /// in it here, entering only the actions of the state that keep running once it is entered or that set up what the
    /// others work on (ActionRegistry). The state's own actions are put back after, also when one of them throws as it
    /// starts, which is logged and leaves the FSM as it is: thrown on, the entity was left half taken over, with its
    /// copy still on and the rest of its FSMs never given their states.
    /// A state that runs its actions one after another goes on with the first of these and ends after it. Which of its
    /// actions the other game had got to is not known, and PlayMaker counted on in the whole list from where it was in
    /// the shorter one, which did again or left out what came between, such as a hurt of the player.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="state">The state.</param>
    private static void ResumeState(PlayMakerFSM fsm, FsmState state) {
        var oldActions = state.Actions;
        state.Actions = oldActions.Where(a =>
            ActionRegistry.IsActionContinuous(a) || ActionRegistry.IsActionTransferSafeSetup(a)
        ).ToArray();
        try {
            fsm.SetStateAsItRuns(state.Name);
        } catch (Exception e) {
            SSMP.Logging.Logger.Warn(
                $"Could not go on in '{state.Name}' of the FSM '{fsm.FsmName}' of '{fsm.gameObject.name}': {e}"
            );
            return;
        } finally {
            state.Actions = oldActions;
        }

        if (state.IsSequence && fsm.Fsm.ActiveState == state) {
            ActiveActionIndexField?.SetValue(state, oldActions.Length - 1);
        }
    }

    /// <summary>
    /// Switches the room's own copy on when this game takes a creature over, without PlayMaker starting over the FSMs
    /// that were just given the state the other game's copy was in.
    ///
    /// PlayMaker starts an FSM over from its first state whenever its object is switched on (RestartOnEnable, which
    /// is on for nearly every FSM in the game), and the object is switched on only after the states are set. So every
    /// handover threw them away and the creature took its very first road again from wherever the copy had got to -
    /// seen as a flyer that had been chasing a player vanishing the moment the other player left. PlayMaker keeps the
    /// active state when the setting is off (Fsm.OnEnable, checked in IL), so for the moment of switching on it is
    /// turned off for those FSMs and put back straight after. One that never started is started by PlayMaker on the
    /// next frame in the state it was given, rather than in its first one.
    /// </summary>
    /// <param name="active">Whether the copy is to be switched on at all.</param>
    /// <param name="resumed">Per host FSM, whether it was given the other game's state.</param>
    private void SwitchOnWithoutStartingOver(bool active, bool[] resumed) {
        var restarts = new bool[_fsms.Host.Count];
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex].Fsm;
            restarts[fsmIndex] = fsm.RestartOnEnable;
            if (fsmIndex < resumed.Length && resumed[fsmIndex]) {
                fsm.RestartOnEnable = false;
            }
        }

        try {
            Object.Host.SetActive(active);
        } finally {
            for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
                _fsms.Host[fsmIndex].Fsm.RestartOnEnable = restarts[fsmIndex];
            }
        }
    }

    /// <summary>
    /// Says, once per creature and handover, what this game took over: where it stands, whether it can be seen and
    /// hit, and which state each FSM goes on from. A creature that vanishes when a room changes hands leaves nothing
    /// else behind to tell what happened to it.
    /// </summary>
    private void SayWhatWasTakenOver() {
        var seen = Object.Host.GetComponent<Renderer>();
        var touched = Object.Host.GetComponent<Collider2D>();
        var body = Object.Host.GetComponent<Rigidbody2D>();
        var states = string.Join(", ", _fsms.Host.Select(fsm => $"{fsm.FsmName}: {fsm.ActiveStateName}"));

        SSMP.Logging.Logger.Info(
            $"Took over '{Object.Host.name}' at {Object.Host.transform.position}, " +
            $"on: {Object.Host.activeInHierarchy}, " +
            $"drawn: {(seen == null ? "-" : seen.enabled.ToString())}, " +
            $"touchable: {(touched == null ? "-" : touched.enabled.ToString())}, " +
            $"body: {(body == null ? "-" : body.bodyType.ToString())}, going on in {states}"
        );
    }

    /// <summary>
    /// Gives the room's own creature the tint of the copy as this game takes it over. The copy has been tinted by the
    /// scene host's colour actions all along, and by the colours its sprites ended up with there (TintComponent), and
    /// the FSM goes on from where the copy was, without the state that tinted it last. A crow that roosts in front of
    /// the room is drawn black until it flies at the player: the room's own one had been made black by its own first
    /// states, before it was put to sleep for the other game to run, and went on fighting black once this game took it
    /// over. The sprites under the creature that the FSMs on it colour go the same way.
    /// </summary>
    private void TakeTintFromCopy() {
        if (Object.Client.TryGetComponent<tk2dBaseSprite>(out var copySprite) &&
            Object.Host.TryGetComponent<tk2dBaseSprite>(out var roomSprite)) {
            roomSprite.color = copySprite.color;
        }

        if (Object.Client.TryGetComponent<SpriteRenderer>(out var copyRenderer) &&
            Object.Host.TryGetComponent<SpriteRenderer>(out var roomRenderer)) {
            roomRenderer.color = copyRenderer.color;
        }

        if (_components.TryGetValue(EntityComponentType.Tint, out var component) && component is TintComponent tint) {
            tint.TakeFromCopy();
        }
    }

    /// <summary>
    /// Gives a bell creature that burrows the corpse and the animations that its state deciding whether it is a silver
    /// one sets as properties ("Normal" or "Silver" of "Control"): its copy as it is made, and the room's own creature
    /// as this game takes it over. The room has neither on it: the creature gets them from that state, which it goes
    /// through before anything can kill it. Without a corpse, the first thing it does as it dies throws. The room's own
    /// creature never went through that state here while the other game ran the room, so once taken over the rest of
    /// its dying - going under the ground out of reach - never happened, and on spikes it was killed again every step,
    /// without end. The copy, made from the room's creature before that and following the scene host's states without
    /// running them, died without a body thrown out, without the shake and the hold of the blow that killed it, and
    /// into no journal (the friend's game on 11-13 at 21:50:32: "'Bell Goomba(Clone)'s SimulateDeath in 'Die' of
    /// 'Control' could not be played here: NullReferenceException").
    /// </summary>
    /// <param name="creature">The copy or the room's own creature.</param>
    /// <param name="fsms">Its FSMs.</param>
    private void GiveFurmItsCorpse(GameObject creature, List<PlayMakerFSM> fsms) {
        if (Type != EntityType.Furm) {
            return;
        }

        foreach (var fsm in fsms) {
            if (fsm == null || fsm.FsmName != "Control") {
                continue;
            }

            // Which of the two it is: for the room's own creature taken over, as the other game said with the variables
            // just put on it; for the copy as it is made, as the room has it, where none is silver ('Silver?' always
            // says NORMAL, its roll switched off)
            var state = fsm.GetStateOrNull(fsm.FsmVariables.FindFsmBool("Is Silver") is { Value: true }
                ? "Silver"
                : "Normal");
            if (state == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (action is SetPropertyV2 { Enabled: true } property) {
                    property.TargetProperty.SetValue();
                }
            }

            var corpse = creature.TryGetComponent<EnemyDeathEffects>(out var deathEffects)
                ? deathEffects.CorpsePrefab
                : null;
            SSMP.Logging.Logger.Info(
                $"[Deaths] '{creature.name}' ({Id}) is given what '{state.Name}' of 'Control' sets: its corpse " +
                $"'{(corpse == null ? "none" : corpse.name)}' and its animations"
            );
        }
    }

    /// <summary>
    /// Everything that was under the copy when it was made, by which what its FSMs let go of into the room is told from
    /// anything else (see <see cref="EntityFsmActions.SwitchOffWhatTheCopyLetGo"/>).
    /// </summary>
    private readonly Transform[] _madeWithCopy;

    /// <summary>
    /// Lets the parts of the room's own creature that hold other creatures, and that its FSMs let go of into the room,
    /// go into the room switched on, as this game is about to take the room over: before any creature is taken over
    /// (EntityManager.BecomeSceneHost), since one whose part is switched on only after it would start over. A knot of
    /// thread lets the group of creatures that wait in it out into the room as it starts, in the game that runs the
    /// room. In this game it never ran, so the group was still under it and switched off: taken over, the creatures
    /// of the group went on switched off, gone for both players, and breaking the knot would have switched them off
    /// with it. Each of those creatures is switched on or off by its own takeover, as the other game had it (see also
    /// EntityInitializer.IsWantedWhenTakingOver).
    /// </summary>
    internal void LetGoOfTheCreaturesItHolds() {
        if (!_isControlled || Object.Host == null) {
            return;
        }

        foreach (var part in EntityFsmActions.PartsLetGoBy(Object.Host)) {
            if (!part.transform.IsChildOf(Object.Host.transform) || !HoldsOtherCreatures(part, Object.Host)) {
                continue;
            }

            part.transform.SetParent(null, true);
            part.SetActive(true);
            SSMP.Logging.Logger.Info(
                $"Let '{part.name}' of '{Object.Host.name}' ({Id}, {Type}) go with the creatures in it, as the " +
                "game that ran the room did, before taking them over"
            );
        }
    }

    /// <summary>
    /// Whether an object is, or holds, the room's own object of an entity other than the given one.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="self">The room's own object of the entity it belongs to, or null.</param>
    internal static bool HoldsOtherCreatures(GameObject gameObject, GameObject? self) {
        foreach (var transform in gameObject.GetComponentsInChildren<Transform>(true)) {
            if (transform.gameObject != self && EntitiesByRoomObject.ContainsKey(transform.gameObject)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Points the variables of an FSM of a creature taken over that are named for the player it goes after, and are
    /// empty, at this game's player, as the creature's own states point them in a room of its own (MakeHost). What the
    /// FSM keeps of objects is not told with the rest of it, an object meaning nothing in the other game: a variable
    /// that the creature's states fill as it goes after someone, which the room's own creature here never went
    /// through, was empty, and all that read it went after no one - a flyer taken over in the air flew off for good
    /// rather than come down on a player. What aims at the player is turned to whom the creature goes after
    /// (GamePatcher.EnemyTargeting), from there as from anywhere.
    ///
    /// Only a variable that the FSM itself puts the player in somewhere (GetHero, or SetGameObject from Hero), and
    /// never asks whether it holds anything: some keep in a variable named like that the creature an ally fights or the
    /// place a worker flies to, found as they go, and go one way or another by its being empty.
    /// </summary>
    /// <param name="fsm">The FSM of the room's own creature.</param>
    private void FillEmptyPlayerVariables(PlayMakerFSM fsm) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return;
        }

        HashSet<string>? empty = null;
        foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
            if (variable.Value == null && GamePatcher.IsTargetVariableName(variable.Name)) {
                (empty ??= []).Add(variable.Name);
            }
        }

        if (empty == null) {
            return;
        }

        var fromPlayer = new HashSet<string>();
        var asked = new HashSet<string>();
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                switch (action) {
                    case GetHero { storeResult: { } stored } when empty.Contains(stored.Name):
                        fromPlayer.Add(stored.Name);
                        break;
                    case SetGameObject { variable: { } set, gameObject: { UseVariable: true, Name: "Hero" } }
                        when empty.Contains(set.Name):
                        fromPlayer.Add(set.Name);
                        break;
                    default:
                        NoteAskedAbout(action, empty, asked);
                        break;
                }
            }
        }

        List<string>? filled = null;
        foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
            if (variable.Value == null && fromPlayer.Contains(variable.Name) && !asked.Contains(variable.Name)) {
                variable.Value = hero.gameObject;
                (filled ??= []).Add(variable.Name);
            }
        }

        if (filled != null) {
            SSMP.Logging.Logger.Info(
                $"'{fsm.FsmName}' of entity {Id}, taken over, kept no player in {string.Join(", ", filled)}, and " +
                "now keeps this game's player there"
            );
        }
    }

    /// <summary>
    /// Notes which of the given variables an action asks about: whether one holds anything, or the same as another
    /// (GameObjectIsNull, GameObjectCompare, SetGameObjectIfNull and their kind), by the variables of its fields.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="names">The names of the variables.</param>
    /// <param name="asked">Where the names it asks about go.</param>
    private static void NoteAskedAbout(FsmStateAction? action, HashSet<string> names, HashSet<string> asked) {
        var type = action?.GetType();
        if (type == null || !type.Name.Contains("IsNull") && !type.Name.Contains("Compare") &&
            !type.Name.Contains("IfNull")) {
            return;
        }

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            var aim = field.GetValue(action) switch {
                FsmGameObject value => value,
                FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } pair => pair.GameObject,
                _ => null
            };
            if (aim is { UseVariable: true } && names.Contains(aim.Name)) {
                asked.Add(aim.Name);
            }
        }
    }

    /// <summary>
    /// Makes the entity a host entity if the client user became the scene host.
    /// </summary>
    public void MakeHost(uint sceneHostEpoch) {
        // The copy plays the end of the boss for the local player by itself, which takes them out of the room, and the
        // scene host has gone on to the end of its own. Taken over, the room's own boss would go on from where the
        // scene host's was instead: into the memory at once, from the middle of the binding (RunEachGamePart).
        if (_runHereForGood) {
            SSMP.Logging.Logger.Info($"Not taking over entity {Id}, whose copy plays its end for the local player");
            return;
        }

        // A talk of the local player with the copy ends here: the room's own creature goes on from where the scene
        // host's was, and the copy that the talk ran on is put away
        EndTalkHere(null);

        // And from what the scene host last sent of it, with all that the copy was behind with taken in first
        CatchUpWithWhatCameSince("this game takes over the room");

        ResetAnticipation();
        ForgetPosePackets();

        // If the client object is null, we don't have to care about doing anything for the host object anymore
        if (Object.Client == null) {
            if (Object.Host != null) {
                Object.Host.SetActive(false);
            }

            _isControlled = false;
            SaveWhereItRuns(copyRuns: false);

            foreach (var component in _components.Values) {
                component.IsControlled = false;
                component.InitializeHost(sceneHostEpoch);
            }

            return;
        }

        // What the scene host sent of a move that the copy plays by itself and that still waits for the copy goes to
        // it now, while it takes such things in: the room's own FSM goes on from where the scene host's was
        // (ResumeState) without doing again what that did on its way there (TakeWhatWaitsInTheMove)
        TakeWhatWaitsInTheMove();

        // A catch of the local player that the copy plays by itself goes on in the room's own creature from where the
        // copy has got to in it, with what the copy's FSM holds: it is the local player's game's (D35), and the scene
        // host's FSM was never sent it if nobody was in the room to be sent it, or did not take it. Gone on from the
        // state that the scene host last said, the room's own creature never let go of the player that the copy left
        // to it (StopRunningHere below), who stayed hidden and without control
        if (PlaysACatchByItself && _runHere != null) {
            _fsmSnapshots[_runHereIndex] = TakeSnapshot(_runHere);
            SSMP.Logging.Logger.Info(
                $"Entity {Id} goes on from '{_runHere.ActiveStateName}' of '{_runHere.FsmName}', where its copy " +
                "plays a catch of the local player by itself"
            );
        }

        // Make sure that the sprite animator doesn't play the default clip after enabling the object
        if (_animator.Host != null) {
            _animator.Host.playAutomatically = false;
        }

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];

            // The other game never said anything about it, and what it does is about this game: it starts over,
            // looking its room up afresh, when the object is switched on
            if (IsRunByEachGame(fsm)) {
                continue;
            }

            var snapshot = _fsmSnapshots[fsmIndex];

            // Force initialize the host FSM, since it might have been disabled before initializing. Only the setting
            // up it never did: the other game's copy has been hiding, showing and moving this creature all along, and
            // doing a first state's hiding again made it invisible for both players while it went on fighting
            EntityInitializer.InitializeFsm(fsm, takingOver: true, currentState: snapshot.CurrentState);

            for (var i = 0; i < snapshot.Floats.Length; i++) {
                fsm.FsmVariables.FloatVariables[i].Value = snapshot.Floats[i];
            }

            for (var i = 0; i < snapshot.Ints.Length; i++) {
                fsm.FsmVariables.IntVariables[i].Value = snapshot.Ints[i];
            }

            for (var i = 0; i < snapshot.Bools.Length; i++) {
                fsm.FsmVariables.BoolVariables[i].Value = snapshot.Bools[i];
            }

            for (var i = 0; i < snapshot.Strings.Length; i++) {
                fsm.FsmVariables.StringVariables[i].Value = snapshot.Strings[i];
            }

            for (var i = 0; i < snapshot.Vector2s.Length; i++) {
                fsm.FsmVariables.Vector2Variables[i].Value = snapshot.Vector2s[i];
            }

            for (var i = 0; i < snapshot.Vector3s.Length; i++) {
                fsm.FsmVariables.Vector3Variables[i].Value = snapshot.Vector3s[i];
            }

            FillEmptyPlayerVariables(fsm);
        }

        GiveFurmItsCorpse(Object.Host, _fsms.Host);

        // Only now to where the copy stands. The setting up above is done where the room put the creature, as in a
        // game where it started with the room: a creature that lets go of the markers it hides at, so that they stay
        // where the room has them, let them go wherever the copy had run to, and hid beside itself after
        if (_hasParent) {
            Object.Host.transform.localPosition = _lastPosition = Object.Client.transform.localPosition;
            Object.Host.transform.localScale = _lastScale = Object.Client.transform.localScale;
        } else {
            // Where the copy stands is where the room's own creature must stand. Worked out by hand from the position
            // of its parent alone, this left out the parent's scale: a crawler on a platform scaled a little narrower
            // was put down almost half a unit from the ledge it had been crawling on, and circled in the air after.
            Object.Host.transform.position = Object.Client.transform.position;
            _lastPosition = Object.Host.transform.position;

            // Since the scale of the client object is the entire scale we have and the host object scale can be in a
            // hierarchy, we need to calculate what the new local scale of the host will be to match the client scale
            var clientScale = Object.Client.transform.localScale;
            var hostLocalScale = Object.Host.transform.localScale;
            var hostLossyScale = Object.Host.transform.lossyScale;

            var newScaleX = hostLocalScale.x == 0 || hostLossyScale.x == 0
                ? 0f
                : clientScale.x / (hostLossyScale.x / hostLocalScale.x);
            var newScaleY = hostLocalScale.y == 0 || hostLossyScale.y == 0
                ? 0f
                : clientScale.y / (hostLossyScale.y / hostLocalScale.y);
            var newScaleZ = hostLocalScale.z == 0 || hostLossyScale.z == 0
                ? 0f
                : clientScale.z / (hostLossyScale.z / hostLocalScale.z);

            Object.Host.transform.localScale = _lastScale = new Vector3(newScaleX, newScaleY, newScaleZ);
        }

        // Which FSMs were given the state the other game's copy was in, so that switching the object on below does
        // not start just those over
        var resumed = new bool[_fsms.Host.Count];

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            var snapshot = _fsmSnapshots[fsmIndex];
            if (IsRunByEachGame(fsm)) {
                continue;
            }

            // Before setting the state, we replace the actions of the to-be state to only include the ones that
            // should be executed again (including actions with "everyFrame" on true or that continuously check
            // collisions for example).
            if (string.IsNullOrEmpty(snapshot.CurrentState)) {
                continue;
            }

            var state = fsm.GetStateOrNull(snapshot.CurrentState);
            if (state == null) {
                continue;
            }

            ResumeState(fsm, state);
            resumed[fsmIndex] = true;
        }

        // The body is left the kind it is, which is the kind the other game last said the creature left it as
        // (BodyTypeComponent). Making every body move by physics here pushed a crawler that is built to hug the
        // walls it crawls on away from them.

        _isControlled = false;

        foreach (var component in _components.Values) {
            component.IsControlled = false;
        }

        if (_animator.Client != null) {
            var currentClip = _animator.Client.CurrentClip;
            if (currentClip != null) {
                var clientAnimation = currentClip.name;
                var wrapMode = currentClip.wrapMode;

                LateUpdateAnimation(_animator.Host, clientAnimation, wrapMode);
            }
        }

        TakeTintFromCopy();

        // How the copy was moving by itself is taken before its replays are stopped and it is switched off, for the
        // room's own object to carry on with (OwnMotionComponent)
        if (_components.TryGetValue(EntityComponentType.OwnMotion, out var ownMotion)) {
            ((OwnMotionComponent) ownMotion).TakeMotionFromCopy();
        }

        // A player that the copy holds stays held by the room's own creature, which goes on from there
        StopRunningHere(letGoOfThePlayer: false);
        EntityFsmActions.LeaveStatesOf(_fsms.Client);

        // Not from a copy that is off already, like one that died: what it dropped as it went stays, as it does in the
        // room's own creature's game, which never let go of anything of its own in its place
        if (Object.Client.activeSelf) {
            HandOverWhatTheCopyLetGo();
            EntityFsmActions.SwitchOffWhatTheCopyLetGo(Object.Client, Object.Host, _madeWithCopy);
        }

        // What the copy kept in the save goes to the room's own creature, which saves it from now on
        HandSaveToTheRoom();
        SaveWhereItRuns(copyRuns: false);

        var clientActive = Object.Client.activeSelf;
        _sceneHostHasItOn = false;
        Object.Client.SetActive(false);
        SwitchOnWithoutStartingOver(clientActive, resumed);
        SayWhatWasTakenOver();

        // Said as this game takes the creature over, as it is when this game settles to run the room
        // (InitializeHost): the server kept what the game that ran it before said, and gave that to whoever walked in
        // next. Flyers that were switched off in both games came on for a player who walked in after the room changed
        // hands, as the server still had them on (USER 10-24 "凭空多出来了一个怪")
        _lastIsActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;
        _netClient.UpdateManager.UpdateEntityIsActive(Id, _lastIsActive);

        foreach (var component in _components.Values) {
            component.InitializeHost(sceneHostEpoch);
        }
    }

    /// <summary>
    /// Events that the FSMs of this entity send themselves when the player touches it, or null for none.
    /// </summary>
    private HashSet<string>? _touchEvents;

    /// <summary>
    /// What a cast of the body of an entity carried on after an input found on the way (see <see cref="CarryOn"/>).
    /// </summary>
    private static readonly RaycastHit2D[] StrikeCastHits = new RaycastHit2D[8];

    /// <summary>
    /// How far short of the room an entity carried on after an input stops, so that it is not left touching it.
    /// </summary>
    private const float StrikeCastSkin = 0.02f;

    /// <summary>
    /// Raised on a scene client when its player touched the copy of an entity, or one of the copy's parts caught them
    /// or a thing of theirs: the entity, the index of the FSM, the event that the FSM is sent for it, for a catch what
    /// the part set on the FSM along with it (null for a touch), and whether the part that told it grabbed the player
    /// themselves (see <see cref="HearCopyTold"/>). What the event leads to is played on the copy at once where the
    /// entity or the catch says so (see <see cref="PlayHere"/>) and sent to the scene host.
    /// </summary>
    public static event Action<Entity, byte, string, ToldValues?, bool>? CopyTouchedLocalPlayer;

    /// <summary>
    /// The events with which the game's catching parts - a blade, a claw, a coil that holds the player for a string of
    /// blows - tell the creature they belong to that they caught the player, and which start its combo. The strands of
    /// the boss at the end of the second act tell it from the room that they hang in.
    /// </summary>
    public static readonly HashSet<string> CatchEvents = ["MULTI HIT CONNECT", "HORNET CAUGHT"];

    /// <summary>
    /// The entities, by the object of their copy (see <see cref="OnBroadcastToObject"/>).
    /// </summary>
    private static readonly Dictionary<GameObject, Entity> EntitiesByCopy = new();

    /// <summary>
    /// The entities, by the room's own object of each.
    /// </summary>
    private static readonly Dictionary<GameObject, Entity> EntitiesByRoomObject = new();

    /// <summary>
    /// Whether an object, the room's own of a creature or its copy, is a creature of its own, whose copy is put where
    /// the creature is said to be and is seen to go at the speed that shows (PredictiveInterpolation), rather than a
    /// part of another creature, which the copy of that one carries.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    internal static bool IsACreatureOfItsOwn(GameObject gameObject) =>
        (EntitiesByRoomObject.TryGetValue(gameObject, out var entity) ||
         EntitiesByCopy.TryGetValue(gameObject, out entity)) && !entity._hasParent;

    /// <summary>
    /// What a replay that puts an object under a parent - one of the room's own objects, or none for the top of its
    /// scene - is to put there: the object itself, or for the copy of a creature, the room's own creature, as the scene
    /// host's creature put itself there, while the copy stays at the top of its scene. Null when nothing is to be put
    /// anywhere: the copy's first states set up, which say nothing of where the scene host's creature is now.
    ///
    /// Rooms count what is under their own objects. A fight counts the husks in the folder they come back to as they
    /// fall, and goes on once all four are back; the husks leave the folder as they come in. Here the room's own husks
    /// slept in the folder all along, while the copies were put in and taken out: the folder never held four at the
    /// right time, so this game's fight never went on to its next part, nor to anything after it (USER 10-27: "转阶段
    /// 出场的很慢", "是清完小怪还要等很久"). Now the room's own creature comes and goes in this game as the scene host's
    /// does in its own, and the room counts the same in both. The copy is carried to where it is told it is, in the
    /// world, from the top of its scene; one put under something of the room before is brought back up.
    /// </summary>
    /// <param name="gameObject">The object the replay puts somewhere.</param>
    /// <param name="parent">Where it puts it, or null for the top of its scene.</param>
    /// <param name="live">Whether the replay is of what the scene host's creature did just now, rather than of the
    /// first states of the copy as it is set up.</param>
    internal static GameObject? ObjectToPutUnder(GameObject gameObject, GameObject? parent, bool live) {
        // A copy that hangs under the copy of another creature goes where its own replays say, and so does one put
        // under another creature. A creature that this game took over by now is left where it runs, whatever came late
        // from the game that ran it before.
        if (!EntitiesByCopy.TryGetValue(gameObject, out var entity) || entity._hasParent || !entity._isControlled ||
            parent != null && !EntityFsmActions.IsRoomPart(parent)) {
            return gameObject;
        }

        if (gameObject.transform.parent != null) {
            gameObject.transform.SetParent(null, true);
        }

        if (!live || entity.Object.Host == null) {
            return null;
        }

        // Whether it belongs to a fight goes by where the room has the creature, which is worked out before the room's
        // own creature first goes anywhere else, as it never did before: out of its fight, it would be woken as the
        // local player comes near, outside the rules of fights
        entity.WakesInAFight();

        if (!entity._saidPutUnder) {
            entity._saidPutUnder = true;
            SSMP.Logging.Logger.Info(
                $"[Room parts] The room's own '{entity.Object.Host.name}' ({entity.Id}) goes where the scene host's " +
                $"puts itself, first {(parent == null ? "to the top of its scene" : $"under '{parent.name}'")}, and " +
                "its copy stays at the top (said once)"
            );
        }

        return entity.Object.Host;
    }

    /// <summary>
    /// Whether <see cref="ObjectToPutUnder"/> said in the log that the room's own creature goes where the scene host's
    /// puts itself.
    /// </summary>
    private bool _saidPutUnder;

    /// <summary>
    /// The parent of the room's own creature whose copy an object is, which is where the scene host's creature put
    /// itself (see <see cref="ObjectToPutUnder"/>), for what the copy is asked of its parent.
    /// </summary>
    /// <param name="copy">The object.</param>
    /// <param name="parent">The parent of the room's own creature, or null for none.</param>
    /// <returns>Whether the object is the copy of a creature whose parent is that of the room's own creature.</returns>
    internal static bool TryGetRoomParent(GameObject copy, out Transform? parent) {
        parent = null;
        if (!EntitiesByCopy.TryGetValue(copy, out var entity) || entity._hasParent || entity.Object.Host == null) {
            return false;
        }

        parent = entity.Object.Host.transform.parent;
        return true;
    }

    /// <summary>
    /// Whether an object is the room's own object of an entity or its copy, looked up rather than gone through entity
    /// by entity, for going through a whole room (see ScenePath.FindByUniqueName).
    /// </summary>
    /// <param name="gameObject">The object.</param>
    internal static bool IsEntityObject(GameObject gameObject) {
        return EntitiesByCopy.ContainsKey(gameObject) || EntitiesByRoomObject.ContainsKey(gameObject);
    }

    /// <summary>
    /// The entity whose copy an object is, or is a part of, or null for anything else.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    internal static Entity? FindByCopyPart(GameObject? gameObject) {
        for (var current = gameObject == null ? null : gameObject.transform; current != null; current = current.parent) {
            if (EntitiesByCopy.TryGetValue(current.gameObject, out var entity)) {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// What the game that runs this creature last said of which way it faces (the sign of its x scale), and how long ago,
    /// for the log of what hurt the player (CoopSave.Hurts).
    /// </summary>
    internal string DescribeToldFacing() => _toldFacingAt <= 0f
        ? "never told which way it faces"
        : $"told x scale {(_toldFacing > 0f ? "+" : "-")} {Time.unscaledTime - _toldFacingAt:0.0} s ago";

    /// <summary>
    /// How fast this game moves the copy between the positions it is told, for the same log, or null for a copy that
    /// is not moved that way.
    /// </summary>
    internal Vector3? CopyVelocity => Object.Client != null &&
                                      Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)
        ? interpolation.Velocity
        : null;

    /// <summary>
    /// The same part of the copy of a creature as a part of the room's own creature (see RoomFollowers), or null for
    /// anything that is not under the room's own object of a creature.
    /// </summary>
    /// <param name="part">The part of the room's own creature, or the creature itself.</param>
    internal static Transform? CopyOfRoomPart(Transform part) {
        var path = new List<string>();
        for (var current = part; current != null; current = current.parent) {
            if (EntitiesByRoomObject.TryGetValue(current.gameObject, out var entity)) {
                var copy = entity.Object.Client.transform;
                for (var i = path.Count - 1; i >= 0 && copy != null; i--) {
                    copy = copy.Find(path[i]);
                }

                return copy;
            }

            path.Add(current.name);
        }

        return null;
    }

    /// <summary>
    /// The entity that an object is, or is a part of - the room's own object or the copy - or null for anything else.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    internal static Entity? FindByPart(GameObject? gameObject) {
        for (var current = gameObject == null ? null : gameObject.transform; current != null; current = current.parent) {
            if (EntitiesByCopy.TryGetValue(current.gameObject, out var entity) ||
                EntitiesByRoomObject.TryGetValue(current.gameObject, out entity)) {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an FSM is one of a creature's own that this game runs for every game: an FSM of the room's own object of
    /// an entity whose scene host this game is, that is not run by each game (see <see cref="IsRunByEachGame"/>), or
    /// one of a creature that every game runs by itself, in the scene host's game (see OwnCreatures.RunsHere). What
    /// such an FSM decides, the other games see the creature do.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    internal static bool RunsHere(PlayMakerFSM? fsm) {
        return fsm != null &&
               (FindByPart(fsm.gameObject) is { _isSceneHostDetermined: true, _isControlled: false } entity &&
                entity._fsms.Host.Contains(fsm) && !entity.IsRunByEachGame(fsm) ||
                OwnCreatures.RunsHere(fsm.gameObject));
    }

    /// <summary>
    /// Whether this game runs the creature that an object is a part of: the game of the scene host, once that is
    /// settled, where the creature's own FSMs run (see <see cref="RunsHere"/>).
    /// </summary>
    /// <param name="part">The creature or one of its parts.</param>
    internal static bool RunsCreatureHere(GameObject? part) {
        return part != null && (FindByPart(part) is { _isSceneHostDetermined: true, _isControlled: false } ||
                                OwnCreatures.RunsHere(part));
    }

    /// <summary>
    /// Whether an FSM is one of those of this entity that only the game of the scene host runs: an FSM of the creature
    /// itself, on the room's own object or on the copy, that is not run by each game (see
    /// <see cref="IsRunByEachGame"/>). What such an FSM opens - a line, a prompt - opens in that game alone.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    internal bool IsRunBySceneHostAlone(PlayMakerFSM? fsm) {
        return fsm != null && (_fsms.Host.Contains(fsm) || _fsms.Client.Contains(fsm)) && !IsRunByEachGame(fsm);
    }

    /// <summary>
    /// The hook that holds copies within their bounds in the space the bounds are kept in (see
    /// <see cref="OnConstrainLateUpdate"/>), put in place with the first copy that needs it.
    /// </summary>
    private static Hook? _constrainHook;

    /// <summary>
    /// Whether <see cref="_constrainHook"/> was looked for, so that a game without the method says so only once.
    /// </summary>
    private static bool _constrainHookTried;

    /// <summary>
    /// Holds the copy of a creature within the bounds its game holds the room's own creature in, in the space they are
    /// kept in. Some creatures are held between bounds kept in the space of what they sit under in the room - the
    /// fight they belong to - and a copy sits under nothing, so the same bounds held it in the world instead: a
    /// creature whose fight is far from the corner of the room was put back at the corner every frame, out of sight,
    /// while what it threw still came from where it really was (USER 10-10, "刚刚有小怪我这里看不到，但是投的针能投到我",
    /// "竞技场的怪我能看到一部分"). Done as the game does it (ConstrainPosition.LateUpdate), only through what the room's
    /// own creature sits under; everything else is held by the game itself.
    /// </summary>
    private static void OnConstrainLateUpdate(Action<ConstrainPosition> orig, ConstrainPosition self) {
        if (!self.localSpace || !EntitiesByCopy.TryGetValue(self.gameObject, out var entity) || entity._hasParent ||
            entity.Object.Host == null || entity.Object.Host.transform.parent is not { } space) {
            orig(self);
            return;
        }

        var transform = self.transform;
        var position = space.InverseTransformPoint(transform.position);
        var constrained = false;
        if (self.constrainX) {
            if (position.x < self.xMin) {
                position.x = self.xMin;
                constrained = true;
            } else if (position.x > self.xMax) {
                position.x = self.xMax;
                constrained = true;
            }
        }

        if (self.constrainY) {
            if (position.y < self.yMin) {
                position.y = self.yMin;
                constrained = true;
            } else if (position.y > self.yMax) {
                position.y = self.yMax;
                constrained = true;
            }
        }

        if (!constrained || Time.timeScale <= Mathf.Epsilon) {
            return;
        }

        transform.position = space.TransformPoint(position);
        if (self.cutVelocityOnConstrain && self.rb != null) {
            self.rb.linearVelocity = Vector2.zero;
        }

        self.OnConstrained?.Invoke();
    }

    /// <summary>
    /// The hook that hears events sent to the objects of copies, put in place with the first entity.
    /// </summary>
    private static Hook? _broadcastHook;

    /// <summary>
    /// The hook that hears events sent by name to one FSM of the objects of copies, put in place with the first entity.
    /// </summary>
    private static Hook? _sendToFsmHook;

    /// <summary>
    /// Whether <see cref="_sendToFsmHook"/> was looked for, so that a game without the method says so only once.
    /// </summary>
    private static bool _sendToFsmHookTried;

    /// <summary>
    /// The hook that notes which FSM a collider is entering the trigger of (see <see cref="_triggeredFsm"/>), put in
    /// place with the first entity.
    /// </summary>
    private static Hook? _triggerEnterHook;

    /// <summary>
    /// The FSM that a collider is entering the trigger of right now, while the FSM does what that sets off, or null.
    /// The collider it keeps as the one that set it off stays there after that, until the next one enters.
    /// </summary>
    private static HutongGames.PlayMaker.Fsm? _triggeredFsm;

    /// <summary>
    /// The events with which the game grabs the player: holds them, stuns them and hides them, until the creature that
    /// grabbed them lets go.
    /// </summary>
    private static readonly HashSet<string> GrabEvents = ["HERO GRAB", "HERO GRAB VULNERABLE"];

    /// <summary>
    /// Whether each state of the FSMs of creatures and their parts grabs the player, found the first time it is asked
    /// (see <see cref="GrabsThePlayerIn"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<FsmState, StrongBox<bool>> GrabbingStates = new();

    /// <summary>
    /// The fields of each kind of action that hold the name of an event or an event, by type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> EventNameFields = new();

    /// <summary>
    /// The local player's character and the collider of their hit box, found once for each character.
    /// </summary>
    private static (HeroController Hero, Collider2D? Box)? _heroBox;

    /// <summary>
    /// Makes the copy of this entity answer the local player touching it, the way the entity itself answers its own
    /// player. The copy runs none of its FSMs, and in the game that does, the player of this game is only a figure
    /// that nothing can touch: a rock that hit the player of a scene client fell on through them. With this, the
    /// game of the player who was touched plays what the event leads to at once (see <see cref="PlayHere"/>) and the
    /// scene host plays it too - the way a hit is played where it lands and sent on.
    /// </summary>
    /// <param name="events">The events that the FSMs send themselves when the player touches the entity.</param>
    public void ListenForTouches(IEnumerable<string> events) {
        _touchEvents = new HashSet<string>(events);

        if (Object.Client == null) {
            return;
        }

        var listener = Object.Client.GetComponent<TouchListener>() ?? Object.Client.AddComponent<TouchListener>();
        listener.Touched += OnCopyTouched;
    }

    /// <summary>
    /// Says that the local player touched the copy, if the state its FSM is in - its own while it runs here, the scene
    /// host's otherwise - leads anywhere on one of the touch events.
    /// </summary>
    /// <param name="other">The collider that started touching the copy.</param>
    private void OnCopyTouched(Collider2D other) {
        if (!_isControlled || _touchEvents == null || !IsLocalPlayer(other)) {
            return;
        }

        for (var fsmIndex = 0; fsmIndex < _fsms.Client.Count; fsmIndex++) {
            if (StateOfCopy(_fsms.Client[fsmIndex]) is not { } state) {
                continue;
            }

            foreach (var transition in state.Transitions) {
                if (_touchEvents.Contains(transition.EventName) && transition.ToFsmState != null) {
                    CopyTouchedLocalPlayer?.Invoke(this, (byte) fsmIndex, transition.EventName, null, false);
                    return;
                }
            }
        }
    }

    /// <summary>
    /// The state that an FSM of the copy is in: its own while it runs here, the one the scene host says otherwise.
    /// </summary>
    private FsmState? StateOfCopy(PlayMakerFSM? fsm) {
        return fsm != null &&
               (fsm == _runHere ? fsm.ActiveStateName : EntityFsmActions.HostStateOf(fsm.Fsm)) is { } stateName
            ? fsm.Fsm.GetState(stateName)
            : null;
    }

    /// <summary>
    /// Hook for an FSM sending an event to the FSMs of an object, which hears one of the parts of a copy catching the
    /// local player or a thing of theirs or struck by them (see <see cref="HearCopyTold"/>), and a part of the room's
    /// own creature struck by them while it holds another player (see <see cref="HearRoomPartStruck"/>).
    /// </summary>
    private static void OnBroadcastToObject(
        Action<HutongGames.PlayMaker.Fsm, GameObject, FsmEvent, FsmEventData, bool, bool> orig,
        HutongGames.PlayMaker.Fsm self,
        GameObject go,
        FsmEvent fsmEvent,
        FsmEventData eventData,
        bool sendToChildren,
        bool excludeSelf
    ) {
        if (go != null && fsmEvent != null) {
            GoAfterGrabbedPlayer(self, go, null);
        }

        orig(self, go, fsmEvent, eventData, sendToChildren, excludeSelf);

        if (go != null && fsmEvent != null) {
            HearCopyTold(self, go, null, fsmEvent.Name);
            HearRoomPartStruck(self, go, null, fsmEvent.Name);
        }
    }

    /// <summary>
    /// Hook for an FSM sending an event to the FSM of an object that has a given name, which hears one of the parts of a
    /// copy catching the local player or a thing of theirs or struck by them (see <see cref="HearCopyTold"/>), and a
    /// part of the room's own creature struck by them while it holds another player (see
    /// <see cref="HearRoomPartStruck"/>). A tendril tells the creature it grows from by the name of its FSM.
    /// </summary>
    private static void OnSendToFsmOnObject(
        Action<HutongGames.PlayMaker.Fsm, GameObject, string, FsmEvent> orig,
        HutongGames.PlayMaker.Fsm self,
        GameObject go,
        string fsmName,
        FsmEvent fsmEvent
    ) {
        if (go != null && fsmEvent != null) {
            GoAfterGrabbedPlayer(self, go, fsmName);
        }

        orig(self, go, fsmName, fsmEvent);

        if (go != null && fsmEvent != null) {
            HearCopyTold(self, go, fsmName, fsmEvent.Name);
            HearRoomPartStruck(self, go, fsmName, fsmEvent.Name);
        }
    }

    /// <summary>
    /// Has a creature whose own part is telling it that it grabbed the local player go after them, before the creature
    /// takes the grab (see <see cref="GamePatcher.GoAfterGrabbed"/>): in the game that runs it, and on a copy that
    /// plays the catch here. A part grabs this game's player alone, as the partner's figure touches nothing (see
    /// <see cref="GrabsThePlayer"/>). Left to the nearest player it noticed, the catch went to the partner's figure
    /// where that stood nearer to the creature's body than the player at the end of its tendril: the scene host's
    /// player was held while the tendril pulled the partner's figure up, and the partner's game, which plays what the
    /// scene host's creature does, showed them hanging from it where they stood free (USER 11-08,
    /// "我看到有个我的大黄蜂定格在被藤蔓抓上去的样子，但是实际上我并没有被抓").
    /// </summary>
    /// <param name="sender">The FSM that tells the creature.</param>
    /// <param name="target">The object that it tells.</param>
    /// <param name="fsmName">The name of the FSM of the object that it tells, or null for all of them.</param>
    private static void GoAfterGrabbedPlayer(HutongGames.PlayMaker.Fsm sender, GameObject target, string? fsmName) {
        if (sender.Owner is not PlayMakerFSM { enabled: true } || sender.GameObject is not { } part ||
            !part.transform.IsChildOf(target.transform) || !GrabsThePlayer(sender) ||
            HeroController.SilentInstance is not { } hero) {
            return;
        }

        // The creature itself watches a grab box of its own and tells the FSM that carries the player off by its name
        var grabbed = part == target
            ? !string.IsNullOrEmpty(fsmName) && fsmName != sender.Name && TouchesWhatItWatches(sender)
            : TouchesTheLocalPlayer(part);
        if (grabbed) {
            GamePatcher.GoAfterGrabbed(target, hero.gameObject);
        }
    }

    /// <summary>
    /// Hears an FSM that runs in this game telling the copy of an entity an event, as a part of the creature does once
    /// it caught something: the local player, which the game's catching parts say with <see cref="CatchEvents"/>, or
    /// which a part that grabs the player tells from where it is touching them (see <see cref="GrabsThePlayer"/>) - a
    /// tendril that reels them in, a charge that seizes them to drain their silk, the grab box of a creature that
    /// pounces on them whole and carries them off - or a thing of theirs that the game marks for catching (see
    /// <see cref="IsCatchableThingOfTheLocalPlayer"/>); or that the local player struck the part (see
    /// <see cref="OnCopyPartStruck"/>). The part runs by itself in this game, and did to what it caught or felt all
    /// that it does to it, but the copy's own FSMs are switched off and did not hear it: the player's flier that a
    /// tendril took simply was gone, and the creature never ate it in either game; a player that a charge seized was
    /// held, hidden, for good. An FSM that is switched off only sends what the scene host's game did, replayed on it.
    /// </summary>
    /// <param name="sender">The FSM that sends the event.</param>
    /// <param name="target">The object that it sends the event to.</param>
    /// <param name="fsmName">The name of the FSM of the object that it sends the event to, or null for all of them.
    /// </param>
    /// <param name="eventName">The event.</param>
    private static void HearCopyTold(
        HutongGames.PlayMaker.Fsm sender,
        GameObject target,
        string? fsmName,
        string eventName
    ) {
        if (sender.Owner is not PlayMakerFSM { enabled: true } || !EntitiesByCopy.TryGetValue(target, out var entity)) {
            return;
        }

        if (CatchEvents.Contains(eventName)) {
            entity.OnCopyCaught(sender, fsmName, eventName, false);
            return;
        }

        // Anything else counts only from a part of the copy itself, which caught it here: whatever else tells the
        // creature something about the player or their things does so in the scene host's game as well
        if (sender.GameObject is not { } part || !part.transform.IsChildOf(target.transform)) {
            return;
        }

        // Or from a part through which the local player talks to the creature, whose talk ends by telling the creature
        // to go on from it, like the knight asked to spar (see Entity.HandOver)
        if (part != target && IsInTalkPart(part, target)) {
            entity.OnCopyToldByTalk(fsmName, eventName);
            return;
        }

        // Or from an FSM of the copy itself that runs here, which only one that each game runs by itself does
        // (EntityRegistryEntry.EachGameFsms): what heard a sign of the local player and tells the creature what to make
        // of it, or what watches the grab box of a creature that pounces on the player whole and tells the FSM that
        // carries them off, by its name. That one grabs nobody itself - that FSM does, once it takes the grab - so a
        // grab that no FSM of the copy takes leaves nobody to let go.
        if (part == target) {
            if (OwnSign is { } sign && sender.Owner is PlayMakerFSM listener && entity.IsRunByEachGame(listener) &&
                ListensFor(sender, sign)) {
                entity.OnCopyHeardOwnSign(fsmName, eventName, sign);
                return;
            }

            if (!string.IsNullOrEmpty(fsmName) && fsmName != sender.Name && !entity.PlaysACombo &&
                GrabsThePlayer(sender) && TouchesWhatItWatches(sender)) {
                entity.OnCopyCaught(sender, fsmName, eventName, true);
            }

            return;
        }

        // A thing counts only while it is entering the part, the collider that the part keeps as the one that set it
        // off being that thing's; the one that set it off last stays there after. So does a strike of theirs that the
        // part felt, unless the part grabs them. What the parts say while the copy plays the combo of a catch of the
        // local player is part of that combo.
        if (sender == _triggeredFsm && IsCatchableThingOfTheLocalPlayer(sender.TriggerCollider2D)) {
            entity.OnCopyCaught(sender, fsmName, eventName, false);
        } else if (!entity.PlaysACombo && GrabsThePlayer(sender) && TouchesTheLocalPlayer(part)) {
            // Nothing goes on with a catch that no FSM of the copy can take from where it is: the part waits for the
            // creature to set it again (see SetThePartAgain), and a part that grabs the player itself before it tells
            // the creature lets them go at once
            if (!entity.OnCopyCaught(sender, fsmName, eventName, true)) {
                entity.SetThePartAgainLater(sender, fsmName, eventName);
                if (!AnyLeadsACatch()) {
                    EntityFsmActions.LetGoOfTheHeldLocalPlayer(
                        $"no FSM of the copy of entity {entity.Id} takes '{eventName}'"
                    );
                }
            }
        } else if (sender == _triggeredFsm && IsStrikeOfTheLocalPlayer(sender.TriggerCollider2D)) {
            entity.OnCopyPartStruck(fsmName, eventName);
        }
    }

    /// <summary>
    /// Takes it that a part of the copy caught the local player or a thing of theirs and told the copy so. In the game
    /// that runs the creature, its FSM goes from there into what it does with the catch - the combo that holds the
    /// player and strikes them, the maw that a tendril reels a thing into; here the part held the player while the copy
    /// flew on, or took the thing and the copy never moved. Each FSM of the copy that goes anywhere on the event from
    /// the state it is in is played as a catch: at once here, where the catch is theirs, and on the scene host with
    /// what the part set on that FSM along with the event (see <see cref="PlayHere"/>).
    /// </summary>
    /// <param name="sender">The FSM of the part.</param>
    /// <param name="fsmName">The name of the FSM that the part told, or null for all of them.</param>
    /// <param name="eventName">The event with which the part told the copy.</param>
    /// <param name="grabbedThePlayer">Whether the part caught the player themselves - grabbed them, or caught them for
    /// the creature as a part of the room does (see HearRoomPartCatchOnCopy) - rather than being one that names its
    /// catch or having caught a thing of theirs: what the copy can't play of it goes nowhere.</param>
    /// <returns>Whether any FSM of the copy took the event.</returns>
    private bool OnCopyCaught(HutongGames.PlayMaker.Fsm sender, string? fsmName, string eventName, bool grabbedThePlayer) {
        if (!_isControlled || Object.Client == null) {
            return false;
        }

        var taken = false;

        for (var fsmIndex = 0; fsmIndex < _fsms.Client.Count; fsmIndex++) {
            var fsm = _fsms.Client[fsmIndex];
            if (!CopyFsmTakes(fsm, fsmName, eventName)) {
                continue;
            }

            taken = true;
            CopyTouchedLocalPlayer?.Invoke(
                this, (byte) fsmIndex, eventName, ToldValues.From(sender, Object.Client, fsm), grabbedThePlayer
            );
        }

        return taken;
    }

    /// <summary>
    /// Whether an FSM of the copy takes an event that a part told the FSM of the given name, or all of them, from the
    /// state it is in (see <see cref="StateOfCopy"/>). One that runs by itself on the copy heard the event already.
    /// </summary>
    private bool CopyFsmTakes(PlayMakerFSM? fsm, string? fsmName, string eventName) {
        return fsm != null && !fsm.enabled && (string.IsNullOrEmpty(fsmName) || fsm.FsmName == fsmName) &&
               StateOfCopy(fsm) is { } state && EntityFsmActions.FindTransition(fsm.Fsm, state, eventName) != null;
    }

    /// <summary>
    /// A part of the copy whose grab of the local player no FSM of the copy took, with the state it waits in for the
    /// creature to set it again, the FSM it told and the grab; or null (see <see cref="SetThePartAgain"/>).
    /// </summary>
    private (HutongGames.PlayMaker.Fsm Part, FsmState Waits, string? FsmName, string Event)? _partToSetAgain;

    /// <summary>
    /// Notes a part of the copy whose grab of the local player no FSM of the copy took, to be set again once one takes
    /// it (see <see cref="SetThePartAgain"/>).
    /// </summary>
    /// <param name="part">The FSM of the part.</param>
    /// <param name="fsmName">The name of the FSM that the part told, or null for all of them.</param>
    /// <param name="eventName">The grab.</param>
    private void SetThePartAgainLater(HutongGames.PlayMaker.Fsm part, string? fsmName, string eventName) {
        _partToSetAgain = (part, part.ActiveState, fsmName, eventName);
        SSMP.Logging.Logger.Info(
            $"[Catches] No FSM of the copy of entity {Id} takes '{eventName}' of '{part.GameObjectName}', which " +
            $"waits in '{part.ActiveStateName}' until the copy can take it"
        );
    }

    /// <summary>
    /// Sets a part of the copy again whose grab of the local player no FSM of the copy took, as soon as one takes such
    /// a grab (see <see cref="_partToSetAgain"/>): the part goes on from where it waits by the one way out of there,
    /// as the creature sends it in the game itself once it is through with a catch, and its own trigger looks for the
    /// player afresh, as the game itself has it. In the game itself a creature that a part tells of a grab is always
    /// where it takes it, and a part waits for the creature to set it again; a copy that the scene host showed
    /// elsewhere, or that played a move by itself, could not take it, and the part waited for good. The tendril of a
    /// vine that the copy's own move put back grabbed the player standing under it at once, while the copy still
    /// waited at the end of the move, and the vine never caught that player again until the scene host's vine caught
    /// the other one (USER 11-14 "我朋友被抓过，然后我就没法被抓", "我做场景主机就可以"). A part that the creature or
    /// its own FSM set again meanwhile is left be, as is one that goes on by itself or waits for more than one thing.
    /// </summary>
    private void SetThePartAgain() {
        if (_partToSetAgain is not { } waiting) {
            return;
        }

        if (waiting.Part.ActiveState != waiting.Waits) {
            _partToSetAgain = null;
            return;
        }

        if (!_fsms.Client.Exists(fsm => CopyFsmTakes(fsm, waiting.FsmName, waiting.Event))) {
            return;
        }

        _partToSetAgain = null;
        if (waiting.Waits.Transitions is not [{ FsmEvent: { } again }] || again == FsmEvent.Finished) {
            SSMP.Logging.Logger.Info(
                $"[Catches] The copy of entity {Id} takes '{waiting.Event}' again, but " +
                $"'{waiting.Part.GameObjectName}' waits in '{waiting.Waits.Name}' for what the copy can't tell it"
            );
            return;
        }

        SSMP.Logging.Logger.Info(
            $"[Catches] The copy of entity {Id} takes '{waiting.Event}' again, so '{waiting.Part.GameObjectName}' is " +
            $"set again from '{waiting.Waits.Name}' with '{again.Name}'"
        );
        waiting.Part.Event(again);
    }

    /// <summary>
    /// Hook for a collider entering the trigger of an FSM, which notes the FSM while it does what that sets off (see
    /// <see cref="_triggeredFsm"/>).
    /// </summary>
    private static void OnFsmTriggerEnter2D(
        Action<HutongGames.PlayMaker.Fsm, Collider2D> orig,
        HutongGames.PlayMaker.Fsm self,
        Collider2D other
    ) {
        var outer = _triggeredFsm;
        var from = self.ActiveState;
        _triggeredFsm = self;
        try {
            orig(self, other);
        } finally {
            _triggeredFsm = outer;
        }

        SayTouchOfCopyGrabber(self, other, from);
    }

    /// <summary>
    /// Says in the log that the local player came into a part of a copy that grabs the player, with the state its FSM
    /// went to from where it was, whether the game lets the player be grabbed, and where the scene host has the
    /// creature's own FSMs. A tendril of a copy that never took a scene client standing in it, while it took the scene
    /// host's player every time, left nothing in the log to tell why (USER 11-08,
    /// "场景主机碰得到，客机碰不到，后来我当场景主机就能碰到了").
    /// </summary>
    /// <param name="fsm">The FSM whose trigger was come into.</param>
    /// <param name="other">What came into it.</param>
    /// <param name="from">The state the FSM was in before.</param>
    private static void SayTouchOfCopyGrabber(HutongGames.PlayMaker.Fsm fsm, Collider2D other, FsmState? from) {
        if (other == null || HeroController.SilentInstance is not { } hero ||
            !other.transform.IsChildOf(hero.transform) || fsm.GameObject is not { } part ||
            FindByPart(part) is not { _isControlled: true } entity || !Array.Exists(fsm.States, GrabsThePlayerIn)) {
            return;
        }

        var hostStates = string.Join(
            ", ", entity._fsms.Client.Where(copy => copy != null)
                .Select(copy => $"'{copy.FsmName}' in '{entity.StateOfCopy(copy)?.Name}'")
        );
        SSMP.Logging.Logger.Info(
            $"[Catches] The local player came into '{ScenePath.Get(part.transform)}' of the copy of entity " +
            $"{entity.Id}, whose '{fsm.Name}' went from '{from?.Name}' to '{fsm.ActiveState?.Name}'; the game " +
            $"lets them be grabbed: {hero.CanBeGrabbed()}, by a tendril: {hero.CanBeBarnacleGrabbed()}; the scene " +
            $"host has {hostStates}"
        );
    }

    /// <summary>
    /// Whether what set a part off is a thing of the local player that the game marks for catching. The bombs, the
    /// flier, the bola and the like carry a <see cref="CustomTag"/>, by which the parts that catch things - a tendril
    /// that reels them in, a maw that sucks them up - tell what they caught, and which kind of catch it is. Only this
    /// game's player's own things count: those of the partner here are copies, and the partner's game catches the real
    /// ones and says so.
    /// </summary>
    /// <param name="collider">The collider that set the part's FSM off.</param>
    private static bool IsCatchableThingOfTheLocalPlayer(Collider2D? collider) {
        return collider != null && collider.GetComponent<CustomTag>() != null &&
               LocalToolComponent.IsLocalTool(collider.gameObject);
    }

    /// <summary>
    /// Whether what set a part off is a strike of the local player: an attack of theirs on the layer of the players'
    /// attacks - their blade, the harpoon, a tool they threw - and no copy of the partner's, whose game says what
    /// theirs struck (see CoopHits.IsLocalAttack).
    /// </summary>
    /// <param name="collider">The collider that set the part's FSM off.</param>
    internal static bool IsStrikeOfTheLocalPlayer(Collider2D? collider) {
        return collider != null && collider.gameObject.layer == (int) GlobalEnums.PhysLayers.HERO_ATTACK &&
               !RemoteAttackComponent.IsRemoteAttack(collider.gameObject) && CoopHits.IsLocalAttack(collider);
    }

    /// <summary>
    /// Whether an FSM of a part grabs the player with what it tells its creature now: the state it tells it from, or
    /// the one it came there from, asks whether they can be grabbed or names the game's grab (see
    /// <see cref="GrabEvents"/>), itself or in a template it runs. What else the same part tells - a thing it took
    /// from someone - is no grab, nor is anything a part tells that only strikes the player - a blade, a coil - like a
    /// parry: the ones that catch the player for a combo say so by name (<see cref="CatchEvents"/>). The partner's
    /// figure in this game touches nothing (it is on the default layer), so the player such a part grabs here is the
    /// local one.
    /// </summary>
    private static bool GrabsThePlayer(HutongGames.PlayMaker.Fsm fsm) {
        return fsm.ActiveState is { } state && GrabsThePlayerIn(state) ||
               fsm.PreviousActiveState is { } previous && GrabsThePlayerIn(previous);
    }

    /// <summary>
    /// Whether a state of a creature's FSM grabs the player: it asks whether they can be grabbed or names the game's
    /// grab (see <see cref="GrabEvents"/>), itself or in a template it runs, like the one that grabs and hides them,
    /// which picks the name of the grab it sends out of two.
    /// </summary>
    internal static bool GrabsThePlayerIn(FsmState state) {
        if (GrabbingStates.TryGetValue(state, out var known)) {
            return known.Value;
        }

        var grabs = Array.Exists(
            state.Actions,
            action => AsksOrNamesTheGrab(action) ||
                      EntityFsmActions.SubFsmOf(action) is { States: { } states } &&
                      Array.Exists(states, sub => Array.Exists(sub.Actions, AsksOrNamesTheGrab))
        );
        GrabbingStates.Add(state, new StrongBox<bool>(grabs));
        return grabs;

        static bool AsksOrNamesTheGrab(FsmStateAction action) {
            return action.GetType().Name.StartsWith("CanHeroBeGrabbed", StringComparison.Ordinal) ||
                   NamesAGrabEvent(action);
        }
    }

    /// <summary>
    /// Whether an action is given one of the <see cref="GrabEvents"/>, as an event or by its name.
    /// </summary>
    private static bool NamesAGrabEvent(FsmStateAction action) {
        var type = action.GetType();
        if (!EventNameFields.TryGetValue(type, out var fields)) {
            fields = Array.FindAll(
                type.GetFields(BindingFlags.Instance | BindingFlags.Public),
                field => field.FieldType == typeof(FsmString) || field.FieldType == typeof(FsmString[]) ||
                         field.FieldType == typeof(FsmEvent)
            );
            EventNameFields[type] = fields;
        }

        foreach (var field in fields) {
            switch (field.GetValue(action)) {
                case FsmString { Value: { } name } when GrabEvents.Contains(name):
                case FsmEvent { Name: { } eventName } when GrabEvents.Contains(eventName):
                case FsmString[] names when Array.Exists(names, name => name?.Value is { } value && GrabEvents.Contains(value)):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a collider of a part is touching the body or the hit box of the local player right now.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="hitBoxOnly">Whether only the hit box counts, for a part that waits for the hit box by its tag, the
    /// way the game's own trigger of it does: the body of the player does not set it off.</param>
    internal static bool TouchesTheLocalPlayer(GameObject part, bool hitBoxOnly = false) {
        if (HeroController.SilentInstance is not { } hero) {
            return false;
        }

        var (body, box) = CollidersOf(hero);
        foreach (var collider in part.GetComponents<Collider2D>()) {
            if (collider.isActiveAndEnabled && (!hitBoxOnly && Touches(collider, body) || Touches(collider, box))) {
                return true;
            }
        }

        return false;

        static bool Touches(Collider2D collider, Collider2D? other) {
            return other != null && other.isActiveAndEnabled &&
                   (collider.IsTouching(other) || collider.Distance(other).isOverlapped);
        }
    }

    /// <summary>
    /// Whether a part of a creature that hurts the local player would touch their body or their hit box, were the
    /// creature moved by the given amount: a collider that is on, of an object of it whose damager of the player is
    /// on, at its place moved by that much.
    /// </summary>
    /// <param name="creature">The creature.</param>
    /// <param name="by">How far it would be moved.</param>
    public static bool WouldTouchTheLocalPlayer(GameObject creature, Vector2 by) {
        if (HeroController.SilentInstance is not { } hero) {
            return false;
        }

        var (body, box) = CollidersOf(hero);
        foreach (var damager in creature.GetComponentsInChildren<DamageHero>()) {
            if (!damager.enabled || damager.damageDealt <= 0) {
                continue;
            }

            foreach (var collider in damager.GetComponents<Collider2D>()) {
                if (collider.isActiveAndEnabled &&
                    (TouchesMoved(collider, by, body) || TouchesMoved(collider, by, box))) {
                    return true;
                }
            }
        }

        return false;

        // Unity places a collider at a given place by the body that it moves with, and can't place one without a body:
        // the box around such a one, moved, stands for it
        static bool TouchesMoved(Collider2D collider, Vector2 by, Collider2D? other) {
            if (other == null || !other.isActiveAndEnabled) {
                return false;
            }

            var itsBody = collider.attachedRigidbody;
            var otherBody = other.attachedRigidbody;
            if (itsBody == null || otherBody == null) {
                var moved = collider.bounds;
                var with = other.bounds;
                return Mathf.Abs(moved.center.x + by.x - with.center.x) < moved.extents.x + with.extents.x &&
                       Mathf.Abs(moved.center.y + by.y - with.center.y) < moved.extents.y + with.extents.y;
            }

            return Physics2D.Distance(
                collider, (Vector2) itsBody.transform.position + by, itsBody.rotation,
                other, otherBody.position, otherBody.rotation
            ).isOverlapped;
        }
    }

    /// <summary>
    /// The collider of the body of the local player's character and that of their hit box, the latter found once for
    /// each character.
    /// </summary>
    private static (Collider2D? Body, Collider2D? Box) CollidersOf(HeroController hero) {
        if (_heroBox is not { } known || known.Hero != hero) {
            var box = hero.GetComponentInChildren<HeroBox>(true);
            _heroBox = known = (hero, box != null ? box.GetComponent<Collider2D>() : null);
        }

        return (hero.GetComponent<Collider2D>(), known.Box);
    }

    /// <summary>
    /// Whether the local player is touching an object whose trigger an FSM watches right now, for an FSM on the
    /// creature itself (see <see cref="HearCopyTold"/>): its own colliders are its body, and what it grabs the player
    /// with is a box of its own that it watches.
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    private static bool TouchesWhatItWatches(HutongGames.PlayMaker.Fsm fsm) {
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                var type = action.GetType();
                if (type.Name.StartsWith("Trigger2dEvent", StringComparison.Ordinal) &&
                    type.GetField("gameObject", BindingFlags.Instance | BindingFlags.Public)?.GetValue(action) is
                        FsmOwnerDefault watched &&
                    fsm.GetOwnerDefaultTarget(watched) is { } watchedObject && TouchesTheLocalPlayer(watchedObject)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a collider is the body or the hit box of the local player, rather than one of their attacks.
    /// </summary>
    private static bool IsLocalPlayer(Collider2D other) {
        var hero = HeroController.SilentInstance;
        return hero != null && other != null &&
               (other.gameObject == hero.gameObject || other.GetComponent<HeroBox>() != null);
    }

    /// <summary>
    /// Carries the body of the room's own object of the entity on for a while the way the physics would: along at its
    /// speed, falling as its gravity says and turning at its spin. It stops short at the room on the way, which the
    /// partner's copy bumped into rather than went through.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <param name="elapsed">For how long, in seconds.</param>
    private void CarryOn(Rigidbody2D body, float elapsed) {
        var velocity = body.linearVelocity;
        var gravity = body.bodyType == RigidbodyType2D.Dynamic ? Physics2D.gravity * body.gravityScale : Vector2.zero;
        var way = velocity * elapsed + 0.5f * elapsed * elapsed * gravity;

        var distance = way.magnitude;
        if (distance > 0f) {
            var direction = way / distance;
            var hitCount = body.Cast(direction, StrikeCastHits, distance);
            for (var i = 0; i < hitCount; i++) {
                var collider = StrikeCastHits[i].collider;
                if (collider != null && !collider.isTrigger &&
                    collider.gameObject.layer == (int) GlobalEnums.PhysLayers.TERRAIN) {
                    distance = Mathf.Min(distance, Mathf.Max(0f, StrikeCastHits[i].distance - StrikeCastSkin));
                }
            }

            way = direction * distance;
        }

        PlaceBody(body, body.position + way, body.rotation + body.angularVelocity * elapsed);
        body.linearVelocity = velocity + gravity * elapsed;
    }

    /// <summary>
    /// Puts the body of the room's own object of the entity somewhere, the object with it, so that what reads where
    /// the object is before the next step of physics finds it there.
    /// </summary>
    private void PlaceBody(Rigidbody2D body, Vector2 position, float angle) {
        var transform = Object.Host.transform;
        transform.position = new Vector3(position.x, position.y, transform.position.z);

        var eulerAngles = transform.eulerAngles;
        transform.eulerAngles = new Vector3(eulerAngles.x, eulerAngles.y, angle);

        body.position = position;
        body.rotation = angle;
    }

    /// <summary>
    /// Takes the number for something the local player is about to do to this entity before the scene host has heard
    /// of it, and starts waiting for the scene host to say it has taken it in.
    /// </summary>
    /// <returns>The number to send with it.</returns>
    public byte BeginAnticipation() {
        // Zero is kept for "nothing", so the count goes round to one rather than to it
        _nextAnticipation = (byte) (_nextAnticipation == byte.MaxValue ? 1 : _nextAnticipation + 1);
        _outstandingAnticipation = _nextAnticipation;
        _outstandingExpiry = Time.unscaledTime + AnticipationHoldTime;

        return _outstandingAnticipation;
    }

    /// <summary>
    /// Takes the number for a knockback of the local player's that the local game has just played on the copy, as
    /// <see cref="BeginAnticipation"/> does. The scene host's game plays the knockback too, from where it has the
    /// creature, and says where it lands as soon as it starts (CoopHits.ApplyKnockback). What it sends before that was
    /// sent before it heard of the knockback, with nothing of it in it, and the copy follows that as it follows any
    /// positions, smoothed and going on between them, its own knockback drawn on top (<see cref="CarryKnockedHere"/>):
    /// the creature does not stop while it is knocked back. Told where the scene host's knockback lands, the copy goes
    /// there smoothly once its own knockback has played out, and what is sent while the scene host's goes on, with some
    /// of its push in it, waits until it is over (<see cref="TakeWhileKnockedBack"/>). USER 11-06: "主机收到立刻回话，
    /// 带着她那边开始击退的位置，然后我这边按照这个位置把落点算出来，平滑挪到那个位置上"; the scene host's game works the
    /// landing out, as it knows its own knockback. That replaced the count of how far the scene host had pushed the
    /// creature, which the copy took out of every position (71483e3, 5f77ed7): a knockback that took the creature over an
    /// edge in one game and not in the other was found out only once the scene host's knockback was over
    /// ("你是不是把地形想得太简单了").
    /// </summary>
    /// <returns>The number to send with it.</returns>
    public byte BeginKnockbackAnticipation() {
        // The new hit cuts the copy's own knockback short, as it cuts the creature's short over there: what the scene
        // host already had the whole of is taken now
        if (_wholeDue is { } whole && Object.Client != null &&
            Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
            _outstandingAnticipation = 0;
            HandOverAt(whole, "the scene host had it, as the next knockback cut the copy's own short", interpolation);
        }

        // A knockback in the middle of the wait on another goes on from where that one has got to. Where the one before
        // it lands over there is not where it ends, as the new one stops it there as it did here
        var goesOn = IsAnticipating() && _knockbackWaits;
        var anticipation = BeginAnticipation();
        _knockbackWaits = true;
        _knockbackNumber = anticipation;
        _knockedHere = true;
        _landingDue = null;
        if (!goesOn) {
            _landedFor = 0;
        }

        return anticipation;
    }

    /// <summary>
    /// Notes that the copy's own knockback of the latest knockback of the local player's in the wait has played out
    /// (CoopHits.OnRecoilStep), and takes what the scene host said meanwhile: the copy goes to where its knockback lands,
    /// or follows its positions again if it has the whole of it by now. USER 11-06, "我这边先演完击退再挪": taken as soon
    /// as it came, where the scene host's knockback lands cut the copy's own knockback short when it came first, and
    /// the copy was smoothed the rest of the way, slower than any knockback.
    /// </summary>
    public void KnockedHereOver() {
        if (!_knockedHere) {
            return;
        }

        _knockedHere = false;
        if (Object.Client == null || !Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
            return;
        }

        if (_wholeDue is { } whole) {
            _outstandingAnticipation = 0;
            HandOverAt(whole, "the scene host had it, once the copy's own knockback had played out", interpolation);
            return;
        }

        if (_landingDue is { } landing) {
            _landingDue = null;
            Land(landing.At, landing.HeardAt, interpolation);
        }
    }

    /// <summary>
    /// Sends the copy to where the scene host said the latest knockback of the local player's lands in its game,
    /// smoothly from where it is drawn and going on the way it went, with nothing of its own knockback carried any more:
    /// the landing has the whole of it (see <see cref="TakeWhileKnockedBack"/>).
    /// </summary>
    /// <param name="landing">Where it lands.</param>
    /// <param name="heardAt">When that was heard, in game time.</param>
    /// <param name="interpolation">What draws the copy by its positions.</param>
    private void Land(Vector3 landing, float heardAt, PredictiveInterpolation interpolation) {
        _landedFor = _knockbackNumber;
        interpolation.LetGoOfWhatItCarries();
        interpolation.Rebase(landing, interpolation.Velocity);
        LastLanding = (Time.time, -(Vector2) interpolation.VisualOffset, heardAt);
    }

    /// <summary>
    /// Ends the wait on a knockback that the local game played first once the scene host has the whole of it, with the
    /// copy following its positions again from this one, taken from where the copy is drawn and going on at the speed it
    /// goes: the speed read out of the step to it would have the whole of the scene host's knockback in it, and slid
    /// the copy on past where it stops.
    /// </summary>
    /// <param name="position">The position.</param>
    /// <param name="how">How it came to end, for the [Knock] lines (CoopHits).</param>
    /// <param name="interpolation">What draws the copy by its positions.</param>
    private void HandOverAt(Vector3 position, string how, PredictiveInterpolation interpolation) {
        EndKnockbackWait(how);
        interpolation.Rebase(position, interpolation.Velocity);

        // What is left to smooth away of it is all of the slide there is, the two knockbacks apart
        if (!_wasMovedHere) {
            LastHandOver = (Time.time, -(Vector2) interpolation.VisualOffset);
        }

        _positionsHeldBack = 0;
    }

    /// <summary>
    /// Stops waiting on the last number taken, for something that turned out not to be done after all.
    /// </summary>
    public void EndAnticipation() {
        EndKnockbackWait("the knockback was not sent");
        _outstandingAnticipation = 0;
    }

    /// <summary>
    /// Carries the copy a step of its own knockback of a knockback of the local player's, drawn on top of where its
    /// positions put it, while the local game waits for the scene host to have it (see
    /// <see cref="BeginKnockbackAnticipation"/>).
    /// </summary>
    /// <param name="step">How far the step of the knockback moved the copy.</param>
    /// <returns>Whether it was carried: not with no such wait.</returns>
    public bool CarryKnockedHere(Vector2 step) {
        if (!_knockbackWaits || Object.Client == null ||
            !Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
            return false;
        }

        interpolation.Carry(step);
        return true;
    }

    /// <summary>
    /// Ends the wait on a knockback that the local game played first, with the copy left drawn where it is: what its
    /// own knockback still carries it by is smoothed away from there, like any other distance between the copy and its
    /// positions, and the positions taken from now on are the scene host's whole ones.
    /// </summary>
    /// <param name="how">What ended it.</param>
    private void EndKnockbackWait(string how) {
        if (!_knockbackWaits) {
            return;
        }

        _knockbackWaits = false;
        _knockedHere = false;
        _landingDue = null;
        _wholeDue = null;
        LastKnockbackWait = (Time.time, how);
        if (Object.Client != null && Object.Client.TryGetComponent<PredictiveInterpolation>(out var interpolation)) {
            interpolation.LetGoOfWhatItCarries();
        }
    }

    /// <summary>
    /// Notes that a pull of the local player's own, like the storm of a silk skill or a snare they set, moved the copy
    /// on this step of physics, which shows here at once. Until shortly after the last such step the copy is left where
    /// the pull puts it rather than following the scene host's positions, which only show the pull a round trip later;
    /// then it goes on from where it stands to the scene host's positions. The scene host's game moves the entity
    /// itself with its copy of the same skill or thing, so the two mostly differ by what the entity did by itself
    /// meanwhile.
    /// </summary>
    public void NotePulledHere() {
        _pulledHereUntil = Time.time + PulledHereHoldTime;
    }

    /// <summary>
    /// Notes that the scene host has been told of something a scene client did to this entity, which what it sends
    /// will have the whole of in it once a step of physics and the time it takes to happen have gone by.
    /// </summary>
    /// <param name="tag">The tag of the game that sent it (see <see cref="RequestTag"/>).</param>
    /// <param name="anticipation">The number it was sent under.</param>
    /// <param name="settleTime">
    /// How much longer what was done goes on moving the entity here, in seconds. The player waiting on this has
    /// already watched their own copy do the whole of it, so anything said before then only sends them back into
    /// the middle of it. Nothing that takes no time waits at all, and nothing waits longer than
    /// <see cref="AnticipationSettleCap"/> however long it says it takes.
    /// </param>
    /// <param name="landsAt">
    /// For a knockback that has just started here, where it takes the entity, which goes to that player beside every
    /// position until it is over (see <see cref="BeginKnockbackAnticipation"/>); null for anything else.
    /// </param>
    public void NoteAnticipation(ushort tag, byte anticipation, float settleTime = 0f, Vector2? landsAt = null) {
        if (anticipation == 0) {
            return;
        }

        var stamp = _stamps.Find(other => other.Tag == tag);
        if (stamp == null) {
            stamp = new AnticipationStamp(tag);
            _stamps.Add(stamp);
        }

        // Sent at once, also for a creature that the ground keeps from moving at all, which sends no position of itself
        if (landsAt is { } landing) {
            stamp.Knocking = anticipation;
            stamp.KnocksTo = landing;
            stamp.SendsLeft = AnticipationForcedSends;
        }

        // What still goes on here from something before it, which this number answers for as well, is waited for as
        // long. A blow's wound comes right behind its knockback, and taken in a step later it said "I have this" for
        // both from the start of the knockback: the player's copy, which their game had knocked back the whole way,
        // was pulled back to where it was struck (USER 11-06, "直接被拉回主机当时的位置了")
        var settledAt = Time.unscaledTime + Mathf.Min(settleTime, AnticipationSettleCap);
        if (stamp.Pending != 0 && stamp.PendingSettledAt > settledAt) {
            settledAt = stamp.PendingSettledAt;
        }

        stamp.Pending = anticipation;
        stamp.PendingSinceStep = MonoBehaviourUtil.FixedStep;
        stamp.PendingSettledAt = settledAt;
    }

    /// <summary>
    /// Notes that a knockback has just started on the entity in this game as the scene host, which stops any knockback
    /// of a scene client's still going on it, as far as it got: what is sent from here on has the whole of that one in
    /// it and says so, and the player of that client follows the positions again rather than wait where it would have
    /// landed, while the creature goes somewhere else (CoopHits.OnRecoilByDirection). Something that player did after
    /// it is still waited for as long as it takes. A knockback of a scene client's own notes where it lands after this
    /// (see <see cref="NoteAnticipation"/>).
    /// </summary>
    public void KnockbackStartedHere() {
        foreach (var stamp in _stamps) {
            if (stamp.Knocking == 0) {
                continue;
            }

            if (stamp.Pending == stamp.Knocking) {
                stamp.PendingSettledAt = Time.unscaledTime;
            } else {
                stamp.Knocking = 0;
            }
        }
    }

    /// <summary>
    /// Picks the tag of this game (see <see cref="RequestTag"/>). Zero is kept for none.
    /// </summary>
    private static ushort PickRequestTag() {
        var tag = BitConverter.ToUInt16(Guid.NewGuid().ToByteArray(), 0);
        return tag == 0 ? (ushort) 1 : tag;
    }

    /// <summary>
    /// How far the scene host has got through the things one scene client did to this entity (see
    /// <see cref="NoteAnticipation"/>).
    /// </summary>
    /// <param name="tag">The tag of that client's game.</param>
    private sealed class AnticipationStamp(ushort tag) {
        public ushort Tag { get; } = tag;

        /// <summary>
        /// The number of a knockback of that client's that goes on here, from its start until what is sent has the
        /// whole of it in it, or zero, and where it takes the entity (see <see cref="NoteAnticipation"/>).
        /// </summary>
        public byte Knocking { get; set; }

        public Vector2 KnocksTo { get; set; }

        /// <summary>
        /// The number of the last thing it did that the scene host has been told about but which nothing it has sent
        /// since can show yet, or zero when there is none.
        /// </summary>
        public byte Pending { get; set; }

        /// <summary>
        /// The step of physics the game was on when <see cref="Pending"/> was taken in. Nothing set in motion has
        /// moved until a step after that one.
        /// </summary>
        public uint PendingSinceStep { get; set; }

        /// <summary>
        /// When what <see cref="Pending"/> stands for has finished happening here, so that what is sent from then on
        /// has the whole of it in it rather than the first moment of it.
        /// </summary>
        public float PendingSettledAt { get; set; }

        /// <summary>
        /// The number of the last thing it did which what the scene host sends now has in it.
        /// </summary>
        public byte Incorporated { get; set; }

        /// <summary>
        /// How many more positions are sent for this entity whether it has moved or not, to carry what the scene host
        /// has taken in to the player who is waiting on it.
        /// </summary>
        public int SendsLeft { get; set; }

        /// <summary>
        /// Until when what the scene host has taken in is sent beside the positions of this entity.
        /// </summary>
        public float StampUntil { get; set; }
    }

    /// <summary>
    /// Forgets both sides of this, for an entity that is changing hands or starting again. A number from before the
    /// change means nothing after it: the game that would have answered it is not the one answering now.
    /// </summary>
    private void ResetAnticipation() {
        EndKnockbackWait("the entity changed hands or started again");
        _outstandingAnticipation = 0;
        _stamps.Clear();
        _wasMovedHere = false;
    }

    /// <summary>
    /// Whether the copy is moving by itself from how the entity set off (<see cref="OwnMotionComponent"/>).
    /// </summary>
    private bool MovesByItself() {
        return _components.TryGetValue(EntityComponentType.OwnMotion, out var component) &&
               component is OwnMotionComponent { IsMoving: true };
    }

    /// <summary>
    /// Whether the entity moves by itself here, in the scene host's game, from how it set off
    /// (<see cref="OwnMotionComponent"/>).
    /// </summary>
    private bool HostMovesByItself() {
        return _components.TryGetValue(EntityComponentType.OwnMotion, out var component) &&
               component is OwnMotionComponent { IsHostMoving: true };
    }

    /// <summary>
    /// Has how the entity moves by itself sent again, for a player who has just walked into the room: what was kept
    /// for them is where it last set off or stopped, and without this its copy waited there, not moving, until the
    /// next one (<see cref="OwnMotionComponent"/>).
    /// </summary>
    public void SendOwnMotionAgain() {
        if (!_isControlled && _components.TryGetValue(EntityComponentType.OwnMotion, out var component)) {
            ((OwnMotionComponent) component).MarkChanged();
        }
    }

    /// <summary>
    /// Whether something the local player did to this entity is still waiting to come back from the scene host,
    /// giving up on it once it has waited longer than anything can take.
    /// </summary>
    private bool IsAnticipating() {
        // The copy goes back to following the scene host the usual way, however much later the next position comes
        if (_outstandingAnticipation != 0 && Time.unscaledTime > _outstandingExpiry) {
            EndKnockbackWait("it waited too long");
            _outstandingAnticipation = 0;
        }

        return _outstandingAnticipation != 0;
    }

    /// <summary>
    /// Whether a position of the scene host may be taken while the local game is waiting for it to take in something
    /// the local player did to this entity.
    ///
    /// A position that says nothing is refused while there is something to wait for, because the whole point is
    /// that the ones sent before the scene host heard say nothing. So the only way out that does not depend on the
    /// scene host answering is the wait giving up, and that is why it gives up at all: a position that is a little
    /// old costs a little smoothing, while positions refused forever stop the entity dead, and a room of enemies
    /// once stood still for nine minutes on the wrong side of a gate like this one.
    /// </summary>
    /// <param name="stamps">What the scene host said it had taken in of what each game did, by the tag of that game,
    /// or null if it said nothing.</param>
    private bool AcceptsWhileAnticipating(IReadOnlyList<AnticipationReport>? stamps) {
        if (!IsAnticipating()) {
            return true;
        }

        if (!HasTheWholeOfIt(stamps)) {
            return false;
        }

        _outstandingAnticipation = 0;
        return true;
    }

    /// <summary>
    /// Whether the scene host says beside a position that it has the whole of what the local player did to this entity
    /// in it (see <see cref="AcceptsWhileAnticipating"/>).
    /// </summary>
    /// <param name="stamps">What the scene host said it had taken in of what each game did, by the tag of that game,
    /// or null if it said nothing.</param>
    private bool HasTheWholeOfIt(IReadOnlyList<AnticipationReport>? stamps) {
        if (stamps == null) {
            return false;
        }

        // Only what is under this game's own tag says anything of what this game did. Compared by the sign of the
        // difference in the size the numbers are kept in, so that the step from the largest back round to one reads
        // as one forward rather than as the whole way back
        foreach (var stamp in stamps) {
            if (stamp.Tag == RequestTag && stamp.Number != 0 &&
                (sbyte) (stamp.Number - _outstandingAnticipation) >= 0) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Updates the position of the client entity.
    /// </summary>
    /// <param name="position">The new position.</param>
    /// <param name="sequence">The sequence number of the packet it arrived in.</param>
    /// <param name="anticipation">
    /// How far the scene host had got through what the local player did to this entity when it sent this, or null if
    /// it didn't say.
    /// </param>
    public void UpdatePosition(
        Math_Vector3 position,
        ushort sequence,
        IReadOnlyList<AnticipationReport>? anticipation
    ) {
        // An older position arriving after a newer one is thrown away: nothing below this transport orders what it
        // carries, so one that had to be sent again lands after ones sent later, and applying it puts the entity
        // back where it was that much earlier.
        if (!_positionSequence.Accepts(sequence, out var packetsCovered)) {
            return;
        }

        if (Object.Client == null || Object.Host == null) {
            return;
        }

        // The depth comes from the scene host like the rest. It used to be this game's own room copy's, which is
        // wherever that copy stood when it was switched off - part way through a boss rising out of the scenery, say,
        // so that the boss fought on from deep in the background, small and blurred, for the whole fight
        var unityPos = new Vector3(position.X, position.Y, position.Z);

        // A part of another entity, like a head on the torso of a body, is carried by the copy of that body and moved
        // by its animation there, the way the body moves it in the scene host's game. Made a copy of its own instead,
        // it was put into the room by positions that came a few times a second and were guessed in between, beside a
        // body that the animation moved smoothly every frame: it shook.
        if (_hasParent) {
            return;
        }

        var positionInterpolation = Object.Client.GetComponent<PredictiveInterpolation>();
        if (positionInterpolation == null) {
            return;
        }

        // While something the local player did to this entity is still on its way to the scene host and back, the
        // positions it sends were measured before it had even heard. Where what runs here for it moves the copy
        // (RunHereMovesTheCopy), they would pull it straight back to where it stood, in front of a player who had
        // just hit it, in a game where walking into an enemy hurts: they are counted and dropped until the scene host
        // says it has taken that in, and the count goes with the first position taken afterwards so that the speed
        // read out of it covers the right stretch of time rather than a single tick. A copy that nothing moves here
        // follows them as ever, the creature going on with what it does over there: dropped, a boss stood still at
        // every blow of the local player, slashing on the spot as it set off on a dash, and then shot across to where
        // it had got to (USER 11-07 "拿刀下划砍的动作的刀光有时候没有").
        //
        // For a knockback that the local game played first, they are followed until the scene host's own knockback
        // starts, and then held while it goes on, with the copy sent to where it lands, and nothing the scene host
        // says moves the copy before the copy's own knockback has played out (TakeWhileKnockedBack)
        if (_knockbackWaits) {
            TakeWhileKnockedBack(unityPos, anticipation, packetsCovered, positionInterpolation);
            return;
        }

        // Nor while the copy plays a catch of the local player, which it plays by itself whatever the scene host's
        // creature does (PlaysACatchByItself): the copy strikes or holds the player where it caught them. Held only
        // once the scene host had answered, they were taken in between, and the boss was put straight over to where
        // the scene host's was, away from the player it had just pulled in (USER 11-11 "这局被莫名其妙拉过去的次数更多了")
        if ((!AcceptsWhileAnticipating(anticipation) || PlaysACatchByItself) && RunHereMovesTheCopy) {
            _positionsHeldBack += packetsCovered;
            return;
        }

        positionInterpolation.SetNewPosition(unityPos, _positionsHeldBack + packetsCovered, _behind > 0f);
        _positionsHeldBack = 0;
        StartWhereTheSceneHostDidAfterAll();
    }

    /// <summary>
    /// Takes a position of the scene host's that came while the local game waits on a knockback it played first (see
    /// <see cref="BeginKnockbackAnticipation"/>).
    ///
    /// One that has the whole of what the local player did in it ends the wait, and the copy follows the scene host's
    /// positions again from there, smoothly from where it is drawn. One sent while a knockback of the local player's
    /// goes on over there has some of its push in it, and is held until it is over; beside it, where it lands, and the
    /// copy goes there smoothly, going on the way it went. Only where the latest lands: where one before it lands is
    /// not where it ends over there, as the next one stops it there as it did here. Any other is followed as any
    /// position is, the copy's own knockback drawn on top, as it was sent before the scene host's knockback started.
    ///
    /// The end of the wait and the landing both wait for the copy's own knockback to play out (USER 11-06,
    /// "我这边先演完击退再挪", see <see cref="KnockedHereOver"/>). Not while something else moves the copy here: its own FSM
    /// run for the local player (RunHereMovesTheCopy), how it set off, or a pull of the local player's.
    /// </summary>
    /// <param name="position">The position.</param>
    /// <param name="reports">What the scene host said beside it of what each game did, or null if nothing.</param>
    /// <param name="packetsCovered">How many packets of the scene host's the step since the last position took.</param>
    /// <param name="interpolation">What draws the copy by its positions.</param>
    private void TakeWhileKnockedBack(
        Vector3 position,
        IReadOnlyList<AnticipationReport>? reports,
        int packetsCovered,
        PredictiveInterpolation interpolation
    ) {
        // Also once the wait ran out of time (IsAnticipating), which ends it
        if (_wholeDue != null || !IsAnticipating() || HasTheWholeOfIt(reports)) {
            if (_knockedHere) {
                _wholeDue = position;
                _positionsHeldBack += packetsCovered;
                interpolation.TookHeldPosition();
                return;
            }

            _outstandingAnticipation = 0;
            HandOverAt(position, "the scene host had it", interpolation);
            return;
        }

        if (RunHereMovesTheCopy || MovesByItself() || Time.time < _pulledHereUntil) {
            _positionsHeldBack += packetsCovered;
            return;
        }

        if (reports != null) {
            foreach (var report in reports) {
                if (report.Tag != RequestTag || report.Knocking == 0) {
                    continue;
                }

                if (report.Knocking == _knockbackNumber && report.Knocking != _landedFor) {
                    var landing = new Vector3(report.LandsAtX, report.LandsAtY, position.z);
                    if (_knockedHere) {
                        _landingDue ??= (landing, Time.time);
                    } else {
                        Land(landing, Time.time, interpolation);
                    }
                }

                _positionsHeldBack += packetsCovered;
                interpolation.TookHeldPosition();
                return;
            }
        }

        interpolation.SetNewPosition(position, _positionsHeldBack + packetsCovered, _behind > 0f);
        _positionsHeldBack = 0;
    }

    /// <summary>
    /// Turns the copy, and the room's own creature with it, to the angle that the scene host's creature had turned to
    /// as it went on turning (see RotationComponent), unless a newer angle came already, or the copy plays a move by
    /// itself, which turns it there as the move turns the creature here: the angle that a turn ends up at comes as
    /// data, which waits for the copy to get as far (UpdateData).
    /// </summary>
    /// <param name="rotation">The angle about its depth.</param>
    /// <param name="sequence">The number of the packet it came in.</param>
    public void UpdateRotation(float rotation, ushort sequence) {
        if (_runHereMove || !_rotationSequence.Accepts(sequence, out _)) {
            return;
        }

        RotationComponent.Turn(Object.Client, rotation);
        RotationComponent.Turn(Object.Host, rotation);
    }

    /// <summary>
    /// Updates the scale of the client entity.
    /// </summary>
    /// <param name="scale">The new scale data.</param>
    /// <param name="sequence">The number of the packet it came in, or 0 for none.</param>
    public void UpdateScale(EntityUpdate.ScaleData scale, ushort sequence = 0) {
        // An older scale arriving after a newer one is thrown away, as an older position is (UpdatePosition): with the
        // facing riding along with every position, one held back on the way would turn the copy back for a moment, and
        // a turn held back past the last of them would for good.
        if (!_scaleSequence.Accepts(sequence, out _)) {
            return;
        }

        if (scale.x) {
            _toldFacing = scale.xFlipped ? (scale.xPos ? 1f : -1f) : Mathf.Sign(scale.xScale);
            _toldFacingAt = Time.unscaledTime;
        }

        // The part of an FSM that each game runs by itself turns the copy to the local player (RunEachGamePart), and so
        // does a talk with them (TalkHere)
        if (Object.Client == null || _runHereForGood || _runHereTalk) {
            return;
        }

        // Held for as long as an FSM of the copy that can move it runs here (PlayHere, RunHereMovesTheCopy), as its
        // positions are not taken meanwhile either: what the scene host sends is from before the input, or of its own
        // creature, which may face elsewhere, and now that the facing rides along with every position it would turn the
        // copy back from what its own FSM turned it to, frame after frame. It is taken once the copy follows the scene
        // host again.
        if (RunHereMovesTheCopy) {
            _heldScale ??= new EntityUpdate.ScaleData();
            _heldScale.TakeNewer(scale);
            return;
        }

        var transform = Object.Client.transform;
        var localScale = transform.localScale;

        if (scale.x) {
            if (scale.xFlipped) {
                var currentScaleX = localScale.x;

                if (currentScaleX > 0 != scale.xPos) {
                    currentScaleX *= -1;

                    localScale.x = currentScaleX;
                }
            } else {
                localScale.x = scale.xScale;
            }
        }

        if (scale.y) {
            if (scale.yFlipped) {
                var currentScaleY = localScale.y;

                if (currentScaleY > 0 != scale.yPos) {
                    currentScaleY *= -1;

                    localScale.y = currentScaleY;
                }
            } else {
                localScale.y = scale.yScale;
            }
        }

        if (scale.z) {
            if (scale.zFlipped) {
                var currentScaleZ = localScale.z;

                if (currentScaleZ > 0 != scale.zPos) {
                    currentScaleZ *= -1;

                    localScale.z = currentScaleZ;
                }
            } else {
                localScale.z = scale.zScale;
            }
        }

        // Only when it changes: the facing that rides along with every position mostly says what the copy has already
        if (transform.localScale != localScale) {
            transform.localScale = localScale;
        }
    }

    /// <summary>
    /// Updates the animation of the client entity.
    /// </summary>
    /// <param name="animationId">The ID of the animation.</param>
    /// <param name="wrapMode">The wrap mode of the animation clip.</param>
    /// <param name="alreadyInSceneUpdate">Whether this update is when entering a new scene.</param>
    /// <param name="packet">The packet that brought it, or 0 for one that came in none.</param>
    public void UpdateAnimation(
        byte animationId,
        tk2dSpriteAnimationClip.WrapMode wrapMode,
        bool alreadyInSceneUpdate,
        ushort packet = 0
    ) {
        if (_animator.Client == null) {
            return;
        }

        if (!_animationClipNameIds.TryGetValue(animationId, out var clipName)) {
            return;
        }

        // From before the clip shown, which came in a newer packet (Entity.Poses)
        if (IsLatePose(packet, clipName)) {
            return;
        }

        // Played by the copy's own FSM until the scene host has answered its input, if what runs here plays any, through
        // the combo of a catch, and through a talk of the local player, and held till then (PlayHere, TalkHere)
        if (WaitsForEcho && RunHerePlaysClips || _runHereCombo != null || _runHereTalk) {
            _heldAnimation = (animationId, wrapMode);
            return;
        }

        // All paths lead to calling the Play method of the sprite animator that is hooked, so we allow the call
        // through the hook
        _allowClientAnimation = true;
        _copyPosePacket = packet;

        if (alreadyInSceneUpdate) {
            // Since this is an animation update from an entity that was already present in a scene,
            // we need to determine where to start playing this specific animation
            LateUpdateAnimation(_animator.Client, clipName, wrapMode);
        }

        // Otherwise, default to just playing the clip
        _animator.Client.Play(clipName);
    }

    /// <summary>
    /// Update the animation for the given animator with the given clip name and wrap mode. This assumes that we need
    /// to replicate animation behaviour for a late update.
    /// </summary>
    /// <param name="animator">The sprite animator to update.</param>
    /// <param name="clipName">The name of the animation clip.</param>
    /// <param name="wrapMode">The wrap mode for the animation.</param>
    private void LateUpdateAnimation(
        tk2dSpriteAnimator animator,
        string? clipName,
        tk2dSpriteAnimationClip.WrapMode wrapMode
    ) {
        if (wrapMode == tk2dSpriteAnimationClip.WrapMode.Loop) {
            animator.Play(clipName);
            return;
        }

        var clip = animator.GetClipByName(clipName);

        switch (wrapMode) {
            case tk2dSpriteAnimationClip.WrapMode.LoopSection:
                // The clip loops in a specific section in the frames, so we start playing
                // it from the start of that section
                animator.PlayFromFrame(clipName, clip.loopStart);
                return;
            case tk2dSpriteAnimationClip.WrapMode.Once or tk2dSpriteAnimationClip.WrapMode.Single: {
                // Since the clip was played once, it stops on the last frame,
                // so we emulate that by only "playing" the last frame of the clip
                var clipLength = clip.frames.Length;
                animator.PlayFromFrame(clipName, clipLength - 1);

                break;
            }
        }
    }

    /// <summary>
    /// Updates whether the game object for the client entity is active.
    /// </summary>
    /// <param name="active">The new value for active.</param>
    public void UpdateIsActive(bool active) {
        _sceneHostHasItOn = active;
        _timesToldIfOn++;
        _lastToldIfOn = Time.unscaledTime;

        // Each word from the scene host starts the wait of SayWhyTheCopyIsOff over, so a copy that stays off anyway
        // is said again
        _copyOffSince = -1f;
        _saidTheCopyIsOff = false;

        if (Object.Client != null) {
            if (Object.Client.TryGetComponent<SaysWhoSwitchesTheCopyOff>(out var says)) {
                says.Caller = null;
            } else if (active) {
                Object.Client.AddComponent<SaysWhoSwitchesTheCopyOff>().Entity = this;
            }

            // Not while the copy plays a catch of the local player by itself, which goes on to its end whatever the
            // scene host's creature does (D35): switched off, the copy let go of them at once. It goes off as the
            // catch is through (FollowSceneHost)
            _offAfterTheCatch = !active && PlaysACatchByItself;
            if (_offAfterTheCatch) {
                SSMP.Logging.Logger.Info(
                    $"The scene host switched entity {Id} off, which its copy is once the catch of the local player " +
                    "that it plays by itself is through"
                );
                return;
            }

            Object.Client.SetActive(active);
        }
    }

    /// <summary>
    /// Updates generic data for the client entity.
    /// </summary>
    /// <param name="entityNetworkData">A list of data to update the client entity with.</param>
    /// <param name="alreadyInSceneUpdate">Whether this data is from an already in scene update.</param>
    /// <param name="sequence">The number of the packet it was first sent in, or 0 for none, as of what was held.
    /// </param>
    public void UpdateData(List<EntityNetworkData> entityNetworkData, bool alreadyInSceneUpdate, ushort sequence = 0) {
        foreach (var data in entityNetworkData) {
            if (data.Type == EntityComponentType.Echo) {
                HearEcho(data);
                continue;
            }

            // What came after the answer to an input that the copy plays on to its end waits for that (see
            // PlayOnPastTheRefusal), but for the creature's health, its death and the music of the room, which go as
            // they come (TakeInAsItComes)
            if (_playOnUntil != null && data.Type is not (EntityComponentType.Health or EntityComponentType.Death or
                    EntityComponentType.Music)) {
                HoldForEcho(data);
                continue;
            }

            // An angle that the creature turned to, in one order with its turn as it goes on (UpdateRotation) and with
            // the replays of the turns that the copy makes by itself: one sent again after a newer one came is not
            // taken, and one that came beside the newest is the newer (RotationComponent)
            if (data.Type == EntityComponentType.Rotation && !_rotationSequence.Accepts(sequence, out _, true)) {
                continue;
            }

            if (data.Type == EntityComponentType.Fsm) {
                PlayMakerFSM fsm;
                var fsmIndex = 0;

                if (_fsms.Client == null) {
                    continue;
                }

                if (_fsms.Client.Count > 1) {
                    // Do a check on the length of the data
                    if (data.Packet.Length < 3) {
                        continue;
                    }

                    fsmIndex = data.Packet.ReadByte();
                    if (fsmIndex >= _fsms.Client.Count) {
                        continue;
                    }

                    fsm = _fsms.Client[fsmIndex];
                } else {
                    // Do a check on the length of the data
                    if (data.Packet.Length < 2) {
                        continue;
                    }

                    if (_fsms.Client.Count == 0) {
                        continue;
                    }

                    fsm = _fsms.Client[0];
                }

                if (fsm == null || fsm.FsmStates == null) {
                    continue;
                }

                var stateIndex = data.Packet.ReadByte();
                var actionIndex = data.Packet.ReadByte();

                if (stateIndex >= fsm.FsmStates.Length) {
                    continue;
                }

                // A step of the scene host's FSM, whose effects the copy does with its own actions of the state, in
                // their order, each taken as any action of the scene host's is
                if (actionIndex == EntityFsmActions.StepMarker) {
                    UpdateData(TakeStep(fsmIndex, stateIndex, data), alreadyInSceneUpdate, sequence);
                    continue;
                }

                var state = fsm.FsmStates[stateIndex];
                if (state?.Actions == null || actionIndex >= state.Actions.Length) {
                    continue;
                }

                var action = state.Actions[actionIndex];

                // What became of the ring that a stun puts over the creature's head (SayWhereTheDazeRingIsSoon)
                var ringSpawn = IsDazeRingSpawn(action);
                if (ringSpawn) {
                    NoteDazeRingSpawn("came from the scene host and was not played here");
                }

                // Of a move that the copy is about to play by itself, from what came along (StartMoveHeard)
                if (HoldsForTheMoveHeard(fsm, state, data)) {
                    continue;
                }

                // Played here by the copy's own FSM until the scene host has answered its input, and held till then:
                // all but what the copy leaves to the scene host, which only comes from there (PlayHere) - unless that
                // works on a thing that something held makes, and waits for it (HoldsWithWhatMadeIt). The combo of
                // a catch is played here all through, and not again from what the scene host sends of it, and so is
                // the part of an FSM that each game runs by itself (RunEachGamePart). What comes after what the copy
                // plays by itself out of a catch that this game led is held until it has played that
                // (HoldsForTheAftermath).
                HearFromSceneHost(fsm, state);
                if (fsm == _runHere) {
                    var muted = _mutedHere.Contains(action);

                    // What only the scene host does in a state of a move that the copy plays by itself is done here as
                    // the copy gets to that state (WaitsForTheCopy)
                    if (muted && WaitsForTheCopy(state)) {
                        HoldForTheCopy(state, data);
                        continue;
                    }

                    // And while it runs here for a talk of the local player, until the talk is over (TalkHere)
                    if ((!muted || HoldsWithWhatMadeIt(action)) &&
                        (WaitsForEcho || HoldsForTheAftermath(state) || _runHereTalk)) {
                        HoldForEcho(data, action);
                        continue;
                    }

                    if (!muted && (_runHereForGood || _runHereCombo?.Contains(state) == true)) {
                        continue;
                    }
                }

                // Nor the death that a boss dies in that part while it waits for the local player to be stood up or
                // to come into the room: the copy dies it there itself once the part starts, from its first state
                if (_eachGamePartWaiting is { } waiting && waiting.Fsm == fsm && waiting.Part.Contains(state) &&
                    EntityFsmActions.IsSimulatedDeath(action)) {
                    continue;
                }

                EntityFsmActions.ReadSubject(data, action);
                // What the pool puts out meanwhile is the copy's (NotePutOut); an action of a kind not known throws
                _replaying = this;
                try {
                    EntityFsmActions.ApplyNetworkDataFromAction(data, action);
                } finally {
                    _replaying = null;
                }

                // A turn that the copy makes by itself from here on is newer than any angle sent before it, which a
                // packet lost on the way may bring after it (UpdateRotation)
                if (EntityFsmActions.TurnsTheCopysRoot(action)) {
                    _rotationSequence.Accepts(sequence, out _, true);
                }

                if (ringSpawn) {
                    NoteDazeRingSpawnMade((SpawnObjectFromGlobalPool) action);
                }

                continue;
            }

            // How the scene host switches its creature in a move that the copy plays by itself - drawn, turned, on
            // which layer, whether it can be hit or hurts, how it moves by itself - waits for the copy to get to the
            // state of the move that the scene host's FSM is at (WaitsForTheCopy). Not its health or death, which are
            // the scene host's to settle as they come, nor the music of the room. A boss that rose out of the lava
            // turned back as it came out, which came here before the copy's own rise turned it: it rose here and
            // stayed on its side. What the scene host sends once its FSM came out of the move first waits for the copy
            // to be through it, with all else it sends then (KeepsForLater)
            if (!_takingWhatWaited && data.Type is not (EntityComponentType.Health or EntityComponentType.Death or
                    EntityComponentType.Music)) {
                // So does what came along with the start of the move, where the scene host's FSM was heard to be
                // further into it than its first state, for the move to start (HoldsSwitchForTheMoveHeard)
                if (HoldsSwitchForTheMoveHeard(data)) {
                    continue;
                }

                if (_runHereMove && _moveHostAt is { } hostAt && WaitsForTheCopy(hostAt)) {
                    HoldForTheCopy(hostAt, data);
                    continue;
                }
            }

            // How the entity moves by itself, the colours its FSMs leave it in, and whether the damage of its parts is
            // on, are its own FSM's to say while that runs here doing more than decide where it goes, and held until
            // the scene host has answered the input (PlayHere), or through a catch that the copy plays by itself
            // (PlaysACatchByItself): the scene host's creature, at another move, would switch the slashes of a combo
            // off on the player it strikes, or its own on
            if ((data.Type is EntityComponentType.OwnMotion or EntityComponentType.Tint or
                    EntityComponentType.DamageHero) && (WaitsForEcho || PlaysACatchByItself) && RunHereActs) {
                HoldForEcho(data);
                continue;
            }

            // The colours are the copy's own while it runs the part of an FSM that each game runs by itself, or waits
            // to: the scene host's run of that part colours the scene host's creature (RunEachGamePart)
            if (data.Type == EntityComponentType.Tint && (_runHereForGood || _eachGamePartWaiting != null)) {
                continue;
            }

            // An angle goes only while the creature makes no turn that the copy makes by itself (RotationComponent), so
            // what the copy still turns that way ends: the change of state that ended it may have been lost on the way.
            // Not the angle kept for the room, which is older than the turns of the state it is told of
            // (StartTheTurnsOf)
            if (data.Type == EntityComponentType.Rotation && !alreadyInSceneUpdate) {
                EntityFsmActions.StopTurnsOf(Object.Client);
            }

            if (_components.TryGetValue(data.Type, out var component)) {
                component.Update(data, alreadyInSceneUpdate);
            }
        }
    }

    /// <summary>
    /// Takes apart a step of an FSM of the scene host's creature (see <see cref="FlushStep"/>) into what each of its
    /// effects says, as the data of one action of the state, for the copy's own action there to do: held, left to the
    /// copy's own FSM where that runs here, or done, as any action of the scene host's.
    /// </summary>
    /// <param name="fsmIndex">The index of the FSM.</param>
    /// <param name="stateIndex">The index of the state.</param>
    /// <param name="step">The step, read up to its effects.</param>
    private List<EntityNetworkData> TakeStep(int fsmIndex, byte stateIndex, EntityNetworkData step) {
        var count = step.Packet.ReadByte();
        var effects = new List<EntityNetworkData>(count);

        // Read in place, after the head of the step and how many it has: the index of each effect's action and how
        // long what it says is, low byte first as the packet writes it, then that
        var head = _fsms.Client.Count > 1 ? 3 : 2;
        var at = head + 1;
        for (var i = 0; i < count; i++) {
            step.Packet.CopyTo(StepEntryHead, 0, at, StepEntryHead.Length);
            var length = StepEntryHead[1] | StepEntryHead[2] << 8;
            var bytes = new byte[head + length];
            if (head == 3) {
                bytes[0] = (byte) fsmIndex;
            }

            bytes[head - 2] = stateIndex;
            bytes[head - 1] = StepEntryHead[0];
            step.Packet.CopyTo(bytes, head, at + StepEntryHead.Length, length);
            at += StepEntryHead.Length + length;
            effects.Add(new EntityNetworkData {
                Type = EntityComponentType.Fsm,
                SenderId = step.SenderId,
                Packet = new global::SSMP.Networking.Packet.Packet(bytes, 0, bytes.Length)
            });
        }

        return effects;
    }

    /// <summary>
    /// The index of the action of one effect of a step and the length of what it says (see <see cref="TakeStep"/>).
    /// </summary>
    private static readonly byte[] StepEntryHead = new byte[3];

    /// <summary>
    /// Update the FSMs of the host entity to prepare for host transfer or disconnects.
    /// </summary>
    /// <param name="hostFsmData">Dictionary mapping FSM index to data.</param>
    /// <param name="fromTheRoom">Whether it came with the state of the room this game walks into.</param>
    public void UpdateHostFsmData(Dictionary<byte, EntityHostFsmData> hostFsmData, bool fromTheRoom) {
        foreach (var (fsmIndex, data) in hostFsmData) {
            if (_fsms.Host.Count <= fsmIndex) {
                continue;
            }

            if (_fsms.Client == null || _fsms.Client.Count <= fsmIndex || _fsms.Client[fsmIndex] == null) {
                continue;
            }

            var hostFsm = _fsms.Host[fsmIndex];
            var snapshot = _fsmSnapshots[fsmIndex];

            if (data.Types.Contains(EntityHostFsmData.Type.State)) {
                // Named by the copy's FSM, made from the same template as the scene host's: the room's own FSM here
                // can be the stand-in it was loaded with, never made, whose states can be fewer or in another order
                // (Entity.WaitForTheFsmToBeMade)
                var states = _fsms.Client[fsmIndex].FsmStates;
                if (data.CurrentState == byte.MaxValue) {
                    // No state at all, which is how the scene host sends a state it cannot find: its FSM stopped, as it
                    // does when its creature is switched off or dies. The game's FSM leaves the state it was in as it
                    // stops, which ends what that state was doing, and so does the copy. A creature that died sucking
                    // silk out of a player went on drawing the silk stream where it died, and what the stream did
                    // every frame was never taken off. Only that number means it: the FSM here can be a stand-in with
                    // fewer states than the scene host's (Entity.WaitForTheFsmToBeMade)
                    snapshot.CurrentState = "";
                    snapshot.CurrentStep = 0;
                    EntityFsmActions.RegisterStateChange(_fsms.Client[fsmIndex].Fsm, "");
                } else if (states.Length > data.CurrentState) {
                    var stateName = states[data.CurrentState].Name;

                    SayStunned(hostFsm, snapshot.CurrentState, stateName, false);
                    var before = snapshot.CurrentState;
                    snapshot.CurrentState = stateName;
                    snapshot.CurrentStep = data.StateStep;
                    if (_runHereMove && fsmIndex == _runHereIndex) {
                        _moveHostSteps[stateName] = data.StateStep;
                    }

                    // Also propagate this state change to the EntityFsmActions class with the client FSM for the
                    // same index
                    EntityFsmActions.RegisterStateChange(_fsms.Client[fsmIndex].Fsm, stateName);
                    HearStateFromSceneHost(_fsms.Client[fsmIndex], stateName, before);
                    if (fromTheRoom) {
                        StartTheTurnsOf(_fsms.Client[fsmIndex], stateName);
                    }
                }
            }

            // What the scene host's FSM held before it took the local player's input is not written into the copy's
            // FSM that runs here for it meanwhile, which has gone on from there: the copy is given it only if the
            // scene host went another way (PlayHere). Nor is anything written into the part that each game runs by
            // itself, whose count of binds left is the local player's (RunEachGamePart), nor into a catch of the local
            // player that the copy plays by itself, one this game leads or the combo of any catch, whose numbers are
            // its own until it is through, when FollowSceneHost gives it the scene host's (PlaysACatchByItself), nor
            // into a move that the copy plays by itself, whose clock and place are its own (RunMoveHere).
            var clientFsm = _fsms.Client[fsmIndex];
            var writesCopy = clientFsm != _runHere ||
                             !WaitsForEcho && !_runHereForGood && !PlaysACatchByItself && !_runHereTalk &&
                             !_runHereMove;

            if (data.Types.Contains(EntityHostFsmData.Type.Floats)) {
                foreach (var (index, val) in data.Floats) {
                    if (index < hostFsm.FsmVariables.FloatVariables.Length) {
                        hostFsm.FsmVariables.FloatVariables[index].Value = val;
                        snapshot.Floats[index] = val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.FloatVariables.Length) {
                        clientFsm.FsmVariables.FloatVariables[index].Value = val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.FloatVariables[index]);
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Ints)) {
                foreach (var (index, val) in data.Ints) {
                    if (index < hostFsm.FsmVariables.IntVariables.Length) {
                        hostFsm.FsmVariables.IntVariables[index].Value = val;
                        snapshot.Ints[index] = val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.IntVariables.Length) {
                        clientFsm.FsmVariables.IntVariables[index].Value = val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.IntVariables[index]);
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Bools)) {
                foreach (var (index, val) in data.Bools) {
                    if (index < hostFsm.FsmVariables.BoolVariables.Length) {
                        hostFsm.FsmVariables.BoolVariables[index].Value = val;
                        snapshot.Bools[index] = val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.BoolVariables.Length) {
                        clientFsm.FsmVariables.BoolVariables[index].Value = val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.BoolVariables[index]);
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Strings)) {
                foreach (var (index, val) in data.Strings) {
                    if (index < hostFsm.FsmVariables.StringVariables.Length) {
                        hostFsm.FsmVariables.StringVariables[index].Value = val;
                        snapshot.Strings[index] = val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.StringVariables.Length) {
                        clientFsm.FsmVariables.StringVariables[index].Value = val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.StringVariables[index]);
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Vector2s)) {
                foreach (var (index, val) in data.Vec2s) {
                    if (index < hostFsm.FsmVariables.Vector2Variables.Length) {
                        hostFsm.FsmVariables.Vector2Variables[index].Value = (Vector2) val;
                        snapshot.Vector2s[index] = (Vector2) val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.Vector2Variables.Length) {
                        clientFsm.FsmVariables.Vector2Variables[index].Value = (Vector2) val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.Vector2Variables[index]);
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Vector3s)) {
                foreach (var (index, val) in data.Vec3s) {
                    if (index < hostFsm.FsmVariables.Vector3Variables.Length) {
                        hostFsm.FsmVariables.Vector3Variables[index].Value = (Vector3) val;
                        snapshot.Vector3s[index] = (Vector3) val;
                    }

                    if (writesCopy && index < clientFsm.FsmVariables.Vector3Variables.Length) {
                        clientFsm.FsmVariables.Vector3Variables[index].Value = (Vector3) val;
                        EntityFsmActions.NoteHostWrote(clientFsm.FsmVariables.Vector3Variables[index]);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Destroys the entity.
    /// </summary>
    public void Destroy() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= OnLateUpdate;
        _heldUntilPlaced = null;
        ForgetWhatCameSince("the entity goes");

        // What the entity was doing to the local player is undone first. Its hooks and parts go whatever happens there:
        // left behind, they would go on acting for a room that is gone
        try {
            LetGoOfRunHere();
            EndAllLeads();
            LetThePlayerBackIn(true);
        } finally {
            ForgetIn(EntitiesByCopy, Object.Client);
            ForgetIn(EntitiesByRoomObject, Object.Host);

            // An FSM that was still to be made is no longer this entity's to hook, nor is any its to note the ways of
            foreach (var fsm in _fsms.Host) {
                if (FsmsMadeLater.TryGetValue(fsm, out var waiting) && waiting == this) {
                    FsmsMadeLater.Remove(fsm);
                }

                if (RoomFsmWays.TryGetValue(fsm, out var ways) && ways.Owner == this) {
                    RoomFsmWays.Remove(fsm);
                }
            }

            // Nor is a step it was putting together its to send
            if (_stepState != null) {
                _stepState = null;
                _stepSaid.Clear();
                Stepping.Remove(this);
            }

            ForgetIn(EntitiesByAnimator, _animator.Host);
            ForgetIn(EntitiesByAnimator, _animator.Client);

            foreach (var component in _components.Values.Distinct()) {
                component.Destroy();
            }

            GamePatcher.OnEntityDestroyed(Object.Host);
            GamePatcher.OnEntityDestroyed(Object.Client);
        }
    }

    /// <summary>
    /// Takes the entry of an object out of one of the lookups of entities if it is this entity's: an entity made for
    /// the same object since keeps its own.
    /// </summary>
    /// <param name="lookup">The lookup.</param>
    /// <param name="key">The object, or null.</param>
    private void ForgetIn<TKey>(Dictionary<TKey, Entity> lookup, TKey? key) where TKey : UnityEngine.Object {
        if (key is not null && lookup.TryGetValue(key, out var entity) && entity == this) {
            lookup.Remove(key);
        }
    }

    /// <summary>
    /// Get the list of client FSMs.
    /// </summary>
    /// <returns>A list containing the client FSM instances.</returns>
    public List<PlayMakerFSM> GetClientFsms() {
        return _fsms.Client;
    }
}
