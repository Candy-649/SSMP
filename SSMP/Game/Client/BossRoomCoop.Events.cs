using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Rules for boss rooms whose fight starts from an event instead of a trigger, like talking, challenging the boss, or a
/// signal from another object: the event waits until every player is in the room. The room is where the camera locks
/// inside the boss scene, bounded by the gates of the room. An arena that counts as a boss waits the same way (see
/// BossRoomCoop.Arenas). Events that other players' objects send to bosses before the fight are passed on to the scene
/// host, whose game starts it.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// How many steps that happen by themselves may lie between an event and the start of a fight.
    /// </summary>
    private const int MaxEventStartSteps = 8;

    /// <summary>
    /// How far, in units, other players may be from where a fight starts in a room without camera locks or gates.
    /// </summary>
    private const float FallbackRoomRadius = 15f;

    /// <summary>
    /// How far, in units, other players may be from where a fight starts in a room with gates but without camera locks.
    /// </summary>
    private const float GateRoomRadius = 60f;

    /// <summary>
    /// How often, in seconds, a boss room is read again when objects in it woke up.
    /// </summary>
    private const float RoomAnalysisInterval = 1f;

    /// <summary>
    /// How often, in seconds, the same event of a boss room may be passed on to the scene host.
    /// </summary>
    private const float ForwardInterval = 0.5f;

    /// <summary>
    /// The event that states send to themselves when their actions finish.
    /// </summary>
    private const string FinishedEventName = "FINISHED";

    /// <summary>
    /// The event that ends the tense music before a fight as that begins.
    /// </summary>
    internal const string TensionEndEvent = "TENSION END";

    /// <summary>
    /// Part of the names of what plays the tense music before a fight.
    /// </summary>
    private const string TensionNamePart = "Tension";

    /// <summary>
    /// The name of the action that shows the title of a boss when its fight starts.
    /// </summary>
    private const string BossTitleActionName = "DisplayBossTitle";

    /// <summary>
    /// The prefix of the names of actions that run another FSM inside a state, whose events come back to the state.
    /// </summary>
    private const string SubFsmActionPrefix = "RunFSM";

    /// <summary>
    /// Prefixes of the names of actions that notice where players are, whose events players cause.
    /// </summary>
    private static readonly string[] DetectionActionPrefixes = [
        "CheckAlertRange", "CheckHeroPerformanceRegion", "Trigger2dEvent", "CheckXPosition", "CheckYPosition",
        "TriggerEnterEventSubscribe", "CheckTrackTriggerCount", "CheckCanSeeHero"
    ];

    /// <summary>
    /// The fields of each action type that hold events.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> EventFields = new();

    /// <summary>
    /// The boss rooms of the current scene, by their root object.
    /// </summary>
    private readonly Dictionary<Transform, BossRoom> _bossRooms = new();

    /// <summary>
    /// The boss room of each FSM, or null for FSMs outside boss rooms.
    /// </summary>
    private readonly Dictionary<Fsm, BossRoom?> _fsmBossRooms = new();

    /// <summary>
    /// What the FSMs of the boss rooms of the current scene are, read once each, as a reading of a room for what woke
    /// in it meanwhile reads every FSM of it (see AnalyzeRoom).
    /// </summary>
    private readonly Dictionary<Fsm, FightGraph> _fightGraphs = new();

    /// <summary>
    /// Where the player who passed on the event that is being sent is, while the scene host sends it.
    /// </summary>
    private Vector2? _forwardedAnchor;

    /// <summary>
    /// When each event of a boss room may be passed on to the scene host again, in unscaled seconds, by the path of the
    /// room and the name of the event.
    /// </summary>
    private readonly Dictionary<string, float> _nextForwardTimes = new();

    /// <summary>
    /// When the local player may be told again that an event they passed on waits for other players, in unscaled
    /// seconds.
    /// </summary>
    private float _nextForwardNoticeTime;

    /// <summary>
    /// Registers the hooks for boss rooms that start from events.
    /// </summary>
    private void RegisterEventHooks() {
        _hooks.Add(
            typeof(Fsm).GetMethod("Event", InstanceFlags, null, [typeof(FsmEventTarget), typeof(FsmEvent)], null),
            new Action<Action<Fsm, FsmEventTarget, FsmEvent>, Fsm, FsmEventTarget, FsmEvent>(OnFsmEvent)
        );
    }

    /// <summary>
    /// Passes events that start a fight on to the scene host, when an object of the local player sends them to other
    /// objects before the fight began.
    /// </summary>
    private void OnFsmEvent(
        Action<Fsm, FsmEventTarget, FsmEvent> orig,
        Fsm self,
        FsmEventTarget eventTarget,
        FsmEvent fsmEvent
    ) {
        // What this game's challenge spot tells its receiver as it makes another player's challenge here too is not
        // heard again (see ChallengeSpots)
        if (KeepsChallengeTell(self, eventTarget, fsmEvent)) {
            return;
        }

        orig(self, eventTarget, fsmEvent);

        if (fsmEvent?.Name is not { } eventName || eventTarget == null ||
            eventTarget.target == FsmEventTarget.EventTarget.Self || !_netClient.IsConnected) {
            return;
        }

        // Some challenges are told to every game (see ChallengeSpots)
        NoteChallengeTell(self, eventTarget, eventName);
        if (!IsFollower()) {
            return;
        }

        var room = GetBossRoom(self);
        if (room == null || room.FightBegan || !room.FightEvents.Contains(eventName) || GetInfo(self).IsCreature) {
            return;
        }

        // What a talk tells the boss as it ends comes in each game from the talk of its own player, and waits there
        // until every player is through theirs (see TryHoldFightGate). Passed on, it began the fight as the first
        // player was through, and the roar cut off the scene host's player, who still read (both logs of 12-25,
        // 22:31:14.729 and 22:31:14.813)
        if (_dialogueFsms.Contains(self)) {
            return;
        }

        // Objects may send an event every frame
        var path = ScenePath.Get(room.Root);
        var key = path + "\n" + eventName;
        if (_nextForwardTimes.TryGetValue(key, out var nextForwardTime) && Time.unscaledTime < nextForwardTime) {
            return;
        }

        _nextForwardTimes[key] = Time.unscaledTime + ForwardInterval;
        Logger.Info($"Passing event '{eventName}' of '{GetPath(self)}' on to the scene host");
        Send(BossRoomUpdateKind.RoomEvent, path, "", "", "", eventName, objectScene: room.Root.gameObject.scene.name);

        var shape = room.Wait?.Shape ?? GetRoomShape(room, GetLocalAnchor(room, self));
        if (room.Started || AreAllInRoom(shape)) {
            return;
        }

        // The scene host holds the event for its bosses, so the local player waits in the room until everyone is in,
        // while the intro of the room plays on for a while first
        room.ForwardPending = true;
        BeginRoomWait(room, shape, null, null, false);

        // The local player wouldn't know why nothing happens, unless an object of the room already waits here
        if (Time.unscaledTime >= _nextForwardNoticeTime && !HoldsEventOf(room)) {
            _nextForwardNoticeTime = Time.unscaledTime + NoticeInterval;
            UiManager.InternalChatBox.AddMessage(WaitingMessage);
        }
    }

    /// <summary>
    /// Sends an event that another player's object sent to the bosses of the scene host that wait for it.
    /// </summary>
    private void OnRoomEvent(BossRoomUpdate update) {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) {
            return;
        }

        var rootObject = FindObject(update);
        if (rootObject == null) {
            return;
        }

        var room = GetBossRoom(rootObject.transform);
        if (room.FightBegan) {
            return;
        }

        Vector2? anchor = _playerData.TryGetValue(update.PlayerId, out var playerData) &&
                          playerData.PlayerContainer != null
            ? PlayerTargetRegistry.GetPlayerPlace(playerData.PlayerContainer)
            : null;
        foreach (var playMakerFsm in rootObject.GetComponentsInChildren<PlayMakerFSM>()) {
            var fsm = playMakerFsm.Fsm;
            if (!playMakerFsm.enabled || fsm?.ActiveState is not { } state || !GetInfo(fsm).IsCreature ||
                !IsEventStart(room, fsm, state, update.EventName)) {
                continue;
            }

            Logger.Info($"Another player sent '{update.EventName}' to '{GetPath(fsm)}'");
            _forwardedAnchor = anchor;
            try {
                fsm.Event(update.EventName);
            } finally {
                _forwardedAnchor = null;
            }
        }
    }

    /// <summary>
    /// The boss room whose fight an event in a state of an FSM starts, or null if it starts none, or one that started
    /// already.
    /// </summary>
    private BossRoom? FindRoomStartedBy(Fsm fsm, FsmState state, string eventName) {
        var room = GetBossRoom(fsm);
        if (room == null || room.Started || !room.StartEventNames.Contains(eventName)) {
            return null;
        }

        // Triggers wait in their own way
        if (!IsEventStart(room, fsm, state, eventName) || GetStartTrigger(fsm, state, eventName) != null) {
            return null;
        }

        // When the boss of the room waits for every player, the room's own objects play their part of the intro for
        // each player as they come in
        if (room.HasBossStarts && !GetInfo(fsm).IsCreature) {
            return null;
        }

        // Of the events that an object sends itself, only those of noticing players are caused by players
        return FsmExecutionStack.ExecutingFsm == fsm && !IsDetectionEvent(state, eventName) ? null : room;
    }

    /// <summary>
    /// Holds back an event that starts the fight of a boss room, or of an arena that counts as a boss, until every
    /// player is in the room.
    /// </summary>
    /// <returns>Whether the event is held back.</returns>
    private bool TryHoldEventStart(Fsm fsm, FsmState state, string eventName) {
        // Started already where it came from: a step of the scene host's creature
        if (Entity.OwnCreatures.PlaysSceneHostsStep(fsm)) {
            return false;
        }

        var room = FindRoomStartedBy(fsm, state, eventName) ?? FindArenaStartedBy(fsm, state.Name, eventName);
        if (room == null) {
            return false;
        }

        if (IsOverForSceneHost(room)) {
            if (!room.SaidOver) {
                room.SaidOver = true;
                Logger.Info(
                    $"'{GetPath(fsm)}' does not hear '{eventName}': the scene host's game has no fight in boss arena " +
                    $"'{GetRoomPath(room)}' any more"
                );
            }

            return true;
        }

        // A sign of a player, or what one sets off, is never held for later, and leaves what waits as it is: one that
        // comes before every player is in the room never reached the boss (see ShutsOutSign)
        if (Entity.PlayerSigns.IsGivingOne || Entity.PlayerSigns.Contains(eventName)) {
            if (!AreAllInRoom(SignShape(room, fsm))) {
                Logger.Info($"'{GetPath(fsm)}' does not hear '{eventName}': not every player is in the room yet");
                return true;
            }

            room.Started = true;
            OnBossFightStarting(room);
            return false;
        }

        var shape = FindHeld(fsm, state, eventName)?.Shape ??
                    GetRoomShape(room, _forwardedAnchor ?? GetLocalAnchor(room, fsm));
        if (AreAllInRoom(shape)) {
            room.Started = true;
            OnBossFightStarting(room);
            return false;
        }

        KeepUntilAllInRoom(fsm, state, eventName, room, shape, "every player is in the room");
        return true;
    }

    /// <summary>
    /// Keeps an event that would start the fight of a boss room until every player is in the room, with the local
    /// player kept in the room meanwhile, free to move (see <see cref="BeginRoomWait"/>): an event that starts the
    /// fight, a challenge at a spot, a call of a fight, whatever act of the player's sent it.
    /// </summary>
    /// <param name="fsm">The state machine that waits.</param>
    /// <param name="state">The state that it waits in.</param>
    /// <param name="eventName">The event.</param>
    /// <param name="room">The boss room.</param>
    /// <param name="shape">The part of the room that every player must be in.</param>
    /// <param name="why">What it waits for, for the log.</param>
    /// <returns>What is kept.</returns>
    private HeldEvent KeepUntilAllInRoom(
        Fsm fsm,
        FsmState state,
        string eventName,
        BossRoom room,
        RoomShape shape,
        string why
    ) {
        var heroController = HeroController.instance;
        var isLocalThere = heroController != null && shape.Contains(heroController.transform.position);

        // One that is kept already and now waits for something else, as a challenge that waited for a player in its
        // room and then for one clear of its gates, is kept as it is, with the new reason in the log: it is asked
        // again in every frame, and the control that the act took was given back as the player made it. Given back
        // again at each change, a player who meanwhile lay down or talked had theirs back in the middle of that
        var wasKept = _heldEvents.TryGetValue(fsm, out var before) && before.StateName == state.Name &&
                      before.EventName == eventName;
        if (Hold(fsm, state, eventName, why, isLocalThere) is { } held && !wasKept) {
            held.Shape = shape;
            held.HoldStill(fsm.GameObject);

            // An interaction that took control from the local player, like talking, gives it back right away, while an
            // intro that sent the event plays on for a while first. An event that another player passed on didn't take
            // control from the local player, who may be busy elsewhere, like sitting on a bench
            var sender = FsmExecutionStack.ExecutingFsm;
            BeginRoomWait(room, shape, held, fsm, _forwardedAnchor == null && (sender == null || sender == fsm));
        }

        return _heldEvents[fsm];
    }

    /// <summary>
    /// Whether an FSM of a boss room hears no sign of a player in a state (see Entity.PlayerSigns), because not every
    /// player is in the room yet: one of the fight's own - one that begins it, or that an event starts it from - while
    /// it waits for the fight. A sign is not held back for later like an event that starts a fight, which would start
    /// it once everybody is there from a taunt that came before: it never reaches the boss (the user, 10-14).
    /// </summary>
    /// <param name="fsm">The FSM.</param>
    /// <param name="stateName">The state it is in.</param>
    private bool ShutsOutSign(Fsm fsm, string stateName) {
        if (!IsHoldActive() ||
            GetBossRoom(fsm) is not { Started: false, FightBegan: false } room ||
            !room.PreFightStates.TryGetValue(fsm, out var waits) || !waits.Contains(stateName) ||
            (!room.BaseFightStates.TryGetValue(fsm, out var began) || began.Count == 0) &&
            (!room.EventStarts.TryGetValue(fsm, out var starts) || starts.Count == 0)) {
            return false;
        }

        return !AreAllInRoom(SignShape(room, fsm));
    }

    /// <summary>
    /// The part of a boss room that every player must be in for an FSM of it to hear a sign: that of the wait of the
    /// room if it waits, or else the one around the local player or the FSM.
    /// </summary>
    private static RoomShape SignShape(BossRoom room, Fsm fsm) {
        return room.Wait?.Shape ?? GetRoomShape(room, GetLocalAnchor(room, fsm));
    }

    /// <summary>
    /// Remembers that the fight of the boss room of an FSM began, if the FSM went into a state that closes gates or
    /// shows the title of a boss. Events don't wait for players anymore after that, and aren't passed on either.
    /// </summary>
    private void MarkFightBegan(Fsm fsm, string stateName) {
        if (GetBossRoom(fsm) is not { FightBegan: false } room ||
            !room.BaseFightStates.TryGetValue(fsm, out var baseFightStates) || !baseFightStates.Contains(stateName)) {
            return;
        }

        // The room's own objects close gates in each player's intro, before the boss that waits for every player starts
        if (room.HasBossStarts && !GetInfo(fsm).IsCreature) {
            return;
        }

        room.FightBegan = true;
        room.Started = true;
        OnBossFightStarting(room);
    }

    /// <summary>
    /// Has the tense music before a fight end as that begins also where the local player has not come to where it plays
    /// yet: what still waits for them there has no way for the end of it, and played it under the fight once they
    /// walked in (two test games, 12-23). In a game of one nobody begins the fight from further off than that. In one
    /// arena its start ends it.
    /// </summary>
    /// <returns>Whether it ended so.</returns>
    private bool EndsTensionAhead(Fsm fsm, string eventName) {
        if (eventName is not (TensionEndEvent or ArenaCoop.WaveStartEvent) ||
            !fsm.GameObject.name.Contains(TensionNamePart) || !IsCoopActive() || fsm.ActiveState is not { } state ||
            Array.Exists(state.Transitions, way => way.EventName == eventName) ||
            fsm.States.SelectMany(each => each.Transitions).FirstOrDefault(way => way.EventName == eventName)
                is not { } end || state.Name == end.ToState) {
            return false;
        }

        Logger.Info(
            $"The tense music of '{GetPath(fsm)}' ends in '{state.Name}', before the local player came to it: the " +
            "fight begins"
        );
        fsm.SetState(end.ToState);
        return true;
    }

    /// <summary>
    /// Whether the local player and every other connected player are in a room (see <see cref="HaveAllArrivedAt"/>).
    /// With nobody to wait for, it isn't asked where the local player is either.
    /// </summary>
    private bool AreAllInRoom(RoomShape shape) {
        var heroController = HeroController.instance;
        return HaveAllArrivedAt(
            player => heroController != null && IsIn(heroController.gameObject) && IsIn(player.PlayerContainer)
        );

        bool IsIn(GameObject? figure) =>
            figure != null && shape.Contains(PlayerTargetRegistry.GetPlayerPlace(figure));
    }

    /// <summary>
    /// Gets a point in a room to find its shape from: the local player if they are where the camera locks, else the
    /// object that waits for the event.
    /// </summary>
    private static Vector2 GetLocalAnchor(BossRoom room, Fsm fsm) {
        var heroController = HeroController.instance;
        var heroPosition = heroController != null ? (Vector2) heroController.transform.position : (Vector2?) null;
        if (heroPosition is { } position && (room.LockAreas.Count == 0 || IsInRegions(room.LockAreas, position))) {
            return position;
        }

        var ownerPosition = fsm.GameObject != null
            ? (Vector2) fsm.GameObject.transform.position
            : (Vector2) room.Root.position;
        return IsInRegions(room.LockAreas, ownerPosition) ? ownerPosition : heroPosition ?? ownerPosition;
    }

    /// <summary>
    /// Gets the shape of the part of a room that contains a point: the camera locks of the room around it, on its side
    /// of each gate. A boss arena is one part, wherever it is asked from.
    /// </summary>
    private static RoomShape GetRoomShape(BossRoom room, Vector2 anchor) {
        return room.ArenaShape ?? RoomShape.Around(anchor, room.LockAreas, room.GateColliders);
    }

    /// <summary>
    /// Gets the bounds of a collider in the world, also for colliders that are inactive.
    /// </summary>
    internal static Rect? GetWorldBounds(Collider2D collider) {
        var offset = collider.offset;
        var points = new List<Vector2>();
        switch (collider) {
            case BoxCollider2D box:
                AddCorners(points, offset, box.size / 2f);
                break;
            case CapsuleCollider2D capsule:
                AddCorners(points, offset, capsule.size / 2f);
                break;
            case CircleCollider2D circle:
                AddCorners(points, offset, Vector2.one * circle.radius);
                break;
            case PolygonCollider2D polygon:
                for (var i = 0; i < polygon.pathCount; i++) {
                    points.AddRange(polygon.GetPath(i).Select(point => point + offset));
                }

                break;
            case EdgeCollider2D edge:
                points.AddRange(edge.points.Select(point => point + offset));
                break;
        }

        if (points.Count == 0) {
            return null;
        }

        var transform = collider.transform;
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        foreach (var point in points) {
            var world = (Vector2) transform.TransformPoint(point);
            min = Vector2.Min(min, world);
            max = Vector2.Max(max, world);
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    /// <summary>
    /// Adds the corners of a box around a center to a list of points.
    /// </summary>
    private static void AddCorners(List<Vector2> points, Vector2 center, Vector2 halfSize) {
        points.Add(center - halfSize);
        points.Add(center + halfSize);
        points.Add(new Vector2(center.x - halfSize.x, center.y + halfSize.y));
        points.Add(new Vector2(center.x + halfSize.x, center.y - halfSize.y));
    }

    /// <summary>
    /// Whether an event in a state of an FSM of a boss room starts its fight, while the FSM waits for its fight.
    /// </summary>
    private static bool IsEventStart(BossRoom room, Fsm fsm, FsmState state, string eventName) {
        if (!room.EventStarts.TryGetValue(fsm, out var starts) || starts.Count == 0) {
            return false;
        }

        return starts.Contains(GetTransitionKey(state.Name, eventName)) ||
               (starts.Contains(GetTransitionKey("", eventName)) &&
                room.PreFightStates.TryGetValue(fsm, out var preFightStates) && preFightStates.Contains(state.Name));
    }

    /// <summary>
    /// Whether an event is a reaction to fighting, like taking damage or being stunned, which never waits: a player who
    /// attacks a boss already started its fight.
    /// </summary>
    private static bool IsCombatEvent(string eventName) {
        return eventName.Contains("DAMAGE") || eventName.Contains("STUN") || eventName.Contains("PARRY") ||
               eventName == "BLOCKED HIT";
    }

    /// <summary>
    /// Whether an action in a state that notices where players are sends the given event.
    /// </summary>
    private static bool IsDetectionEvent(FsmState state, string eventName) {
        foreach (var action in state.Actions ?? []) {
            if (action == null || !action.Enabled || !IsDetectionAction(action)) {
                continue;
            }

            var names = new HashSet<string>();
            AddEventFieldNames(action, names);
            if (names.Contains(eventName)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an action notices where players are.
    /// </summary>
    private static bool IsDetectionAction(FsmStateAction? action) {
        if (action == null) {
            return false;
        }

        var name = action.GetType().Name;
        if (!DetectionActionPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))) {
            return false;
        }

        // Position checks of the object itself, like whether it landed, don't notice players
        return (!name.StartsWith("CheckXPosition", StringComparison.Ordinal) &&
                !name.StartsWith("CheckYPosition", StringComparison.Ordinal)) ||
               GetActionField(action, "gameObject") is not FsmOwnerDefault {
                   OwnerOption: OwnerDefaultOption.UseOwner
               };
    }

    /// <summary>
    /// Adds the names of the events that an action holds to a set.
    /// </summary>
    private static void AddEventFieldNames(FsmStateAction action, HashSet<string> names) {
        foreach (var field in GetEventFields(action.GetType())) {
            switch (field.GetValue(action)) {
                case FsmEvent { Name: { Length: > 0 } name }:
                    names.Add(name);
                    break;
                case FsmEvent[] events:
                    foreach (var fsmEvent in events) {
                        if (fsmEvent?.Name is { Length: > 0 } eventName) {
                            names.Add(eventName);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// The fields of a type of action that hold events.
    /// </summary>
    private static FieldInfo[] GetEventFields(Type type) {
        if (!EventFields.TryGetValue(type, out var fields)) {
            fields = type.GetFields(InstanceFlags)
                .Where(field => field.FieldType == typeof(FsmEvent) || field.FieldType == typeof(FsmEvent[]))
                .ToArray();
            EventFields[type] = fields;
        }

        return fields;
    }

    /// <summary>
    /// Gets the boss room that an FSM is in, or null if it isn't in one. FSMs of arenas aren't in boss rooms.
    /// </summary>
    private BossRoom? GetBossRoom(Fsm fsm) {
        if (!_fsmBossRooms.TryGetValue(fsm, out var room)) {
            var gameObject = fsm.GameObject;
            var root = gameObject == null || gameObject.GetComponentInParent<BattleScene>(true) != null
                ? null
                : FindBossRoot(gameObject.transform);
            room = root == null ? null : GetBossRoom(root);
            _fsmBossRooms[fsm] = room;
        }

        // Objects that woke up after the room was read may start the fight too; one that starts it from beside the room
        // (see FindStartFromOutside) is never found in it, and had it read anew every second for the whole fight
        if (room != null && fsm.Owner != null && !room.AwakeFsms.Contains(fsm) &&
            Time.unscaledTime >= room.NextAnalysisTime && fsm.GameObject.transform.IsChildOf(room.Root)) {
            AnalyzeRoom(room);
        }

        return room;
    }

    /// <summary>
    /// Gets the boss room with the given root object.
    /// </summary>
    private BossRoom GetBossRoom(Transform root) {
        if (!_bossRooms.TryGetValue(root, out var room)) {
            room = new BossRoom(root);
            _bossRooms[root] = room;
            AnalyzeRoom(room);
        }

        return room;
    }

    /// <summary>
    /// Finds the outermost boss scene that an object is in.
    /// </summary>
    internal static Transform? FindBossRoot(Transform transform) {
        Transform? root = null;
        for (var current = transform; current != null; current = current.parent) {
            if (current.name.StartsWith(BossSceneNamePrefix, StringComparison.Ordinal)) {
                root = current;
            }
        }

        return root;
    }

    /// <summary>
    /// Reads where a boss room is and which events start its fight.
    /// </summary>
    private void AnalyzeRoom(BossRoom room) {
        room.NextAnalysisTime = Time.unscaledTime + RoomAnalysisInterval;
        room.LockAreas.Clear();
        room.GateColliders.Clear();
        room.Gates.Clear();
        room.AwakeFsms.Clear();
        if (room.Root == null) {
            return;
        }

        foreach (var lockArea in room.Root.GetComponentsInChildren<CameraLockArea>(true)) {
            room.LockAreas.AddRange(lockArea.GetComponents<Collider2D>());
        }

        var graphs = new List<FightGraph>();
        var seen = new HashSet<Fsm>();
        foreach (var playMakerFsm in room.Root.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var fsm = playMakerFsm.Fsm;
            if (fsm?.GameObject == null || !seen.Add(fsm)) {
                continue;
            }

            // One whose actions can't be read yet is read as its object wakes, which reads the room again
            // (GetBossRoom, see IsReadable)
            var readable = IsReadable(fsm);
            if (fsm.Owner != null && readable) {
                room.AwakeFsms.Add(fsm);
            }

            if (fsm.GameObject.GetComponentInParent<BattleScene>(true) != null) {
                continue;
            }

            var info = GetInfo(fsm);
            if (info.IsGate) {
                room.Gates.Add(fsm);
                foreach (var collider in fsm.GameObject.GetComponentsInChildren<Collider2D>(true)) {
                    if (!collider.isTrigger && !room.GateColliders.Contains(collider)) {
                        room.GateColliders.Add(collider);
                    }
                }

                continue;
            }

            if (!readable) {
                continue;
            }

            if (!_fightGraphs.TryGetValue(fsm, out var graph)) {
                try {
                    graph = new FightGraph(fsm, info.IsCreature);
                } catch (Exception e) {
                    Logger.Warn($"Could not read FSM '{fsm.Name}' of boss room '{room.Root.name}':\n{e}");
                    continue;
                }

                _fightGraphs[fsm] = graph;
            }

            graph.Reset();
            graphs.Add(graph);
        }

        room.FightEvents.Clear();
        room.StartEventNames.Clear();
        room.EventStarts.Clear();
        room.PreFightStates.Clear();
        room.BaseFightStates.Clear();

        // Fights start in states that close gates or show the title of a boss, and in states that send events that
        // start fights in other objects of the room
        for (var round = 0; round < 8; round++) {
            var changed = false;
            foreach (var graph in graphs) {
                changed |= graph.AddSendersOf(room.FightEvents);
                graph.UpdateStates();
                foreach (var eventName in graph.GetFightEvents()) {
                    changed |= room.FightEvents.Add(eventName);
                }
            }

            if (!changed) {
                break;
            }
        }

        foreach (var graph in graphs) {
            graph.AddSendersOf(room.FightEvents);
            graph.UpdateStates();
            room.PreFightStates[graph.Fsm] = graph.PreFightStates;
            room.BaseFightStates[graph.Fsm] = graph.BaseFightStates;

            var starts = graph.GetEventStarts();
            room.EventStarts[graph.Fsm] = starts;
            foreach (var key in starts) {
                room.StartEventNames.Add(key[(key.IndexOf('\n') + 1)..]);
            }
        }

        // A boss that starts from its own events or triggers can wait for every player by itself
        room.HasBossStarts = graphs.Any(graph =>
            graph.IsCreature && (room.EventStarts[graph.Fsm].Count > 0 || GetInfo(graph.Fsm).StartTriggers.Count > 0)
        );

        Logger.Info(
            $"Boss room '{ScenePath.Get(room.Root)}': {room.LockAreas.Count} camera locks, " +
            $"{room.GateColliders.Count} gate colliders, boss waits: {room.HasBossStarts}, " +
            $"fights start with: {string.Join(", ", room.StartEventNames)}"
        );
    }

    /// <summary>
    /// Forgets the boss rooms of the current scene.
    /// </summary>
    private void ClearBossRooms() {
        _bossRooms.Clear();
        _arenaRooms.Clear();
        _fsmBossRooms.Clear();
        _fightGraphs.Clear();
        _nextForwardTimes.Clear();
    }

    /// <summary>
    /// A boss scene: where its camera locks and gates are, and which events start its fight.
    /// </summary>
    private sealed class BossRoom {
        /// <summary>
        /// The root object of the boss scene.
        /// </summary>
        public readonly Transform Root;

        /// <summary>
        /// The colliders of the camera locks of the boss scene.
        /// </summary>
        public readonly List<Collider2D> LockAreas = [];

        /// <summary>
        /// The solid colliders of the gates of the boss scene.
        /// </summary>
        public readonly List<Collider2D> GateColliders = [];

        /// <summary>
        /// The names of the events that start the fight when an object of the room receives them while it waits, which
        /// makes the objects that send them start the fight too.
        /// </summary>
        public readonly HashSet<string> FightEvents = [];

        /// <summary>
        /// The names of all events that start the fight in one of the objects of the room.
        /// </summary>
        public readonly HashSet<string> StartEventNames = [];

        /// <summary>
        /// The transitions of each FSM of the room that start its fight.
        /// </summary>
        public readonly Dictionary<Fsm, HashSet<string>> EventStarts = new();

        /// <summary>
        /// The states of each FSM of the room in which it waits for its fight.
        /// </summary>
        public readonly Dictionary<Fsm, HashSet<string>> PreFightStates = new();

        /// <summary>
        /// The states of each FSM of the room in which its fight began: they close gates or show the title of a boss.
        /// </summary>
        public readonly Dictionary<Fsm, HashSet<string>> BaseFightStates = new();

        /// <summary>
        /// The FSMs of the room that were awake when it was read.
        /// </summary>
        public readonly HashSet<Fsm> AwakeFsms = [];

        /// <summary>
        /// When the room may be read again, in unscaled seconds.
        /// </summary>
        public float NextAnalysisTime;

        /// <summary>
        /// Whether the fight of the room started, with every player in it or because its gates closed, after which its
        /// events don't wait anymore.
        /// </summary>
        public bool Started;

        /// <summary>
        /// Whether an object of the room went into a state where the fight began, after which events aren't passed on
        /// to the scene host anymore.
        /// </summary>
        public bool FightBegan;

        /// <summary>
        /// The FSMs of the gates of the room.
        /// </summary>
        public readonly List<Fsm> Gates = [];

        /// <summary>
        /// Whether a boss of the room starts from its own events or triggers, which wait for every player. The room's
        /// own objects then play their part of the intro for each player as they come in.
        /// </summary>
        public bool HasBossStarts;

        /// <summary>
        /// Whether the local player passed on an event that waits at the scene host until everyone is in the room.
        /// </summary>
        public bool ForwardPending;

        /// <summary>
        /// The arena, for one that counts as a boss (see BossRoomCoop.Arenas), or null for a boss room.
        /// </summary>
        public BattleScene? Arena;

        /// <summary>
        /// The part of the scene that such an arena takes.
        /// </summary>
        public RoomShape? ArenaShape;

        /// <summary>
        /// Whether the local player walked into the trigger of such an arena, whose battle waits for the other players.
        /// </summary>
        public bool BattleHeld;

        /// <summary>
        /// Whether the log says already that such an arena is not fought here (see IsOverForSceneHost).
        /// </summary>
        public bool SaidOver;

        /// <summary>
        /// The wait of the room for the other players, or null while it doesn't wait.
        /// </summary>
        public RoomWait? Wait;

        public BossRoom(Transform root) {
            Root = root;
        }
    }

    /// <summary>
    /// The part of a room that players must be in: inside its camera locks, on the inner side of its gates.
    /// </summary>
    private sealed class RoomShape {
        /// <summary>
        /// The point that the shape was found from.
        /// </summary>
        public readonly Vector2 Anchor;

        /// <summary>
        /// The camera locks that contain the anchor.
        /// </summary>
        public readonly List<Collider2D> LockAreas = [];

        /// <summary>
        /// The sides of gates that the room is on.
        /// </summary>
        public readonly List<RoomLimit> Limits = [];

        /// <summary>
        /// The areas that are part of the room whatever its camera locks and gates say.
        /// </summary>
        public readonly List<Collider2D> OwnAreas = [];

        /// <summary>
        /// How far, in units, outside its camera locks a point still counts as within them.
        /// </summary>
        private readonly float _lockMargin;

        private RoomShape(Vector2 anchor, float lockMargin) {
            Anchor = anchor;
            _lockMargin = lockMargin;
        }

        /// <summary>
        /// Makes the shape of the part of a room around a point: the camera locks around it, on its side of each gate.
        /// </summary>
        /// <param name="anchor">The point.</param>
        /// <param name="lockAreas">The camera locks of the room.</param>
        /// <param name="gates">The solid colliders of the gates that bound the room.</param>
        /// <param name="lockMargin">How far outside its camera locks a point still counts as within them.</param>
        public static RoomShape Around(
            Vector2 anchor,
            IEnumerable<Collider2D> lockAreas,
            IEnumerable<Collider2D> gates,
            float lockMargin = 0f
        ) {
            var shape = new RoomShape(anchor, lockMargin);
            shape.LockAreas.AddRange(lockAreas.Where(area => area != null && ContainsPoint(area, anchor)));
            foreach (var gate in gates) {
                if (gate == null || GetWorldBounds(gate) is not { } bounds) {
                    continue;
                }

                // A gate blocks along its thin side; a point within its span can't tell which side is inside
                var isVertical = bounds.height >= bounds.width;
                var coordinate = isVertical ? anchor.x : anchor.y;
                var min = isVertical ? bounds.xMin : bounds.yMin;
                var max = isVertical ? bounds.xMax : bounds.yMax;
                if (coordinate < min) {
                    shape.Limits.Add(new RoomLimit(isVertical, min, true));
                } else if (coordinate > max) {
                    shape.Limits.Add(new RoomLimit(isVertical, max, false));
                }
            }

            return shape;
        }

        /// <summary>
        /// Whether a point is in the room.
        /// </summary>
        public bool Contains(Vector2 point) {
            if (IsInRegions(OwnAreas, point)) {
                return true;
            }

            if (LockAreas.Count > 0 && !IsWithinLocks(point)) {
                return false;
            }

            foreach (var limit in Limits) {
                var coordinate = limit.IsVertical ? point.x : point.y;
                if (limit.IsBelow ? coordinate >= limit.Value : coordinate <= limit.Value) {
                    return false;
                }
            }

            return LockAreas.Count > 0 ||
                   Vector2.Distance(point, Anchor) <= (Limits.Count > 0 ? GateRoomRadius : FallbackRoomRadius);
        }

        /// <summary>
        /// Whether a point is within the camera locks of the room, or no further outside of one than its margin.
        /// </summary>
        private bool IsWithinLocks(Vector2 point) {
            if (IsInRegions(LockAreas, point)) {
                return true;
            }

            return _lockMargin > 0f && LockAreas.Any(area =>
                area != null && GetWorldBounds(area) is { } bounds &&
                point.x >= bounds.xMin - _lockMargin && point.x <= bounds.xMax + _lockMargin &&
                point.y >= bounds.yMin - _lockMargin && point.y <= bounds.yMax + _lockMargin
            );
        }
    }

    /// <summary>
    /// The side of a gate that a room is on: below or above a coordinate, horizontally for gates that stand upright.
    /// </summary>
    private readonly struct RoomLimit {
        public readonly bool IsVertical;
        public readonly float Value;
        public readonly bool IsBelow;

        public RoomLimit(bool isVertical, float value, bool isBelow) {
            IsVertical = isVertical;
            Value = value;
            IsBelow = isBelow;
        }
    }

    /// <summary>
    /// The states and transitions of one FSM of a boss room, for finding out which events start the fight.
    /// </summary>
    private sealed class FightGraph {
        /// <summary>
        /// The FSM.
        /// </summary>
        public readonly Fsm Fsm;

        /// <summary>
        /// Whether the FSM belongs to a creature.
        /// </summary>
        public readonly bool IsCreature;

        /// <summary>
        /// The states in which the fight began: they close gates or show the title of a boss.
        /// </summary>
        public readonly HashSet<string> BaseFightStates = [];

        /// <summary>
        /// The states in which the FSM waits for its fight, as of the last update.
        /// </summary>
        public HashSet<string> PreFightStates { get; private set; } = [];

        private readonly FsmState[] _states;
        private readonly Dictionary<string, FsmState> _statesByName = new();
        private readonly Dictionary<string, HashSet<string>> _ownEvents = new();
        private readonly HashSet<string> _subFsmStates = [];

        private readonly Dictionary<string, List<string>> _sentEvents = new();
        private readonly HashSet<string> _fightStates = [];
        private HashSet<string> _leadingStates = [];
        private HashSet<string> _inevitableStates = [];
        private HashSet<string> _fightReachableStates = [];
        private HashSet<string> _entryStates = [];

        public FightGraph(Fsm fsm, bool isCreature) {
            Fsm = fsm;
            IsCreature = isCreature;
            _states = fsm.States ?? [];
            foreach (var state in _states) {
                _statesByName[state.Name] = state;
                var ownEvents = new HashSet<string> { FinishedEventName };
                var sentEvents = new List<string>();
                foreach (var action in state.Actions ?? []) {
                    // Disabled actions never run
                    if (action == null || !action.Enabled) {
                        continue;
                    }

                    // Nor does the test of whether the game runs in its editor say anything in the game itself. Taken
                    // for a step of the state's own, the event it would say there made the state in which a boss waits
                    // for the lift's own FSM to wake it one that starts the fight by itself, so the event was never
                    // held for the other player: the fight that the walk out of the lift starts, once it was fought
                    // before, began with that player in another room (the user, 11-09), and the one that the arrival
                    // film starts, the first time, as the first player's film ended (the user, 11-07)
                    var actionName = action.GetType().Name;
                    if (actionName == "CheckIsInEditor") {
                        continue;
                    }
                    if (GetSentEventName(action) is { } sentEvent) {
                        sentEvents.Add(sentEvent);
                        if (CloseEventNames.Contains(sentEvent)) {
                            BaseFightStates.Add(state.Name);
                        }
                    }

                    if (isCreature && actionName == BossTitleActionName) {
                        BaseFightStates.Add(state.Name);
                    }

                    // Whatever another FSM run by the state sends back happens by itself too
                    if (actionName.StartsWith(SubFsmActionPrefix, StringComparison.Ordinal)) {
                        _subFsmStates.Add(state.Name);
                    }

                    // Events of actions that notice players are caused by players, not by the state itself
                    if (!IsDetectionAction(action)) {
                        AddEventFieldNames(action, ownEvents);
                    }
                }

                _ownEvents[state.Name] = ownEvents;
                _sentEvents[state.Name] = sentEvents;
            }

            _fightStates.UnionWith(BaseFightStates);
        }

        /// <summary>
        /// Lets go of what the last reading of the room found from the other FSMs of it, for the next reading, which
        /// finds it again (see AddSendersOf); what the FSM itself is stays.
        /// </summary>
        public void Reset() {
            _fightStates.Clear();
            _fightStates.UnionWith(BaseFightStates);
        }

        /// <summary>
        /// Adds the states that send one of the given events to the states where the fight starts.
        /// </summary>
        /// <returns>Whether states were added.</returns>
        public bool AddSendersOf(HashSet<string> fightEvents) {
            var changed = false;
            foreach (var pair in _sentEvents) {
                if (pair.Value.Any(fightEvents.Contains)) {
                    changed |= _fightStates.Add(pair.Key);
                }
            }

            return changed;
        }

        /// <summary>
        /// Finds the states from which the fight starts by itself, and the states in which the FSM waits for its fight.
        /// </summary>
        public void UpdateStates() {
            UpdateLeadingStates();
            UpdateInevitableStates();
            UpdateFightReachableStates();
            UpdateEntryStates();
            PreFightStates = FindPreFightStates();
        }

        /// <summary>
        /// Finds the states from which the fight starts by steps that happen by themselves.
        /// </summary>
        private void UpdateLeadingStates() {
            _leadingStates = StatesLeadingTo(_fightStates);
        }

        /// <summary>
        /// Finds the states that are no part of the fight and from which the FSM goes into it by steps that happen by
        /// themselves, though not through a state where the fight begins: a boss that waits again where it waited after
        /// a player died to it goes from there at the players as soon as it notices one, with no title and no gate to
        /// close (the user, 11-15).
        /// </summary>
        private void UpdateEntryStates() {
            _entryStates = StatesLeadingTo(_fightReachableStates);
            _entryStates.ExceptWith(_fightReachableStates);
        }

        /// <summary>
        /// The states from which one of the given states is reached by steps that happen by themselves, in at most
        /// MaxEventStartSteps steps, the given states among them.
        /// </summary>
        private HashSet<string> StatesLeadingTo(IEnumerable<string> targets) {
            var sources = new Dictionary<string, List<string>>();
            foreach (var state in _states) {
                foreach (var transition in state.Transitions ?? []) {
                    if (transition.ToState == null || !IsOwnEvent(state.Name, transition.EventName)) {
                        continue;
                    }

                    if (!sources.TryGetValue(transition.ToState, out var list)) {
                        list = [];
                        sources[transition.ToState] = list;
                    }

                    list.Add(state.Name);
                }
            }

            var steps = new Dictionary<string, int>();
            var queue = new Queue<string>();
            foreach (var target in targets) {
                steps[target] = 0;
                queue.Enqueue(target);
            }

            while (queue.Count > 0) {
                var stateName = queue.Dequeue();
                if (steps[stateName] >= MaxEventStartSteps || !sources.TryGetValue(stateName, out var list)) {
                    continue;
                }

                foreach (var source in list) {
                    if (!steps.ContainsKey(source)) {
                        steps[source] = steps[stateName] + 1;
                        queue.Enqueue(source);
                    }
                }
            }

            return new HashSet<string>(steps.Keys);
        }

        /// <summary>
        /// Finds the states from which the fight starts no matter what: every step that happens by itself goes there. A
        /// state that only might start the fight, like one that tests whether it was won before, can still be one in
        /// which the FSM waits for its fight.
        /// </summary>
        private void UpdateInevitableStates() {
            var inevitableStates = new HashSet<string>(_fightStates);
            for (var round = 0; round < MaxEventStartSteps; round++) {
                var added = false;
                foreach (var state in _states) {
                    if (inevitableStates.Contains(state.Name) || !_leadingStates.Contains(state.Name)) {
                        continue;
                    }

                    var hasOwnTransition = false;
                    var allLeadToFight = true;
                    foreach (var transition in state.Transitions ?? []) {
                        if (!IsOwnEvent(state.Name, transition.EventName)) {
                            continue;
                        }

                        hasOwnTransition = true;
                        if (transition.ToState == null || !inevitableStates.Contains(transition.ToState)) {
                            allLeadToFight = false;
                            break;
                        }
                    }

                    if (hasOwnTransition && allLeadToFight) {
                        added |= inevitableStates.Add(state.Name);
                    }
                }

                if (!added) {
                    break;
                }
            }

            _inevitableStates = inevitableStates;
        }

        /// <summary>
        /// Finds the states that the FSM can go to once its fight began.
        /// </summary>
        private void UpdateFightReachableStates() {
            var reachableStates = new HashSet<string>(_fightStates);
            var queue = new Queue<string>(reachableStates);
            while (queue.Count > 0) {
                if (!_statesByName.TryGetValue(queue.Dequeue(), out var state)) {
                    continue;
                }

                foreach (var transition in state.Transitions ?? []) {
                    if (transition.ToState is { } toState && _statesByName.ContainsKey(toState) &&
                        reachableStates.Add(toState)) {
                        queue.Enqueue(toState);
                    }
                }
            }

            _fightReachableStates = reachableStates;
        }

        /// <summary>
        /// Finds the states in which the FSM waits for its fight: reached from its start state through states in which
        /// it can wait. States of the fight itself lie beyond those.
        /// </summary>
        private HashSet<string> FindPreFightStates() {
            var preFightStates = new HashSet<string>();
            if (Fsm.StartState is not { Length: > 0 } startState || !_statesByName.ContainsKey(startState) ||
                !CanWaitIn(startState)) {
                return preFightStates;
            }

            var queue = new Queue<string>();
            preFightStates.Add(startState);
            queue.Enqueue(startState);
            while (queue.Count > 0) {
                foreach (var transition in _statesByName[queue.Dequeue()].Transitions ?? []) {
                    if (transition.ToState is { } toState && _statesByName.ContainsKey(toState) &&
                        CanWaitIn(toState) && preFightStates.Add(toState)) {
                        queue.Enqueue(toState);
                    }
                }
            }

            return preFightStates;
        }

        /// <summary>
        /// Whether the FSM can wait for its fight in a state: the fight doesn't start from it no matter what, and if it
        /// might start from it, the fight doesn't come back to it, like to the state that chooses the next attack.
        /// </summary>
        private bool CanWaitIn(string stateName) {
            return !_inevitableStates.Contains(stateName) &&
                   (!_leadingStates.Contains(stateName) || !_fightReachableStates.Contains(stateName));
        }

        /// <summary>
        /// Gets the events that start the fight when this FSM receives them while it waits for its fight.
        /// </summary>
        public IEnumerable<string> GetFightEvents() {
            foreach (var state in _states) {
                if (!PreFightStates.Contains(state.Name)) {
                    continue;
                }

                foreach (var transition in state.Transitions ?? []) {
                    if (IsStartTransition(state.Name, transition)) {
                        yield return transition.EventName;
                    }
                }
            }
        }

        /// <summary>
        /// Gets the transitions that start the fight from a state in which the FSM waits for it, with an empty state name
        /// for global transitions.
        /// </summary>
        public HashSet<string> GetEventStarts() {
            var starts = new HashSet<string>();
            foreach (var state in _states) {
                if (!PreFightStates.Contains(state.Name)) {
                    continue;
                }

                foreach (var transition in state.Transitions ?? []) {
                    if (IsStartTransition(state.Name, transition)) {
                        starts.Add(GetTransitionKey(state.Name, transition.EventName));
                    }
                }
            }

            foreach (var transition in Fsm.GlobalTransitions ?? []) {
                if (IsStartTransition(null, transition)) {
                    starts.Add(GetTransitionKey("", transition.EventName));
                }
            }

            return starts;
        }

        /// <summary>
        /// Whether a transition is caused from outside the state and leads to the fight by steps that happen by
        /// themselves: to where the fight begins, or as the notice of a player that takes the FSM into the fight by
        /// itself (see <see cref="IsEntryNotice"/>).
        /// </summary>
        private bool IsStartTransition(string? stateName, FsmTransition transition) {
            return transition.EventName is { Length: > 0 } eventName && eventName != FinishedEventName &&
                   !IsCombatEvent(eventName) && transition.ToState is { } toState &&
                   (_leadingStates.Contains(toState) || IsEntryNotice(stateName, eventName, toState)) &&
                   (stateName == null || !IsOwnEvent(stateName, eventName));
        }

        /// <summary>
        /// Whether an event is the notice of a player, by an action of the state that looks for them, that takes the
        /// FSM out of a state that is no part of its fight into one that goes into the fight by itself (see
        /// UpdateEntryStates). Any other way into such a state, like a boss's partner calling it in or the end of a
        /// move that another FSM tells, is a step of a fight that began elsewhere.
        /// </summary>
        private bool IsEntryNotice(string? stateName, string eventName, string toState) {
            return stateName != null && !_fightReachableStates.Contains(stateName) && _entryStates.Contains(toState) &&
                   IsDetectionEvent(_statesByName[stateName], eventName);
        }

        /// <summary>
        /// Whether a state sends an event to itself, like when its actions finish or test something.
        /// </summary>
        private bool IsOwnEvent(string stateName, string? eventName) {
            return eventName != null && (_subFsmStates.Contains(stateName) ||
                                         (_ownEvents.TryGetValue(stateName, out var events) &&
                                          events.Contains(eventName)));
        }
    }
}
