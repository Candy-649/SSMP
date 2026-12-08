using SSMP.Animation;
using SSMP.Api.Server;
using SSMP.Game.Server.Auth;
using SSMP.Internals;
using SSMP.Math;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server;

/// <inheritdoc />
internal class ServerPlayerData : IServerPlayer {
    private long _entryOrder = long.MinValue;
    private long _positionOrder = long.MinValue;
    private long _scaleOrder = long.MinValue;
    private long _mapPositionOrder = long.MinValue;
    private long _mapIconOrder = long.MinValue;

    internal void ResetSpatialState() {
        _entryOrder = _positionOrder = _scaleOrder = _mapPositionOrder = _mapIconOrder = long.MinValue;
        Position = MapPosition = null;
        Scale = false;
    }

    internal bool EnterScene(ServerPlayerEnterScene entry, out PlayerUpdateType superseded) {
        superseded = PlayerUpdateType.None;
        RoomsEntered++;
        var order = entry.OriginalOrder;
        if (order <= _entryOrder) return false;
        _entryOrder = order;
        CurrentScene = entry.NewSceneName;
        if (order >= _positionOrder) {
            superseded |= PlayerUpdateType.Position;
            Position = entry.Position;
            _positionOrder = order;
        }
        if (order >= _scaleOrder) {
            superseded |= PlayerUpdateType.Scale;
            Scale = entry.Scale;
            _scaleOrder = order;
        }
        if (order > _mapPositionOrder) {
            superseded |= PlayerUpdateType.MapPosition;
            MapPosition = null;
        }
        AnimationId = entry.AnimationClipId;
        DiedForGood = Down = false;
        return true;
    }

    internal bool ApplyMapIcon(PlayerMapUpdate icon) {
        if (icon.OriginalOrder <= _mapIconOrder) return false;
        _mapIconOrder = icon.OriginalOrder;
        HasMapIcon = icon.HasIcon;
        return true;
    }

    internal PlayerUpdateType ApplyUpdate(PlayerUpdate update) {
        var fields = PlayerUpdateType.None;
        var order = update.ReceivedOrder;
        if (update.HasUpdate(PlayerUpdateType.Position) && order > _positionOrder) {
            Position = update.Position;
            _positionOrder = order;
            fields |= PlayerUpdateType.Position;
        }
        if (update.HasUpdate(PlayerUpdateType.Scale) && order > _scaleOrder) {
            Scale = update.Scale;
            _scaleOrder = order;
            fields |= PlayerUpdateType.Scale;
        }
        if (update.HasUpdate(PlayerUpdateType.MapPosition) && order >= _entryOrder && order > _mapPositionOrder) {
            MapPosition = update.MapPosition;
            _mapPositionOrder = order;
            fields |= PlayerUpdateType.MapPosition;
        }

        // Find the last animation clip that is not a custom clip to set as the players animation ID
        // Since that is the last clip that the player updated
        if (update.HasUpdate(PlayerUpdateType.Animation) && update.AnimationInfos.Count > 0) {
            fields |= PlayerUpdateType.Animation;
            var animationInfos = update.AnimationInfos;
            for (var i = animationInfos.Count - 1; i >= 0; i--) {
                var clipId = animationInfos[i].ClipId;
                if (clipId < (ushort) AnimationClip.DashEnd) {
                    AnimationId = clipId;
                    break;
                }
            }
        }

        if (update.HasUpdate(PlayerUpdateType.ClipState)) {
            fields |= PlayerUpdateType.ClipState;
        }

        return fields;
    }

    /// <inheritdoc />
    public ushort Id { get; }

    /// <inheritdoc />
    public string UniqueClientIdentifier { get; }

    /// <inheritdoc />
    public string AuthKey { get; }

    /// <inheritdoc />
    public bool IsAuthorized => _authorizedList.Contains(AuthKey);

    /// <inheritdoc />
    public string Username { get; }

    /// <inheritdoc />
    public string CurrentScene { get; set; }

    /// <inheritdoc />
    public Vector2? Position { get; set; }

    /// <inheritdoc />
    public bool Scale { get; set; }

    /// <inheritdoc />
    public bool HasMapIcon { get; set; }

    /// <inheritdoc />
    public Vector2? MapPosition { get; set; }

    /// <inheritdoc />
    public ushort AnimationId { get; set; }

    /// <inheritdoc />
    public Team Team { get; set; } = Team.None;

    /// <inheritdoc />
    public string Skin { get; set; } = "";

    /// <inheritdoc />
    public CrestType CrestType { get; set; } = CrestType.Hunter;

    /// <summary>
    /// The number of the last update of their settings taken in from this player's game, or null before the first.
    /// </summary>
    public ushort? SettingUpdateTaken { get; set; }
    
    /// <summary>
    /// Whether this player is the host of their current scene.
    /// </summary>
    public bool IsSceneHost { get; set; }

    /// <summary>
    /// Whether this player died for good in their current scene, with nobody left standing to pull them up: their
    /// game is on its way to where it brings them back, and runs nothing of the room any more
    /// (see ServerManager.MarkDiedForGood). Until they come into a scene again.
    /// </summary>
    public bool DiedForGood { get; set; }

    /// <summary>
    /// Whether this player lies in their cocoon, waiting to be pulled back up, as their game last said
    /// (CoopSaveUpdateKind.RescueOffer, RescueStoodUp and RescueEnd). Until they come into a scene again.
    /// </summary>
    public bool Down { get; set; }

    internal ulong RescueKey { get; set; }

    /// <summary>
    /// How many times this player came into a scene since they connected, which their game counts the same way: what
    /// it says of a room it was in goes by it (see ServerManager.OnCoopSaveUpdate).
    /// </summary>
    public uint RoomsEntered { get; set; }

    /// <summary>
    /// Reference of the authorized list for checking whether this player is authorized.
    /// </summary>
    private readonly AuthKeyList _authorizedList;

    /// <summary>
    /// Constructs new server player data given ID, name, auth key and reference of authorized list.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="uniqueClientIdentifier">The SteamID or IP Address of the client as a string.</param>
    /// <param name="username">The username of the player.</param>
    /// <param name="authKey">The authentication key of the player.</param>
    /// <param name="authorizedList">A reference to the authorized list of the server.</param>
    public ServerPlayerData(
        ushort id,
        string uniqueClientIdentifier,
        string username,
        string authKey,
        AuthKeyList authorizedList
    ) {
        Id = id;
        UniqueClientIdentifier = uniqueClientIdentifier;
        Username = username;
        AuthKey = authKey;

        CurrentScene = "";

        _authorizedList = authorizedList;
    }
}
