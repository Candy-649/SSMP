using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Co-op rules for arenas, where gates close and waves of enemies attack (<see cref="BattleScene"/>).
/// The players in a room share its battle. Whoever walks in first starts it, but the gates only close for the players
/// who walked in: a player outside can still come in to help, and can't leave again until the battle is won.
/// The scene host controls the enemies, so its game counts them, starts the waves and wins the battle, and the games of
/// the other players follow it. If the scene host dies or leaves, the next scene host continues from the last state it
/// received. After every player left the room, the battle starts over like it does alone.
/// A battle that the scene host had already won before is not fought again, so other players can walk through it. In a
/// two-player save the world is one, so an arena that one player won is won for both, wherever the other one was: the
/// saves share the win, and an arena that the partner won a moment ago shows as won right away. Arenas that count as
/// bosses are fought together instead (<see cref="BossArenaScenes"/>). An arena whose every enemy is a creature that
/// every game runs by itself is run by every game by itself, started by whoever walks in (see
/// <see cref="IsOwnArena"/>).
/// </summary>
internal partial class ArenaCoop {
    /// <summary>
    /// Binding flags for the private members of the game.
    /// </summary>
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// Event that opens the gates of an arena.
    /// </summary>
    private const string OpenGatesEvent = "BG OPEN";

    /// <summary>
    /// Event that opens the gates of an arena at once, as the game shows one that was won before its room loaded.
    /// </summary>
    private const string QuickOpenGatesEvent = "BG QUICK OPEN";

    /// <summary>
    /// Event that closes the gates of an arena.
    /// </summary>
    private const string CloseGatesEvent = "BG CLOSE";

    /// <summary>
    /// How long, in seconds, a gate that was still closing when the local player was let out of its arena is waited
    /// for, to be opened once it is shut (see OpenGatesThatFinishedClosing).
    /// </summary>
    private const float GateCloseWait = 3f;

    /// <summary>
    /// The event that the interact button sends to the FSM of what it was pressed on.
    /// </summary>
    private const string InteractEvent = "INTERACT";

    /// <summary>
    /// The arena method that an FSM calls with a message to start the battle itself.
    /// </summary>
    private const string StartBattleMessage = "StartBattle";

    /// <summary>
    /// Names of the arena methods that count enemies or end waves. Players who follow the scene host skip them, since
    /// the scene host sends them the number of enemies and the waves.
    /// </summary>
    private static readonly string[] ProgressMethodNames =
        ["DecrementEnemy", "DecrementBigEnemy", "DoCheckEnemiesNew"];

    /// <summary>
    /// Reflected field that tells whether the battle of an arena was won.
    /// </summary>
    private static readonly FieldInfo? CompletedField = typeof(BattleScene).GetField("completed", InstanceFlags);

    /// <summary>
    /// Reflected field with the number of enemies that an arena counts as remaining.
    /// </summary>
    private static readonly FieldInfo? CurrentEnemiesField =
        typeof(BattleScene).GetField("currentEnemies", InstanceFlags);

    /// <summary>
    /// Reflected field with the number of frames before an arena turns off the enemies of its waves after loading.
    /// </summary>
    private static readonly FieldInfo? LoopsUntilDeactivateField =
        typeof(BattleScene).GetField("loopsUntilDeactivate", InstanceFlags);

    /// <summary>
    /// Reflected field with the waves of an arena.
    /// </summary>
    private static readonly FieldInfo? WavesField = typeof(BattleScene).GetField("waves", InstanceFlags);

    /// <summary>
    /// How long, in seconds, a battle goes without a single enemy dying before this game writes down what every enemy
    /// of the waves that are running is doing. A battle that can no longer be won looks exactly like this, and nothing
    /// else afterwards can tell which enemy it was waiting for.
    /// </summary>
    private const float QuietBattleReportDelay = 30f;

    /// <summary>
    /// The event a wave sends its enemies to call them out at the players.
    /// </summary>
    internal const string WaveStartEvent = "BATTLE START";

    /// <summary>
    /// Whether a wave of an arena calls its enemies out here at this moment.
    /// </summary>
    internal static bool IsCallingWaveOut { get; private set; }

    /// <summary>
    /// Reflected field with the camera locks that an arena turns on when it locks in the local player.
    /// </summary>
    private static readonly FieldInfo? CamLocksField = typeof(BattleScene).GetField("camLocks", InstanceFlags);

    /// <summary>
    /// Reflected field with the box trigger that starts the battle of an arena.
    /// </summary>
    private static readonly FieldInfo? BoxColliderField =
        typeof(BattleScene).GetField("boxCollider2D", InstanceFlags);

    /// <summary>
    /// Reflected field with the polygon trigger that starts the battle of an arena.
    /// </summary>
    private static readonly FieldInfo? PolygonColliderField =
        typeof(BattleScene).GetField("polygonCollider2D", InstanceFlags);

    /// <summary>
    /// Reflected method that starts the battle of an arena.
    /// </summary>
    private static readonly MethodInfo? StartBattleMethod =
        typeof(BattleScene).GetMethod("StartBattle", InstanceFlags);

    /// <summary>
    /// Reflected method that closes the gates of an arena and turns on its camera locks.
    /// </summary>
    private static readonly MethodInfo? LockInBattleMethod =
        typeof(BattleScene).GetMethod("LockInBattle", InstanceFlags);

    /// <summary>
    /// Reflected coroutine method that starts a wave of an arena.
    /// </summary>
    private static readonly MethodInfo? StartWaveMethod = typeof(BattleScene).GetMethod("StartWave", InstanceFlags);

    /// <summary>
    /// Reflected coroutine method that wins the battle of an arena.
    /// </summary>
    private static readonly MethodInfo? EndBattleMethod = typeof(BattleScene).GetMethod("EndBattle", InstanceFlags);

    /// <summary>
    /// Reflected method that sends an event to the gates of an arena.
    /// </summary>
    private static readonly MethodInfo? SendEventToChildrenMethod =
        typeof(BattleScene).GetMethod("SendEventToChildren", InstanceFlags);

    /// <summary>
    /// Reflected field with the FSMs of the gates of an arena, which SendEventToChildren sends its events to.
    /// </summary>
    private static readonly FieldInfo? GateFsmsField = typeof(BattleScene).GetField("gateFsms", InstanceFlags);

    /// <summary>
    /// Reflected method that turns the FSMs and enemy detection of a wave's enemies on or off.
    /// </summary>
    private static readonly MethodInfo? WaveSetActiveMethod = typeof(BattleWave).GetMethod("SetActive", InstanceFlags);

    /// <summary>
    /// Reflected method that shows an arena as won when its room loads: it turns the triggers off, opens the gates at
    /// once and switches the waves off.
    /// </summary>
    private static readonly MethodInfo? BattleCompletedMethod =
        typeof(BattleScene).GetMethod("BattleCompleted", InstanceFlags);

    /// <summary>
    /// Reflected coroutine method that switches the objects of an arena that depend on its win on or off, half a second
    /// after its room loaded.
    /// </summary>
    private static readonly MethodInfo? CheckCompletionMethod =
        typeof(BattleScene).GetMethod("CheckCompletion", InstanceFlags);

    /// <summary>
    /// The scenes whose arena counts as a boss, which both players fight together, so that its win is not given to a
    /// player who wasn't there. These are the arenas where a boss shows its title, which the user decided count as
    /// bosses on 2026-10-02, and the bosses that are fought in an arena. tools/coop_world_items.py keeps the same list,
    /// which leaves their saved wins out of the ones that two-player saves share.
    /// </summary>
    internal static readonly HashSet<string> BossArenaScenes = new(StringComparer.OrdinalIgnoreCase) {
        "tut_03", "room_crowcourt_02", "shadow_18", "coral_27", "dust_chef", "bone_steel_servant", "song_04",
        "weave_03", "slab_16b", "bay_01_boss", "bay_cave_11"
    };

    /// <summary>
    /// The start of the names of the scenes that play a memory, whose arenas are no win of the world.
    /// </summary>
    private const string MemoryScenePrefix = "memory_";

    /// <summary>
    /// Delegate for the original <c>BattleWave.WaveStarted</c>, which adds the enemies of a wave to a count.
    /// </summary>
    private delegate void WaveStartedOrig(BattleWave self, bool activateEnemies, ref int currentEnemies);

    /// <summary>
    /// Delegate for the hook on <c>BattleWave.WaveStarted</c>.
    /// </summary>
    private delegate void WaveStartedHook(
        WaveStartedOrig orig,
        BattleWave self,
        bool activateEnemies,
        ref int currentEnemies
    );

    /// <summary>
    /// The net client for sending arena states to other players.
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
    /// Whether the local player plays a checked two-player save with the players around them, whose world is one, so
    /// that an arena that one of them won is won for both.
    /// </summary>
    private readonly Func<bool> _isSharedSave;

    /// <summary>
    /// The co-op state of the arenas in the current scene.
    /// </summary>
    private readonly Dictionary<BattleScene, ArenaState> _arenas = new();

    /// <summary>
    /// The hooks on arenas and waves.
    /// </summary>
    private readonly HookSet _hooks = new();

    /// <summary>
    /// Where each enemy of a wave stood when its wave called it out, for putting back one that ended up somewhere it
    /// can never be reached.
    /// </summary>
    private readonly Dictionary<GameObject, Vector3> _waveEnemyPlaces = new();

    /// <summary>
    /// The wave that called out each thing besides its creatures that it held then (see <see cref="OnWaveEnd"/>).
    /// </summary>
    private readonly Dictionary<GameObject, BattleWave> _waveOfMachine = new();

    /// <summary>
    /// The enemies already put back together, so that a battle which stays stuck is not fought over every half minute.
    /// </summary>
    private readonly HashSet<GameObject> _putBackEnemies = [];

    /// <summary>
    /// When each enemy of a wave that started was last seen with its collider on, in unscaled time, looked at every
    /// <see cref="TouchLookEvery"/> seconds while its battle runs (see <see cref="NoteTouchableEnemies"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _touchableAt = new();

    /// <summary>
    /// How often the enemies of a running battle are looked at for whether they can be touched, in seconds: far more
    /// often than one that digs into the ground comes up again.
    /// </summary>
    private const float TouchLookEvery = 0.2f;

    /// <summary>
    /// The arena that this game is changing for another player, or null.
    /// </summary>
    private BattleScene? _remoteTarget;

    /// <summary>
    /// The arena whose trigger the local player is walking into, or null.
    /// </summary>
    private BattleScene? _heroTriggerTarget;

    /// <summary>
    /// The arena whose start this game is running a step of, or null.
    /// </summary>
    private BattleScene? _startingArena;

    /// <summary>
    /// TEMPORARY debug (see BossRoomCoop.DebugCommands): whether the local player is on the trip of /1 or /2 and still
    /// in the room it was asked for in, whose arenas this game says nothing of: from the room of the fight itself, the
    /// trip leads into a load of the same room anew, where a player who came in before them has the fight fresh,
    /// and would take the word of a battle that runs here as the scene host's, which has it follow that battle at the
    /// wave it is at here (review of ae5ae80). Given by the client manager.
    /// </summary>
    public Func<bool>? IsLeavingOnDebugTrip { get; set; }

    public ArenaCoop(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        EntityManager entityManager,
        Func<bool> isSharedSave,
        Func<BattleScene, bool> holdsBossBattle,
        Func<BattleScene, Vector2, bool> isInBossArena
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _entityManager = entityManager;
        _isSharedSave = isSharedSave;
        _holdsBossBattle = holdsBossBattle;
        _isInBossArena = isInBossArena;
    }

    /// <summary>
    /// Registers the hooks for arena co-op.
    /// </summary>
    public void RegisterHooks() {
        if (CompletedField == null || CurrentEnemiesField == null || LoopsUntilDeactivateField == null ||
            WavesField == null || CamLocksField == null || BoxColliderField == null || PolygonColliderField == null ||
            StartBattleMethod == null || LockInBattleMethod == null || StartWaveMethod == null ||
            EndBattleMethod == null || SendEventToChildrenMethod == null || WaveSetActiveMethod == null ||
            BattleCompletedMethod == null || CheckCompletionMethod == null) {
            Logger.Error("Could not find the arena members of the game; arena co-op is disabled");
            return;
        }

        _hooks.Add(typeof(BattleScene), "StartBattle", new Action<Action<BattleScene>, BattleScene>(OnStartBattle));
        _hooks.Add(
            typeof(BattleScene),
            "OnTriggerEnter2D",
            new Action<Action<BattleScene, Collider2D>, BattleScene, Collider2D>(OnTriggerEnter2D)
        );
        _hooks.Add(typeof(BattleScene), "LockInBattle", new Action<Action<BattleScene>, BattleScene>(OnLockInBattle));
        _hooks.Add(
            typeof(BattleScene),
            "DoStartBattle",
            new Func<Func<BattleScene, IEnumerator>, BattleScene, IEnumerator>(OnDoStartBattle)
        );
        _hooks.Add(typeof(Gate), "ForceClose", new Action<Action<Gate>, Gate>(OnGateForceClose));
        _hooks.Add(
            typeof(BattleScene),
            "StartWave",
            new Func<Func<BattleScene, int, IEnumerator>, BattleScene, int, IEnumerator>(OnStartWave)
        );
        _hooks.Add(
            typeof(BattleScene),
            "EndBattle",
            new Func<Func<BattleScene, bool, IEnumerator>, BattleScene, bool, IEnumerator>(OnEndBattle)
        );
        foreach (var methodName in ProgressMethodNames) {
            _hooks.Add(typeof(BattleScene), methodName, new Action<Action<BattleScene>, BattleScene>(OnProgress));
        }

        _hooks.Add(typeof(BattleScene), "WaveEnd", new Action<Action<BattleScene>, BattleScene>(OnWaveEnd));
        _hooks.Add(typeof(BattleScene), "Update", new Action<Action<BattleScene>, BattleScene>(OnUpdate));
        _hooks.Add(typeof(BattleWave), "WaveStarted", new WaveStartedHook(OnWaveStarted));
        RegisterSharedWinHooks();

        SceneManager.activeSceneChanged += OnActiveSceneChanged;
    }

    /// <summary>
    /// Disposes the hooks for arena co-op.
    /// </summary>
    public void DeregisterHooks() {
        _hooks.TakeOff();
        ForgetRescueThanks();

        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        _arenas.Clear();
        _remoteTarget = null;
    }

    /// <summary>
    /// Callback method for when another player in the scene sends the state of an arena.
    /// </summary>
    /// <param name="update">The BattleSceneUpdate packet data.</param>
    public void OnBattleSceneUpdate(BattleSceneUpdate update) {
        if (SceneManager.GetActiveScene().name != update.SceneName) {
            return;
        }

        var battleScene = FindBattleScene(update.Path);
        if (update.Status == BattleSceneStatus.StartRequest) {
            OnStartRequest(update.Path, battleScene);
            return;
        }

        // The word of whoever started the battle of an arena that every game runs by itself, the scene host's game too
        if (TakeOwnArenaWord(battleScene, update)) {
            return;
        }

        // Only players who follow the scene host take its state
        if (battleScene == null || (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost)) {
            return;
        }

        var state = GetState(battleScene);
        if (state.HostUpdate?.Status != update.Status) {
            Logger.Info($"Arena '{state.Path}' is {update.Status} for the scene host");
        }

        state.HostUpdate = update;
        state.HostUpdatePending = true;
        state.StartAsked = false;

        if (IsFollower()) {
            ApplyHostUpdate(battleScene, state);
        }
    }

    /// <summary>
    /// Sends the state of the arenas in the scene to a player who entered it, if the local player is the scene host:
    /// of those that are out, and of those of a memory that were won here and switched off as the way past them opened,
    /// whose ends the player who comes into the memory later has played as they walk into them (see
    /// TryPlayMemoryEnd). An arena whose battle every game runs by itself is not asked about as they walk in (see
    /// OnStartBattle), and they would fight alone every chamber that the scene host had won, while it waited for them
    /// at the boss. Only once it is settled that this game runs the room, and then to those who walked in before
    /// (EntityManager.SettledAsHostWithOthersIn): the role of the room before stays until then, and a game that had
    /// run the room before told a member whom it found in this one of its own arenas, which a third player took for
    /// the scene host's, while the scene host's game, heard of a player before it was settled, told them nothing.
    /// </summary>
    public void OnPlayerEnterScene() {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) {
            return;
        }

        var battleScenes = Object.FindObjectsByType<BattleScene>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var battleScene in battleScenes) {
            var isOut = battleScene.gameObject.activeInHierarchy;
            if (IsCompleted(battleScene) && (isOut || IsInMemory(battleScene))) {
                Send(GetState(battleScene).Path, BattleSceneStatus.AlreadyWon);
            } else if (isOut && GetState(battleScene) is { Started: true } state) {
                SendRunning(battleScene, state);
            }
        }
    }

    /// <summary>
    /// Continues the battles of the previous scene host after the local player became the scene host.
    /// </summary>
    public void OnBecomeSceneHost() {
        foreach (var pair in _arenas.ToList()) {
            var battleScene = pair.Key;
            var state = pair.Value;

            state.HostUpdate = null;
            state.HostUpdatePending = false;
            state.StartAsked = false;

            if (battleScene == null || IsCompleted(battleScene)) {
                continue;
            }

            if (state.Started) {
                Logger.Info($"Continuing arena '{state.Path}' as the scene host");
                SendRunning(battleScene, state);
            } else if (state.LockedIn) {
                // The previous scene host left before it started the battle, while the local player is behind the gates
                Logger.Info($"Starting arena '{state.Path}' as the scene host");
                CallArenaMethod(StartBattleMethod!, battleScene);
            }
        }
    }

    /// <summary>
    /// Asks the player who runs the room now to start every arena the local player waits behind the closed gates of.
    /// A scene host that left before its game took the ask in answered nothing, and the player who took the room over
    /// did not take the ask in either, as it did not run the room then; standing outside the gates, nothing else has
    /// it start the battle (review of 6dbf9e0, 12-06: with three players, the one behind the gates waited for good).
    /// </summary>
    public void OnOtherBecameSceneHost() {
        foreach (var state in _arenas.Values) {
            if (!state.StartAsked) {
                continue;
            }

            Logger.Info($"Another player runs the room now, asking them to start arena '{state.Path}'");
            Send(state.Path, BattleSceneStatus.StartRequest);
        }
    }

    /// <summary>
    /// Starts the battle of an arena for another player who walked into it, if the local player is the scene host.
    /// </summary>
    private void OnStartRequest(string path, BattleScene? battleScene) {
        if (!_entityManager.IsSceneHost) {
            return;
        }

        if (battleScene == null || !battleScene.gameObject.activeInHierarchy) {
            // A memory switches off the arenas it was climbed through once the way past them is open. One that was won
            // here was won all the same, and the player who comes to it later has its end played (TryPlayMemoryEnd)
            if (battleScene != null && IsCompleted(battleScene) && IsInMemory(battleScene)) {
                Logger.Info($"Another player walked into arena '{path}', which was won here and is switched off now");
                Send(path, BattleSceneStatus.AlreadyWon);
                return;
            }

            Logger.Info($"Another player walked into arena '{path}', which is not active here");
            Send(path, BattleSceneStatus.Unavailable);
            return;
        }

        var state = GetState(battleScene);
        if (IsCompleted(battleScene)) {
            Send(state.Path, BattleSceneStatus.AlreadyWon);
            return;
        }

        if (!state.Started) {
            Logger.Info($"Another player walked into arena '{state.Path}', starting the battle");
            StartForOtherPlayer(battleScene);
        }

        SendRunning(battleScene, state);
    }

    /// <summary>
    /// Starts the battle of an arena. The scene host, or a player alone in the room, starts it as usual and tells the
    /// other players. A player who follows the scene host only closes their own gates and asks the scene host to start
    /// the battle.
    /// </summary>
    private void OnStartBattle(Action<BattleScene> orig, BattleScene self) {
        var state = GetState(self);
        var isRemote = IsRemoteTarget(self);

        // An arena whose end is played for the local player without the fight is not fought again
        if (state.LiveEndOwed || state.LiveEndPlayed) {
            return;
        }

        // Nor is one that was won here, which a machine of the room starts as one who had stayed outside until then
        // walks in (see StaysOpen)
        if (!isRemote && IsCompleted(self)) {
            return;
        }

        // Nor is one that the scene host's game won already or has no battle in, which a player who follows the scene
        // host walks into, whether their game follows the scene host's battle there or runs its own (see IsOwnArena):
        // the end of a memory's arena that the scene host won is played as they walk in
        if (!isRemote && IsOverForSceneHost(self)) {
            TryPlayMemoryEnd(self, state, false);
            return;
        }

        // A boss arena starts once every player is in it
        if (_heroTriggerTarget == self && IsBossArena(self) && !state.Started && !IsCompleted(self) &&
            _holdsBossBattle(self)) {
            return;
        }

        if (isRemote || !FollowsHostIn(self)) {
            // The battle only starts once. Players who walk in after it started are locked in by OnTriggerEnter2D, and
            // so is the local player whose own start of it here comes after the word of another player's, which started
            // it here for them with the gates open: an arena with no trigger of its own is started by a machine of the
            // room, as the roar of the start range of Hang_04_boss calls StartBattle, and nobody ever walks into it
            // (the user, 11-29)
            if (state.Started) {
                if (!isRemote && IsLocalHeroInArena(self)) {
                    LockIn(self, state);
                }

                return;
            }

            state.Started = true;

            if (isRemote || IsLocalHeroInArena(self)) {
                orig(self);
            } else {
                // Enemies can start a battle when they notice another player, so the gates stay open for the local
                // player until they walk in, unless they stand in a boss arena (see LockInIfInBossArena)
                StartForOtherPlayer(self, () => orig(self));
            }

            if (!isRemote) {
                SendRunning(self, state);
            }

            ReportBossArenaStarted(self, state);
            return;
        }

        LockIn(self, state);

        if (state.HostUpdate == null && !state.StartAsked) {
            Logger.Info($"Asking the scene host to start arena '{state.Path}'");
            state.StartAsked = true;
            Send(state.Path, BattleSceneStatus.StartRequest);
        }
    }

    /// <summary>
    /// Lets the arena start its battle when the local player walks into it, remembering that the local player is the
    /// one who walked in. Locks in the local player if the battle already runs.
    /// </summary>
    private void OnTriggerEnter2D(Action<BattleScene, Collider2D> orig, BattleScene self, Collider2D collision) {
        var isLocalHero = IsLocalHero(collision);
        var previousTarget = _heroTriggerTarget;
        if (isLocalHero) {
            _heroTriggerTarget = self;
        }

        try {
            orig(self, collision);
        } finally {
            _heroTriggerTarget = previousTarget;
        }

        if (!isLocalHero || !_arenas.TryGetValue(self, out var state) || state.LockedIn || IsCompleted(self)) {
            return;
        }

        var isRunning = FollowsHostIn(self) ? state.HostUpdate?.Status == BattleSceneStatus.Running : state.Started;
        if (isRunning) {
            LockIn(self, state);
        }
    }

    /// <summary>
    /// Closes the gates of an arena for the local player, unless this game starts the battle for another player. The
    /// gates that the start of the battle left open for the local player close now as well.
    /// </summary>
    private void OnLockInBattle(Action<BattleScene> orig, BattleScene self) {
        if (IsRemoteTarget(self)) {
            return;
        }

        orig(self);

        var state = GetState(self);
        state.LockedIn = true;
        foreach (var gate in state.HeldGates) {
            if (gate != null) {
                Logger.Info($"Closing gate '{gate.name}' of arena '{state.Path}' behind the local player");
                gate.ForceClose();
            }
        }

        state.HeldGates.Clear();
    }

    /// <summary>
    /// Runs the start of an arena one step at a time, so that what its start does can be told apart.
    /// </summary>
    private IEnumerator OnDoStartBattle(Func<BattleScene, IEnumerator> orig, BattleScene self) {
        return RunStart(self, orig(self));
    }

    /// <summary>
    /// Runs the steps of the start of an arena, remembering during each of them which arena is starting.
    /// </summary>
    private IEnumerator RunStart(BattleScene battleScene, IEnumerator routine) {
        while (true) {
            var previousArena = _startingArena;
            _startingArena = battleScene;
            bool hasNext;
            try {
                hasNext = routine.MoveNext();
            } finally {
                _startingArena = previousArena;
            }

            if (!hasNext) {
                yield break;
            }

            yield return routine.Current;
        }
    }

    /// <summary>
    /// Closes a gate, unless the start of an arena closes it while the local player is not locked in there. Most
    /// arenas close their gates by locking in the player (see <see cref="OnLockInBattle"/>), but some gates close on
    /// an event that the start of the battle sends to the whole room, which would shut out a player who has not walked
    /// in. Such a gate stays open until the local player walks in.
    /// </summary>
    private void OnGateForceClose(Action<Gate> orig, Gate self) {
        if (_startingArena != null && _arenas.TryGetValue(_startingArena, out var state) && !state.LockedIn) {
            Logger.Info(
                $"Arena '{state.Path}' closed gate '{self.name}' as its battle started, which stays open here until " +
                "the local player walks in"
            );
            state.HeldGates.Add(self);
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Starts a wave of an arena. A player who follows the scene host only starts the waves that the scene host sent.
    /// The scene host's game starts its waves as the game does, a wave twice where the game does: where a big creature
    /// was the last of its wave, the wave ends as its body goes, by what the waves still hold, the next one is called,
    /// and its death, counted a second later as the game counts that of a big creature, calls the next one a second
    /// time, whose creatures are then counted twice, which makes up for it. A count one too high is set right by what
    /// the waves still hold as its creatures die; one too low by nothing. Called only once, the next wave counted one
    /// creature fewer than it held, and the battle was won with one of them alive (the user, 11-29, 12-03, 12-04: two
    /// big creatures there, the last of their waves, one of which falls through the floor it breaks onto a spiked cog).
    /// The scene host tells the other players about each wave.
    /// </summary>
    private IEnumerator OnStartWave(Func<BattleScene, int, IEnumerator> orig, BattleScene self, int waveNumber) {
        var state = GetState(self);
        var isRemote = IsRemoteTarget(self);
        if (!isRemote && FollowsHostIn(self)) {
            return NoRoutine();
        }

        state.Wave = waveNumber;
        var routine = orig(self, waveNumber);

        if (!isRemote && SendsHowItGoes(self)) {
            SendRunning(self, state);
        }

        return routine;
    }

    /// <summary>
    /// Wins the battle of an arena. A player who follows the scene host only wins it when the scene host did, and the
    /// scene host tells the players in the room.
    /// </summary>
    private IEnumerator OnEndBattle(Func<BattleScene, bool, IEnumerator> orig, BattleScene self, bool waitExtra) {
        var isRemote = IsRemoteTarget(self);
        if (!isRemote && FollowsHostIn(self)) {
            return NoRoutine();
        }

        var state = GetState(self);
        if (!state.Ended && !IsCompleted(self)) {
            state.Ended = true;
            state.LockedIn = false;

            Logger.Info(
                $"Won arena '{state.Path}'{(isRemote ? " as the scene host's game has" : "")}, with " +
                $"{CountLiving(state)} of its creatures alive here"
            );
            if (!isRemote && SendsHowItGoes(self)) {
                Send(state.Path, BattleSceneStatus.Won);
            }

            // An arena that doesn't save its win leaves a mark of it, which the partner's save gets too
            if (_isSharedSave()) {
                LeaveWonMark(self, state);
            }

            ReportArenaWon(self, state);
        }

        return orig(self, waitExtra);
    }

    /// <summary>
    /// Event raised when an arena is won in this game, or by the scene host while the local player won it before in
    /// their own save, with the name of the room it is in.
    /// </summary>
    public event Action<string>? ArenaWonEvent;

    /// <summary>
    /// Tells the two-player save that an arena was won (see <see cref="ArenaWonEvent"/>), and that a boss fell if the
    /// arena counts as one.
    /// </summary>
    private void ReportArenaWon(BattleScene battleScene, ArenaState state) {
        try {
            ArenaWonEvent?.Invoke(battleScene.gameObject.scene.name);
        } catch (Exception e) {
            Logger.Error($"Could not report the win of arena '{state.Path}':\n{e}");
        }

        ReportBossArenaWon(battleScene, state);
    }

    /// <summary>
    /// Counts enemies, except for a player who follows the scene host, which sends them instead.
    /// </summary>
    private void OnProgress(Action<BattleScene> orig, BattleScene self) {
        if (FollowsHostIn(self)) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Ends a wave, except for a player who follows the scene host, which sends it instead. A machine of a wave that
    /// ends it a while after it was called out, like the spikes that grow before the next creatures come, ends its own
    /// wave alone: in a game where the next one was called out a moment before, it ended that one with all its
    /// creatures alive, and the one after it came out on top of it (the user, 12-01).
    /// </summary>
    private void OnWaveEnd(Action<BattleScene> orig, BattleScene self) {
        if (FsmExecutionStack.ExecutingFsm?.GameObject is { } machine && machine != null &&
            _waveOfMachine.TryGetValue(machine, out var wave) && wave != null &&
            WavesField!.GetValue(self) is IList waves && waves.IndexOf(wave) is var number && number >= 0 &&
            number < self.currentWave && CountLiving(GetState(self)) > 0) {
            Logger.Info(
                $"Arena '{GetState(self).Path}': '{machine.name}' of wave {number} would end it as wave " +
                $"{self.currentWave} was called out here already, which goes on"
            );
            return;
        }

        OnProgress(orig, self);
    }

    /// <summary>
    /// How many of the creatures that the waves of an arena counted as they called them out are alive here.
    /// </summary>
    private static int CountLiving(ArenaState state) {
        return state.Counted.Count(health => health != null && !health.isDead);
    }

    /// <summary>
    /// Turns on the enemies of a wave. A player who follows the scene host doesn't add them to the count of the arena,
    /// since the scene host sends it.
    /// </summary>
    private void OnWaveStarted(WaveStartedOrig orig, BattleWave self, bool activateEnemies, ref int currentEnemies) {
        NoteEnemiesOfWave(self);
        GamePatcher.AimMachinesOfWave(self);

        var arena = self.GetComponentInParent<BattleScene>(true);
        IsCallingWaveOut = true;
        try {
            if (!(arena != null ? FollowsHostIn(arena) : IsFollower())) {
                if (arena != null) {
                    GetState(arena).Counted.UnionWith(GetHealthManagersOf(self));
                }

                orig(self, activateEnemies, ref currentEnemies);
            } else {
                var ignoredEnemies = currentEnemies;
                orig(self, activateEnemies, ref ignoredEnemies);
            }
        } finally {
            IsCallingWaveOut = false;
        }
    }

    /// <summary>
    /// The creatures that a wave holds, which its arena counts as it calls them out.
    /// </summary>
    private static IEnumerable<HealthManager> GetHealthManagersOf(BattleWave wave) {
        foreach (Transform child in wave.transform) {
            if (child.TryGetComponent<HealthManager>(out var health)) {
                yield return health;
            }
        }
    }

    /// <summary>
    /// Writes down the enemies of a wave as it calls them out: where each stands (see <see cref="_waveEnemyPlaces"/>),
    /// which wave each of its machines is of (see <see cref="OnWaveEnd"/>), and what it is made of, for the log.
    /// </summary>
    private void NoteEnemiesOfWave(BattleWave wave) {
        foreach (Transform child in wave.transform) {
            _waveEnemyPlaces[child.gameObject] = child.position;
            if (!child.TryGetComponent<HealthManager>(out _)) {
                _waveOfMachine[child.gameObject] = wave;
            }

            SayWhatAnEnemyIsMadeOf(child, "as its wave calls it out");
        }
    }

    /// <summary>
    /// Applies the state of the scene host for a player who follows it. For the scene host, sends the number of enemies
    /// whenever it changes, so that the next scene host can continue the battle.
    /// </summary>
    private void OnUpdate(Action<BattleScene> orig, BattleScene self) {
        orig(self);

        UnlockHatchForPlayerOutside(self);

        if (!_arenas.TryGetValue(self, out var state)) {
            return;
        }

        StartOwnArena(self, state);

        UpdateLiveEnd(self, state);
        WatchForABattleThatStopped(self, state);
        OpenGatesThatFinishedClosing(state);

        if (!IsOtherPlayerInScene()) {
            return;
        }

        if (FollowsHostIn(self)) {
            if (state.HostUpdatePending || state.StartAsked) {
                ApplyHostUpdate(self, state);
            }
        } else if (state.Started && !state.Ended && GetCurrentEnemies(self) != state.SentEnemies &&
                   SendsHowItGoes(self)) {
            SendRunning(self, state);
        }
    }

    /// <summary>
    /// Applies the last state of the scene host to an arena, for a player who follows the scene host.
    /// </summary>
    private void ApplyHostUpdate(BattleScene battleScene, ArenaState state) {
        var update = state.HostUpdate;
        if (update == null) {
            return;
        }

        // Wait until the arena is active and turned off the enemies of its waves after loading
        if (!battleScene.gameObject.activeInHierarchy || GetInt(LoopsUntilDeactivateField, battleScene) > 0) {
            return;
        }

        state.HostUpdatePending = false;

        switch (update.Status) {
            case BattleSceneStatus.Running:
                // A battle that the local player already won in their own save has nothing to follow
                if (IsCompleted(battleScene)) {
                    break;
                }

                if (!state.Started) {
                    StartForOtherPlayer(battleScene);
                }

                if (update.Wave > state.Wave) {
                    StartWaveForOtherPlayer(battleScene, state, update.Wave);
                }

                CurrentEnemiesField!.SetValue(battleScene, (int) update.Enemies);
                break;
            case BattleSceneStatus.Won:
                if (!state.Ended && !IsCompleted(battleScene)) {
                    EndForOtherPlayer(battleScene);
                } else if (!state.Ended) {
                    // An arena that the local player won before in their own save stays as it is here, while the fight
                    // that the scene host's game had them in is over all the same
                    state.Ended = true;
                    ReportArenaWon(battleScene, state);
                }

                break;
            case BattleSceneStatus.AlreadyWon:
                // The answer to the local player walking in, who has the end of a memory's arena played now
                var walkedIn = state.LockedIn;
                if (state.LockedIn) {
                    Release(battleScene, state);
                }

                if (walkedIn) {
                    TryPlayMemoryEnd(battleScene, state, true);
                }

                if (!IsCompleted(battleScene) && SharesWin(battleScene)) {
                    if (FindLiveEnd(battleScene) != null) {
                        BeginLiveEnd(battleScene, state, "the scene host won it");
                    } else {
                        ShowWonBefore(battleScene, state);
                    }
                }

                break;
            case BattleSceneStatus.Unavailable:
                if (state.LockedIn) {
                    Release(battleScene, state);
                }

                break;
        }
    }

    /// <summary>
    /// Whether the win of an arena is one for both players, which it is in a two-player save, whose world is one,
    /// except in the arenas that count as bosses and in memories.
    /// </summary>
    private bool SharesWin(BattleScene battleScene) {
        var sceneName = battleScene.gameObject.scene.name;
        return _isSharedSave() && !BossArenaScenes.Contains(sceneName) &&
               !sceneName.StartsWith(MemoryScenePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Shows an arena that the scene host won before as won for the local player as well, the way the game shows an
    /// arena that was won when its room loads: its triggers and waves off, its gates open at once, and the objects that
    /// depend on its win switched over half a second later. An arena that one player won counts as won for both, and
    /// the save of the local player gets the win from the save of the partner too, which usually happened before the
    /// room loaded. This is for when it didn't, like when the partner won it a moment ago.
    /// </summary>
    private static void ShowWonBefore(BattleScene battleScene, ArenaState state) {
        Logger.Info($"Arena '{state.Path}' was won before by the scene host, showing it as won here too");
        CompletedField!.SetValue(battleScene, true);
        CallArenaMethod(BattleCompletedMethod!, battleScene);
        OpenGatesThatKnowOnlyTheEnd(battleScene, state);
        if (CallArenaMethod(CheckCompletionMethod!, battleScene) is IEnumerator routine) {
            battleScene.StartCoroutine(routine);
        }
    }

    /// <summary>
    /// Tells the gates of an arena shown as won that its battle ended, where they know no other event that opens them.
    /// Such a gate looks the win up in the save by itself as its room loads, or belongs to a battle whose win the game
    /// never saves, so that alone it is fought at every visit: the cannon that shoots a player on from one flying ship
    /// to the next comes up as that battle ends. One who came back in after the partner had won it found no creature to
    /// fight and the cannon still down, with nothing left to bring it up (both players' logs of 12-25).
    /// </summary>
    private static void OpenGatesThatKnowOnlyTheEnd(BattleScene battleScene, ArenaState state) {
        if (GateFsmsField?.GetValue(battleScene) is not List<PlayMakerFSM> gates) {
            return;
        }

        foreach (var gate in gates) {
            if (gate != null && TakesEvent(gate, OpenGatesEvent) && !TakesEvent(gate, QuickOpenGatesEvent)) {
                Logger.Info(
                    $"Gate '{gate.gameObject.name}' of arena '{state.Path}' knows only the end of the battle, and is " +
                    $"told of it now, in '{gate.ActiveStateName}'"
                );
                gate.SendEvent(OpenGatesEvent);
            }
        }
    }

    /// <summary>
    /// Starts the battle of an arena for another player, leaving the gates of the local player open, unless the local
    /// player stands in a boss arena (see <see cref="LockInIfInBossArena"/>).
    /// </summary>
    /// <param name="battleScene">The arena.</param>
    /// <param name="start">The action that starts the battle, or null to call <c>StartBattle</c>.</param>
    private void StartForOtherPlayer(BattleScene battleScene, Action? start = null) {
        // Starting the battle turns off the trigger, which the local player still needs to be locked in when they walk in
        var boxCollider = BoxColliderField!.GetValue(battleScene) as Collider2D;
        var polygonCollider = PolygonColliderField!.GetValue(battleScene) as Collider2D;
        var boxEnabled = boxCollider != null && boxCollider.enabled;
        var polygonEnabled = polygonCollider != null && polygonCollider.enabled;

        start ??= () => CallArenaMethod(StartBattleMethod!, battleScene);
        ApplyRemote(battleScene, start);

        if (boxCollider != null) {
            boxCollider.enabled = boxEnabled;
        }

        if (polygonCollider != null) {
            polygonCollider.enabled = polygonEnabled;
        }

        TakeOverStarter(battleScene);

        // The tense music before the battle ends for this player as well, who may come to where it plays only now (see
        // BossRoomCoop.EndsTensionAhead): in some arenas what the player who started it set off ended it for them
        EventRegister.SendEvent(BossRoomCoop.TensionEndEvent, null);
        LockInIfInBossArena(battleScene, GetState(battleScene));
    }

    /// <summary>
    /// Makes the room as dark as the start of the battle made it for the player who started it, for one who comes in
    /// once it is on, and what started it serves no second time, where one use of it is for everybody, with what it
    /// broke broken.
    ///
    /// Some arenas start from the interact button: the FSM of what the player pressed it on calls the arena's
    /// StartBattle itself, and in one of them the same state lights up the dark room. That FSM plays for whoever is in
    /// the room then (see CoopMechanism.FreeStarts), and the dark is drawn around each player's own character, so the
    /// room stayed dark for one who came later. Of that state only the darkness and what it breaks are taken over: it
    /// also closes the way in, which stays open for a player who hasn't come in. Reached for once more after the
    /// fight, where its item lies, it would close that way for good, as it opens it again at the end of a fight.
    /// </summary>
    private static void TakeOverStarter(BattleScene battleScene) {
        var fsms = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (var fsm in fsms) {
            // A starter that isn't waiting for the button any more ran here, and changed the darkness itself
            var transitions = fsm.Fsm.ActiveState?.Transitions;
            if (transitions == null || !transitions.Any(transition => transition.EventName == InteractEvent)) {
                continue;
            }

            foreach (var state in fsm.FsmStates) {
                if (!state.Actions.Any(action => IsStartBattleMessage(fsm, action, battleScene))) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action is HutongGames.PlayMaker.Actions.SetDarknessLevel { Enabled: true } darkness &&
                        !darkness.SetLevel.IsNone) {
                        DarknessRegion.SetDarknessLevel(darkness.SetLevel.Value);
                        Logger.Info(
                            $"Arena '{battleScene.name}' started for another player, so the room is as dark here as " +
                            $"'{fsm.gameObject.name}' made it for them ({darkness.SetLevel.Value})"
                        );
                    }
                }

                if (Save.CoopMechanism.FreeStartOf(fsm.Fsm) != null &&
                    fsm.TryGetComponent<InteractableBase>(out var starter)) {
                    Logger.Info(
                        $"'{fsm.gameObject.name}' started '{battleScene.name}' already, so it is out of reach here"
                    );
                    starter.Deactivate(false);
                    if (FindLiveEnd(battleScene) is { } liveEnd) {
                        BreakAsStartDid(battleScene, liveEnd);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Whether an FSM action is the message that starts the battle of the given arena.
    /// </summary>
    private static bool IsStartBattleMessage(
        PlayMakerFSM fsm,
        HutongGames.PlayMaker.FsmStateAction action,
        BattleScene battleScene
    ) {
        return action is HutongGames.PlayMaker.Actions.SendMessage { Enabled: true } message &&
               message.functionCall?.FunctionName == StartBattleMessage &&
               fsm.Fsm.GetOwnerDefaultTarget(message.gameObject) == battleScene.gameObject;
    }

    /// <summary>
    /// Starts the wave that the scene host started. Earlier waves that this game skipped get their enemies turned on, in
    /// case some of them are still alive when this game has to run the battle.
    /// </summary>
    private void StartWaveForOtherPlayer(BattleScene battleScene, ArenaState state, int waveNumber) {
        if (WavesField!.GetValue(battleScene) is IList waves) {
            for (var i = state.Wave + 1; i < waveNumber && i < waves.Count; i++) {
                if (waves[i] is BattleWave wave && wave != null) {
                    CallArenaMethod(WaveSetActiveMethod!, wave, true);
                }
            }
        }

        ApplyRemote(battleScene, () => {
            if (CallArenaMethod(StartWaveMethod!, battleScene, waveNumber) is IEnumerator routine) {
                battleScene.StartCoroutine(routine);
            }
        });
    }

    /// <summary>
    /// Wins the battle of an arena as the scene host's game has won it.
    /// </summary>
    private void EndForOtherPlayer(BattleScene battleScene) {
        ApplyRemote(battleScene, () => {
            if (CallArenaMethod(EndBattleMethod!, battleScene, false) is IEnumerator routine) {
                battleScene.StartCoroutine(routine);
            }
        });
    }

    /// <summary>
    /// Watches a battle that is running, and writes down what every enemy of the waves that started is doing once it
    /// has gone a long while without a single enemy dying. A battle that can no longer be won ends up standing still
    /// behind closed gates, and afterwards nothing can tell which enemy it was waiting for or what it was waiting to
    /// hear. This only reads and says; it never touches the battle.
    /// </summary>
    private void WatchForABattleThatStopped(BattleScene battleScene, ArenaState state) {
        if (!_netClient.IsConnected || !state.Started || state.Ended || IsCompleted(battleScene)) {
            state.QuietSince = null;
            return;
        }

        NoteTouchableEnemies(battleScene, state);

        var enemies = GetCurrentEnemies(battleScene);
        if (state.QuietSince == null || enemies != state.WatchedEnemies) {
            state.WatchedEnemies = enemies;
            state.QuietSince = Time.unscaledTime;
            return;
        }

        var quietFrom = state.QuietSince.Value;
        if (Time.unscaledTime - quietFrom < QuietBattleReportDelay) {
            return;
        }

        state.QuietSince = Time.unscaledTime;
        SayWhatTheWavesAreDoing(battleScene, state, enemies, quietFrom);
    }

    /// <summary>
    /// Notes, every <see cref="TouchLookEvery"/> seconds, which enemies of the waves that started can be touched now,
    /// for telling an enemy that nothing can ever reach from one that only is out of reach for a while: one that digs
    /// into the ground cannot be touched while it is down there, and looked at only once the battle had been quiet for
    /// half a minute, one caught under the ground was taken for one that never comes up. It was put back where its wave
    /// called it out and shown there in the middle of its digging (the user, 10-31 log, 17:36:56 and 17:37:26).
    /// </summary>
    private void NoteTouchableEnemies(BattleScene battleScene, ArenaState state) {
        var now = Time.unscaledTime;
        if (now < state.NextTouchLookAt || IsFollower() || WavesField!.GetValue(battleScene) is not IList waves) {
            return;
        }

        state.NextTouchLookAt = now + TouchLookEvery;
        for (var waveNumber = 0; waveNumber <= state.Wave && waveNumber < waves.Count; waveNumber++) {
            if (waves[waveNumber] is not BattleWave wave || wave == null) {
                continue;
            }

            // By index rather than by the transform's enumerator, which is made anew each time
            var waveTransform = wave.transform;
            for (var i = 0; i < waveTransform.childCount; i++) {
                var child = waveTransform.GetChild(i);
                if (child.TryGetComponent<Collider2D>(out var touched) && touched.enabled &&
                    child.gameObject.activeInHierarchy) {
                    _touchableAt[child.gameObject] = now;
                }
            }
        }
    }

    /// <summary>
    /// Writes down what every enemy of the waves that started is doing, one line each.
    /// </summary>
    /// <param name="battleScene">The battle.</param>
    /// <param name="state">Its co-op state.</param>
    /// <param name="enemies">How many enemies it has left.</param>
    /// <param name="quietFrom">Since when no enemy of it died, in unscaled time.</param>
    private void SayWhatTheWavesAreDoing(BattleScene battleScene, ArenaState state, int enemies, float quietFrom) {
        Logger.Warn(
            $"Arena '{state.Path}' has been on wave {state.Wave} with {enemies} enemy(s) left for " +
            $"{QuietBattleReportDelay:0} seconds without one dying, as " +
            $"{(IsFollower() ? "a player following the other game" : "the player whose game runs the enemies")}"
        );

        if (WavesField!.GetValue(battleScene) is not IList waves) {
            return;
        }

        for (var waveNumber = 0; waveNumber <= state.Wave && waveNumber < waves.Count; waveNumber++) {
            if (waves[waveNumber] is not BattleWave wave || wave == null) {
                continue;
            }

            foreach (Transform child in wave.transform) {
                var health = child.GetComponent<HealthManager>();
                var states = string.Join(
                    ", ",
                    child.GetComponents<PlayMakerFSM>().Select(fsm => $"{fsm.FsmName} is in {fsm.ActiveStateName}")
                );

                Logger.Warn(
                    $"  wave {waveNumber}: '{child.name}' is " +
                    $"{(child.gameObject.activeInHierarchy ? "on" : "off")} with " +
                    $"{(health == null ? "no health of its own" : health.hp + " health")}" +
                    $"{(states.Length == 0 ? "" : " and " + states)}"
                );

                // Where it is and what it is made of, because an enemy that cannot be seen, cannot be hit and cannot
                // land is one whose body was left switched off, and none of that can be told apart afterwards
                var body = child.GetComponent<Rigidbody2D>();
                var seen = child.GetComponent<Renderer>();
                var touched = child.GetComponent<Collider2D>();

                Logger.Warn(
                    $"      at {child.position}, drawn: " +
                    $"{(seen == null ? "no renderer" : seen.enabled ? "yes" : "NO")}, touchable: " +
                    $"{(touched == null ? "no collider" : touched.enabled ? "yes" : "NO")}, " +
                    $"{(body == null ? "no body" : body.bodyType + $", going {body.linearVelocity}")}"
                );

                PutBackAnEnemyNobodyCanReach(child, health, seen, touched, body, quietFrom);
            }
        }
    }

    /// <summary>
    /// What the local player is told when the gates of an arena open because they gave up on the battle.
    /// </summary>
    private static string GaveUpMessage => Lang.Pick(
        "The gates are open. The battle carries on for whoever stays in.",
        "门开了。留在里面的人还在打。"
    );

    /// <summary>
    /// Opens the gates of the arenas the local player is locked into, without ending the battle for anyone else.
    /// It is the way out of a battle that cannot be won any more.
    /// </summary>
    /// <returns>Whether any gates were opened.</returns>
    public bool GiveUpBattle() {
        var gaveUp = false;

        foreach (var pair in _arenas) {
            var battleScene = pair.Key;
            var state = pair.Value;
            if (!state.LockedIn || battleScene == null || IsCompleted(battleScene)) {
                continue;
            }

            gaveUp = true;
            Logger.Info($"Opening the gates of arena '{state.Path}', since the local player gave up on it");
            Release(battleScene, state);
        }

        if (gaveUp) {
            UiManager.InternalChatBox.AddMessage(GaveUpMessage);
        }

        return gaveUp;
    }

    /// <summary>
    /// Writes down what an enemy is made of at a moment worth remembering: where it stands, whether it is drawn,
    /// whether it can be touched, and what each of its FSMs is doing. An enemy that turns out to be unreachable later
    /// was turned that way at some point, and only two lines apart can say whether it was already so when its wave
    /// called it, or became so afterwards.
    /// </summary>
    private static void SayWhatAnEnemyIsMadeOf(Transform child, string moment) {
        var seen = child.GetComponent<Renderer>();
        var touched = child.GetComponent<Collider2D>();
        var states = string.Join(
            ", ",
            child.GetComponents<PlayMakerFSM>().Select(fsm => $"{fsm.FsmName} in {fsm.ActiveStateName}")
        );

        Logger.Info(
            $"Enemy '{child.name}' {moment}: at {child.position}, " +
            $"{(child.gameObject.activeInHierarchy ? "on" : "off")}, drawn: " +
            $"{(seen == null ? "no renderer" : seen.enabled ? "yes" : "NO")}, touchable: " +
            $"{(touched == null ? "no collider" : touched.enabled ? "yes" : "NO")}" +
            $"{(states.Length == 0 ? "" : ", " + states)}"
        );
    }

    /// <summary>
    /// Puts back together an enemy of a running wave that is alive but cannot be touched, so that the battle can be
    /// won at all.
    /// An enemy whose collider was switched off cannot be hit, and the states an enemy attacks from leave only on
    /// touching the ground, so it can never come down either. It stays alive, it stays counted, and every player is
    /// then shut in a room with a battle that no amount of fighting can finish. This is not a guess about what an
    /// enemy is waiting for: an enemy of a wave that started, still has its health, has gone half a minute without a
    /// single enemy in the battle dying, and has had no collider all that time, is one that nothing in the game will
    /// ever reach. All that time, not only as it is looked at: one that digs into the ground has none while it is down
    /// there, and comes up again (see <see cref="NoteTouchableEnemies"/>).
    /// It is given back the body its wave gave it - seen, touchable, standing still - in the place it stood when its
    /// wave called it out, and only once. Nothing else about it is touched, and only the game that runs the enemies
    /// does this.
    /// </summary>
    /// <param name="child">The enemy.</param>
    /// <param name="health">Its health.</param>
    /// <param name="seen">Its renderer.</param>
    /// <param name="touched">Its collider.</param>
    /// <param name="body">Its body.</param>
    /// <param name="quietFrom">Since when no enemy of its battle died, in unscaled time.</param>
    private void PutBackAnEnemyNobodyCanReach(
        Transform child,
        HealthManager? health,
        Renderer? seen,
        Collider2D? touched,
        Rigidbody2D? body,
        float quietFrom
    ) {
        if (IsFollower() || health == null || health.hp <= 0 || !child.gameObject.activeInHierarchy) {
            return;
        }

        if (touched == null || touched.enabled || _putBackEnemies.Contains(child.gameObject)) {
            return;
        }

        if (_touchableAt.TryGetValue(child.gameObject, out var touchableAt) && touchableAt >= quietFrom) {
            Logger.Warn(
                $"      '{child.name}' cannot be touched now, but could {Time.unscaledTime - touchableAt:0.0} s ago, " +
                "so it is left as it is"
            );
            return;
        }

        _putBackEnemies.Add(child.gameObject);

        Logger.Warn(
            $"      putting '{child.name}' back together: it is alive and counts, but nothing can touch it, so this " +
            "battle could never be won"
        );

        touched.enabled = true;

        if (seen != null) {
            seen.enabled = true;
        }

        if (body != null) {
            body.linearVelocity = Vector2.zero;
        }

        if (_waveEnemyPlaces.TryGetValue(child.gameObject, out var place)) {
            child.position = place;
        }
    }

    /// <summary>
    /// Whether the gates of an arena that isn't won yet are closed for the local player.
    /// </summary>
    public bool IsLocalHeroLockedIn() {
        foreach (var pair in _arenas) {
            if (pair.Value.LockedIn && pair.Key != null && !IsCompleted(pair.Key)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Closes the gates of an arena for the local player, if they are not closed yet.
    /// </summary>
    private static void LockIn(BattleScene battleScene, ArenaState state) {
        if (!state.LockedIn) {
            CallArenaMethod(LockInBattleMethod!, battleScene);
        }
    }

    /// <summary>
    /// Whether a gate that something shuts stays open, as the arena that it belongs to was won, with the camera let go
    /// of there. Alone, a player who shuts one by walking in is inside until the battle ends, which is all that opens
    /// it. Of two, one can stay outside until the other has won: the machine of the mess hall of a ship, the closer of
    /// the doors of a library and the start of the battle itself shut them in then for good (two test games, 12-24).
    /// </summary>
    /// <param name="gate">The state machine that is told to shut.</param>
    public bool StaysOpen(Fsm gate) {
        if (gate.GameObject is not { } shut || shut.GetComponentInParent<BattleScene>(true) is not { } arena ||
            !IsCompleted(arena)) {
            return false;
        }

        Logger.Info($"Gate '{shut.name}' of arena '{GetState(arena).Path}' stays open, as the arena was won already");
        if (CamLocksField!.GetValue(arena) is GameObject camLocks && camLocks != null) {
            camLocks.SetActive(false);
        }

        return true;
    }

    /// <summary>
    /// Opens the gates of an arena for the local player again.
    /// </summary>
    private static void Release(BattleScene battleScene, ArenaState state) {
        state.LockedIn = false;
        CallArenaMethod(SendEventToChildrenMethod!, battleScene, OpenGatesEvent);
        NoteGatesStillClosing(battleScene, state);

        if (CamLocksField!.GetValue(battleScene) is GameObject camLocks && camLocks != null) {
            camLocks.SetActive(false);
        }
    }

    /// <summary>
    /// Notes the gates of an arena that were still on their way shut when the local player was let out. A gate takes
    /// the event that opens it only once it is shut, so it dropped the one sent on the way and would have stayed shut
    /// with the local player behind it, which a quick answer of the scene host to them walking in did.
    /// </summary>
    private static void NoteGatesStillClosing(BattleScene battleScene, ArenaState state) {
        state.GatesStillClosing.Clear();
        if (GateFsmsField?.GetValue(battleScene) is not List<PlayMakerFSM> gates) {
            return;
        }

        foreach (var gate in gates) {
            if (gate != null && gate.isActiveAndEnabled && IsOnItsWay(gate)) {
                Logger.Info(
                    $"Gate '{gate.gameObject.name}' of arena '{state.Path}' is still on its way ('{gate.ActiveStateName}') " +
                    "as the local player is let out, so it is opened if it ends up shut"
                );
                state.GatesStillClosing.Add(gate);
            }
        }

        // Game time, which the gates close in, and which stands still while the game is paused
        state.GatesClosingUntil = Time.time + GateCloseWait;
    }

    /// <summary>
    /// Whether a gate is on its way between open and shut: in a state that goes on by itself and takes neither the
    /// event that opens it nor the one that closes it. A gate that stays shut for good waits in a state that goes
    /// nowhere.
    /// </summary>
    private static bool IsOnItsWay(PlayMakerFSM gate) {
        return gate.Fsm?.ActiveState is { Transitions.Length: > 0 } && !TakesEvent(gate, OpenGatesEvent) &&
               !TakesEvent(gate, CloseGatesEvent);
    }

    /// <summary>
    /// Opens the gates that were still on their way shut when the local player was let out of an arena, as each is
    /// shut, unless the local player was locked in again since. A gate that turned out to be on its way open, or to
    /// stay shut for good, is left.
    /// </summary>
    private static void OpenGatesThatFinishedClosing(ArenaState state) {
        var gates = state.GatesStillClosing;
        if (gates.Count == 0) {
            return;
        }

        if (state.LockedIn) {
            gates.Clear();
            return;
        }

        var late = Time.time > state.GatesClosingUntil;
        for (var i = gates.Count - 1; i >= 0; i--) {
            var gate = gates[i];
            if (gate == null || !gate.isActiveAndEnabled) {
                gates.RemoveAt(i);
                continue;
            }

            var shut = TakesEvent(gate, OpenGatesEvent);
            if (!shut && !IsOnItsWay(gate)) {
                gates.RemoveAt(i);
                continue;
            }

            if (late) {
                gates.RemoveAt(i);
                Logger.Warn(
                    $"Gate '{gate.gameObject.name}' of arena '{state.Path}' was still on its way when the local player " +
                    $"was let out and is {(shut ? "shut" : $"in '{gate.ActiveStateName}'")} {GateCloseWait} s later, " +
                    "left as it is"
                );
            } else if (shut) {
                gates.RemoveAt(i);
                Logger.Info(
                    $"Gate '{gate.gameObject.name}' of arena '{state.Path}' is shut now ('{gate.ActiveStateName}'), " +
                    "opening it for the local player, who was let out while it was closing"
                );
                gate.SendEvent(OpenGatesEvent);
            }
        }
    }

    /// <summary>
    /// Runs an action that changes an arena for another player, so that the hooks don't treat it as the local player's.
    /// </summary>
    private void ApplyRemote(BattleScene battleScene, Action action) {
        var previousTarget = _remoteTarget;
        _remoteTarget = battleScene;
        try {
            action();
        } finally {
            _remoteTarget = previousTarget;
        }
    }

    /// <summary>
    /// Whether this game is changing the given arena for another player.
    /// </summary>
    private bool IsRemoteTarget(BattleScene battleScene) {
        return _remoteTarget != null && _remoteTarget == battleScene;
    }

    /// <summary>
    /// Calls a method of the game on an object, logging an error instead of throwing if it fails.
    /// </summary>
    private static object? CallArenaMethod(MethodInfo method, Object target, params object[] parameters) {
        try {
            return method.Invoke(target, parameters);
        } catch (Exception e) {
            Logger.Error($"Could not call {method.Name} on '{target.name}':\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Sends that the battle of an arena runs, with its last wave and number of enemies.
    /// </summary>
    private void SendRunning(BattleScene battleScene, ArenaState state) {
        state.SentEnemies = GetCurrentEnemies(battleScene);
        Send(state.Path, BattleSceneStatus.Running, state.Wave, state.SentEnemies);
    }

    /// <summary>
    /// Sends the state of an arena to the other players in the scene.
    /// </summary>
    private void Send(string path, BattleSceneStatus status, int wave = -1, int enemies = 0) {
        if (!_netClient.IsConnected || !IsOtherPlayerInScene() || IsLeavingOnDebugTrip?.Invoke() == true) {
            return;
        }

        _netClient.UpdateManager.QueueInOrder(
            ServerUpdatePacketId.BattleSceneUpdate,
            new BattleSceneUpdate {
                SceneName = SceneManager.GetActiveScene().name,
                Path = path,
                Status = status,
                Wave = (short) Mathf.Clamp(wave, short.MinValue, short.MaxValue),
                Enemies = (short) Mathf.Clamp(enemies, short.MinValue, short.MaxValue)
            }
        );
    }

    /// <summary>
    /// Whether the local player follows the battles of the scene host, because another player in the scene controls
    /// the enemies.
    /// </summary>
    private bool IsFollower() {
        return _netClient.IsConnected && _entityManager.IsSceneRoleDetermined &&
               !_entityManager.IsSceneHost && IsOtherPlayerInScene();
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
    /// Gets the co-op state of an arena, creating it if needed.
    /// </summary>
    private ArenaState GetState(BattleScene battleScene) {
        if (!_arenas.TryGetValue(battleScene, out var state)) {
            state = new ArenaState(ScenePath.Get(battleScene.transform));
            _arenas[battleScene] = state;
        }

        return state;
    }

    /// <summary>
    /// Finds the arena with the given path in the loaded scenes, or null if there is none.
    /// </summary>
    private BattleScene? FindBattleScene(string path) {
        foreach (var pair in _arenas) {
            if (pair.Key != null && pair.Value.Path == path) {
                return pair.Key;
            }
        }

        var battleScenes = Object.FindObjectsByType<BattleScene>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var battleScene in battleScenes) {
            if (GetState(battleScene).Path == path) {
                return battleScene;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a collider that entered a trigger belongs to the local player, in the same way that arenas check it.
    /// </summary>
    private static bool IsLocalHero(Collider2D collision) {
        if (!collision.CompareTag("Player")) {
            return false;
        }

        var heroController = collision.GetComponent<HeroController>();
        return heroController != null && heroController.isHeroInPosition;
    }

    /// <summary>
    /// Whether the local player is in an arena whose battle starts on this game. That is the case when they walked into
    /// its trigger or stand in it. When no other player is in the room, or the arena has no trigger to check, the gates
    /// close like they do alone.
    /// </summary>
    private bool IsLocalHeroInArena(BattleScene battleScene) {
        if (_heroTriggerTarget == battleScene || !IsOtherPlayerInScene()) {
            return true;
        }

        var heroController = HeroController.instance;
        if (heroController == null) {
            return true;
        }

        var heroPosition = (Vector2) heroController.transform.position;
        var hasTrigger = false;
        foreach (var field in new[] { BoxColliderField, PolygonColliderField }) {
            if (field?.GetValue(battleScene) is not Collider2D trigger || trigger == null || !trigger.enabled) {
                continue;
            }

            hasTrigger = true;
            if (trigger.OverlapPoint(heroPosition)) {
                return true;
            }
        }

        return !hasTrigger;
    }

    /// <summary>
    /// Whether the battle of an arena was won.
    /// </summary>
    internal static bool IsCompleted(BattleScene battleScene) {
        return CompletedField?.GetValue(battleScene) is true;
    }

    /// <summary>
    /// Gets the number of enemies that an arena counts as remaining.
    /// </summary>
    private static int GetCurrentEnemies(BattleScene battleScene) {
        return GetInt(CurrentEnemiesField, battleScene);
    }

    /// <summary>
    /// Gets the value of an integer field of an arena, or 0 if the field is missing.
    /// </summary>
    private static int GetInt(FieldInfo? field, BattleScene battleScene) {
        return field?.GetValue(battleScene) is int value ? value : 0;
    }

    /// <summary>
    /// A coroutine that does nothing, for waves and battle ends that a player who follows the scene host skips.
    /// </summary>
    private static IEnumerator NoRoutine() {
        yield break;
    }

    /// <summary>
    /// Forgets the arenas of the previous scene.
    /// </summary>
    private void OnActiveSceneChanged(Scene oldScene, Scene newScene) {
        _arenas.Clear();
        _lockingHatches.Clear();
        OnRescueSceneChanged(newScene.name);
        _waveEnemyPlaces.Clear();
        _waveOfMachine.Clear();
        _putBackEnemies.Clear();
        _touchableAt.Clear();
        _remoteTarget = null;
    }

    /// <summary>
    /// The co-op state of an arena in the current scene.
    /// </summary>
    private class ArenaState {
        /// <summary>
        /// The path of the arena in the scene, which finds it in the games of other players.
        /// </summary>
        public readonly string Path;

        /// <summary>
        /// Whether this game started the battle, for the local player or for another player.
        /// </summary>
        public bool Started;

        /// <summary>
        /// Whether every enemy of its waves is a creature that every game runs by itself, as found (see
        /// <see cref="ArenaCoop.IsOwnArena"/>).
        /// </summary>
        public bool Own;

        /// <summary>
        /// Whether something of its waves is no creature that every game runs by itself while others are, as found
        /// while its battle ran, which the scene host's game leads for the stay in the room then (see
        /// <see cref="ArenaCoop.IsOwnArena"/>).
        /// </summary>
        public bool Mixed;

        /// <summary>
        /// What each thing that its waves hold besides their creatures holds itself, as found once: the creatures in it
        /// and whether a state machine of it makes creatures (see <see cref="ArenaCoop.IsBattleMachine"/>).
        /// </summary>
        public readonly Dictionary<Transform, (HealthManager[] Creatures, bool Makes)> Things = new();

        /// <summary>
        /// Whether this game follows the scene host's battle of such an arena, which ran already as the local player
        /// came into it (see <see cref="ArenaCoop.TakeOwnArenaWord"/>).
        /// </summary>
        public bool FollowsTheHost;

        /// <summary>
        /// Whether such an arena is to start here by itself, as another player's game started it (see
        /// <see cref="ArenaCoop.StartOwnArena"/>).
        /// </summary>
        public bool OwnStartPending;

        /// <summary>
        /// Whether the gates are closed for the local player.
        /// </summary>
        public bool LockedIn;

        /// <summary>
        /// The last wave that this game started, or -1 if it didn't start one yet.
        /// </summary>
        public int Wave = -1;

        /// <summary>
        /// The creatures that its waves counted as this game called them out, once each, as a wave may be called out
        /// twice (see <see cref="ArenaCoop.CountLiving"/>).
        /// </summary>
        public readonly HashSet<HealthManager> Counted = [];

        /// <summary>
        /// Whether this game won the battle.
        /// </summary>
        public bool Ended;

        /// <summary>
        /// The number of enemies that was last sent to other players, or -1 if none was sent.
        /// </summary>
        public int SentEnemies = -1;

        /// <summary>
        /// The last state that the scene host sent, or null.
        /// </summary>
        public BattleSceneUpdate? HostUpdate;

        /// <summary>
        /// Whether the last state of the scene host still has to be applied.
        /// </summary>
        public bool HostUpdatePending;

        /// <summary>
        /// Whether the local player asked the scene host to start the battle and waits for its answer.
        /// </summary>
        public bool StartAsked;

        /// <summary>
        /// The number of enemies the battle was last seen with, for telling a battle that stands still from one that
        /// is being fought.
        /// </summary>
        public int WatchedEnemies = int.MinValue;

        /// <summary>
        /// The time since which the number of enemies has not changed, or null if the battle is not running.
        /// </summary>
        public float? QuietSince;

        /// <summary>
        /// When the enemies of the waves that started are next looked at for whether they can be touched, in unscaled
        /// time (see <see cref="ArenaCoop.NoteTouchableEnemies"/>).
        /// </summary>
        public float NextTouchLookAt;

        /// <summary>
        /// The gates that the start of the battle closed while the local player was not locked in, which close once
        /// they walk in.
        /// </summary>
        public readonly List<Gate> HeldGates = [];

        /// <summary>
        /// Whether the end of the fight of an arena without a saved win is still to be played for the local player,
        /// who didn't fight it.
        /// </summary>
        public bool LiveEndOwed;

        /// <summary>
        /// Whether the end of the fight of an arena without a saved win was played for the local player.
        /// </summary>
        public bool LiveEndPlayed;

        /// <summary>
        /// Whether what starts the fight of such an arena was switched off for the end that is played.
        /// </summary>
        public bool LiveEndStarterOff;

        /// <summary>
        /// The gates that were still on their way shut when the local player was let out, to be opened once they are
        /// shut (see OpenGatesThatFinishedClosing).
        /// </summary>
        public readonly List<PlayMakerFSM> GatesStillClosing = [];

        /// <summary>
        /// Until when, in game time, the gates still closing are waited for.
        /// </summary>
        public float GatesClosingUntil;

        public ArenaState(string path) {
            Path = path;
        }
    }
}
