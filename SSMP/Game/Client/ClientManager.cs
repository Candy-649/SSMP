using System;
using System.Collections.Generic;
using System.Diagnostics;
using GlobalEnums;
using Steamworks;
using SSMP.Animation;
using SSMP.Animation.Effects;
using SSMP.Api.Client;
using SSMP.Api.Server;
using SSMP.Eventing;
using SSMP.Fsm;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Game.Command.Client;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Logging;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.HolePunch;
using SSMP.Networking.Transport.SteamRelay;
using SSMP.Networking.Transport.UDP;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Math_Vector2 = SSMP.Math.Vector2;
using Vector2 = SSMP.Math.Vector2;

namespace SSMP.Game.Client;

/// <summary>
/// Class that manages the client state (similar to ServerManager).
/// </summary>
internal class ClientManager : IClientManager {
    #region Internal client manager variables and properties

    /// <summary>
    /// The net client instance.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The packet manager instance for registering packet handler when we connect to a server.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// The UI manager instance.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// Opens the save selection of a player who joined, once everyone in the waiting room is ready. Null when this
    /// client is not waiting to choose a save.
    /// </summary>
    private Action? _openSaveAfterReady;

    /// <summary>
    /// The current server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    /// <summary>
    /// The loaded mod settings.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// The player manager instance.
    /// </summary>
    private readonly PlayerManager _playerManager;

    /// <summary>
    /// The animation manager instance.
    /// </summary>
    private readonly AnimationManager _animationManager;

    /// <summary>
    /// The map manager instance.
    /// </summary>
    private readonly MapManager _mapManager;

    /// <summary>
    /// The entity manager instance.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// Whether the local player hosts the server.
    /// </summary>
    private bool _isHostingServer;

    /// <summary>
    /// The pause manager instance.
    /// </summary>
    private readonly PauseManager _pauseManager;

    /// <summary>
    /// The game patcher instance.
    /// </summary>
    private readonly GamePatcher _gamePatcher;

    /// <summary>
    /// The bench co-op instance.
    /// </summary>
    private readonly BenchCoop _benchCoop;

    /// <summary>
    /// The enemy health co-op instance.
    /// </summary>
    private readonly EnemyHealthCoop _enemyHealthCoop;

    /// <summary>
    /// The outline around this player's own hero in a fight.
    /// </summary>
    private readonly FightOutline _fightOutline;

    /// <summary>
    /// The bind co-op instance.
    /// </summary>
    private readonly BindCoop _bindCoop;

    /// <summary>
    /// The arena co-op instance.
    /// </summary>
    private readonly ArenaCoop _arenaCoop;

    /// <summary>
    /// The boss room co-op instance.
    /// </summary>
    private readonly BossRoomCoop _bossRoomCoop;

    /// <summary>
    /// Co-op saves: marking saves for co-op and keeping them in step.
    /// </summary>
    private readonly CoopSave _coopSave;

    /// <summary>
    /// Replays the hits of the partner in a two-player save.
    /// </summary>
    private readonly CoopHits _coopHits;

    /// <summary>
    /// The comparison of the room that both players of a checked two-player save are in, between their games.
    /// </summary>
    private readonly CoopStateCheck _coopStateCheck;

    /// <summary>
    /// The comparison of what can hurt a player as it comes up in the room, between the games of the members in it.
    /// </summary>
    private readonly CoopAttackCheck _coopAttackCheck;

    /// <summary>
    /// The games that each player plays on their own: who plays a round, whom to hide, and watching another's round.
    /// </summary>
    private readonly MinigameCoop _minigameCoop;

    /// <summary>
    /// The FSM patcher instance.
    /// </summary>
    private readonly FsmPatcher _fsmPatcher;

    /// <summary>
    /// The client addon manager instance.
    /// </summary>
    private readonly ClientAddonManager _addonManager;

    /// <summary>
    /// The client command manager instance.
    /// </summary>
    private readonly ClientCommandManager _commandManager;

    /// <summary>
    /// Dictionary containing a mapping from user IDs to the client player data.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Whether we are automatically connected to an in-game hosted server.
    /// </summary>
    private bool _autoConnect;

    /// <summary>
    /// Stores the fallback address (IP:Port) of the last connection attempt for automatic retries.
    /// </summary>
    private string? _lastFallbackAddress;

    /// <summary>
    /// The Steam lobby this connection was made through, if any, which is left with it.
    /// </summary>
    private CSteamID _connectionLobby = CSteamID.Nil;

    /// <summary>
    /// The Steam ID of the host of a game joined over Steam, whose leaving the lobby of the connection ends it; 0 for
    /// any other connection, the player's own game among them.
    /// </summary>
    private ulong _hostSteamId;

    /// <summary>
    /// How long nothing may come from the host, after Steam says they left the lobby of the connection, before the game
    /// they hosted is taken as over, in seconds. Longer than the stalls of Steam's own lock, which has held back what
    /// arrived for over a second.
    /// </summary>
    private const float HostLeftQuietSeconds = 3f;

    /// <summary>
    /// How long the host's game is watched after Steam says they left, in seconds. A game that went on sending all that
    /// time is still there, and from then on only the wait for anything to arrive ends it.
    /// </summary>
    private const float HostLeftWatchSeconds = 10f;

    /// <summary>
    /// Whether the host's game is being watched after Steam said they left the lobby of the connection.
    /// </summary>
    private bool _watchingHostLeft;

    /// <summary>
    /// Whether the connection that ends now was lost, or the host's game went without a word, which keeps its game as
    /// the last room for the multiplayer menu to go back to (<see cref="KeepLastRoom"/>); any other end was the
    /// player's, or the host's who closed it.
    /// </summary>
    private bool _connectionLost;

    /// <summary>
    /// Whether this connection plays in the game that is kept as the last room, whose end by the player or the host
    /// takes it away. The end of another connection doesn't: hosting a game, or a join that never got to a save.
    /// </summary>
    private bool _inLastRoom;

    /// <summary>
    /// The username that was last used to connect with.
    /// </summary>
    private string? _username;

    /// <summary>
    /// Keeps track of the last updated location of the local player object.
    /// </summary>
    private Vector3 _lastPosition;

    /// <summary>
    /// Stopwatch to keep track of the last time that the position of the local player object was updated.
    /// Used to throttle position updates to 60 Hz maximum to avoid having to update the packet every frame.
    /// </summary>
    private readonly Stopwatch _lastPositionStopwatch;

    /// <summary>
    /// How often the position of the local player is sent while it stays the same, in milliseconds.
    /// </summary>
    internal const int StillPositionEvery = 250;

    /// <summary>
    /// The last scale of the local player object that was sent (see <see cref="OnHeroControllerUpdate"/>), or null.
    /// </summary>
    private bool? _lastScale;

    /// <summary>
    /// The last scene that the player was in, to check whether we should be sending that we left a certain scene.
    /// </summary>
    private string? _lastScene;

    /// <summary>
    /// How many times the local player came into a scene on this connection, which the server counts the same way, so
    /// that it can tell which room something the local game says of the room it is in was said of (see
    /// CoopSave.NobodyIsComing).
    /// </summary>
    internal static uint RoomsEntered { get; private set; }

    /// <summary>
    /// The crest that this client last told the server the local player wears, or last tried to and found no crest
    /// type for, so that it is not tried again every frame; null when it has told none since it connected (see
    /// <see cref="SendChangedCrest"/>).
    /// </summary>
    private string? _sentCrestId;

    /// <summary>
    /// What this game last told the server that its player wears through skin mods, empty for the game's own look,
    /// which the server assumes until told.
    /// </summary>
    private string _sentSkinLook = "";

    /// <summary>
    /// When to tell the server again what the player wears, after a setting of a skin mod changed, or below 0.
    /// </summary>
    private float _skinLookDueAt = -1f;

    /// <summary>
    /// The crest that this client last told the server the local player wears, or null if none since it connected.
    /// </summary>
    private SSMP.Internals.CrestType? _sentCrestType;

    /// <summary>
    /// How many updates of the player's settings this game sent the server since it connected, which numbers them.
    /// </summary>
    private ushort _settingVersion;

    /// <summary>
    /// The number of the last update of each other player's settings taken in, by their ID. An update numbered no
    /// higher came again after it was lost, and says less than the one taken in. Kept after a player leaves: the server
    /// numbers across all players, so a late update of one who left is older than any of a player who gets their ID.
    /// </summary>
    private readonly Dictionary<ushort, ushort> _settingVersions = new();

    /// <summary>
    /// The newest update of the settings of each player whose arrival had not come yet, by their ID, taken in when it
    /// comes: a lost packet that brought the arrival comes again late, after updates that were sent after it.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerSettingUpdate> _settingsBeforeArrival = new();

    /// <summary>
    /// The number of the last update of this player's own team taken in, or null if none since it connected.
    /// </summary>
    private ushort? _selfSettingVersion;

    /// <summary>
    /// Whether we have already determined whether we are scene host or not for the entity system.
    /// </summary>
    private bool _sceneHostDetermined;

    /// <summary>
    /// Whether this game told its player that the link to the server is being made anew, and not yet that it carries
    /// things again (see <see cref="OnLinkStalled"/>). Only used on the main thread.
    /// </summary>
    private bool _linkStallTold;

    /// <summary>
    /// The players of the server this game hosts whose link this game told its player is being made anew, from whom
    /// nothing has come since (see <see cref="OnPlayerLinkStalled"/>). Only used on the main thread.
    /// </summary>
    private readonly HashSet<ushort> _playerLinkStallsTold = [];

    /// <summary>
    /// The server that this game runs when it hosts, which says how the links of its players stand.
    /// </summary>
    private ServerManager? _ownServer;

    #endregion

    #region IClientManager properties

    /// <inheritdoc />
    public IPlayerManager PlayerManager => _playerManager;

    /// <inheritdoc />
    public IMapManager MapManager => _mapManager;

    /// <inheritdoc />
    public IServerSettings ServerSettings => _serverSettings;

    /// <inheritdoc />
    public IModSettings ModSettings => _modSettings;

    /// <inheritdoc />
    public string Username => !_netClient.IsConnected
        ? throw new Exception("Client is not connected, username is undefined")
        : _username!;

    /// <inheritdoc />
    public IReadOnlyCollection<IClientPlayer> Players => _playerData.Values;

    /// <inheritdoc />
    public event Action? ConnectEvent;

    /// <inheritdoc />
    public event Action? DisconnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerConnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerDisconnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerEnterSceneEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerLeaveSceneEvent;

    /// <inheritdoc />
    public Team Team => _playerManager.LocalPlayerTeam;

    #endregion

    public ClientManager(
        NetClient netClient,
        PacketManager packetManager,
        UiManager uiManager,
        ServerSettings serverSettings,
        ModSettings modSettings
    ) {
        _netClient = netClient;
        _packetManager = packetManager;
        _uiManager = uiManager;
        _serverSettings = serverSettings;
        _modSettings = modSettings;

        _playerData = new Dictionary<ushort, ClientPlayerData>();

        _playerManager = new PlayerManager(serverSettings, modSettings, netClient, _playerData);
        _modSettings.ChangedEvent += OnModSettingChanged;
        Skin.PlayerColorMod.ColourChanged += OnCloakColourChanged;
        _animationManager = new AnimationManager(netClient, _playerManager, serverSettings, _playerData);
        Animation.Effects.TeammateEffects.Start(modSettings);
        _mapManager = new MapManager(netClient, serverSettings, modSettings);

        _entityManager = new EntityManager(netClient);
        OwnCreatures.SceneRole = () => _entityManager.IsSceneRoleDetermined ? _entityManager.IsSceneHost : null;

        _pauseManager = new PauseManager(netClient);
        _gamePatcher = new GamePatcher(netClient);
        _benchCoop = new BenchCoop(
            netClient, _playerData, () => _isHostingServer, () => AuthUtil.GetSaveKey(_modSettings.AuthKey)
        );
        _enemyHealthCoop = new EnemyHealthCoop(
            _playerData, _serverSettings, health => _coopHits!.WorksOutLoss(health)
        );
        _fightOutline = new FightOutline(modSettings, _playerData);
        _bindCoop = new BindCoop();
        _arenaCoop = new ArenaCoop(
            netClient,
            _playerData,
            _entityManager,
            // Made here and called later, by which time the two-player save and the boss rooms below exist
            () => _coopSave!.CheckedMemberIds.Count > 0,
            arena => _bossRoomCoop!.HoldsBattle(arena),
            (arena, point) => _bossRoomCoop!.IsInArena(arena, point)
        ) {
            IsLeavingOnDebugTrip = () => _bossRoomCoop!.IsLeavingOnDebugTrip
        };
        _bossRoomCoop = new BossRoomCoop(
            netClient,
            _playerData,
            _entityManager,
            // Made here and called later, by which time the two-player save below exists. It cannot be made first,
            // because it asks this one for the room a player waits in.
            () => _coopSave!.IsPartnerMissing(),
            _arenaCoop
        ) {
            IsTalkStoryPaidInSave = story => _coopSave!.IsTalkStoryPaid(story),
            MarkTalkStoryPaidInSave = story => _coopSave!.MarkTalkStoryPaid(story)
        };
        _coopSave = new CoopSave(netClient, _playerData, modSettings, uiManager) {
            IsHeroLockedInArena = _arenaCoop.IsLocalHeroLockedIn,
            IsHeroInWaitingBossRoom = _bossRoomCoop.IsLocalHeroInWaitingRoom,
            IsReadingMissedWords = () => _bossRoomCoop.ShowsMissedWords,
            EndMissedWords = () => _bossRoomCoop.EndMissedWordsNow(),
            IsSceneHost = () => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost,
            IsSceneClient = () => _entityManager.IsSceneRoleDetermined && !_entityManager.IsSceneHost,
            IsHosting = () => _isHostingServer,
            IsLeavingOnDebugTrip = () => _bossRoomCoop.IsLeavingOnDebugTrip,
            StartsBossFight = _bossRoomCoop.StartsFight
        };
        _bossRoomCoop.BossFightStartedEvent += _coopSave.OnBossFightStarted;

        // How the battles stand, for those who walked in before it was settled that this game runs the room (see
        // EntityManager.SettledAsHostWithOthersIn)
        _entityManager.SettledAsHostWithOthersIn += _arenaCoop.OnPlayerEnterScene;
        _arenaCoop.BossFightStartedEvent += _coopSave.OnBossFightStarted;
        _arenaCoop.BossArenaWonEvent += _coopSave.OnBossArenaWon;
        _arenaCoop.ArenaWonEvent += _coopSave.OnArenaWon;
        _coopHits = new CoopHits(
            netClient, _playerData, _gamePatcher, _entityManager, () => _coopSave.CheckedMemberIds
        );
        _coopHits.CreatureHitEvent += _fightOutline.NoteCreatureHit;
        _minigameCoop = new MinigameCoop(netClient, _playerData, () => _coopSave.CheckedMemberIds, uiManager);
        _coopStateCheck = new CoopStateCheck(
            netClient, _playerData, _entityManager, _coopSave, () => _coopSave.CheckedMemberIds
        );
        _coopAttackCheck = new CoopAttackCheck(
            netClient, _playerData, _entityManager, () => _coopSave.CheckedMemberIds
        );
        _coopSave.OnFleaGameScore = _minigameCoop.OnMemberGame;
        _coopSave.OnMinigameWatch = _minigameCoop.OnMemberWatch;
        _coopSave.OnPartnerFlagSet = _arenaCoop.OnPartnerFlagSet;
        _coopSave.OnFleaGamesOutroReady = _minigameCoop.OnMemberOutroReady;
        _fsmPatcher = new FsmPatcher();

        _commandManager = new ClientCommandManager();
        var eventAggregator = new EventAggregator();

        var clientApi = new ClientApi(this, _commandManager, uiManager, netClient, eventAggregator);
        _addonManager = new ClientAddonManager(clientApi, _modSettings);

        _lastPositionStopwatch = new Stopwatch();
    }

    #region Internal client-manager methods

    /// <summary>
    /// Initialize the client manager by initializing other classes and setting, hooking, or otherwise handling things
    /// that only need to be done once. Each part on its own, so that one that throws leaves the others set up (see
    /// <see cref="PartSteps"/>): the effects of the moves threw once, and the button to connect was never linked.
    /// </summary>
    public void Initialize(ServerManager serverManager) {
        PartSteps.Run("set up the effects of the players' moves", () => _animationManager.Initialize(_serverSettings));
        _animationManager.IsArriving = () => _bossRoomCoop.IsLocalPlayerArriving;
        PartSteps.Run("set up the map", _mapManager.Initialize);

        PartSteps.Run("set up the two-player save", _coopSave.Initialize);

        PartSteps.Run("register the commands", RegisterCommands);

        PartSteps.Run("load the addons", _addonManager.LoadAddons);

        PartSteps.Run("authorize the key of this game on its own server", () => {
            // Check if there is a valid authentication key and if not, generate a new one
            if (!AuthUtil.IsValidAuthKey(_modSettings.AuthKey)) {
                _modSettings.AuthKey = AuthUtil.GenerateAuthKey();
            }

            // Then authorize the key on the locally hosted server
            serverManager.AuthorizeKey(_modSettings.AuthKey!);
        });

        // Register handlers for events from UI
        _uiManager.RequestClientConnectEvent +=
            (address, port, username, transportType, autoConnect, fallbackAddress) => {
                _autoConnect = autoConnect;
                Connect(address, port, username, transportType, fallbackAddress);
            };
        _uiManager.RequestClientDisconnectEvent += Disconnect;
        _uiManager.RequestServerStartHostEvent += (_, _, _, _, _) => { _isHostingServer = true; };
        _uiManager.RequestServerStopHostEvent += () => { _isHostingServer = false; };
        _uiManager.HostSaveLoadedEvent += SendCrest;
        _uiManager.ReadyToggledEvent += ready => _coopSave.SendWaitingRoomReady(ready);
        _uiManager.BothReadyEvent += OpenSaveAfterReady;

        UiManager.ChatInputEvent += OnChatInput;

        _netClient.ConnectEvent += _ => _uiManager.OnSuccessfulConnect();
        _netClient.ConnectFailedEvent += OnConnectFailed;

        // Register client connect and timeout handler
        _netClient.ConnectEvent += OnClientConnect;
        _netClient.TimeoutEvent += OnTimeout;
        _netClient.UpdateManager.ReceiveResumed += gap => ThreadUtil.RunActionOnMainThread(() => OnReceiveResumed(gap));
        _ownServer = serverManager;
        _netClient.UpdateManager.LinkStalled += () => ThreadUtil.RunActionOnMainThread(OnLinkStalled);
        serverManager.PlayerLinkStalled += (id, username) =>
            ThreadUtil.RunActionOnMainThread(() => OnPlayerLinkStalled(id, username));
        serverManager.PlayerLinkBack += id => ThreadUtil.RunActionOnMainThread(() => OnPlayerLinkBack(id));
        SteamManager.LobbyMemberLeftEvent += (lobby, member) =>
            ThreadUtil.RunActionOnMainThread(() => OnLobbyMemberLeft(lobby, member));

        EventHooks.GameManagerQuitGame += () => { _modSettings.Save(); };
    }

    /// <summary>
    /// Register the hooks of the client manager and the internal instances, each component on its own, so that one
    /// that throws leaves the others hooked (see <see cref="PartSteps"/>).
    /// </summary>
    private void RegisterHooks() {
        // Have internal components register their hooks
        PartSteps.Run("hook the players' figures", _playerManager.RegisterHooks);
        PartSteps.Run("hook the players' moves", _animationManager.RegisterHooks);
        PartSteps.Run("hook the map", _mapManager.RegisterHooks);
        PartSteps.Run("hook the pauses", _pauseManager.RegisterHooks);
        PartSteps.Run("hook the patches of the game", _gamePatcher.RegisterHooks);
        PartSteps.Run("hook the benches", _benchCoop.RegisterHooks);
        PartSteps.Run("hook the boats", TravelBoat.RegisterHooks);
        PartSteps.Run("hook the health of the enemies", _enemyHealthCoop.RegisterHooks);
        PartSteps.Run("hook the outline in fights", _fightOutline.RegisterHooks);
        PartSteps.Run("hook the binds", _bindCoop.RegisterHooks);
        PartSteps.Run("hook the arenas", _arenaCoop.RegisterHooks);
        PartSteps.Run("hook the boss rooms", _bossRoomCoop.RegisterHooks);
        PartSteps.Run("hook the hits", _coopHits.RegisterHooks);
        PartSteps.Run("hook the check of the states", _coopStateCheck.RegisterHooks);
        PartSteps.Run("hook the check of the attacks", _coopAttackCheck.RegisterHooks);
        PartSteps.Run("hook the minigames", _minigameCoop.RegisterHooks);
        PartSteps.Run("hook the state machines", _fsmPatcher.RegisterHooks);

        PartSteps.Run("hook the creatures", _entityManager.RegisterHooks);

        // Register handlers for various things
        SceneManager.activeSceneChanged += OnSceneChange;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdateSkinLook;
        _playerManager.LocalSkinLookChanged += OnLocalSkinLookChanged;
        CustomHooks.HeroControllerStartAction += OnHeroControllerStart;

        EventHooks.HeroControllerUpdate += OnHeroControllerUpdate;

        CustomHooks.AfterEnterSceneHeroTransformed += OnEnterScene;

        EventHooks.ToolItemManagerSetEquippedCrest += OnSetEquippedCrest;
    }

    /// <summary>
    /// Deregister the hooks of the client manager and the internal instances, each component on its own, so that one
    /// that throws does not leave the others hooked with nobody connected (see <see cref="PartSteps"/>).
    /// </summary>
    private void DeregisterHooks() {
        // Have internal components deregister their hooks
        PartSteps.Run("unhook the players' figures", _playerManager.DeregisterHooks);
        PartSteps.Run("unhook the players' moves", _animationManager.DeregisterHooks);
        PartSteps.Run("unhook the map", _mapManager.DeregisterHooks);
        PartSteps.Run("unhook the pauses", _pauseManager.DeregisterHooks);
        PartSteps.Run("unhook the patches of the game", _gamePatcher.DeregisterHooks);
        PartSteps.Run("unhook the benches", _benchCoop.DeregisterHooks);
        PartSteps.Run("unhook the boats", TravelBoat.DeregisterHooks);
        PartSteps.Run("unhook the health of the enemies", _enemyHealthCoop.DeregisterHooks);
        PartSteps.Run("unhook the outline in fights", _fightOutline.DeregisterHooks);
        PartSteps.Run("unhook the binds", _bindCoop.DeregisterHooks);
        PartSteps.Run("unhook the arenas", _arenaCoop.DeregisterHooks);
        PartSteps.Run("unhook the boss rooms", _bossRoomCoop.DeregisterHooks);
        PartSteps.Run("unhook the hits", _coopHits.DeregisterHooks);
        PartSteps.Run("unhook the check of the states", _coopStateCheck.DeregisterHooks);
        PartSteps.Run("unhook the check of the attacks", _coopAttackCheck.DeregisterHooks);
        PartSteps.Run("unhook the minigames", _minigameCoop.DeregisterHooks);
        PartSteps.Run("unhook the state machines", _fsmPatcher.DeregisterHooks);

        PartSteps.Run("unhook the creatures", _entityManager.DeregisterHooks);

        // Deregister handlers for various things
        SceneManager.activeSceneChanged -= OnSceneChange;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdateSkinLook;
        _playerManager.LocalSkinLookChanged -= OnLocalSkinLookChanged;
        _skinLookDueAt = -1f;
        CustomHooks.HeroControllerStartAction -= OnHeroControllerStart;

        EventHooks.HeroControllerUpdate -= OnHeroControllerUpdate;

        CustomHooks.AfterEnterSceneHeroTransformed -= OnEnterScene;

        EventHooks.ToolItemManagerSetEquippedCrest -= OnSetEquippedCrest;
    }

    /// <summary>
    /// Register the default client commands.
    /// </summary>
    private void RegisterCommands() {
        _commandManager.RegisterCommand(new AddonCommand(_addonManager, _netClient));
        _commandManager.RegisterCommand(new InviteCommand());
        _commandManager.RegisterCommand(new GiveUpCommand(_arenaCoop));
        _commandManager.RegisterCommand(new MemoryCommand());
        _commandManager.RegisterCommand(new CoopSaveCommand(_coopSave));
        _commandManager.RegisterCommand(new CopyCommand(_coopSave));
        _commandManager.RegisterCommand(new DeleteCommand(_coopSave));
        _commandManager.RegisterCommand(new CurseCommand());
        _commandManager.RegisterCommand(new QuitCommand(_uiManager));

        // TEMPORARY debug commands for going through the boss fights and the encounters, to be taken out again once
        // they are gone through
        foreach (var command in new[] { 0, 1, 2, 3 }) {
            _commandManager.RegisterCommand(new DebugFightCommand(_bossRoomCoop, command));
        }
    }

    /// <summary>
    /// Register the packet handlers.
    /// </summary>
    private void RegisterPacketHandlers() {
        _packetManager.RegisterClientUpdatePacketHandler<ServerClientDisconnect>(
            ClientUpdatePacketId.ServerClientDisconnect,
            OnDisconnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerConnect>(
            ClientUpdatePacketId.PlayerConnect,
            OnPlayerConnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerDisconnect>(
            ClientUpdatePacketId.PlayerDisconnect,
            OnPlayerDisconnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerEnterScene>(
            ClientUpdatePacketId.PlayerEnterScene,
            OnPlayerEnterSceneData
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerAlreadyInScene>(
            ClientUpdatePacketId.PlayerAlreadyInScene,
            OnPlayerAlreadyInScene
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerLeaveScene>(
            ClientUpdatePacketId.PlayerLeaveScene,
            OnPlayerLeaveScene
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerRoom>(
            ClientUpdatePacketId.PlayerRoom,
            OnPlayerRoom
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerUpdate>(
            ClientUpdatePacketId.PlayerUpdate,
            OnPlayerUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerMapUpdate>(
            ClientUpdatePacketId.PlayerMapUpdate,
            OnPlayerMapUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<ServerSettingsUpdate>(
            ClientUpdatePacketId.ServerSettingsUpdated,
            OnServerSettingsUpdated
        );
        _packetManager.RegisterClientUpdatePacketHandler<ChatMessage>(
            ClientUpdatePacketId.ChatMessage,
            OnChatMessage
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerSettingUpdate>(
            ClientUpdatePacketId.PlayerSetting,
            OnPlayerSettingUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<GenericClientData>(
            ClientUpdatePacketId.SemiPersistentReset,
            _benchCoop.OnSemiPersistentReset
        );
        _packetManager.RegisterClientUpdatePacketHandler<BattleSceneUpdate>(
            ClientUpdatePacketId.BattleSceneUpdate,
            _arenaCoop.OnBattleSceneUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<BossRoomUpdate>(
            ClientUpdatePacketId.BossRoomUpdate,
            _bossRoomCoop.OnBossRoomUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<CoopSaveUpdate>(
            ClientUpdatePacketId.CoopSaveUpdate,
            _coopSave.OnCoopSaveUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<CoopHitUpdate>(
            ClientUpdatePacketId.CoopHitUpdate,
            _coopHits.OnCoopHitUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<CoopCheckUpdate>(
            ClientUpdatePacketId.CoopCheckUpdate,
            update => {
                if (update.Kind == CoopCheckKind.Attacks) {
                    _coopAttackCheck.OnAttacks(update);
                } else {
                    _coopStateCheck.OnCoopCheckUpdate(update);
                }
            }
        );

        _packetManager.RegisterClientUpdatePacketHandler<HostTransfer>(
            ClientUpdatePacketId.SceneHostTransfer,
            OnSceneHostTransfer
        );
    }

    /// <summary>
    /// De-register packet handlers.
    /// </summary>
    private void DeregisterPacketHandlers() {
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ServerClientDisconnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerConnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerDisconnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerEnterScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerAlreadyInScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerLeaveScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerRoom);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerMapUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ServerSettingsUpdated);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ChatMessage);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerSetting);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SemiPersistentReset);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.BattleSceneUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.BossRoomUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.CoopSaveUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.CoopHitUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.CoopCheckUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SceneHostTransfer);
    }

    /// <summary>
    /// Connect the client to the server with the given address, port, username and TransportType.
    /// </summary>
    /// <param name="address">The address of the server.</param>
    /// <param name="port">The port of the server.</param>
    /// <param name="username">The username of the client.</param>
    /// <param name="transportType">The transport type to use.</param>
    /// <param name="fallbackAddress">Optional fallback address for hole punching.</param>
    private void Connect(
        string address,
        int port,
        string username,
        TransportType transportType,
        string? fallbackAddress = null
    ) {
        // Kept only for the transport it belongs to. A fallback address is a hole punch address, but it was stored
        // for every connection and handed to the failure handler whichever transport had just failed - which then
        // redialled that stale address over hole punching. After a few attempts in one sitting that reads as the
        // game connecting to somewhere nobody asked for.
        _lastFallbackAddress = transportType == TransportType.HolePunch ? fallbackAddress : null;
        // If we are hosting and using Steam, we need to connect to our own Steam ID
        if (_autoConnect && transportType == TransportType.SteamRelay) {
            address = SteamUser.GetSteamID().ToString();
        }

        // Log connection details based on transport type
        if (transportType == TransportType.SteamRelay) {
            Logger.Info($"Connecting client via Steam to {address} as {username}");
        } else {
            var fallbackString = fallbackAddress == null ? "" : $" (Fallback: {fallbackAddress})";
            Logger.Info($"Connecting client to server: {address}:{port} as {username}{fallbackString}");
        }

        // Stop existing client
        if (_netClient.IsConnected) {
            // Not the lobby the next connection is made through as well, as when an invite to it is accepted again
            if (transportType == TransportType.SteamRelay &&
                SteamManager.IsInitialized && _connectionLobby == SteamManager.Lobby) {
                _connectionLobby = CSteamID.Nil;
            }

            Logger.Info("Client was already connected, disconnecting first");
            Disconnect();
        }

        // Taken after the connection before was let go of, which left the lobby it was made through
        _connectionLobby = SteamManager.IsInitialized ? SteamManager.Lobby : CSteamID.Nil;
        _hostSteamId = 0;
        if (transportType == TransportType.SteamRelay && SteamManager.IsInitialized &&
            ulong.TryParse(address, out var hostSteamId) && hostSteamId != SteamUser.GetSteamID().m_SteamID) {
            _hostSteamId = hostSteamId;
        }

        // Store username, so we know what to send the server if we are connected
        _username = username;
        FigureBody.LocalName = username;

        // Create the appropriate transport
        IEncryptedTransport transport = transportType switch {
            TransportType.Udp => new UdpEncryptedTransport(),
            TransportType.HolePunch => new HolePunchEncryptedTransport(),
            TransportType.SteamRelay => new SteamRelayTransport(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(transportType), transportType, "Unsupported transport type"
            )
        };

        // Connect the network client
        _netClient.Connect(
            address,
            port,
            username,
            _modSettings.AuthKey!,
            _addonManager.GetNetworkedAddonData(),
            transport
        );
    }

    /// <inheritdoc />
    public void Disconnect() {
        if (_netClient.IsConnected) {
            // Send the server that we are disconnecting
            Logger.Info("Sending PlayerDisconnect packet");
            _netClient.UpdateManager.SetPlayerDisconnect();

            InternalDisconnect();
        }
    }

    /// <summary>
    /// Internal logic for disconnecting from the server. Each part is taken down on its own, so that one that throws
    /// does not leave the hooks on or the packet handlers registered (see <see cref="PartSteps"/>).
    /// </summary>
    private void InternalDisconnect() {
        Logger.Info("Disconnecting from server");

        _autoConnect = false;
        _sentCrestId = null;
        _sentCrestType = null;

        PartSteps.Run("disconnect the net client", _netClient.Disconnect);
        PartSteps.Run("let go of the two-player save", _coopSave.OnLocalDisconnect);

        // The lobby this connection was made through, not whichever is current: accepting an invite to the host's next
        // lobby makes that one current before the connection before is let go of, and leaving the current one left the
        // player out of the lobby they had just joined, still in the one before (USER 10-22)
        PartSteps.Run("leave the lobby of the connection", () => SteamManager.LeaveLobby(_connectionLobby));
        _connectionLobby = CSteamID.Nil;
        _hostSteamId = 0;

        // Only a game whose connection was lost is gone back to: the player who left it, or whose host closed it, has
        // nothing to go back to
        PartSteps.Run("forget the last room", () => {
            if (_inLastRoom && !_connectionLost) {
                Logger.Info("The game of the last room was left or closed, so it is no longer the last room");
                _modSettings.LastRoom = null;
                _modSettings.Save();
            }
        });

        _inLastRoom = false;
        _connectionLost = false;

        // Let the player manager know we disconnected
        PartSteps.Run("take down the players", _playerManager.OnDisconnect);

        // Clear the player data dictionary
        Logger.Info($"Clearing {_playerData.Count} player(s) from store");
        _playerData.Clear();
        _linkStallTold = false;
        _playerLinkStallsTold.Clear();

        PartSteps.Run("take down the connection's interface", _uiManager.OnClientDisconnect);

        PartSteps.Run("forget the addon IDs", _addonManager.ClearNetworkedAddonIds);

        // Check whether the game is in the pause menu and reset timescale to 0 in that case
        PartSteps.Run("stop the time in the pause menu", () => {
            if (UIManager.instance.uiState.Equals(UIState.PAUSED)) {
                PauseManager.SetTimeScale(0);
            }
        });

        // Deregister the hooks and handlers
        PartSteps.Run("take off the hooks", DeregisterHooks);
        PartSteps.Run("take off the packet handlers", DeregisterPacketHandlers);

        try {
            DisconnectEvent?.Invoke();
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking Disconnect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when the connection to the server fails with a given result.
    /// </summary>
    /// <param name="result">The result of the failed connection.</param>
    private void OnConnectFailed(ConnectionFailedResult result) {
        _uiManager.OnFailedConnect(result, _lastFallbackAddress);

        if (result.Reason == ConnectionFailedReason.InvalidAddons) {
            // Inform the user of the correct addons that the server needs
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "Server requires the following addons:",
                "服务器需要以下附加组件："
            ));

            // Keep track of addons that the client has that the server does not, by removing all addons
            // that the server reports to have
            var clientAddonData = _addonManager.GetNetworkedAddonData();
            var serverAddonData = ((ConnectionInvalidAddonsResult) result).AddonData;

            // First check for each of the addons that the server has, whether the client has them or not
            foreach (var addonData in serverAddonData) {
                var addonName = addonData.Identifier;
                var addonVersion = addonData.Version;
                var message = $"  {addonName} v{addonVersion}";

                if (_addonManager.TryGetNetworkedAddon(addonName, addonVersion, out var addon)) {
                    if (addon is TogglableClientAddon { Disabled: true }) {
                        message += Lang.Pick(" (disabled)", "（已停用）");
                    } else {
                        message += Lang.Pick(" (installed)", "（已安装）");
                    }
                } else {
                    message += Lang.Pick(" (missing)", "（缺少）");
                }

                UiManager.InternalChatBox.AddMessage(message);

                clientAddonData.Remove(addonData);
            }

            // If the client has additional addons that the server does not, we list these as well
            if (clientAddonData.Count > 0) {
                UiManager.InternalChatBox.AddMessage(Lang.Pick(
                    "Incompatible client addons:",
                    "你这边多出来、服务器没有的附加组件："
                ));

                foreach (var addonData in clientAddonData) {
                    UiManager.InternalChatBox.AddMessage($"  {addonData.Identifier} v{addonData.Version}");
                }
            }
        }
    }

    /// <summary>
    /// Callback method for when chat is input by the local user.
    /// </summary>
    /// <param name="message">The message that was submitted by the user.</param>
    private void OnChatInput(string message) {
        if (_commandManager.ProcessCommand(message)) {
            Logger.Debug("Chat input was processed as command");
            return;
        }

        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.SetChatMessage(message);
    }

    /// <summary>
    /// Callback method for when the net client establishes a connection with a server.
    /// </summary>
    /// <param name="serverInfo">The server info received from the server.</param>
    private void OnClientConnect(ServerInfo serverInfo) {
        Logger.Info("Received server info from server");

        // Counted from the first room this game comes into on this connection, as the server counts them
        RoomsEntered = 0;

        // Nothing sent before this connection counts for it: the first frame of play sends the crest if nothing else
        // has by then
        _sentCrestId = null;
        _sentCrestType = null;
        _sentSkinLook = "";
        _settingVersion = 0;
        _settingVersions.Clear();
        _settingsBeforeArrival.Clear();
        _selfSettingVersion = null;

        // Update the locally stored server settings
        PartSteps.Run("take the server settings", () => {
            _serverSettings.SetAllProperties(serverInfo.ServerSettingsUpdate.ServerSettings);
            Logger.Info($"Enemy health on this server: {EnemyHealthCoop.Describe(_serverSettings)}");
        });

        // Register hooks and packet handlers before we load into the game
        PartSteps.Run("put on the hooks", RegisterHooks);
        PartSteps.Run("register the packet handlers", RegisterPacketHandlers);

        // Relay the addon order from the server info to the addon manager
        PartSteps.Run("take the addon order", () => _addonManager.UpdateNetworkedAddonOrder(serverInfo.AddonOrder));

        // Each connection starts without one: kept from a join that ended before both were ready, it made the host's
        // next room a joining player's room, whose save menu went back by disconnecting the host
        _openSaveAfterReady = null;

        PartSteps.Run("hold the save menu until all are ready", () => {
            if (!_autoConnect) {
                // Held back until both players say they are ready in the waiting room. Joining used to open this at
                // once, which dropped one player into the save menu while the other was still waiting for them - the
                // lopsidedness that made the whole flow so hard to follow.
                _openSaveAfterReady = () => _uiManager.OpenSaveSlotSelection(saveSelected => {
                        // If this callback executes, but we have not selected a save (by pressing the back button on
                        // the save selection screen, we need to disconnect from the server again, because we are not
                        // entering the world
                        if (saveSelected) {
                            SendCrest();
                            KeepLastRoom();
                            return;
                        }

                        Disconnect();
                    }
                );
            } else {
                SendCrest();
            }
        });

        // Fill the player data dictionary with the info from the packet
        PartSteps.Run("list the players", () => {
            foreach (var playerInfo in serverInfo.PlayerInfos) {
                _playerData[playerInfo.Id] = new ClientPlayerData {
                    Id = playerInfo.Id,
                    Username = playerInfo.Username,
                    Team = playerInfo.Team,
                    Skin = playerInfo.Skin,
                    CrestType = playerInfo.CrestType,
                    SaveKey = playerInfo.SaveKey,
                    Room = playerInfo.Room
                };
            }
        });

        // What the players who were here already wear, and what this game can't show of it; then what this player
        // wears, for them
        PartSteps.Run("show what the players wear", _playerManager.OnSkinsKnown);
        PartSteps.Run("send what this player wears", SendSkinLook);

        // Only now, because the waiting room has to list the players who were here before this client arrived, and
        // those only exist in the dictionary once the loop above has run
        PartSteps.Run("show the waiting room", () => {
            if (_openSaveAfterReady != null) {
                var names = new List<string>();
                foreach (var player in _playerData.Values) {
                    names.Add(player.Username);
                }

                _uiManager.ShowJoinWaitingRoom(names);
            }
        });

        // A two-player save that waits in the menu loads if its partner was on the server already
        PartSteps.Run("let the two-player save know of the connection", _coopSave.OnLocalConnect);

        // Add the username to the player if we are in-game already
        PartSteps.Run("put the name on this player", () => {
            if (HeroController.instance && HeroController.instance.gameObject) {
                _playerManager.AddNameToPlayer(
                    HeroController.instance.gameObject,
                    _username!,
                    _playerManager.LocalPlayerTeam
                );
            }
        });

        try {
            ConnectEvent?.Invoke();
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking Connect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Keeps the game that this player joined as the last room, with the save slot that loads in it, which the
    /// multiplayer menu offers to go back to once the connection to it is lost (USER 12-09 "乙吧"). Written now, so
    /// that it is there after a crash of this game as well.
    /// </summary>
    private void KeepLastRoom() {
        var room = _uiManager.ConnectInterface.JoinWay!;
        room.Slot = global::GameManager.instance.profileID;
        _modSettings.LastRoom = room;
        _modSettings.Save();
        _inLastRoom = true;
        Logger.Info($"Kept the game joined by {room.Way} with save slot {room.Slot} as the last room");
    }

    /// <summary>
    /// Sends the crest of the loaded save to the server. A host whose two-player save waits in the menu for its
    /// partner has no save loaded when it connects, so it sends the crest again once the save loads.
    /// </summary>
    private void SendCrest() {
        try {
            var crestId = PlayerData.instance.CurrentCrestID;
            var crestType = CrestTypeExt.FromInternal(crestId);
            _sentCrestId = crestId;
            _sentCrestType = crestType;
            SendPlayerSettings();
        } catch (Exception e) {
            Logger.Warn($"Could not send the crest of the loaded save: {e.Message}");
        }
    }

    /// <summary>
    /// Callback method for when the HeroController is started so we can add the username to the player object.
    /// </summary>
    private void OnHeroControllerStart() {
        Logger.Debug($"OnHeroControllerStart called, netclient connected: {_netClient.IsConnected}");

        if (_netClient.IsConnected) {
            _playerManager.AddNameToPlayer(
                HeroController.instance.gameObject,
                _username!,
                _playerManager.LocalPlayerTeam
            );
        }

        // The skins of Customizer that the player wears are known only once their hero is there
        SendSkinLook();
    }

    /// <summary>
    /// Tells the server what the player wears through skin mods, if that changed since the last time.
    /// </summary>
    private void SendSkinLook() {
        if (!_netClient.IsConnected) {
            return;
        }

        string look;
        try {
            look = _playerManager.LocalSkinLook();
        } catch (Exception e) {
            Logger.Warn($"Could not tell what the player wears through skin mods: {e}");
            return;
        }

        if (look == _sentSkinLook) {
            return;
        }

        _sentSkinLook = look;
        Logger.Info($"Wearing: {(look.Length == 0 ? "the game's own look" : look.Replace('\n', ';'))}");
        SendPlayerSettings();
    }

    /// <summary>
    /// Tells the server all of the player's settings that this game tells it, as last sent: what they wear through
    /// skin mods and their crest. Each update says all of them, numbered, so the newest that arrives is enough; one
    /// that was lost and comes again after it is not taken in.
    /// </summary>
    private void SendPlayerSettings() {
        _netClient.UpdateManager.AddPlayerSettingUpdate(++_settingVersion, _sentSkinLook, _sentCrestType);
    }

    /// <summary>
    /// Callback for a setting of a skin mod changing, which may change what the player wears: told a moment later,
    /// once the player has stopped dragging a slider.
    /// </summary>
    private void OnLocalSkinLookChanged() {
        _skinLookDueAt = Time.unscaledTime + 1f;
    }

    /// <summary>
    /// Tells the server what the player wears once a moment has passed after a setting of a skin mod changed.
    /// </summary>
    private void OnUpdateSkinLook() {
        if (_skinLookDueAt < 0f || Time.unscaledTime < _skinLookDueAt) {
            return;
        }

        _skinLookDueAt = -1f;
        SendSkinLook();
    }

    /// <summary>
    /// Callback method for when we receive a server disconnect.
    /// </summary>
    private void OnDisconnect(ServerClientDisconnect disconnect) {
        Logger.Info($"Received ServerClientDisconnect, reason: {disconnect.Reason}");

        if (disconnect.Reason == DisconnectReason.Banned) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick("You are banned from the server", "你被服务器封禁了"));
        } else if (disconnect.Reason == DisconnectReason.Kicked) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick("You are kicked from the server", "你被踢出服务器了"));
        } else if (disconnect.Reason == DisconnectReason.Shutdown) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                "You are disconnected from the server (server is shutting down)",
                "你和服务器断开了（服务器正在关闭）"
            ));
        }

        _uiManager.ReturnToMainMenuFromGame();

        // Disconnect without sending the server that we disconnect, because the server knows that already
        InternalDisconnect();
    }

    /// <summary>
    /// Callback method for when a player connects to the server.
    /// </summary>
    /// <param name="playerConnect">The PlayerConnect packet data.</param>
    private void OnPlayerConnect(PlayerConnect playerConnect) {
        Logger.Info($"Received PlayerConnect data for ID: {playerConnect.Id}");

        var playerData = new ClientPlayerData {
            Id = playerConnect.Id,
            Username = playerConnect.Username,
            SaveKey = playerConnect.SaveKey
        };
        _playerData[playerConnect.Id] = playerData;

        UiManager.InternalChatBox.AddMessage(Lang.Pick(
            $"Player '{playerConnect.Username}' connected to the server",
            $"{playerConnect.Username} 连上了服务器"
        ));
        _uiManager.OnPlayerJoined(playerData.Username);
        _coopSave.OnPlayerConnect(playerData);
        _bossRoomCoop.TellDebugIsOn();

        try {
            PlayerConnectEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerConnect event:\n{e}"
            );
        }

        // Their settings, if they came before this
        if (_settingsBeforeArrival.TryGetValue(playerConnect.Id, out var settings)) {
            _settingsBeforeArrival.Remove(playerConnect.Id);
            ApplySettings(playerData, settings);
        }
    }

    /// <summary>
    /// Everyone in the waiting room said they are ready, so this client chooses its save now. Runs once: a second
    /// call after the menu is already open would be ignored by the save selection anyway, but clearing it keeps a
    /// later session from reopening a menu that belonged to this one.
    /// </summary>
    private void OpenSaveAfterReady() {
        var open = _openSaveAfterReady;
        _openSaveAfterReady = null;
        open?.Invoke();
    }

    /// <summary>
    /// Callback method for when a player disconnects from the server.
    /// </summary>
    /// <param name="playerDisconnect">The ClientPlayerDisconnect packet data.</param>
    private void OnPlayerDisconnect(ClientPlayerDisconnect playerDisconnect) {
        var id = playerDisconnect.Id;
        var username = playerDisconnect.Username;

        Logger.Info($"Received PlayerDisconnect data for ID: {id}, timed out: {playerDisconnect.TimedOut}");

        // Instruct the player manager to recycle the player object
        _playerManager.RecyclePlayer(id);

        // Destroy map icon
        _mapManager.RemoveEntryForPlayer(id);

        // Store a reference of the player data before removing it to pass to the API event
        // TODO: out var playerData might be null here, check before passing to event (currently, event parameter has
        // null-forgiving operator
        _playerData.TryGetValue(id, out var playerData);
        
        // Tell the animation manager that the player left the scene (because they disconnected)
        if (playerData != null) {
            _animationManager.OnPlayerLeaveScene(playerData);
        }

        // Clear the player from the player data mapping; their number is never this player's own while connected
        _playerData.Remove(id);
        SSMP.Animation.Effects.Tools.ThrownTool.NoteGone(id);
        _settingsBeforeArrival.Remove(id);
        _playerLinkStallsTold.Remove(id);
        _playerManager.OnPlayerLeftSkins(id);

        UiManager.InternalChatBox.AddMessage(
            playerDisconnect.TimedOut
                ? Lang.Pick($"Player '{username}' timed out", $"{username} 掉线了")
                : Lang.Pick($"Player '{username}' disconnected from the server", $"{username} 断开了连接")
        );
        _uiManager.OnPlayerLeft(username);
        _coopSave.OnPlayerDisconnect(id, username);

        try {
            PlayerDisconnectEvent?.Invoke(playerData!);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerDisconnect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when we receive that a player is already in the scene we are entering. Its time goes into
    /// the line about the change of room, as taking the state of the room is part of coming in (see
    /// <see cref="LoadWatch"/>).
    /// </summary>
    /// <param name="alreadyInScene">The ClientPlayerAlreadyInScene packet data.</param>
    private void OnPlayerAlreadyInScene(ClientPlayerAlreadyInScene alreadyInScene) {
        var start = Stopwatch.GetTimestamp();
        if (TakePlayerAlreadyInScene(alreadyInScene)) {
            LoadWatch.OnRoomState(Stopwatch.GetTimestamp() - start, alreadyInScene.PlayerEnterSceneList.Count);
        }
    }

    /// <summary>
    /// Takes the state of the scene we are entering from the server: the players in it, and whether this game runs it.
    /// </summary>
    /// <param name="alreadyInScene">The ClientPlayerAlreadyInScene packet data.</param>
    /// <returns>Whether it was taken, being the state of the scene this game is in.</returns>
    private bool TakePlayerAlreadyInScene(ClientPlayerAlreadyInScene alreadyInScene) {
        // The answer to entering a scene that was left again before it came. Taken here, it put the players of that
        // scene into this one and gave this game the role it had there, and it stopped the question from being asked
        // again: the answer for this scene is still on its way, but until it came, this one counted as settled.
        var sceneName = SceneManager.GetActiveScene().name;
        if (alreadyInScene.SceneName != sceneName) {
            Logger.Info(
                $"Received AlreadyInScene packet for '{alreadyInScene.SceneName}', but this game is in " +
                $"'{sceneName}' now, ignoring"
            );
            return false;
        }

        Logger.Info($"Taking in who was in the room already: {alreadyInScene.PlayerEnterSceneList.Count} player(s)");

        foreach (var playerEnterScene in alreadyInScene.PlayerEnterSceneList) {
            try {
                OnPlayerEnterScene(playerEnterScene);
            } catch (Exception e) {
                Logger.Error($"Could not take in player {playerEnterScene.Id} of this room:\n{e}");
            }
        }

        if (alreadyInScene.SceneHost) {
            // Notify the entity manager that we are scene host
            _entityManager.InitializeSceneHost();
        } else {
            // Notify the entity manager that we are scene client (non-host)
            _entityManager.InitializeSceneClient();
        }

        // Whether there were players in the scene or not, we have now determined whether
        // we are the scene host
        _sceneHostDetermined = true;

        // Who was in the scene already, or came in meanwhile, is told how it stands here now that this is settled
        _coopSave.TellNewcomers();

        return true;
    }

    /// <summary>
    /// Tells the player once things arrive after a stretch in which nothing did, and keeps the creatures of a room that
    /// another game runs from hurting the local player for a moment while they catch up (CoopSave.KeepCreaturesOff).
    /// </summary>
    /// <param name="gap">How long nothing arrived, in seconds.</param>
    private void OnReceiveResumed(double gap) {
        // The creatures of a room that another game runs come back at once to where they have got to, and the moves
        // held up on the way play all together: for a moment they cannot hurt the local player (CoopSave.KeepCreaturesOff)
        var keptOff = _netClient.IsConnected && _sceneHostDetermined && !_entityManager.IsSceneHost;
        if (keptOff) {
            _coopSave.KeepCreaturesOff(gap);
        }

        var keptOffText = Lang.Pick(
            $"for the next {CoopSave.KeptOffAfterGap:0.#} s the creatures cannot hurt you",
            $"接下来 {CoopSave.KeptOffAfterGap:0.#} 秒里怪伤不到你"
        );
        if (_linkStallTold) {
            _linkStallTold = false;
            if (_netClient.IsConnected) {
                UiManager.InternalChatBox.AddMessage(keptOff
                    ? Lang.Pick($"Reconnected to the host, and {keptOffText}", $"和房主重新连上了，{keptOffText}")
                    : Lang.Pick("Reconnected to the host", "和房主重新连上了"));
            }
        } else if (keptOff) {
            UiManager.InternalChatBox.AddMessage(Lang.Pick(
                $"Nothing came from the host for {gap:F0} s: {keptOffText}",
                $"和房主之间断了 {gap:F0} 秒，{keptOffText}"
            ));
        }
    }

    /// <summary>
    /// Tells the player that the link to the server is being made anew, once nothing has come over it for a while
    /// (UpdateManager.LinkStalled). The game waits for it up to a minute in all (UpdateManager.ReconnectCeiling) before
    /// it goes back to the main menu; it used to give up after 30 s, less than half a second before Steam had made the
    /// link anew (USER 11-01 "改吧"). The player hears again once things arrive (<see cref="OnReceiveResumed"/>).
    /// </summary>
    private void OnLinkStalled() {
        // What arrived since the send loop told of the stretch ended it, and was told of before this ran
        if (!_netClient.IsConnected || _linkStallTold || !_netClient.UpdateManager.Stalled) {
            return;
        }

        _linkStallTold = true;
        UiManager.InternalChatBox.AddMessage(Lang.Pick(
            "Lost the connection to the host, reconnecting (back to the main menu after a minute without it)",
            "和房主的连接断了，正在重连（断满一分钟就回主菜单）"
        ));
    }

    /// <summary>
    /// Tells the player of the game that hosts that the link to another player is being made anew, once nothing has
    /// come from them for a while (ServerManager.PlayerLinkStalled): the server keeps them up to a minute in all.
    /// </summary>
    /// <param name="id">The ID of the other player.</param>
    /// <param name="username">The name of the other player.</param>
    private void OnPlayerLinkStalled(ushort id, string username) {
        if (!_netClient.IsConnected || !_playerData.ContainsKey(id) || _ownServer?.IsPlayerLinkStalled(id) != true ||
            !_playerLinkStallsTold.Add(id)) {
            return;
        }

        UiManager.InternalChatBox.AddMessage(Lang.Pick(
            $"Lost the connection to '{username}', waiting for them to reconnect " +
            "(they time out after a minute without it)",
            $"和 {username} 的连接断了，正在等对方重连（断满一分钟算掉线）"
        ));
    }

    /// <summary>
    /// Forgets that the player of the game that hosts was told that the link to another player is being made anew
    /// (<see cref="OnPlayerLinkStalled"/>), as things come from them again, so that the next time is told too. That
    /// they are back is said once, with how long they were stuck ("X 恢复了", ServerManager.OnClientLinkFreed): a
    /// second line, "X 重新连上了", said the same again (USER 11-08 "2按你说的改").
    /// </summary>
    /// <param name="id">The ID of the other player.</param>
    private void OnPlayerLinkBack(ushort id) {
        _playerLinkStallsTold.Remove(id);
    }

    /// <summary>
    /// Callback method for when the server says that another player entered a scene that this game is in.
    /// </summary>
    /// <param name="enterSceneData">The ClientPlayerEnterScene packet data.</param>
    private void OnPlayerEnterSceneData(ClientPlayerEnterScene enterSceneData) {
        // The server hears that this game left a scene some time after the game did, and until then it tells this
        // game about players entering the scene it left. Taken here, that put a frozen copy of the other player in
        // the next scene, and every rule about who is in the room counted them as here until the next scene change:
        // a boss room waited for them, and so did everything else that waits for both players. Seen in play.
        var sceneName = SceneManager.GetActiveScene().name;
        if (enterSceneData.SceneName != sceneName) {
            Logger.Info(
                $"Player {enterSceneData.Id} entered '{enterSceneData.SceneName}', which this game already left for " +
                $"'{sceneName}', ignoring"
            );
            return;
        }

        OnPlayerEnterScene(enterSceneData, true);
    }

    /// <summary>
    /// Callback method for when another player enters our scene.
    /// </summary>
    /// <param name="enterSceneData">The ClientPlayerEnterScene packet data.</param>
    /// <param name="cameIn">Whether they just came into the scene, which their game loaded for it, rather than were in
    /// it already as this game came in.</param>
    private void OnPlayerEnterScene(ClientPlayerEnterScene enterSceneData, bool cameIn = false) {
        // Read ID from player data
        var id = enterSceneData.Id;

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Warn($"Could not find player data for player '{id}' entering scene");
            return;
        }

        Logger.Info($"Player {id} entered scene");

        playerData.IsInLocalScene = true;

        _playerManager.SpawnPlayer(
            playerData,
            enterSceneData.Position,
            enterSceneData.Scale
        );
        _animationManager.UpdatePlayerAnimation(
            id,
            enterSceneData.AnimationClipId,
            0,
            playerData.CrestType,
            alreadyGoing: true
        );
        _animationManager.OnPlayerEnterScene(id);

        // Whether the game hides them or shows them by a figure of the room is heard with their first update after they
        // came in, which goes to the room they came from when it goes with their coming in
        var playerObject = _playerManager.GetPlayerObject(id);
        if (playerObject != null) {
            HeroHidden.HideNewcomer(playerObject);
        }

        // After their last animation, which for a player lying in a cocoon is their death
        _coopSave.HideCharacterOfPartnerInCocoon(playerData);

        _arenaCoop.OnPlayerEnterScene();
        _bossRoomCoop.OnPlayerEnterScene();
        _entityManager.OnPlayerEnterScene();
        _coopSave.OnPlayerEnterScene(playerData, cameIn);

        try {
            PlayerEnterSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerEnterScene event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when another player is in a new room, or in none.
    /// </summary>
    /// <param name="data">The client player room packet data.</param>
    private void OnPlayerRoom(ClientPlayerRoom data) {
        if (_playerData.TryGetValue(data.Id, out var playerData)) {
            playerData.Room = data.SceneName;
        }
    }

    /// <summary>
    /// Callback method for when a player leaves our scene.
    /// </summary>
    /// <param name="data">The client player leave scene packet data.</param>
    private void OnPlayerLeaveScene(ClientPlayerLeaveScene data) {
        var id = data.Id;

        Logger.Info($"Player {id} left scene");

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Info($"Could not find player data for player with ID {id}");
            return;
        }

        if (SceneManager.GetActiveScene().name != data.SceneName) {
            Logger.Info($"Player is leaving other scene than we are currently in ({data.SceneName}), ignoring");
            return;
        }

        // Tell the animation manager that the player left the scene
        _animationManager.OnPlayerLeaveScene(playerData);
        _coopSave.OnPlayerLeaveScene(playerData);
        _bossRoomCoop.OnPlayerLeaveScene(id);

        // Recycle corresponding player
        _playerManager.RecyclePlayer(id);

        playerData.IsInLocalScene = false;

        try {
            PlayerLeaveSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerLeaveScene event:\n{e}"
            );
        }

        // Their character goes back among the spare ones, for whoever comes in next; left on their record, a lookup
        // by the character could take that player for them (USER 12-08 "改吧", after the review of c452906)
        playerData.PlayerObject = null;
    }

    /// <summary>
    /// Callback for when something about the settings of this machine changed, so that a choice about how this
    /// player's own name is drawn takes effect where it was made rather than the next time the game starts.
    /// </summary>
    /// <param name="settingName">The name of what changed.</param>
    private void OnModSettingChanged(string settingName) {
        if (settingName is nameof(Settings.ModSettings.BoldOwnName)
            or nameof(Settings.ModSettings.ColourOwnName)
            or nameof(Settings.ModSettings.OwnNameColour)
            or nameof(Settings.ModSettings.ColourFromCloak)) {
            _playerManager.RedrawOwnName();
        }
    }

    /// <summary>
    /// Callback for when the colour that Player Color draws this player's cloak in changed, which the name over their
    /// own head takes where they chose so. It changes at every step of a strip of colours dragged on the settings page,
    /// and in the menu there is no head: the hero is only asked for where there is one, as asking where there is none
    /// looks through the whole scene for it.
    /// </summary>
    private void OnCloakColourChanged() {
        if (_modSettings.ColourFromCloak && _modSettings.ColourOwnName && HeroController.UnsafeInstance != null) {
            _playerManager.RedrawOwnName();
        }
    }

    /// <summary>
    /// Callback method for when a player update is received.
    /// </summary>
    /// <param name="playerUpdate">The PlayerUpdate packet data.</param>
    private void OnPlayerUpdate(PlayerUpdate playerUpdate) {
        if (_playerData.TryGetValue(playerUpdate.Id, out var player)) {
            player.Hear();
        }

        // Update the values of the player objects in the packet. One who is on something that this game does not have,
        // or does not know yet, as the lifts of a room it just came into, stays where they last were
        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Position)) {
            var carrier = playerUpdate.Carrier is { } id ? FindCarrier(id) : null;
            if (carrier != null || playerUpdate.Carrier == null) {
                _playerManager.UpdatePosition(
                    playerUpdate.Id, playerUpdate.Position, carrier, playerUpdate.ReceivedSequence
                );
            }
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Scale)) {
            _playerManager.UpdateScale(playerUpdate.Id, playerUpdate.Scale);
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.MapPosition)) {
            _mapManager.UpdatePlayerIcon(playerUpdate.Id, playerUpdate.MapPosition);
        }

        // Before what the update plays, as a charged slash in it goes by the element of the needle, which is a look
        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Looks)) {
            _animationManager.OnPlayerLooks(playerUpdate.Id, playerUpdate.LooksStamp, playerUpdate.Looks);
        }

        // The clip changes of an update that came after a newer one of the same player are left out, and only their
        // effects are shown: the clip that they started is over in the player's game (see AnimationManager)
        var clipState = playerUpdate.UpdateTypes.Contains(PlayerUpdateType.ClipState);
        var clipsShown = !clipState || _animationManager.ShowsClipChanges(playerUpdate.Id, playerUpdate.ClipChanges);

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Animation)) {
            foreach (var animationInfo in playerUpdate.AnimationInfos) {
                _animationManager.OnPlayerAnimationUpdate(
                    playerUpdate.Id,
                    animationInfo.ClipId,
                    animationInfo.Frame,
                    animationInfo.EffectInfo,
                    clipsShown
                );
            }
        }

        if (clipState) {
            _animationManager.OnPlayerClipState(
                playerUpdate.Id,
                playerUpdate.ClipChanges,
                playerUpdate.StateClipId,
                playerUpdate.StateClipTime,
                playerUpdate.StateEffectInfo
            );
        }
    }

    /// <summary>
    /// Callback method for when a player's map icon updates.
    /// </summary>
    /// <param name="playerMapUpdate">The PlayerMapUpdate packet data.</param>
    private void OnPlayerMapUpdate(PlayerMapUpdate playerMapUpdate) {
        _mapManager.UpdatePlayerHasIcon(playerMapUpdate.Id, playerMapUpdate.HasIcon);
    }

    /// <summary>
    /// Callback method for when a host transfer is received.
    /// </summary>
    /// <param name="hostTransfer">The HostTransfer packet data.</param>
    private void OnSceneHostTransfer(HostTransfer hostTransfer) {
        Logger.Info(
            $"Received scene host transfer for scene: {hostTransfer.SceneName} (demote: {hostTransfer.Demote})"
        );

        var currentScene = SceneManager.GetActiveScene().name;
        if (currentScene != hostTransfer.SceneName) {
            Logger.Info($"  Current scene ({currentScene}) does not match scene for host transfer, ignoring");
            return;
        }

        if (hostTransfer.Demote) {
            _entityManager.InitializeSceneClient();
            _arenaCoop.OnOtherBecameSceneHost();
            _coopSave.SendWaitingLiftCalls();
        } else {
            _entityManager.BecomeSceneHost();
            _arenaCoop.OnBecomeSceneHost();
            _coopSave.OnBecomeSceneHost();
        }
    }

    /// <summary>
    /// Callback method for when the server settings are updated by the server.
    /// </summary>
    /// <param name="update">The <see cref="ServerSettingsUpdate"/> packet data.</param>
    private void OnServerSettingsUpdated(ServerSettingsUpdate update) {
        var displayNamesChanged = false;
        var alwaysShowMapChanged = false;
        var onlyCompassChanged = false;
        var teamsChanged = false;
        var allowSkinsChanged = false;

        var newServerSettings = update.ServerSettings;

        // Check whether the PvP state changed
        if (_serverSettings.IsPvpEnabled != newServerSettings.IsPvpEnabled) {
            var message = newServerSettings.IsPvpEnabled
                ? Lang.Pick("Players can now hurt each other", "现在可以互相攻击了")
                : Lang.Pick("Players can no longer hurt each other", "现在不能互相攻击了");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the always show map icons state changed
        if (_serverSettings.AlwaysShowMapIcons != newServerSettings.AlwaysShowMapIcons) {
            alwaysShowMapChanged = true;

            var message = newServerSettings.AlwaysShowMapIcons
                ? Lang.Pick("Map icons are now always visible", "地图图标现在始终可见")
                : Lang.Pick("Map icons are now not always visible", "地图图标现在不再始终可见");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the compass map icon setting changed
        if (_serverSettings.OnlyBroadcastMapIconWithCompass !=
            newServerSettings.OnlyBroadcastMapIconWithCompass) {
            onlyCompassChanged = true;

            if (newServerSettings.AlwaysShowMapIcons) {
                // Map icons that are always shown show every player whether or not they wear the compass
                // (MapManager.HeroControllerOnUpdate), so this setting changes nothing that a player would see.
                Logger.Info(
                    $"The compass map icon setting is now {(newServerSettings.OnlyBroadcastMapIconWithCompass ? "on" : "off")}, which changes nothing while map icons are always shown"
                );
            } else {
                var message = newServerSettings.OnlyBroadcastMapIconWithCompass
                    ? Lang.Pick(
                        "While you wear the Compass, teammates see where you are on their map",
                        "现在戴着罗盘时，队友的地图上会显示你的位置"
                    )
                    : Lang.Pick(
                        "Wearing the Compass no longer shows where you are on teammates' maps",
                        "现在戴着罗盘也不会在队友的地图上显示你的位置了"
                    );

                UiManager.InternalChatBox.AddMessage(message);
                Logger.Info(message);
            }
        }

        // Check whether the display names setting changed
        if (_serverSettings.DisplayNames != newServerSettings.DisplayNames) {
            displayNamesChanged = true;

            var message = newServerSettings.DisplayNames
                ? Lang.Pick("Names are now displayed", "现在会显示玩家名字")
                : Lang.Pick("Names are no longer displayed", "不再显示玩家名字");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the teams enabled setting changed
        if (_serverSettings.TeamsEnabled != newServerSettings.TeamsEnabled) {
            teamsChanged = true;

            var message = newServerSettings.TeamsEnabled
                ? Lang.Pick("Teams are now enabled", "队伍功能已开启")
                : Lang.Pick("Teams are no longer enabled", "队伍功能已关闭");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether allow skins setting changed
        if (_serverSettings.AllowSkins != newServerSettings.AllowSkins) {
            allowSkinsChanged = true;

            var message = newServerSettings.AllowSkins
                ? Lang.Pick("Skins are now enabled", "皮肤功能已开启")
                : Lang.Pick("Skins are no longer enabled", "皮肤功能已关闭");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // How enemy health grows with the players, which the host of the server has just changed: said in the chat,
        // as it changes how every fight goes from now on
        var enemyHealthBefore = EnemyHealthCoop.Describe(_serverSettings);
        var enemyHealthNow = EnemyHealthCoop.Describe(newServerSettings);
        if (enemyHealthNow != enemyHealthBefore) {
            var message = Lang.Pick("Enemy health: ", "怪物血量：") + enemyHealthNow;

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Update the settings so callbacks can read updated values
        _serverSettings.SetAllProperties(newServerSettings);

        // Only update the player manager if the either PvP or body damage have been changed
        if (displayNamesChanged) {
            _playerManager.OnServerSettingsUpdated(displayNamesChanged);
        }

        if (alwaysShowMapChanged || onlyCompassChanged) {
            if (_serverSettings is { AlwaysShowMapIcons: false, OnlyBroadcastMapIconWithCompass: false }) {
                _mapManager.RemoveAllIcons();
            }
        }

        // If the teams setting changed, we invoke the registered event handler if they exist
        if (teamsChanged) {
            // If the team setting was disabled, we reset all teams and call the event
            if (!_serverSettings.TeamsEnabled) {
                _playerManager.ResetAllTeams();
            }
        }

        // If the allow skins setting changed, every other player's character is dressed again, in their skin or in the
        // game's own look
        if (allowSkinsChanged) {
            _playerManager.OnSkinsAllowedChanged();
        }
    }

    /// <summary>
    /// Callback method for when the Unity scene changes.
    /// </summary>
    /// <param name="oldScene">The old scene instance.</param>
    /// <param name="newScene">The new scene instance.</param>
    private void OnSceneChange(Scene oldScene, Scene newScene) {
        Logger.Info($"Scene changed from {oldScene.name} to {newScene.name}");
        Logger.Debug($"  Current scene: {SceneManager.GetActiveScene().name}");

        // Always recycle existing players, because we changed scenes
        _playerManager.RecycleAllPlayers();

        // For each known player set that they are not in our scene anymore, nor their character theirs (see
        // OnPlayerLeaveScene)
        foreach (var playerData in _playerData.Values) {
            playerData.IsInLocalScene = false;
            playerData.PlayerObject = null;
        }

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        // Customizer dresses the game anew with every room, with the skins that are active then
        SendSkinLook();

        // Reset the status of whether we determined the scene host or not
        _sceneHostDetermined = false;

        // If the old scene is a gameplay scene, we need to notify the server that we left
        if (!SceneUtil.IsNonGameplayScene(oldScene.name) && oldScene.name == _lastScene) {
            Logger.Debug("Left scene, sending to server");
            _netClient.UpdateManager.SetLeftScene(oldScene.name);
        }
    }

    /// <summary>
    /// Callback method on the HeroController#Update method.
    /// </summary>
    /// <param name="self">The HeroController instance.</param>
    private void OnHeroControllerUpdate(HeroController self) {
        // Ignore player position updates on non-gameplay scenes
        var currentSceneName = SceneUtil.GetCurrentSceneName();
        if (SceneUtil.IsNonGameplayScene(currentSceneName)) {
            return;
        }

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        SendChangedCrest();
        _animationManager.SendClipState();
        _animationManager.SendLooks();

        var heroTransform = HeroController.instance.transform;

        // Which way the player faces in the world: on a platform that is turned around they are turned the other way
        // under it (HeroController.TrySetGlobalScaleX)
        var scale = heroTransform.lossyScale.x > 0;

        // For position updating, we use a stopwatch to check whether the latest update wasn't too soon ago.
        // Because each update of the player position in a packet needs to acquire the packet lock, which without
        // this rate-limit might happen every frame
        if (!_lastPositionStopwatch.IsRunning) {
            _lastPositionStopwatch.Start();
        }

        // Update rate of 60 Hz
        const int updateRate = 1000 / 60;
        if (_lastPositionStopwatch.ElapsedMilliseconds > updateRate) {
            var carrier = FindCarrierUnder(self, out var newPosition);

            // If the position changed since last check, or was last sent a while ago: a position goes in an update
            // that is not sent again if it goes missing, nor taken by a game that has not yet seen the player come
            // into its room, so a player who then stayed where they were was shown where they had been for as long
            // as they stayed. One who woke on a bench after a death was moved to their side of it as they came into
            // the room, and sat in its middle for the other player (USER 10-23: "她坐在椅子中间", "还坐在我的座位上").
            // On what carries them along it is sent each time, changed or not, as it is for one who walks: standing
            // still on it, they had one word of getting on it, and with that lost, a carriage at 25 units a second went
            // on 6 without them until the next
            if (carrier != null || newPosition != _lastPosition ||
                _lastPositionStopwatch.ElapsedMilliseconds > StillPositionEvery) {
                // Update the last position, since it changed
                _lastPosition = newPosition;
                // Restart the stopwatch
                _lastPositionStopwatch.Restart();

                _netClient.UpdateManager.UpdatePlayerPosition(new Vector2(newPosition.x, newPosition.y), carrier);

                // Which way the player is facing rides along with every position they send. On its own it is only
                // ever sent on the frame it changes, in a packet that is not resent if it goes missing, and the
                // other side takes it as an absolute rather than a flip - so a single lost packet leaves the player
                // facing the wrong way for as long as they keep running that way, which is what walking backwards
                // is. Sent with the position it corrects itself on the very next update. It costs one byte.
                _netClient.UpdateManager.UpdatePlayerScale(scale);
            }
        }

        // If the scale changed since last check. Still needed next to the line above: turning on the spot changes
        // nothing about the position, so nothing would carry it.
        if (scale != _lastScale) {
            _netClient.UpdateManager.UpdatePlayerScale(scale);

            // Update the last scale, since it changed
            _lastScale = scale;
        }
    }

    /// <summary>
    /// Finds what carries the local player along, by whose place the others are told where they are: the ferryman's
    /// boat or a lift.
    /// </summary>
    /// <param name="hero">The hero.</param>
    /// <param name="place">Where they are from it, or in the room if nothing carries them.</param>
    /// <returns>The number that every game has for it, or null if nothing carries them.</returns>
    private uint? FindCarrierUnder(HeroController hero, out Vector3 place) {
        place = hero.transform.position;
        if (TravelBoat.Carries(place, out var onBoat)) {
            place = onBoat;
            return TravelBoat.CarrierId;
        }

        if (_coopSave.FindLiftUnder(hero) is not { } lift) {
            return null;
        }

        place -= lift.Body.position;
        return lift.CarrierId;
    }

    /// <summary>
    /// Finds what carries another player along as it is in this game (see <see cref="FindCarrierUnder"/>).
    /// </summary>
    /// <param name="carrierId">The number that every game has for it.</param>
    /// <returns>What moves of it, or null if this game does not have it or does not know it yet.</returns>
    private Transform? FindCarrier(uint carrierId) =>
        carrierId == TravelBoat.CarrierId ? TravelBoat.Here : _coopSave.FindLiftBody(carrierId);

    /// <summary>
    /// Callback method for the local player enters a scene. Used to network to the server that a scene is entered.
    /// </summary>
    private void OnEnterScene() {
        var sceneName = SceneManager.GetActiveScene().name;
        RoomsEntered++;

        Logger.Debug($"OnEnterScene, scene: {sceneName}");

        _lastScene = sceneName;

        // Set some default values for the packet variables in case we don't have a HeroController instance
        // This might happen when we are in a non-gameplay scene without the player
        var position = Vector2.Zero;
        var scale = Vector3.zero;
        ushort animationClipId = 0;

        // If we do have a HeroController instance, use its values
        if (HeroController.instance) {
            var transform = HeroController.instance.transform;
            var transformPos = transform.position;

            position = new Math_Vector2(transformPos.x, transformPos.y);
            scale = transform.localScale;
            animationClipId = (ushort) _animationManager.ClipOfArrival(
                global::GameManager.instance.GetEntryGateName()
            );
        }

        Logger.Debug($"Sending EnterScene packet");

        _netClient.UpdateManager.SetEnterSceneData(
            SceneUtil.GetCurrentSceneName(),
            position,
            scale.x > 0,
            animationClipId
        );

        // With the visit of the room that this game started, which the members take with the server's word of the room
        // the local player is in (see CoopSave.RoomVisits)
        _coopSave.TellStartedVisit();
    }

    /// <summary>
    /// Callback method for when a chat message is received.
    /// </summary>
    /// <param name="chatMessage">The ChatMessage packet data.</param>
    private void OnChatMessage(ChatMessage chatMessage) {
        // Convert &-codes to Unity Rich Text so the client renders colors/bold/italic.
        var text = ColorCodeParser.ParseToUnityRichText(chatMessage.Message);
        if (IsTypedByAPlayer(chatMessage.Message)) {
            UiManager.InternalChatBox.AddTypedMessage(text);
        } else {
            UiManager.InternalChatBox.AddMessage(text);
        }
    }

    /// <summary>
    /// Whether a line of the chat from the server is one that a player typed, which the server sends as
    /// "[name]: text" (ServerManager.OnChatMessage); any other is what the server says, which shows in gold.
    /// </summary>
    /// <param name="message">The line as the server sent it.</param>
    private bool IsTypedByAPlayer(string message) {
        if (message.StartsWith($"[{_username}]: ", StringComparison.Ordinal)) {
            return true;
        }

        foreach (var player in _playerData.Values) {
            if (message.StartsWith($"[{player.Username}]: ", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Callback method for when a player setting update is received.
    /// </summary>
    /// <param name="settingUpdate">The <see cref="ClientPlayerSettingUpdate"/> packet data.</param>
    private void OnPlayerSettingUpdate(ClientPlayerSettingUpdate settingUpdate) {
        // Each update says all of a player's settings, numbered: one that was lost and came again may arrive after a
        // newer one, which said all of it already
        if (settingUpdate.Self) {
            if (_selfSettingVersion is { } taken && (short) (settingUpdate.Version - taken) <= 0) {
                return;
            }

            _selfSettingVersion = settingUpdate.Version;
            if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
                _playerManager.OnPlayerTeamUpdate(true, settingUpdate.Team);
            }

            return;
        }

        var id = settingUpdate.Id;
        if (_settingVersions.TryGetValue(id, out var last) && (short) (settingUpdate.Version - last) <= 0) {
            return;
        }

        _settingVersions[id] = settingUpdate.Version;

        if (!_playerData.TryGetValue(id, out var playerData)) {
            // Taken in when their arrival comes, which a lost packet may bring after this
            _settingsBeforeArrival[id] = settingUpdate;
            return;
        }

        ApplySettings(playerData, settingUpdate);
    }

    /// <summary>
    /// Takes in the settings of another player that an update says, doing nothing again for those that did not change.
    /// A team counts only while the server has teams: the server keeps the team that a player had when they were
    /// switched off, which every update of the player's other settings says again.
    /// </summary>
    /// <param name="playerData">The player.</param>
    /// <param name="settingUpdate">The update.</param>
    private void ApplySettings(ClientPlayerData playerData, ClientPlayerSettingUpdate settingUpdate) {
        var id = playerData.Id;
        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Team) && _serverSettings.TeamsEnabled
            && playerData.Team != settingUpdate.Team) {
            _playerManager.OnPlayerTeamUpdate(false, settingUpdate.Team, id);
        }

        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Skin) && playerData.Skin != settingUpdate.Skin) {
            _playerManager.OnPlayerSkinUpdate(id, settingUpdate.Skin);
        }

        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Crest)
            && playerData.CrestType != settingUpdate.CrestType) {
            Logger.Info($"Received crest update for player: {id}, {settingUpdate.CrestType}");
            playerData.CrestType = settingUpdate.CrestType;
        }
    }

    /// <summary>
    /// A member left the lobby this player is in. When that is the host of the game joined through it, their game is
    /// gone, which their server says in a message of its own as it closes - a message that once never came, while
    /// this game went on as if connected (USER 10-22 "离开并没有正常断开连接"). Steam says so whichever way their game
    /// went, a crash among them.
    ///
    /// Not believed on its own, though: Steam once said the host left while her game went on sending and taking
    /// everything as before, and she never left the lobby (USER 10-25 "明明刚才还有看到我朋友在动，下一秒就断开连接了").
    /// A game that is gone stops sending, so the game they hosted is over once nothing more comes from it.
    /// </summary>
    /// <param name="lobby">The lobby.</param>
    /// <param name="member">The member who left.</param>
    private void OnLobbyMemberLeft(CSteamID lobby, CSteamID member) {
        if (!_netClient.IsConnected || _hostSteamId == 0 || member.m_SteamID != _hostSteamId ||
            lobby != _connectionLobby || _watchingHostLeft) {
            return;
        }

        Logger.Info(
            $"Steam says the host ({_hostSteamId}) left the Steam lobby {lobby}; the game they hosted is taken as " +
            $"over if nothing comes from them for {HostLeftQuietSeconds:F0}s"
        );
        _watchingHostLeft = true;
        MonoBehaviourUtil.Instance.StartCoroutine(WatchHostAfterLeaving(lobby, _hostSteamId));
    }

    /// <summary>
    /// Ends the game joined through a lobby that Steam says its host left, once nothing has come from the host for
    /// <see cref="HostLeftQuietSeconds"/>, or lets it go on if their game goes on sending.
    /// </summary>
    /// <param name="lobby">The lobby.</param>
    /// <param name="host">The Steam ID of its host.</param>
    private System.Collections.IEnumerator WatchHostAfterLeaving(CSteamID lobby, ulong host) {
        var watchUntil = Time.realtimeSinceStartup + HostLeftWatchSeconds;
        try {
            while (Time.realtimeSinceStartup < watchUntil) {
                // Ended some other way meanwhile, like by the goodbye of the host's server
                if (!_netClient.IsConnected || _hostSteamId != host || _connectionLobby != lobby) {
                    yield break;
                }

                var quiet = _netClient.UpdateManager.QuietSeconds;
                if (quiet >= HostLeftQuietSeconds) {
                    Logger.Info(
                        $"Nothing has come from the host for {quiet:F1}s since Steam said they left the Steam lobby " +
                        $"{lobby}, so the game they hosted is over"
                    );
                    UiManager.InternalChatBox.AddMessage(Lang.Pick(
                        "You are disconnected from the server (the host left)",
                        "你和服务器断开了（房主离开了）"
                    ));

                    _uiManager.ReturnToMainMenuFromGame();

                    // Kept as the last room, as for a lost link: a host whose game closed said so before it went
                    // (OnDisconnect), and one whose game crashed is found again in the lobby that it opens anew
                    _connectionLost = true;

                    // As for a server that closes: the host's game knows already
                    InternalDisconnect();
                    yield break;
                }

                yield return null;
            }

            Logger.Info(
                $"Steam said the host left the Steam lobby {lobby}, but their game went on sending for " +
                $"{HostLeftWatchSeconds:F0}s, so this game goes on with it"
            );
        } finally {
            _watchingHostLeft = false;
        }
    }

    /// <summary>
    /// Callback method for when the net client is timed out.
    /// </summary>
    private void OnTimeout() {
        if (!_netClient.IsConnected) {
            return;
        }

        Logger.Info("Connection to server timed out, moving to main menu");

        _uiManager.ReturnToMainMenuFromGame();

        UiManager.InternalChatBox.AddMessage(Lang.Pick(
            "You are disconnected from the server (server timed out)",
            "你和服务器断开了（服务器超时）"
        ));

        _connectionLost = true;
        Disconnect();
    }

    /// <summary>
    /// Callback method for when the equipped crest is changed. Used to network the new crest to the server.
    /// </summary>
    /// <param name="orig">The original method as an action.</param>
    /// <param name="crestId">The new crest ID as a string.</param>
    private void OnSetEquippedCrest(Action<string> orig, string crestId) {
        if (!_netClient.IsConnected) {
            orig(crestId);
            return;
        }

        // Store the currently used crest ID before the original method is executed
        var currentCrestId = PlayerData.instance.CurrentCrestID;

        // Execute original method
        orig(crestId);

        // If the crest ID is the same as the one we had equipped, we don't need to network anything to the server
        if (currentCrestId == crestId) {
            return;
        }

        Logger.Info($"Player's Crest has changed from '{currentCrestId}' to '{crestId}', networking to server");

        var crestType = CrestTypeExt.FromInternal(crestId);
        _sentCrestId = crestId;
        _sentCrestType = crestType;
        SendPlayerSettings();
    }

    /// <summary>
    /// Sends the crest of the local player when it is not the one last sent, whatever changed it. Equipping a crest is
    /// sent as it happens (<see cref="OnSetEquippedCrest"/>), but the game also changes the crest without equipping
    /// one. A save in the room where the player takes their clothes back, before the fight there is won, puts them
    /// back in what the prison left them (PlayerData.OnBeforeSave), and a death saves. So two players who died in that
    /// fight came back to the bench without their clothes, each seeing the other still in theirs - and a grab of the
    /// clothes waits only for the members it sees without theirs, so the next grabs did not wait for each other.
    /// </summary>
    private void SendChangedCrest() {
        var crestId = PlayerData.instance?.CurrentCrestID;
        if (string.IsNullOrEmpty(crestId) || crestId == _sentCrestId) {
            return;
        }

        var sentCrestId = _sentCrestId;
        _sentCrestId = crestId;

        try {
            var crestType = CrestTypeExt.FromInternal(crestId!);
            Logger.Info(sentCrestId == null
                ? $"Player's Crest is '{crestId}', the first sent since connecting, networking to server"
                : $"Player's Crest is '{crestId}' rather than '{sentCrestId}', the one last sent, with no crest " +
                  "equipped to change it, networking to server"
            );
            _sentCrestType = crestType;
            SendPlayerSettings();
        } catch (InvalidOperationException e) {
            Logger.Warn($"Could not send the crest '{crestId}': {e.Message}");
        }
    }

    #endregion

    #region IClientManager methods

    /// <inheritdoc />
    public IClientPlayer? GetPlayer(ushort id) {
        return TryGetPlayer(id, out var player) ? player : null;
    }

    /// <inheritdoc />
    public bool TryGetPlayer(ushort id, out IClientPlayer? player) {
        var found = _playerData.TryGetValue(id, out var playerData);
        player = playerData;

        return found;
    }

    #endregion
}
