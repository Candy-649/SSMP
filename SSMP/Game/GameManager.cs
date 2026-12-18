using SSMP.Game.Client;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMP.Ui;
using SSMP.Ui.Component;
using SSMP.Ui.Resources;
using SSMP.Util;

namespace SSMP.Game;

/// <summary>
/// Instantiates all necessary classes to start multiplayer activities.
/// </summary>
internal class GameManager {
    /// <summary>
    /// The UI manager instance for the mod.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The client manager instance for the mod.
    /// </summary>
    private readonly ClientManager _clientManager;

    /// <summary>
    /// The server manager instance for the mod.
    /// </summary>
    private readonly ModServerManager _serverManager;

    /// <summary>
    /// The server of this game, which runs while its player hosts.
    /// </summary>
    private readonly NetServer _netServer;

    /// <summary>
    /// The connection of this game to a server, its own or another player's.
    /// </summary>
    private readonly NetClient _netClient;
    
    /// <summary>
    /// Constructs this GameManager instance by instantiating all other necessary classes.
    /// </summary>
    public GameManager() {
        var modSettings = ModSettings.Load();

        var packetManager = new PacketManager();

        var netClient = new NetClient(packetManager);
        _netClient = netClient;
        var netServer = new NetServer(packetManager);
        _netServer = netServer;

        var clientServerSettings = new ServerSettings();
        if (modSettings.ServerSettings == null) {
            modSettings.ServerSettings = new ServerSettings();
        }
        var serverServerSettings = modSettings.ServerSettings;

        _uiManager = new UiManager(
            modSettings,
            netClient
        );

        _serverManager = new ModServerManager(
            netServer,
            packetManager,
            serverServerSettings,
            _uiManager,
            modSettings
        );

        _clientManager = new ClientManager(
            netClient,
            packetManager,
            _uiManager,
            clientServerSettings,
            modSettings
        );
    }

    /// <summary>
    /// Initialize all the managers and static utilities, each part on its own, so that one that throws leaves the
    /// others set up (see <see cref="PartSteps"/>).
    /// </summary>
    public void Initialize() {
        PartSteps.Run("start running things on the main thread", ThreadUtil.Instantiate);

        PartSteps.Run("load the textures", TextureManager.LoadTextures);

        // Initialize Steam if available
        PartSteps.Run("start Steam", () => {
            if (!SteamManager.Initialize()) {
                return;
            }

            // Hook lobby cleanup to UI's stop request (explicit user action), NOT ServerShutdownEvent
            // ServerShutdownEvent fires on server restarts too, which would prematurely clean up lobbies
            _uiManager.RequestServerStopHostEvent += () => {
                SteamManager.LeaveLobby();
                // Also close MMS lobby registration if any (for public Steam lobbies)
                _uiManager.ConnectInterface.MmsClient.CloseLobby();
            };
        });

        PartSteps.Run("set up the menus", _uiManager.Initialize);

        // The player who hosts sees how much the client that loses the most of what it sends to their server loses,
        // since their own game is linked to its own server. On its own as well: it goes to a part of the menus that
        // is made in their set-up, which is not there if that threw before it
        PartSteps.Run(
            "show the loss of the hosted server",
            () => _uiManager.SetHostedLoss(() => _netServer.IsStarted ? _netServer.WorstLossShare() : null)
        );
        PartSteps.Run("set up hosting", _serverManager.Initialize);
        PartSteps.Run("set up the client", () => _clientManager.Initialize(_serverManager));

        // The choices that the host of a server makes for everyone in it, such as how tough enemies get with more
        // players: changed on the settings page by the host while their server runs, or for a server of their own
        // while not connected, and seen there by everyone else connected
        PartSteps.Run("link the page of the room's settings", () => _uiManager.ConnectInterface.SetRoomSettings(
            new RoomSettingsLink(
                _clientManager.ServerSettings,
                () => _serverManager.IsRunning,
                () => _netClient.IsConnected,
                _serverManager.OnUpdateServerSettings
            )
        ));
    }

    /// <summary>
    /// Shuts down the game manager and all its subsystems.
    /// </summary>
    public void Shutdown() {
        Logging.Logger.Info("GameManager: Shutting down...");

        // Each step on its own, so that one that fails does not keep the ones after it from running: Steam is let go
        // last, and only once nothing is left asking it anything (SteamRelayRecorder)

        // Stop client first to disconnect from any server
        PartSteps.Run("disconnect from the server while shutting down", () => _clientManager.Disconnect());

        // Stop server if hosting
        PartSteps.Run("stop the server while shutting down", () => _serverManager.Stop());

        // Clean up Steam if initialized
        if (SteamManager.IsInitialized) {
            PartSteps.Run("let Steam go while shutting down", SteamManager.Shutdown);
        }
    }
}
