using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Co-op rules for rooms whose gates are closed by PlayMaker FSMs and for boss scenes, which includes most boss rooms.
/// Arenas with a <see cref="BattleScene"/> are left to <see cref="ArenaCoop"/>.
/// A room only starts once every connected player has reached it: the event of the trigger that starts the room is held
/// back until all players have been inside one of its triggers, and the players hear that someone waits for them.
/// Gates only close for the players in the room, so a player who comes back into a running fight can still walk in.
/// When a gate of the scene host opens after it had closed, it opens for the other players too, and when a room starts
/// for another player but not for the scene host, its gates open again for that player.
/// Defeat and encounter records that a room writes for one player are written for the other players in the scene too.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// Binding flags for the private members of the game.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// Prefix of the names of objects that control boss rooms, including rooms without gates.
    /// </summary>
    private const string BossSceneNamePrefix = "Boss Scene";

    /// <summary>
    /// The name of the object under which the game keeps the boss of a room and its intro in a room without a boss
    /// scene (see <see cref="IsInBossControl"/>).
    /// </summary>
    private const string BossControlName = "Boss Control";

    /// <summary>
    /// How many transitions may lead from a trigger to the state that closes the gates.
    /// </summary>
    private const int MaxCloseSteps = 4;

    /// <summary>
    /// How long, in seconds, the scene host gives its room to start after the room started for another player.
    /// </summary>
    private const float StartCheckTime = 15f;

    /// <summary>
    /// How often, in seconds, the triggers of a room are searched again while none were found.
    /// </summary>
    private const float RegionResolveInterval = 1f;

    /// <summary>
    /// The distance between the points that are checked along the path of a player during a frame.
    /// </summary>
    private const float SampleSpacing = 0.25f;

    /// <summary>
    /// The distance that a player can move in a frame before it counts as a teleport.
    /// </summary>
    private const float MaxSampledDistance = 10f;

    /// <summary>
    /// How long, in seconds, a message about waiting players isn't repeated.
    /// </summary>
    private const float NoticeInterval = 30f;

    /// <summary>
    /// The event that opens a gate for a player whose room can't start.
    /// </summary>
    private const string OpenGateEventName = "BG OPEN";

    /// <summary>
    /// The message for a player who waits in a room for the other players.
    /// </summary>
    private string WaitingMessage => _playerData.Count <= 1
        ? Lang.Pick("Waiting for your teammate to catch up...", "正在等队友跟上来……")
        : Lang.Pick("Waiting for your teammates to catch up...", "正在等队友们跟上来……");

    /// <summary>
    /// The message for a player whose teammate waits in a room.
    /// </summary>
    private string TeammateWaitingMessage => _playerData.Count <= 1
        ? Lang.Pick("Your teammate is waiting for you.", "你的队友正在等你。")
        : Lang.Pick("A teammate is waiting for you.", "有队友正在等你。");

    /// <summary>
    /// Events that close gates.
    /// </summary>
    private static readonly HashSet<string> CloseEventNames = ["BG CLOSE", "BG QUICK CLOSE"];

    /// <summary>
    /// Events that open gates or remove them.
    /// </summary>
    private static readonly HashSet<string> OpenEventNames = ["BG OPEN", "BG QUICK OPEN", "BG DESTROY"];

    /// <summary>
    /// The kind of trigger of each action type.
    /// </summary>
    private static readonly Dictionary<Type, TriggerKind> TriggerKinds = new();

    /// <summary>
    /// Reflected fields of actions, by action type and field name.
    /// </summary>
    private static readonly Dictionary<(Type, string), FieldInfo?> ActionFields = new();

    /// <summary>
    /// The net client for sending room updates to other players.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The data of the other connected players, by player ID.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// The entity manager, which knows whether the local player is the scene host.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// What this class found out about the FSMs in the current scene.
    /// </summary>
    private readonly Dictionary<Fsm, FsmInfo> _fsmInfos = new();

    /// <summary>
    /// The FSMs of the current scene that were searched for triggers that start rooms.
    /// </summary>
    private readonly HashSet<Fsm> _scannedFsms = [];

    /// <summary>
    /// The FSMs of the current scene with triggers that start rooms.
    /// </summary>
    private readonly HashSet<Fsm> _startFsms = [];

    /// <summary>
    /// The players who reached each room of the current scene, by the FSM that starts the room.
    /// </summary>
    private readonly Dictionary<Fsm, RoomArrivals> _arrivals = new();

    /// <summary>
    /// The gates that are closed for the local player, with the FSM that closed each of them if it is known.
    /// </summary>
    private readonly Dictionary<Fsm, Fsm?> _closedGates = new();

    /// <summary>
    /// The gates that a room closed while the local player was outside, which close once they walk in.
    /// </summary>
    private readonly List<PendingClose> _pendingCloses = [];

    /// <summary>
    /// Rooms that started for another player, which the scene host checks started for it too.
    /// </summary>
    private readonly List<StartCheck> _startChecks = [];

    /// <summary>
    /// The positions of the other players in the local scene in the previous frame, by player ID.
    /// </summary>
    private readonly Dictionary<ushort, Vector2> _remotePositions = new();

    /// <summary>
    /// The hooks for boss room co-op.
    /// </summary>
    private readonly HookSet _hooks = new();

    /// <summary>
    /// The FSMs made since the scene was searched, which <see cref="ScanScene"/> looks at in the next update.
    /// </summary>
    private readonly List<PlayMakerFSM> _madeFsms = [];

    /// <summary>
    /// Whether the scene was searched for FSMs that start rooms since it loaded (see <see cref="ScanScene"/>).
    /// </summary>
    private bool _sceneScanned;

    /// <summary>
    /// FSMs made in a boss room too soon after it was read to have it read again then, each with when it can be.
    /// </summary>
    private readonly List<(Fsm Fsm, float ReadAt)> _roomFsmsToRead = [];

    /// <summary>
    /// Whether this class sends an event to a gate itself, which the hooks let through.
    /// </summary>
    private bool _bypassGates;

    /// <summary>
    /// Whether this class writes a record that another player shared, so that it isn't shared back.
    /// </summary>
    private bool _applyingRecord;

    /// <summary>
    /// The position of the local player in the previous frame, or null.
    /// </summary>
    private Vector2? _lastHeroPosition;

    /// <summary>
    /// The handle of the scene of what is kept from room to room, once <see cref="ScanScene"/> came across it, which
    /// tells it apart without reading its name.
    /// </summary>
    private int? _keptObjectsScene;

    /// <summary>
    /// Where the local player was in the previous frame, for the steps of <see cref="OnHeroControllerUpdate"/>.
    /// </summary>
    private Vector2 _stepFrom;

    /// <summary>
    /// Where the local player is in this frame, for the steps of <see cref="OnHeroControllerUpdate"/>.
    /// </summary>
    private Vector2 _stepTo;

    /// <summary>
    /// The steps of <see cref="OnHeroControllerUpdate"/> while rooms wait for other players, each with its name. Made
    /// once: made in every frame, they were a delegate each and a closure for the positions.
    /// </summary>
    private (Action Step, string Name)[]? _holdSteps;

    /// <summary>
    /// The steps of <see cref="OnHeroControllerUpdate"/> of every frame, each with its name, made once.
    /// </summary>
    private (Action Step, string Name)[]? _frameSteps;

    /// <summary>
    /// When the local player can hear again that a teammate waits for them, in unscaled seconds.
    /// </summary>
    private float _nextTeammateNoticeTime;

    /// <summary>
    /// Whether the loaded save is a two-player save whose partner isn't on the server, who then counts as a player that
    /// every room waits for.
    /// </summary>
    private readonly Func<bool> _isPartnerMissing;

    public BossRoomCoop(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        EntityManager entityManager,
        Func<bool> isPartnerMissing,
        ArenaCoop arenaCoop
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _entityManager = entityManager;
        _isPartnerMissing = isPartnerMissing;
        _arenaCoop = arenaCoop;

        // For as long as the game runs, since what other players said holds across connections
        SceneManager.activeSceneChanged += ClearStoryReportsOnMenu;
    }

    /// <summary>
    /// Event raised when the fight of a boss room starts with every player there, which may happen more than once for
    /// a visit of the room.
    /// </summary>
    public event Action? BossFightStartedEvent;

    /// <summary>
    /// Registers the hooks for boss room co-op.
    /// </summary>
    public void RegisterHooks() {
        _hooks.Add(
            typeof(Fsm).GetMethod("ProcessEvent", InstanceFlags, null, [typeof(FsmEvent), typeof(FsmEventData)], null),
            new Action<Action<Fsm, FsmEvent, FsmEventData>, Fsm, FsmEvent, FsmEventData>(OnProcessEvent)
        );
        _hooks.Add(
            typeof(Fsm).GetMethod("SwitchState", InstanceFlags, null, [typeof(FsmState)], null),
            new Action<Action<Fsm, FsmState>, Fsm, FsmState>(OnSwitchState)
        );
        _hooks.Add(
            typeof(PlayerData).GetMethod("SetBool", InstanceFlags, null, [typeof(string), typeof(bool)], null),
            new Action<Action<PlayerData, string, bool>, PlayerData, string, bool>(OnSetPlayerDataBool)
        );
        _hooks.Add(
            typeof(SetPlayerDataVariable).GetMethod("OnEnter", InstanceFlags | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null),
            new Action<Action<SetPlayerDataVariable>, SetPlayerDataVariable>(OnSetPlayerDataVariableEnter)
        );
        _hooks.Add(
            typeof(PlayMakerFSM).GetMethod("Init", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<PlayMakerFSM>, PlayMakerFSM>(OnFsmMade)
        );
        _hooks.Add(
            typeof(PlayMakerFSM).GetMethod(nameof(PlayMakerFSM.Preprocess), InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<PlayMakerFSM>, PlayMakerFSM>(OnFsmMade)
        );
        RegisterDialogueHooks();
        RegisterEventHooks();
        RegisterWaitHooks();
        RegisterEndingHooks();
        RegisterDebugHooks();

        EventHooks.HeroControllerUpdate += OnHeroControllerUpdate;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
    }

    /// <summary>
    /// Disposes the hooks for boss room co-op.
    /// </summary>
    public void DeregisterHooks() {
        _hooks.TakeOff();

        ForgetDebugFight();

        EventHooks.HeroControllerUpdate -= OnHeroControllerUpdate;
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        var heldArenas = _waitingRooms.Where(room => room.BattleHeld).Select(room => room.Arena!).ToList();
        ClearScene();

        // Last, once the hooks are off and no room waits any more
        SendHeldEventsAlone();
        foreach (var arena in heldArenas) {
            Logger.Info($"Boss arena '{arena.name}' starts without the other players, as this game is no longer connected");
            arena.StartBattle();
        }
    }

    /// <summary>
    /// Callback method for when another player sends something that happened in a room.
    /// </summary>
    /// <param name="update">The BossRoomUpdate packet data.</param>
    public void OnBossRoomUpdate(BossRoomUpdate update) {
        // Players hear that a teammate waits for them wherever they are
        if (update.Kind == BossRoomUpdateKind.Waiting) {
            OnTeammateWaiting();
            return;
        }

        // Players hear wherever they are of a teammate at a story scene (see OnStoryReport)
        if (update.Kind is BossRoomUpdateKind.WaitingAtStory or BossRoomUpdateKind.StartedStory or
            BossRoomUpdateKind.LeftStory) {
            OnStoryReport(update);
            return;
        }

        // A player comes out of a film wherever they are, and says what scene they went into one in
        if (update.Kind is BossRoomUpdateKind.CutsceneBegan or BossRoomUpdateKind.CutsceneEnded) {
            OnCutsceneReport(update);
            return;
        }

        // What the end of the boss of a memory wrote is written wherever the player is: one who died in the memory is
        // out of it, and never sees its end
        if (update.Kind == BossRoomUpdateKind.HeartEndRecord) {
            OnHeartEndRecord(update);
            return;
        }

        if (update.Kind == BossRoomUpdateKind.HeartEndText) {
            OnHeartEndText(update);
            return;
        }

        // TEMPORARY debug: a chat command another player typed is carried out wherever the local player is
        if (update.Kind == BossRoomUpdateKind.DebugCommand) {
            OnDebugCommand(update);
            return;
        }

        if (SceneManager.GetActiveScene().name != update.SceneName) {
            return;
        }

        switch (update.Kind) {
            case BossRoomUpdateKind.Arrived:
                OnArrived(update);
                break;
            case BossRoomUpdateKind.Started:
                _startChecks.Add(new StartCheck(update, Time.unscaledTime));
                break;
            case BossRoomUpdateKind.RoomDone:
                OnRoomDone(update);
                break;
            case BossRoomUpdateKind.GateOpened:
                OnGateOpened(update);
                break;
            case BossRoomUpdateKind.RecordSet:
                OnRecordSet(update);
                break;
            case BossRoomUpdateKind.Ready:
                OnReady(update);
                break;
            case BossRoomUpdateKind.RoomEvent:
                OnRoomEvent(update);
                break;
            case BossRoomUpdateKind.BossEvents:
                OnBossEvents(update);
                break;
            case BossRoomUpdateKind.ChallengeUsed:
                OnChallengeUsed(update);
                break;
            case BossRoomUpdateKind.ChallengeTold:
                OnChallengeTold(update);
                break;
            case BossRoomUpdateKind.TalkStoryPaid:
                OnTalkStoryPaid(update);
                break;
            case BossRoomUpdateKind.TalkStoryPlayed:
                OnTalkStoryPlayed(update);
                break;
            case BossRoomUpdateKind.FightCalled:
                OnFightCalled(update);
                break;
        }
    }

    /// <summary>
    /// Tells the other players, wherever they are, that the local player waits for them in a room.
    /// </summary>
    private void TellTeammatesWaiting() {
        Send(BossRoomUpdateKind.Waiting, "", "", "", "", "", to: CoopTargets.Everyone);
    }

    /// <summary>
    /// Tells a player who entered the local scene which rooms and fights the local player already reached and what
    /// their bosses told them, and for which story scenes of the scene they handed over their share. A player who told
    /// of a film of theirs before they came in is kept off the list of whom creatures go after (see
    /// KeepInCutsceneOffTargets).
    /// </summary>
    public void OnPlayerEnterScene() {
        KeepInCutsceneOffTargets();
        foreach (var pair in _arrivals) {
            if (pair.Value.Local && pair.Key.GameObject != null) {
                Send(BossRoomUpdateKind.Arrived, pair.Key, "", "", "");
            }
        }

        TellBossEventsToNewPlayer();
        TellUsedChallengeSpotsToNewPlayer();
        TellTalkStoriesPaid();
        TellFightsReachedToNewPlayer();
        TellCutsceneToNewPlayer();
    }

    /// <summary>
    /// Holds back the start of a room until all players reached it, keeps a gate open while the local player is outside
    /// the room that closes it, and tells other players when a gate of the scene host opens.
    /// </summary>
    private void OnProcessEvent(
        Action<Fsm, FsmEvent, FsmEventData> orig,
        Fsm self,
        FsmEvent fsmEvent,
        FsmEventData eventData
    ) {
        if (_bypassGates || fsmEvent?.Name is not { } eventName) {
            orig(self, fsmEvent!, eventData);
            return;
        }

        // TEMPORARY debug: the win of a boss leads back to the start of its fight, not on to the ending that follows
        if (SkipsDebugEnd(self, eventName)) {
            return;
        }

        NoteOutOfStepEvent(self, eventName);
        if (IsCatchUpDelivery(self, eventName)) {
            orig(self, fsmEvent, eventData);
            return;
        }

        // A boss hears no sign of a player, nor what one sets off, before every player is in its room
        if ((Entity.PlayerSigns.IsGivingOne || Entity.PlayerSigns.Contains(eventName)) &&
            self.ActiveState is { } signState && ShutsOutSign(self, signState.Name)) {
            Logger.Info(
                $"'{GetPath(self)}' does not hear '{eventName}' in '{signState.Name}': not every player is in its " +
                "room yet"
            );
            return;
        }

        // A room doesn't shut its gate on the local player while they are still in its doorway, and the tense music
        // before its fight ends as that begins wherever they are
        if (IsWalkInAtDoorway(self, eventName) || EndsTensionAhead(self, eventName)) {
            return;
        }

        // A story scene that a talk sets off plays once every player has handed over their own share of what it takes
        // and is next to it, in every game (BossRoomCoop.TalkStories)
        if (self.ActiveState is { } talkState && TryTakeTalkStoryEvent(self, talkState, eventName)) {
            return;
        }

        // Where rooms wait for other players: the story scene, the fight after a talk, the start of a room, its event,
        // its water, its challenge and the call of its fight wait for every player to get there
        if (self.ActiveState is { } activeState) {
            if (IsHoldActive() &&
                (TryHoldStoryStart(self, activeState, eventName) || IsHeldBack(self, activeState, eventName))) {
                return;
            }

            if (_heldEvents.Count > 0 && FindHeld(self, activeState, eventName) is { } held) {
                EndHold(self, held);
            }
        }

        var isClose = CloseEventNames.Contains(eventName);
        if (isClose) {
            LeaveGateToFight(self);
            if (_netClient.IsConnected && _arenaCoop.StaysOpen(self)) {
                return;
            }
        }

        if ((!isClose && !OpenEventNames.Contains(eventName)) || !GetInfo(self).IsGate) {
            orig(self, fsmEvent, eventData);
            return;
        }

        if (!isClose) {
            OnGateOpening(self, eventName);
            orig(self, fsmEvent, eventData);
            return;
        }

        var sender = FsmExecutionStack.ExecutingFsm;
        if (!IsCoopActive() || sender == null || sender == self || IsLocalHeroInRoom(sender)) {
            _closedGates[self] = sender;
            RemovePendingClose(self);
            MarkRoomStartedByGate(self);
            orig(self, fsmEvent, eventData);
            return;
        }

        if (AddPendingClose(self, sender, eventName)) {
            Logger.Info($"Gate '{GetPath(self)}' stays open until the local player walks into the room of '{sender.Name}'");
        }
    }

    /// <summary>
    /// Holds back the event of a trigger that starts a room until all players have reached the room.
    /// </summary>
    /// <returns>Whether the event is held back.</returns>
    private bool TryHoldStart(Fsm fsm, FsmState state, string eventName) {
        var trigger = GetStartTrigger(fsm, state, eventName);
        if (trigger == null) {
            return false;
        }

        // When the boss of the room waits for every player, the room's own objects play their part of the intro for
        // each player as they come in, but for its talk, which is one for all
        if (!GetInfo(fsm).IsCreature && !GetInfo(fsm).IsBossTalk && GetBossRoom(fsm) is { HasBossStarts: true }) {
            return false;
        }

        // Without triggers to check, the room starts like it does alone
        var regions = GetRegions(fsm);
        if (regions.Count == 0) {
            return false;
        }

        // Only the local player sets off collider triggers, while alert ranges also see the other players
        var arrivals = GetArrivals(fsm);
        var heroController = HeroController.instance;
        if (trigger.Kind == TriggerKind.Collider ||
            heroController != null && IsInRegions(regions, heroController.transform.position)) {
            MarkLocalArrival(fsm, arrivals);
        }

        if (HaveAllArrived(fsm, arrivals)) {
            OnBossFightStarting(fsm);
            return false;
        }

        if (Hold(fsm, state, eventName, "every player reached it", arrivals.Local) is { } held &&
            GetBossRoom(fsm) is { } bossRoom) {
            BeginRoomWait(bossRoom, null, held, fsm, true);
        }

        return true;
    }

    /// <summary>
    /// Remembers that the local player reached the room of an FSM, and tells the other players.
    /// </summary>
    private void MarkLocalArrival(Fsm fsm, RoomArrivals arrivals) {
        if (arrivals.Local) {
            return;
        }

        arrivals.Local = true;
        Send(BossRoomUpdateKind.Arrived, fsm, "", "", "");
    }

    /// <summary>
    /// Whether the local player and every other connected player have reached the room of an FSM. A player who went
    /// through its triggers while they were still walked in counts from when they are free to act, wherever they are by
    /// then (see <see cref="UpdateArrivals"/>).
    /// </summary>
    private bool HaveAllArrived(Fsm fsm, RoomArrivals arrivals) {
        return arrivals.Local && HaveAllArrivedAt(player => {
            if (arrivals.Remote.Contains(player.Id)) {
                return true;
            }

            var container = player.PlayerContainer;
            return container != null && IsInRegions(GetRegions(fsm), PlayerTargetRegistry.GetPlayerPlace(container)) &&
                   arrivals.Remote.Add(player.Id);
        });
    }

    /// <summary>
    /// Whether every other player is where something that waits for all wants them: true with nobody to wait for (see
    /// <see cref="IsHoldActive"/>), and false while the partner of a two-player save isn't on the server. Every player
    /// is looked at, so that one who is there now counts as having been there while another is still on the way (review
    /// of 17e47be: with three players, one who came and went while the first was missing was never counted).
    /// </summary>
    /// <param name="isThere">Whether a player is there.</param>
    private bool AreOthers(Func<ClientPlayerData, bool> isThere) {
        if (!IsHoldActive()) {
            return true;
        }

        if (_isPartnerMissing()) {
            return false;
        }

        var all = true;
        foreach (var playerData in _playerData.Values) {
            all &= isThere(playerData);
        }

        return all;
    }

    /// <summary>
    /// Whether every player has arrived where something waits for all to be: the others in the scene of the local
    /// player and at the place, and all of them, the local player too, free to act there. A player in a film of the
    /// game, or still walked in, is not there yet, wherever their character stands (see <see cref="TellCutscene"/>). It
    /// was asked of the shape of a boss room alone, so a fight that starts from a trigger, or in a boss arena, began
    /// around a player who was still walked in through its door and could not move yet. Asked of the others alone, the
    /// game of the one walked in started the room at once, and the others' only once they could move (review of 12-22).
    /// A later film of the local player's own is not waited for: what waits may be what ends it.
    /// </summary>
    /// <param name="isAtPlace">Whether another player, who is in the scene, is or has been at the place.</param>
    private bool HaveAllArrivedAt(Func<ClientPlayerData, bool> isAtPlace) {
        return AreOthers(
            player => player.IsInLocalScene && isAtPlace(player) && !_playersInCutscene.Contains(player.Id) &&
                      !IsLocalPlayerArriving
        );
    }

    /// <summary>
    /// Forgets that a gate is closed or waits to close, and tells the other players if the scene host's gate opened.
    /// </summary>
    private void OnGateOpening(Fsm gate, string eventName) {
        var wasClosed = _closedGates.Remove(gate);
        var wasPending = RemovePendingClose(gate);
        if ((!wasClosed && !wasPending) || !_entityManager.IsSceneHost || !IsCoopActive()) {
            return;
        }

        Logger.Info($"Gate '{GetPath(gate)}' opened, opening it for the other players");
        Send(BossRoomUpdateKind.GateOpened, gate, "", "", eventName);
    }

    /// <summary>
    /// Tells the scene host when a room started for the local player, if another player is the scene host.
    /// </summary>
    private void OnSwitchState(Action<Fsm, FsmState> orig, Fsm self, FsmState toState) {
        var fromState = self.ActiveState;

        // Before the state does anything to the local player's figure, which the game would play over otherwise
        HoldForChallengeIntro(self, toState);

        orig(self, toState);

        // A boss fight that began doesn't wait for players anymore
        if (toState != null && _netClient.IsConnected) {
            MarkFightBegan(self, toState.Name);
            NoteChallengeSpotUse(self);
            NoteHeartEndState(self, toState);
            NoteRoomEnding(self, toState);
        }

        TellSceneHostRoomStarted(self, fromState, toState);

        // Last, since it may move the FSM on to another state
        if (toState != null) {
            CatchUpWithBoss(self, toState);
        }
    }

    /// <summary>
    /// Tells the scene host when a trigger of a room that the local player reached took an FSM from one state to another.
    /// </summary>
    private void TellSceneHostRoomStarted(Fsm self, FsmState? fromState, FsmState? toState) {
        if (fromState == null || toState == null || fromState == toState || !IsFollower()) {
            return;
        }

        var transition = self.LastTransition;
        if (transition == null || transition.ToState != toState.Name ||
            GetStartTrigger(self, fromState, transition.EventName) == null || !GetInfo(self).IsController) {
            return;
        }

        Send(BossRoomUpdateKind.Started, self, fromState.Name, toState.Name, transition.EventName);
    }

    /// <summary>
    /// Shares a defeat or encounter record that a room writes as a boolean with the other players in the scene.
    /// </summary>
    private void OnSetPlayerDataBool(Action<PlayerData, string, bool> orig, PlayerData self, string boolName, bool value) {
        orig(self, boolName, value);

        if (value && !_applyingRecord) {
            ShareRecord(boolName, FsmExecutionStack.ExecutingFsm);
        }

        // Pausing that the game allowed again itself isn't disallowed again when a waiting room starts
        if (!value && boolName == DisablePauseName && !HeroHold.IsChangingHero) {
            ForgetDisabledPause();
        }
    }

    /// <summary>
    /// Shares a defeat or encounter record that a room writes as a variable with the other players in the scene.
    /// </summary>
    private void OnSetPlayerDataVariableEnter(Action<SetPlayerDataVariable> orig, SetPlayerDataVariable self) {
        orig(self);

        if (_applyingRecord || GetActionField(self, "VariableName") is not FsmString { Value: { } variableName } ||
            GetActionField(self, "SetValue") is not FsmVar setValue || setValue.RealType != typeof(bool) ||
            setValue.GetValue() is not true) {
            return;
        }

        ShareRecord(variableName, self.Fsm);
    }

    /// <summary>
    /// Takes the fight of a boss in the room as over as a fight of the room writes the record of a defeat, in this game
    /// or in that of another player in the room (see <see cref="ShareRecord"/>, <see cref="OnRecordSet"/>), which the
    /// bars of the bosses and the outline of the player's own hero go by (see EnemyHealthBars.NoteFightOver): a boss
    /// that plays its own death is never dead to the game, and the one of the two drillers that is left as the other
    /// dies goes underground for good, alive, and each kept the outline lit after the win until the room changed (see
    /// FightOutline; the user's log of 12-06, 21:44:06 and 22:05:37; the user, 12-10). Not a record that the co-op save
    /// writes as it takes in what a member has, which is of a fight elsewhere, at any time.
    /// </summary>
    private static void NoteDefeat(string name) {
        if (IsDefeatRecordName(name)) {
            EnemyHealthBars.NoteFightOver($"the game wrote the record of a defeat, '{name}'");
        }
    }

    /// <summary>
    /// Shares a record that an FSM of a room or a boss wrote with the other players in the scene, and any other progress
    /// that a boss writes, like an ability it gives. A defeat ends the fight of the boss here (see
    /// <see cref="NoteDefeat"/>).
    /// </summary>
    private void ShareRecord(string name, Fsm? fsm) {
        if (fsm == null || TryShareHeartEnd(name, fsm) || !IsCoopActive()) {
            return;
        }

        var info = GetInfo(fsm);
        var isRecord = IsSharedRecordName(name) &&
                       (info.IsCreature || info.IsInBossScene || info.IsController || info.StartTriggers.Count > 0);
        if (!isRecord && (!info.IsCreature || IsHeroStateName(name) || !IsBoss(fsm))) {
            return;
        }

        Logger.Info($"Sharing record '{name}' with the other players in the scene");
        Send(BossRoomUpdateKind.RecordSet, "", "", "", "", "", name);
        NoteDefeat(name);
    }

    /// <summary>
    /// Writes a record or other progress that another player in the scene shared, a defeat ending the fight of the boss
    /// here (see <see cref="NoteDefeat"/>).
    /// </summary>
    private void OnRecordSet(BossRoomUpdate update) {
        var playerData = PlayerData.instance;
        if (playerData == null || IsHeroStateName(update.VariableName)) {
            return;
        }

        Logger.Info($"Another player shared record '{update.VariableName}'");
        _applyingRecord = true;
        try {
            playerData.SetBool(update.VariableName, true);
        } finally {
            _applyingRecord = false;
        }

        NoteDefeat(update.VariableName);
    }

    /// <summary>
    /// Whether a record of the player data is a defeat or encounter record, which all players in a room share.
    /// </summary>
    internal static bool IsSharedRecordName(string name) {
        return IsDefeatRecordName(name) || name.StartsWith("encountered", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Encountered", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a record of the player data is a defeat record (see <see cref="IsSharedRecordName"/>).
    /// </summary>
    private static bool IsDefeatRecordName(string name) {
        return name.StartsWith("defeated", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Defeated", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a boolean of the player data holds the state of the hero while a boss plays out, like whether they can
    /// pause or take damage, instead of progress. That state belongs to the player whose game set it.
    /// </summary>
    internal static bool IsHeroStateName(string name) {
        return name.StartsWith("disable", StringComparison.Ordinal) ||
               name.StartsWith("respawn", StringComparison.Ordinal) ||
               name.StartsWith("hazard", StringComparison.Ordinal) ||
               name.EndsWith("Cooldown", StringComparison.Ordinal) ||
               name is "isInvincible" or "atBench";
    }

    /// <summary>
    /// Whether the object of an FSM is a boss: it is part of a boss scene, or one of its FSMs shows the title of a boss.
    /// </summary>
    private static bool IsBoss(Fsm fsm) {
        var gameObject = fsm.GameObject;
        if (gameObject == null) {
            return false;
        }

        if (IsInBossScene(gameObject.transform)) {
            return true;
        }

        foreach (var playMakerFsm in gameObject.GetComponents<PlayMakerFSM>()) {
            foreach (var state in playMakerFsm.FsmStates ?? []) {
                if ((state.Actions ?? []).Any(action => action?.GetType().Name == BossTitleActionName)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Remembers that another player reached a room.
    /// </summary>
    private void OnArrived(BossRoomUpdate update) {
        var fsm = FindFsm(update);
        if (fsm == null) {
            return;
        }

        // Also where this game finds the start only once its own player is there (see FindStartFromOutside): one who
        // leaves the room again is taken off there (see UpdateArrivals)
        GetArrivals(fsm).Remote.Add(update.PlayerId);
        _startFsms.Add(fsm);
    }

    /// <summary>
    /// Tells the local player that a teammate waits for them in a room.
    /// </summary>
    private void OnTeammateWaiting() {
        if (Time.unscaledTime < _nextTeammateNoticeTime) {
            return;
        }

        _nextTeammateNoticeTime = Time.unscaledTime + NoticeInterval;
        UiManager.InternalChatBox.AddMessage(TeammateWaitingMessage);
    }

    /// <summary>
    /// Opens the gates of a room that started for the local player but not for the scene host.
    /// </summary>
    private void OnRoomDone(BossRoomUpdate update) {
        if (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) {
            return;
        }

        var controller = FindFsm(update);
        if (controller == null) {
            return;
        }

        _pendingCloses.RemoveAll(pendingClose => pendingClose.Sender == controller);

        var gates = _closedGates.Where(pair => pair.Value == controller).Select(pair => pair.Key).ToList();
        foreach (var gate in gates) {
            Logger.Info($"'{update.Path}' didn't start for the scene host, opening gate '{GetPath(gate)}'");
            gate.Event(OpenGateEventName);
        }
    }

    /// <summary>
    /// Opens a gate that the scene host opened, if it is closed for the local player or waits to close.
    /// </summary>
    private void OnGateOpened(BossRoomUpdate update) {
        if (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) {
            return;
        }

        var gate = FindFsm(update);
        if (gate == null || (!_closedGates.ContainsKey(gate) && !HasPendingClose(gate))) {
            return;
        }

        Logger.Info($"The scene host opened gate '{update.Path}'");
        gate.Event(update.EventName);
    }

    /// <summary>
    /// Keeps track of which players reached rooms, starts rooms that all players reached, checks rooms that started for
    /// other players, and closes the gates of rooms that the local player walked into.
    /// </summary>
    private void OnHeroControllerUpdate(HeroController heroController) {
        var position = (Vector2) heroController.transform.position;
        _stepFrom = _lastHeroPosition ?? position;
        _stepTo = position;
        _lastHeroPosition = position;

        // Every step is run on its own. This is the one place that ends a wait which has taken a player's control
        // away, and a player without control has no pause menu either - so a step that throws must not be allowed to
        // take the steps after it down with it. That is how a held death once became a game that could only be
        // killed, and the same shape was waiting here.
        _holdSteps ??= [
            (ScanScene, nameof(ScanScene)),
            (() => UpdateArrivals(_stepFrom, _stepTo), nameof(UpdateArrivals))
        ];
        _frameSteps ??= [
            (ReleaseHeldStories, nameof(ReleaseHeldStories)),
            (UpdateTalkStories, nameof(UpdateTalkStories)),
            (UpdateDialogues, nameof(UpdateDialogues)),
            (ReleaseHeldEvents, nameof(ReleaseHeldEvents)),
            (UpdateCatchUps, nameof(UpdateCatchUps)),
            (UpdateRoomWaits, nameof(UpdateRoomWaits)),
            (CheckStartedRooms, nameof(CheckStartedRooms)),
            (() => ClosePendingGates(_stepFrom, _stepTo), nameof(ClosePendingGates)),
            (SwitchOffUsedChallengeSpots, nameof(SwitchOffUsedChallengeSpots)),
            (DeliverToldChallenges, nameof(DeliverToldChallenges)),
            (MakeChallengeHereToo, nameof(MakeChallengeHereToo)),
            (ShowHeartRecords, nameof(ShowHeartRecords)),
            (ShowHeartEndTexts, nameof(ShowHeartEndTexts)),
            (TellCutscene, nameof(TellCutscene)),
            (UpdateDebugCommands, nameof(UpdateDebugCommands))
        ];

        if (IsHoldActive()) {
            foreach (var (step, name) in _holdSteps) {
                RunUpdateStep(step, name);
            }
        } else if (_sceneScanned) {
            // What is made while no room waits is not kept: the scene is searched again once rooms wait again
            _sceneScanned = false;
            _madeFsms.Clear();
        }

        foreach (var (step, name) in _frameSteps) {
            RunUpdateStep(step, name);
        }
    }

    /// <summary>
    /// How long, in seconds, one step of the per-frame update takes at least for it to be written down by its name.
    /// The frame watch names only the update as a whole, which once took 86 ms in a frame right after the local player
    /// was pulled back up in a boss fight, with no way to tell which step it was.
    /// </summary>
    private const double SlowStepTime = 0.05;

    /// <summary>
    /// When a slow step was last written down, in ticks of the stopwatch, so that one that stays slow writes a line a
    /// second at most.
    /// </summary>
    private long _slowStepWrittenAt;

    /// <summary>
    /// Runs one step of the per-frame update, keeping what it throws to itself.
    /// </summary>
    /// <param name="step">The step.</param>
    /// <param name="what">The name of the step, for the one line it writes if it throws.</param>
    private void RunUpdateStep(Action step, string what) {
        var collections = GC.CollectionCount(0);
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try {
            step();
        } catch (Exception e) {
            PartSteps.Tell($"run the step '{what}' of the boss rooms' update", e);
        }

        var end = System.Diagnostics.Stopwatch.GetTimestamp();
        var frequency = (double) System.Diagnostics.Stopwatch.Frequency;
        if ((end - start) / frequency >= SlowStepTime && (end - _slowStepWrittenAt) / frequency >= 1) {
            _slowStepWrittenAt = end;
            // Memory cleaned up meanwhile stops the game whatever made the garbage, so it is said rather than put on
            // the step
            Logger.Info(
                $"[Frames] {DateTime.Now:HH:mm:ss} The step '{what}' of the boss rooms took " +
                $"{(end - start) * 1000 / frequency:0} ms of the frame" +
                (GC.CollectionCount(0) != collections ? ", with memory cleaned up meanwhile" : "")
            );
        }
    }

    /// <summary>
    /// Searches the scene for FSMs with triggers that start rooms: all of it once, in the first update after it loads,
    /// and then only the FSMs made since, which <see cref="OnFsmMade"/> keeps.
    ///
    /// The whole scene was searched again every 5 s, going through every FSM of the game, switched off or not, those
    /// kept from room to room among them, to find the few that came meanwhile: 54 to 74 ms each time on a computer that
    /// had slowed down, a stutter every 5 s (the user, 10-24). The game makes an FSM as its object first wakes, or
    /// afresh from its template (PlayMakerFSM.Init, from Awake and SetFsmTemplate), and SSMP has it made earlier for
    /// creatures (Preprocess); nothing else calls either. A thing that comes switched off is looked at when it wakes,
    /// as it starts nothing before.
    /// </summary>
    private void ScanScene() {
        if (!_sceneScanned) {
            _sceneScanned = true;
            _madeFsms.Clear();
            foreach (var playMakerFsm in RoomParts.All<PlayMakerFSM>()) {
                ScanFsm(playMakerFsm);
            }

            return;
        }

        if (_madeFsms.Count > 0) {
            // By index, as what is looked at may make more of them
            for (var i = 0; i < _madeFsms.Count; i++) {
                var playMakerFsm = _madeFsms[i];
                if (playMakerFsm != null) {
                    ScanFsm(playMakerFsm);
                }
            }

            _madeFsms.Clear();
        }

        // Once the second is over in which a boss room is not read again (BossRoomCoop.Events: GetBossRoom), the room is
        // read again for what was made in it meanwhile. The search every 5 s came to such a thing seconds later, by when
        // it was always over; looked at in the next update, it nearly never is
        for (var i = _roomFsmsToRead.Count - 1; i >= 0; i--) {
            var (fsm, readAt) = _roomFsmsToRead[i];
            if (Time.unscaledTime < readAt) {
                continue;
            }

            _roomFsmsToRead.RemoveAt(i);
            if (fsm.GameObject != null) {
                GetBossRoom(fsm);
            }
        }
    }

    /// <summary>
    /// Looks at an FSM of the scene for triggers that start rooms, and at the boss room it belongs to, once.
    /// </summary>
    /// <param name="playMakerFsm">The FSM.</param>
    private void ScanFsm(PlayMakerFSM playMakerFsm) {
        // Those already looked at are passed over first, before the name of their scene is read, which is a new string
        // each time
        var fsm = playMakerFsm.Fsm;
        if (fsm == null || _scannedFsms.Contains(fsm)) {
            return;
        }

        // An FSM whose object never woke is looked at as it wakes, when the game makes it (see OnFsmMade): taken as
        // looked at now, with nothing of its actions read, it never was (see IsReadable)
        if (!IsReadable(fsm)) {
            return;
        }

        // Only rooms start fights. What is kept from room to room - the hero, the menus, the inventory - was looked at
        // again in every room, and much of it was never switched on: PlayMaker complains about every state of such an
        // FSM that it is asked for, so every room that loaded wrote a few hundred errors, each with an exception, to the
        // game's log
        var scene = playMakerFsm.gameObject.scene;
        if (scene.handle == _keptObjectsScene) {
            return;
        }

        if (scene.name == "DontDestroyOnLoad") {
            _keptObjectsScene = scene.handle;
            return;
        }

        _scannedFsms.Add(fsm);

        if (GetInfo(fsm).StartTriggers.Count > 0) {
            _startFsms.Add(fsm);
        }

        // Reads boss rooms before their fights start, instead of when the first event arrives. A room read less than a
        // second ago is read for it when that second is over (see ScanScene)
        if (GetBossRoom(fsm) is { } room && !room.AwakeFsms.Contains(fsm)) {
            _roomFsmsToRead.Add((fsm, room.NextAnalysisTime));
        }
    }

    /// <summary>
    /// Keeps an FSM that the game has just made for <see cref="ScanScene"/>, once the scene was searched: until then
    /// the search finds it. It is looked at in the next update rather than now, as an object woken by being made is
    /// put in its place only after it woke.
    /// </summary>
    private void OnFsmMade(Action<PlayMakerFSM> orig, PlayMakerFSM self) {
        orig(self);

        if (_sceneScanned) {
            _madeFsms.Add(self);
        }
    }

    /// <summary>
    /// Remembers which players went through the triggers of rooms since the previous frame, the others by where they were
    /// last heard to be (see PlayerTargetRegistry.GetPlayerPlace): guessed to have run on into one that they had stopped
    /// before, they counted as there for as long as they stayed in the scene (review of 75558b72).
    /// </summary>
    private void UpdateArrivals(Vector2 previousPosition, Vector2 position) {
        foreach (var fsm in _startFsms) {
            if (fsm.GameObject == null) {
                continue;
            }

            var arrivals = GetArrivals(fsm);
            arrivals.Remote.RemoveWhere(_isNotInLocalScene ??= IsNotInLocalScene);
            var regions = GetRegions(fsm);
            if (regions.Count == 0) {
                continue;
            }

            if (!arrivals.Local && IsSegmentInRegions(regions, previousPosition, position)) {
                MarkLocalArrival(fsm, arrivals);
            }

            foreach (var playerData in _playerData.Values) {
                var container = playerData.PlayerContainer;
                if (!playerData.IsInLocalScene || container == null || arrivals.Remote.Contains(playerData.Id)) {
                    continue;
                }

                var current = PlayerTargetRegistry.GetPlayerPlace(container);
                var previous = _remotePositions.TryGetValue(playerData.Id, out var last) ? last : current;
                if (IsSegmentInRegions(regions, previous, current)) {
                    arrivals.Remote.Add(playerData.Id);
                }
            }
        }

        foreach (var playerData in _playerData.Values) {
            var container = playerData.PlayerContainer;
            if (playerData.IsInLocalScene && container != null) {
                _remotePositions[playerData.Id] = PlayerTargetRegistry.GetPlayerPlace(container);
            } else {
                _remotePositions.Remove(playerData.Id);
            }
        }
    }

    /// <summary>
    /// Tells a two-player save that the fight of the boss room of an FSM starts with every player there.
    /// </summary>
    private void OnBossFightStarting(Fsm fsm) {
        if (GetBossRoom(fsm) is { } room) {
            OnBossFightStarting(room);
        }
    }

    /// <summary>
    /// Tells a two-player save that the fight of a boss room starts with every player there. A room may report its start
    /// more than once, because the save ignores reports that come too early, like before the partner is in the scene,
    /// and only counts the first one that it accepts for each visit.
    /// </summary>
    private void OnBossFightStarting(BossRoom room) {
        try {
            BossFightStartedEvent?.Invoke();
        } catch (Exception e) {
            Logger.Error($"Could not report the start of boss room '{GetRoomPath(room)}':\n{e}");
        }
    }

    /// <summary>
    /// Opens the gates of other players whose room started while it didn't start for the scene host, for example because
    /// the scene host already won its fight.
    /// </summary>
    private void CheckStartedRooms() {
        for (var i = _startChecks.Count - 1; i >= 0; i--) {
            var check = _startChecks[i];
            if (Time.unscaledTime - check.ReceivedTime < StartCheckTime) {
                continue;
            }

            _startChecks.RemoveAt(i);
            if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) {
                continue;
            }

            var update = check.Update;
            var fsm = FindFsm(update);
            if (fsm != null && fsm.Owner is Behaviour { isActiveAndEnabled: true } &&
                fsm.ActiveState?.Name != update.FromState && (!GetInfo(fsm).ClosesGates || IsFightRunning(fsm))) {
                continue;
            }

            // A room that started for another player while the scene host isn't in it yet waits for the scene host
            if (fsm != null && fsm.Owner is Behaviour { isActiveAndEnabled: true } &&
                fsm.ActiveState?.Name == update.FromState && !IsLocalHeroInBossRoom(fsm)) {
                _startChecks.Add(new StartCheck(update, Time.unscaledTime));
                continue;
            }

            Logger.Info($"'{update.Path}' started for another player, but not for the scene host");
            Send(
                BossRoomUpdateKind.RoomDone, update.Path, update.FsmName, "", "", "", objectScene: update.ObjectScene
            );
        }
    }

    /// <summary>
    /// Closes the gates that wait for the local player once they walk into the room that closed them.
    /// </summary>
    private void ClosePendingGates(Vector2 previousPosition, Vector2 position) {
        // Not copied when empty, which it nearly always is, as this runs every frame
        if (_pendingCloses.Count == 0) {
            return;
        }

        foreach (var pendingClose in _pendingCloses.ToList()) {
            if (pendingClose.Gate.GameObject == null) {
                _pendingCloses.Remove(pendingClose);
                continue;
            }

            if (!IsSegmentInRegions(GetRegions(pendingClose.Sender), previousPosition, position)) {
                continue;
            }

            _pendingCloses.Remove(pendingClose);
            _closedGates[pendingClose.Gate] = pendingClose.Sender;
            MarkRoomStartedByGate(pendingClose.Gate);

            Logger.Info(
                $"The local player walked into the room of '{pendingClose.Sender.Name}', closing gate '{GetPath(pendingClose.Gate)}'"
            );
            _bypassGates = true;
            try {
                pendingClose.Gate.Event(pendingClose.EventName);
            } finally {
                _bypassGates = false;
            }
        }
    }

    /// <summary>
    /// Whether the local player is in the room of an FSM that closes gates. Without triggers to check, the gates close
    /// like they do alone.
    /// </summary>
    private bool IsLocalHeroInRoom(Fsm sender) {
        var regions = GetRegions(sender);
        var heroController = HeroController.instance;
        return regions.Count == 0 || heroController == null || IsInRegions(regions, heroController.transform.position);
    }

    /// <summary>
    /// Whether a point is in one of the given triggers.
    /// </summary>
    private static bool IsInRegions(List<Collider2D> regions, Vector2 point) {
        foreach (var region in regions) {
            if (region != null && ContainsPoint(region, point)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a player who moved between two points during a frame went through one of the given triggers. A move that
    /// is too far to walk counts as a teleport, of which only the end counts.
    /// </summary>
    private static bool IsSegmentInRegions(List<Collider2D> regions, Vector2 from, Vector2 to) {
        if (regions.Count == 0) {
            return false;
        }

        var distance = Vector2.Distance(from, to);
        if (distance > MaxSampledDistance) {
            return IsInRegions(regions, to);
        }

        var steps = Mathf.Max(1, Mathf.CeilToInt(distance / SampleSpacing));
        for (var i = 0; i <= steps; i++) {
            if (IsInRegions(regions, Vector2.Lerp(from, to, (float) i / steps))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the colliders of the triggers that start the room of an FSM, searching them again every so often while
    /// none were found, since some FSMs only find their alert ranges once they run.
    /// </summary>
    private List<Collider2D> GetRegions(Fsm fsm) {
        var info = GetInfo(fsm);
        if (info.StartTriggers.Count == 0 || info.Regions.Count > 0 || Time.unscaledTime < info.NextRegionResolveTime) {
            return info.Regions;
        }

        info.NextRegionResolveTime = Time.unscaledTime + RegionResolveInterval;
        foreach (var trigger in info.StartTriggers) {
            AddRegionColliders(fsm, trigger.Action, trigger.Kind, info.Regions);
        }

        return info.Regions;
    }

    /// <summary>
    /// Gets which players reached the room of an FSM.
    /// </summary>
    private RoomArrivals GetArrivals(Fsm fsm) {
        if (!_arrivals.TryGetValue(fsm, out var arrivals)) {
            arrivals = new RoomArrivals();
            _arrivals[fsm] = arrivals;
        }

        return arrivals;
    }

    /// <summary>
    /// Whether the fight of a room runs for the scene host, because a gate that its FSM closed is still closed or waits
    /// to close.
    /// </summary>
    private bool IsFightRunning(Fsm controller) {
        return _closedGates.ContainsValue(controller) ||
               _pendingCloses.Any(pendingClose => pendingClose.Sender == controller);
    }

    /// <summary>
    /// Remembers that a gate closes once the local player walks into a room.
    /// </summary>
    /// <returns>Whether the gate didn't wait to close yet.</returns>
    private bool AddPendingClose(Fsm gate, Fsm sender, string eventName) {
        var isNew = !RemovePendingClose(gate);
        _pendingCloses.Add(new PendingClose(gate, sender, eventName));
        return isNew;
    }

    /// <summary>
    /// Forgets that a gate waits to close.
    /// </summary>
    /// <returns>Whether the gate waited to close.</returns>
    private bool RemovePendingClose(Fsm gate) {
        return _pendingCloses.RemoveAll(pendingClose => pendingClose.Gate == gate) > 0;
    }

    /// <summary>
    /// Whether a gate waits to close.
    /// </summary>
    private bool HasPendingClose(Fsm gate) {
        return _pendingCloses.Any(pendingClose => pendingClose.Gate == gate);
    }

    /// <summary>
    /// Sends something that happened to an FSM of a room to the other players in the scene.
    /// </summary>
    private void Send(BossRoomUpdateKind kind, Fsm fsm, string fromState, string toState, string eventName) {
        if (fsm.GameObject != null) {
            Send(
                kind, ScenePath.Get(fsm.GameObject.transform), MachineKeys.Of(fsm), fromState, toState, eventName,
                objectScene: fsm.GameObject.scene.name
            );
        }
    }

    /// <summary>
    /// Sends something that happened in a room to the other players in it, or to those given (see
    /// <see cref="CoopTargets"/>).
    /// </summary>
    private void Send(
        BossRoomUpdateKind kind,
        string path,
        string fsmName,
        string fromState,
        string toState,
        string eventName,
        string variableName = "",
        ushort to = CoopTargets.Room,
        string objectScene = ""
    ) {
        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.QueueInOrder(
            ServerUpdatePacketId.BossRoomUpdate,
            new BossRoomUpdate {
                TargetId = to,
                SceneName = SceneManager.GetActiveScene().name,
                ObjectScene = objectScene,
                Kind = kind,
                Path = path,
                FsmName = fsmName,
                FromState = fromState,
                ToState = toState,
                EventName = eventName,
                VariableName = variableName
            }
        );
    }

    /// <summary>
    /// Whether rooms wait for other players, because other players are connected, or the partner of a two-player save
    /// is expected.
    /// </summary>
    private bool IsHoldActive() {
        return (_playerData.Count > 0 || _isPartnerMissing()) && _netClient.IsConnected;
    }

    /// <summary>
    /// Whether another player shares the local scene.
    /// </summary>
    private bool IsCoopActive() {
        return _netClient.IsConnected && IsOtherPlayerInScene();
    }

    /// <summary>
    /// Whether the local player follows the scene host, because another player in the scene controls the bosses.
    /// </summary>
    private bool IsFollower() {
        return IsCoopActive() && _entityManager.IsSceneRoleDetermined && !_entityManager.IsSceneHost;
    }

    /// <summary>
    /// Whether another player is in the local scene.
    /// </summary>
    private bool IsOtherPlayerInScene() {
        foreach (var playerData in _playerData.Values) {
            if (playerData.IsInLocalScene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets what this class knows about an FSM, finding it out the first time.
    /// </summary>
    private FsmInfo GetInfo(Fsm fsm) {
        if (_fsmInfos.TryGetValue(fsm, out var info)) {
            return info;
        }

        // What its actions say is found out once they can be read, as its object wakes
        var readable = IsReadable(fsm);
        try {
            info = BuildInfo(fsm, readable);
        } catch (Exception e) {
            Logger.Warn($"Could not read FSM '{fsm.Name}' for boss room co-op:\n{e}");
            info = new FsmInfo();
        }

        if (readable) {
            _fsmInfos[fsm] = info;
        }

        return info;
    }

    /// <summary>
    /// Whether the actions of the states of an FSM can be read. An FSM whose object never woke has states that it has
    /// not taken as its own yet (Fsm.InitData): reading the actions of such a state loads them broken, their events
    /// missing, and writes an error, and one with an exception for each action, into the game's log every time it is
    /// read. The game loads them afresh as the object wakes. Read anyway, they left what starts a room unknown for
    /// good, and were read again at each reading of the room: 22 readings of the room of the dancers of the clover,
    /// each 150 to 340 ms of a frame in the user's game, whose log held 12947 such errors that evening (the user,
    /// 11-29).
    /// </summary>
    private static bool IsReadable(Fsm fsm) => fsm.States is not { Length: > 0 } states || states[0].IsInitialized;

    /// <summary>
    /// Whether an FSM is that of a gate, which events close and open.
    /// </summary>
    private static bool ShutsAndOpens(Fsm fsm) {
        var hears = (fsm.GlobalTransitions ?? [])
            .Concat((fsm.States ?? []).SelectMany(state => state.Transitions ?? []))
            .Select(transition => transition.EventName ?? "")
            .ToList();
        return hears.Exists(CloseEventNames.Contains) && hears.Exists(OpenEventNames.Contains);
    }

    /// <summary>
    /// Finds out whether an FSM is a gate or controls a room, and which of its triggers start the room: of an FSM whose
    /// actions can't be read yet (see <see cref="IsReadable"/>), only what its steps say.
    /// </summary>
    private static FsmInfo BuildInfo(Fsm fsm, bool readActions) {
        var info = new FsmInfo();
        var gameObject = fsm.GameObject;
        if (gameObject == null) {
            return info;
        }

        var states = fsm.States ?? [];
        var globalTransitions = fsm.GlobalTransitions ?? [];

        var statesByName = new Dictionary<string, FsmState>();
        var closingStates = new HashSet<string>();
        foreach (var state in states) {
            statesByName[state.Name] = state;
            if (!readActions) {
                continue;
            }

            foreach (var action in state.Actions ?? []) {
                var sentEvent = GetSentEventName(action);
                if (sentEvent != null && CloseEventNames.Contains(sentEvent)) {
                    closingStates.Add(state.Name);
                }
            }
        }

        var isInArena = gameObject.GetComponentInParent<BattleScene>(true) != null;
        var isBossScene = gameObject.name.StartsWith(BossSceneNamePrefix, StringComparison.Ordinal);
        info.IsCreature = EntityRegistry.TryGetEntry(gameObject, out var entry) && !entry.EachGameAlone;
        info.IsInBossScene = IsInBossScene(gameObject.transform);
        info.ClosesGates = closingStates.Count > 0;
        info.IsGate = !isInArena && ShutsAndOpens(fsm);
        info.IsController = !isInArena && !info.IsCreature && (info.ClosesGates || isBossScene);
        if (isInArena || !readActions) {
            return info;
        }

        // Boss scenes without gates start their room with the first trigger that a player walks into, and so does the
        // intro of a boss that the game keeps under 'Boss Control' instead (see IsInBossControl), and the talk of one
        // that takes in whoever walks up to it
        info.IsBossTalk = info.IsInBossScene && !info.IsCreature && IsBossTalk(gameObject);
        var isBossControlled = !isBossScene && !info.IsCreature &&
                               (info.IsBossTalk || !info.IsInBossScene && IsInBossControl(gameObject.transform));
        var preFightStates = (isBossScene || isBossControlled) && !info.IsCreature
            ? GetPreFightStates(fsm, statesByName)
            : [];
        var takeOverStates = isBossControlled ? GetTakeOverStates(states) : [];
        foreach (var state in states) {
            foreach (var action in state.Actions ?? []) {
                var kind = GetTriggerKind(action);
                if (kind == TriggerKind.None || GetTriggerEventName(action, kind) is not { } eventName) {
                    continue;
                }

                if (kind == TriggerKind.Collider && preFightStates.Contains(state.Name) &&
                    (isBossScene || LeadsToStates(state, eventName, globalTransitions, statesByName, takeOverStates)) ||
                    info.ClosesGates &&
                    LeadsToStates(state, eventName, globalTransitions, statesByName, closingStates)) {
                    info.StartTriggers.Add(new StartTrigger(state.Name, eventName, action, kind));
                }
            }
        }

        return info;
    }

    /// <summary>
    /// Whether an object or one of its parents is a boss scene.
    /// </summary>
    private static bool IsInBossScene(Transform transform) {
        for (var current = transform; current != null; current = current.parent) {
            if (current.name.StartsWith(BossSceneNamePrefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object is kept under 'Boss Control', where the game keeps the boss of a room and the intro of its
    /// fight in a room without a boss scene. The intro waits for every player like the start of a room: the trigger
    /// that a player walks into for it, when it takes the player's control for the intro (see BindCoop.IsTakeOver),
    /// starts once every player has been in it, and the intro plays in every game at once. Played as each player walked
    /// in, the intro of the player who came in later still roared as the boss, set off by the end of the first player's
    /// intro, came out in their game as in the scene host's, and there were two of it (the user, 12-05). The other
    /// rooms of the game keep their bosses in boss scenes, Ant_19 its boss scene under 'Boss Control', which is left as
    /// it was.
    /// </summary>
    private static bool IsInBossControl(Transform transform) {
        for (var current = transform; current != null; current = current.parent) {
            if (current.name == BossControlName) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an object is a character to talk to that hangs under a boss. The last fight of the pirates' captain
    /// starts with such a talk, which takes in whoever walks up to the boss: run by the scene host's game like the
    /// rest of the boss, it took in the players who were still on their climb up to it too, wherever they were.
    /// </summary>
    private static bool IsBossTalk(GameObject gameObject) {
        return gameObject.TryGetComponent<PlayMakerNPC>(out _) &&
               gameObject.GetComponentInParent<HealthManager>(true) != null;
    }

    /// <summary>
    /// Gets the states of an FSM in which it takes the player's control for an intro (see BindCoop.IsTakeOver).
    /// </summary>
    private static HashSet<string> GetTakeOverStates(FsmState[] states) {
        return states.Where(state => (state.Actions ?? []).Any(BindCoop.IsTakeOver)).Select(state => state.Name)
            .ToHashSet();
    }

    /// <summary>
    /// Gets the states that an FSM reaches from its start state before a player walks into one of its triggers.
    /// </summary>
    private static HashSet<string> GetPreFightStates(Fsm fsm, Dictionary<string, FsmState> statesByName) {
        var preFightStates = new HashSet<string>();
        if (fsm.StartState is not { Length: > 0 } startState || !statesByName.ContainsKey(startState)) {
            return preFightStates;
        }

        var queue = new Queue<string>();
        preFightStates.Add(startState);
        queue.Enqueue(startState);
        while (queue.Count > 0) {
            var state = statesByName[queue.Dequeue()];
            var triggerEvents = new HashSet<string>();
            foreach (var action in state.Actions ?? []) {
                var kind = GetTriggerKind(action);
                if (kind != TriggerKind.None && GetTriggerEventName(action, kind) is { } eventName) {
                    triggerEvents.Add(eventName);
                }
            }

            foreach (var transition in state.Transitions ?? []) {
                if (transition.ToState is not { } toState || triggerEvents.Contains(transition.EventName ?? "") ||
                    !statesByName.ContainsKey(toState) || !preFightStates.Add(toState)) {
                    continue;
                }

                queue.Enqueue(toState);
            }
        }

        return preFightStates;
    }

    /// <summary>
    /// Whether an event in a state leads to one of the given states within a few transitions.
    /// </summary>
    private static bool LeadsToStates(
        FsmState state,
        string eventName,
        FsmTransition[] globalTransitions,
        Dictionary<string, FsmState> statesByName,
        HashSet<string> targetStates
    ) {
        var seen = new HashSet<string>();
        var queue = new Queue<(string name, int steps)>();
        foreach (var transition in (state.Transitions ?? []).Concat(globalTransitions)) {
            if (transition.EventName == eventName && transition.ToState != null && seen.Add(transition.ToState)) {
                queue.Enqueue((transition.ToState, 1));
            }
        }

        while (queue.Count > 0) {
            var (name, steps) = queue.Dequeue();
            if (targetStates.Contains(name)) {
                return true;
            }

            if (steps >= MaxCloseSteps || !statesByName.TryGetValue(name, out var nextState)) {
                continue;
            }

            foreach (var transition in nextState.Transitions ?? []) {
                if (transition.ToState != null && seen.Add(transition.ToState)) {
                    queue.Enqueue((transition.ToState, steps + 1));
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an FSM of a boss room goes from a state into the start of the room's fight by an event, before the
    /// fight started: such a start waits for every player in the room in its own way (see TryHoldStart,
    /// TryHoldEventStart).
    /// </summary>
    internal bool StartsFight(Fsm fsm, FsmState state, string eventName) {
        return GetBossRoom(fsm) is { Started: false } room &&
               (room.StartEventNames.Contains(eventName) || GetStartTrigger(fsm, state, eventName) != null);
    }

    /// <summary>
    /// Gets the trigger of an FSM that starts its room when it sends the given event in the given state, or null.
    /// </summary>
    private StartTrigger? GetStartTrigger(Fsm fsm, FsmState state, string? eventName) {
        // Most events of most FSMs don't come from triggers, which is cheaper to check than the whole FSM
        if (eventName is not { Length: > 0 } || !HasTriggerEvent(state, eventName)) {
            return null;
        }

        foreach (var trigger in GetInfo(fsm).StartTriggers) {
            if (trigger.StateName == state.Name && trigger.EventName == eventName) {
                return trigger;
            }
        }

        return FindStartFromOutside(fsm, state, eventName);
    }

    /// <summary>
    /// The trigger of a machine of the room that starts the fight of a boss scene, which it stands outside of, as a
    /// player walks into it, or null: the controller of the clockwork dancers brings them in by itself, and tells their
    /// boss scene to shut its gates. With the gates alone held for the others, it had the dancers begin in the game of
    /// the player who had come in first, and they danced as far ahead of the ones in the other's game as that one came
    /// in after them, 3 s, until the beats had met 12 s later (two test games, 12-23). Looked for once for each event
    /// that a trigger sends, as it comes: what the machine tells is found as it starts.
    /// </summary>
    private StartTrigger? FindStartFromOutside(Fsm fsm, FsmState state, string eventName) {
        var info = GetInfo(fsm);
        if (info.IsInBossScene || info.IsCreature || !info.LookedOutside.Add((state.Name, eventName))) {
            return null;
        }

        var action = Array.Find(state.Actions, each => GetTriggerKind(each) == TriggerKind.Collider &&
                                                       GetTriggerEventName(each, TriggerKind.Collider) == eventName);
        if (action == null) {
            return null;
        }

        var starts = new Dictionary<string, BossRoom>();
        foreach (var each in fsm.States) {
            foreach (var sender in each.Actions) {
                if (GetSentEventName(sender) is { } sent &&
                    GetActionField(sender, "eventTarget") is FsmEventTarget { gameObject: { } told } &&
                    fsm.GetOwnerDefaultTarget(told) is { } target && target != null &&
                    FindBossRoot(target.transform) is { } root && GetBossRoom(root) is { Started: false } room &&
                    room.StartEventNames.Contains(sent)) {
                    starts[each.Name] = room;
                }
            }
        }

        if (starts.Count == 0 || !LeadsToStates(
                state, eventName, fsm.GlobalTransitions, fsm.States.ToDictionary(each => each.Name), [..starts.Keys]
            )) {
            return null;
        }

        var trigger = new StartTrigger(state.Name, eventName, action, TriggerKind.Collider);
        info.StartTriggers.Add(trigger);
        _startFsms.Add(fsm);
        _fsmBossRooms[fsm] = starts.Values.First();
        Logger.Info(
            $"'{GetPath(fsm)}' starts the fight of boss room '{GetRoomPath(starts.Values.First())}' from outside it, by " +
            $"'{eventName}' in '{state.Name}'"
        );
        return trigger;
    }

    /// <summary>
    /// Whether a state has an action that sends the given event when a player reaches its trigger.
    /// </summary>
    private static bool HasTriggerEvent(FsmState state, string eventName) {
        foreach (var action in state.Actions ?? []) {
            var kind = GetTriggerKind(action);
            if (kind != TriggerKind.None && GetTriggerEventName(action, kind) == eventName) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adds the colliders of the trigger of an action to the given regions.
    /// </summary>
    private static void AddRegionColliders(Fsm fsm, FsmStateAction action, TriggerKind kind, List<Collider2D> regions) {
        var regionObject = kind switch {
            TriggerKind.Collider => GetActionField(action, "gameObject") is FsmOwnerDefault owner
                ? fsm.GetOwnerDefaultTarget(owner)
                : fsm.GameObject,
            TriggerKind.AlertRangeByName => FindAlertRange(
                fsm.GameObject,
                GetActionField(action, "alertRangeName") as string
            )?.gameObject,
            TriggerKind.AlertRange => ((GetActionField(action, "alertRange") as FsmObject)?.Value as AlertRange)
                ?.gameObject,
            _ => null
        };
        if (regionObject == null) {
            return;
        }

        var colliders = regionObject.GetComponents<Collider2D>();
        var hasTrigger = colliders.Any(collider => collider.isTrigger);
        foreach (var collider in colliders) {
            if ((collider.isTrigger || !hasTrigger) && !regions.Contains(collider)) {
                regions.Add(collider);
            }
        }
    }

    /// <summary>
    /// Finds an alert range among the children of an object, like <c>AlertRange.Find</c>.
    /// </summary>
    private static AlertRange? FindAlertRange(GameObject? parent, string? name) {
        if (parent == null) {
            return null;
        }

        foreach (Transform child in parent.transform) {
            var alertRange = child.GetComponent<AlertRange>();
            if (alertRange != null && (string.IsNullOrEmpty(name) || child.name == name)) {
                return alertRange;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the event that a trigger action sends when a player reaches its trigger.
    /// </summary>
    private static string? GetTriggerEventName(FsmStateAction action, TriggerKind kind) {
        return GetEventName(GetActionField(action, kind == TriggerKind.AlertRange ? "InRangeEvent" : "sendEvent"));
    }

    /// <summary>
    /// Gets the name of the event that an action sends to other FSMs, or null if it doesn't send one.
    /// </summary>
    private static string? GetSentEventName(FsmStateAction? action) {
        return action switch {
            null => null,
            SendEventByName sendEventByName => sendEventByName.sendEvent?.Value,
            SendEventByNameV2 sendEventByNameV2 => sendEventByNameV2.sendEvent?.Value,
            _ => action.GetType().Name.StartsWith("SendEventToRegister", StringComparison.Ordinal)
                ? GetEventName(GetActionField(action, "eventName"))
                : null
        };
    }

    /// <summary>
    /// Gets the kind of trigger that an action checks.
    /// </summary>
    private static TriggerKind GetTriggerKind(FsmStateAction? action) {
        if (action == null) {
            return TriggerKind.None;
        }

        var type = action.GetType();
        if (!TriggerKinds.TryGetValue(type, out var kind)) {
            var name = type.Name;
            kind = name.StartsWith("Trigger2dEvent", StringComparison.Ordinal) ||
                   name.StartsWith("SendTrigger2DEvent", StringComparison.Ordinal)
                ? TriggerKind.Collider
                : name switch {
                    "CheckAlertRangeByName" => TriggerKind.AlertRangeByName,
                    "CheckAlertRange" => TriggerKind.AlertRange,
                    _ => TriggerKind.None
                };
            TriggerKinds[type] = kind;
        }

        return kind;
    }

    /// <summary>
    /// Gets the value of a field of an action by name, or null if the action has no such field.
    /// </summary>
    private static object? GetActionField(FsmStateAction action, string fieldName) {
        var key = (action.GetType(), fieldName);
        if (!ActionFields.TryGetValue(key, out var field)) {
            field = action.GetType().GetField(fieldName, InstanceFlags);
            ActionFields[key] = field;
        }

        return field?.GetValue(action);
    }

    /// <summary>
    /// Gets the name of an event from a field that holds an event or its name.
    /// </summary>
    private static string? GetEventName(object? value) {
        return value switch {
            FsmEvent fsmEvent => fsmEvent.Name,
            FsmString fsmString => fsmString.Value,
            string name => name,
            _ => null
        };
    }

    /// <summary>
    /// Whether a collider contains a point. Inactive colliders are checked by their shape, since physics ignores them.
    /// </summary>
    internal static bool ContainsPoint(Collider2D collider, Vector2 point) {
        if (collider.enabled && collider.gameObject.activeInHierarchy) {
            return collider.OverlapPoint(point);
        }

        var local = (Vector2) collider.transform.InverseTransformPoint(point) - collider.offset;
        switch (collider) {
            case BoxCollider2D box:
                return Mathf.Abs(local.x) <= box.size.x / 2f && Mathf.Abs(local.y) <= box.size.y / 2f;
            case CapsuleCollider2D capsule:
                return Mathf.Abs(local.x) <= capsule.size.x / 2f && Mathf.Abs(local.y) <= capsule.size.y / 2f;
            case CircleCollider2D circle:
                return local.sqrMagnitude <= circle.radius * circle.radius;
            case PolygonCollider2D polygon:
                for (var i = 0; i < polygon.pathCount; i++) {
                    if (IsInPolygon(polygon.GetPath(i), local)) {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a point is inside a polygon, by counting how many of its edges a ray from the point crosses.
    /// </summary>
    private static bool IsInPolygon(Vector2[] points, Vector2 point) {
        var inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++) {
            if (points[i].y > point.y != points[j].y > point.y &&
                point.x < (points[j].x - points[i].x) * (point.y - points[i].y) / (points[j].y - points[i].y) +
                points[i].x) {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>
    /// Finds the FSM that a word of another player is about: the one that every game knows by its name (see MachineKeys)
    /// on the object that it names.
    /// </summary>
    private static Fsm? FindFsm(BossRoomUpdate update) {
        var gameObject = FindObject(update);
        return gameObject == null ? null : MachineKeys.Find(gameObject, update.FsmName)?.Fsm;
    }

    /// <summary>
    /// Finds the object that a word of another player is about, in the scene that it is in there. By its path alone, the
    /// one of the room was found for one of the same path in the scene loaded into it: at the end of the flea festival
    /// each game took it that the other's player got to the step of the wrong one, and both waited for good (both logs
    /// of 12-29, 23:33:30.872 and 23:33:38.323).
    /// </summary>
    private static GameObject? FindObject(BossRoomUpdate update) {
        return ScenePath.Find(update.Path, update.ObjectScene.Length > 0 ? update.ObjectScene : null);
    }

    /// <summary>
    /// Gets the path of the object of an FSM, for logging.
    /// </summary>
    private static string GetPath(Fsm fsm) {
        return fsm.GameObject == null ? fsm.Name : ScenePath.Get(fsm.GameObject.transform);
    }

    /// <summary>
    /// Forgets the rooms of the previous scene.
    /// </summary>
    private void OnActiveSceneChanged(Scene oldScene, Scene newScene) {
        ClearScene();
        ForgetHeldEvents();
    }

    /// <summary>
    /// Forgets everything about the rooms of the current scene but the events that are kept for the other players.
    /// </summary>
    private void ClearScene() {
        ClearRoomWaits();
        _fsmInfos.Clear();
        _scannedFsms.Clear();
        _startFsms.Clear();
        _arrivals.Clear();
        ClearStories();
        _closedGates.Clear();
        _pendingCloses.Clear();
        _startChecks.Clear();
        _remotePositions.Clear();
        ClearDialogues();
        ClearBossRooms();
        ClearCatchUps();
        ClearChallengeSpots();
        ClearHeartRecords();
        StopHidingOthers("the room changed");
        _lastHeroPosition = null;
        _sceneScanned = false;
        _madeFsms.Clear();
        _roomFsmsToRead.Clear();
    }

    /// <summary>
    /// The kinds of triggers that start rooms.
    /// </summary>
    private enum TriggerKind {
        None,
        Collider,
        AlertRangeByName,
        AlertRange
    }

    /// <summary>
    /// A trigger action of an FSM that starts its room.
    /// </summary>
    private class StartTrigger {
        /// <summary>
        /// The name of the state that the action is in.
        /// </summary>
        public readonly string StateName;

        /// <summary>
        /// The event that the action sends when a player reaches its trigger.
        /// </summary>
        public readonly string EventName;

        /// <summary>
        /// The trigger action.
        /// </summary>
        public readonly FsmStateAction Action;

        /// <summary>
        /// The kind of trigger that the action checks.
        /// </summary>
        public readonly TriggerKind Kind;

        public StartTrigger(string stateName, string eventName, FsmStateAction action, TriggerKind kind) {
            StateName = stateName;
            EventName = eventName;
            Action = action;
            Kind = kind;
        }
    }

    /// <summary>
    /// What this class knows about an FSM.
    /// </summary>
    private class FsmInfo {
        /// <summary>
        /// Whether the FSM is a gate that closes and opens with events, outside arenas.
        /// </summary>
        public bool IsGate;

        /// <summary>
        /// Whether the FSM belongs to a creature.
        /// </summary>
        public bool IsCreature;

        /// <summary>
        /// Whether the object of the FSM is a boss scene or part of one.
        /// </summary>
        public bool IsInBossScene;

        /// <summary>
        /// Whether the FSM is the talk of a boss in a boss scene (see <see cref="BossRoomCoop.IsBossTalk"/>).
        /// </summary>
        public bool IsBossTalk;

        /// <summary>
        /// Whether the FSM sends events that close gates.
        /// </summary>
        public bool ClosesGates;

        /// <summary>
        /// Whether the FSM controls a room outside arenas: it closes gates or runs a boss scene, and isn't a
        /// creature's.
        /// </summary>
        public bool IsController;

        /// <summary>
        /// The trigger actions of the FSM that start its room.
        /// </summary>
        public readonly List<StartTrigger> StartTriggers = [];

        /// <summary>
        /// The events of its triggers, by their state, by which it was asked whether it starts a boss room that it
        /// stands outside of (see <see cref="FindStartFromOutside"/>).
        /// </summary>
        public readonly HashSet<(string State, string Event)> LookedOutside = [];

        /// <summary>
        /// The colliders of the triggers that start the room of the FSM, once they are found.
        /// </summary>
        public readonly List<Collider2D> Regions = [];

        /// <summary>
        /// When the colliders of the triggers are searched again if none were found, in unscaled seconds.
        /// </summary>
        public float NextRegionResolveTime;
    }

    /// <summary>
    /// The players who reached a room.
    /// </summary>
    private class RoomArrivals {
        /// <summary>
        /// Whether the local player reached the room.
        /// </summary>
        public bool Local;

        /// <summary>
        /// The IDs of the other players who reached the room.
        /// </summary>
        public readonly HashSet<ushort> Remote = [];
    }

    /// <summary>
    /// A gate that closes once the local player walks into a room.
    /// </summary>
    private class PendingClose {
        /// <summary>
        /// The FSM of the gate.
        /// </summary>
        public readonly Fsm Gate;

        /// <summary>
        /// The FSM that closed the gate, whose triggers the local player has to walk into.
        /// </summary>
        public readonly Fsm Sender;

        /// <summary>
        /// The event that closes the gate.
        /// </summary>
        public readonly string EventName;

        public PendingClose(Fsm gate, Fsm sender, string eventName) {
            Gate = gate;
            Sender = sender;
            EventName = eventName;
        }
    }

    /// <summary>
    /// A room that started for another player, which the scene host checks started for it too.
    /// </summary>
    private class StartCheck {
        /// <summary>
        /// The update about the room that started.
        /// </summary>
        public readonly BossRoomUpdate Update;

        /// <summary>
        /// When the update arrived, in unscaled seconds.
        /// </summary>
        public readonly float ReceivedTime;

        public StartCheck(BossRoomUpdate update, float receivedTime) {
            Update = update;
            ReceivedTime = receivedTime;
        }
    }
}
