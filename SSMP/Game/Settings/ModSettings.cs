using System.IO;
using Newtonsoft.Json;
using SSMP.Serialization;
using SSMP.Ui.Menu;
using SSMP.Util;

namespace SSMP.Game.Settings;

/// <summary>
/// Settings class that stores user preferences.
/// </summary>
internal class ModSettings {
    /// <summary>
    /// The name of the file containing the mod settings.
    /// </summary>
    private const string ModSettingsFileName = "modsettings.json";

    /// <summary>
    /// Event triggered whenever any of the mod settings are changed.
    /// </summary>
    public event System.Action<string>? ChangedEvent;
    
    /// <summary>
    /// The authentication key for the user.
    /// </summary>
    public string? AuthKey { get; set; }

    /// <summary>
    /// The keybinds for SSMP.
    /// </summary>
    [JsonConverter(typeof(PlayerActionSetConverter))]
    public Keybinds Keybinds { get; } = new();

    /// <summary>
    /// The last used address to join a server.
    /// </summary>
    public string ConnectAddress {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ConnectAddress));
        }
    } = "";

    /// <summary>
    /// The last used port to join a server.
    /// </summary>
    public int ConnectPort {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ConnectPort));
        }
    } = -1;

    /// <summary>
    /// The last used username to join a server.
    /// </summary>
    public string Username {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(Username));
        }
    } = "";

    /// <summary>
    /// Whether to display a UI element for the ping.
    /// </summary>
    public bool DisplayPing {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(DisplayPing));
        }
    } = true;

    /// <summary>
    /// Whether to draw this player's own name heavier than it is drawn otherwise.
    ///
    /// Both this and <see cref="ColourOwnName"/> touch only the name over this player's own head, and only on this
    /// machine. Nothing about them is sent anywhere: how one player picks themselves out of a fight is no business
    /// of the other's, and the two do not have to agree.
    /// </summary>
    public bool BoldOwnName {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(BoldOwnName));
        }
    } = true;

    /// <summary>
    /// Whether to draw this player's own name in <see cref="OwnNameColour"/> instead of white.
    /// </summary>
    public bool ColourOwnName {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ColourOwnName));
        }
    } = true;

    /// <summary>
    /// What colour to draw this player's own name in: yellow, green, cyan, orange or red.
    ///
    /// A word rather than a number, so that it can be read and changed in this file by hand. Chosen rather than
    /// handed out by joining order, because a colour that moves is worse than no colour: a player who has learnt to
    /// follow one has to learn again every time it changes.
    /// </summary>
    public string OwnNameColour {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(OwnNameColour));
        }
    } = "yellow";

    /// <summary>
    /// Whether to draw an outline in <see cref="OwnNameColour"/> around this player's own head on the map, which is
    /// otherwise the same icon as everyone else's. Only on this machine, like the name settings.
    /// </summary>
    public bool OutlineOwnMapIcon {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(OutlineOwnMapIcon));
        }
    } = true;

    /// <summary>
    /// Whether to draw an outline in <see cref="OwnNameColour"/> around this player's own hero in a fight with another
    /// player on the screen (Game.Client.FightOutline), where every player's hero is the same Hornet. Only on this
    /// machine, like the name settings.
    /// </summary>
    public bool OutlineOwnHeroInFights {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(OutlineOwnHeroInFights));
        }
    } = true;

    /// <summary>
    /// Whether this player's own colour - of their name, where they colour it, and of their outlines, of their head on
    /// the map and of their hero in fights - is the colour they chose for their cloak in Player Color, another mod,
    /// rather than <see cref="OwnNameColour"/>, which it stays while they keep the cloak's own colour. Offered only
    /// where Player Color is installed (USER 10-25: "好想玩联机那个高光跟随player color的颜色呀", then of the name:
    /// "还有名字颜色没有跟随皮肤"). Kept in the file under the name it had while it was the outlines' alone.
    /// </summary>
    [JsonProperty("OutlineInCloakColour")]
    public bool ColourFromCloak {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ColourFromCloak));
        }
    }

    /// <summary>
    /// Whether to draw the health bars of creatures that were hurt: above their heads, and along the bottom of the
    /// screen for a boss (see Ui.EnemyHealthBars). Only on this machine, like the name settings. Off unless a player
    /// switches them on, as the game itself has none (USER 10-13: 血条最好默认关).
    /// </summary>
    public bool ShowEnemyHealthBars {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(ShowEnemyHealthBars));
        }
    }

    /// <summary>
    /// How strongly what the tools and the silk skills of the other players let out is drawn on this machine: normal,
    /// faint or fainter (see Animation.Effects.TeammateEffects). A word rather than a number, like
    /// <see cref="OwnNameColour"/>.
    /// </summary>
    public string TeammateEffects {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(TeammateEffects));
        }
    } = "normal";

    /// <summary>
    /// What this player's own slashes are drawn from (Game.Client.Skin.SlashSkin): empty for the skin that Hornet wears,
    /// "*" for the game's own art, or else the name of the folder of a skin of Silksong Customizer. Only the look of
    /// this player's own slashes, which the other players see if they have the same skin.
    /// </summary>
    public string SlashSkin {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangedEvent?.Invoke(nameof(SlashSkin));
        }
    } = "";

    /// <summary>
    /// The last used server settings in a hosted server.
    /// </summary>
    public ServerSettings? ServerSettings { get; set; }

    /// <summary>
    /// The settings for the MatchMaking Server (MMS).
    /// </summary>
    public MmsSettings MmsSettings { get; set; } = new();

    /// <summary>
    /// The game that this player joined and lost the connection to, which the multiplayer menu offers to go back to, or
    /// null.
    /// </summary>
    public LastRoom? LastRoom { get; set; }

    /// <summary>
    /// Load the mod settings from file or create a new instance.
    /// </summary>
    /// <returns>The mod settings instance.</returns>
    public static ModSettings Load() {
        var path = FileUtil.GetConfigPath();
        var filePath = Path.Combine(path, ModSettingsFileName);
        if (!Directory.Exists(path)) {
            return New();
        }

        // Try to load the mod settings from the file or construct a new instance if the util returns null
        var modSettings = FileUtil.LoadObjectFromJsonFile<ModSettings>(filePath);

        return modSettings ?? New();

        ModSettings New() {
            var newModSettings = new ModSettings();
            newModSettings.Save();
            return newModSettings;
        }
    }

    /// <summary>
    /// Save the mod settings to file.
    /// </summary>
    public void Save() {
        var path = FileUtil.GetConfigPath();
        var filePath = Path.Combine(path, ModSettingsFileName);

        if (!Directory.Exists(path)) {
            Directory.CreateDirectory(path);
        }

        FileUtil.WriteObjectToJsonFile(this, filePath);
    }
}
