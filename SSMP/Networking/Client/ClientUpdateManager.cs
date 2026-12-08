using System.Linq;
using SSMP.Animation;
using SSMP.Game;
using SSMP.Game.Settings;
using SSMP.Internals;
using SSMP.Math;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;

namespace SSMP.Networking.Client;

/// <summary>
/// Specialization of <see cref="UpdateManager{TOutgoing,TPacketId}"/> for client to server packet sending.
/// </summary>
internal class ClientUpdateManager : UpdateManager<ServerUpdatePacket, ServerUpdatePacketId> {
    internal volatile DirectJoinDiagnostics? DirectJoin;
    internal volatile bool RestoringQuickWorld;
    internal volatile bool SupportsRoomTargets;

    /// <inheritdoc />
    protected override int RenewalHoldMs => 8000;

    /// <inheritdoc />
    protected override int LossRenewalWaitMs => 1000;

    /// <inheritdoc />
    public override void ResendReliableData(ServerUpdatePacket lostPacket) {
        // Transports with built-in reliability (e.g., the Steam relay) don't need app-level resending
        if (!RequiresReliability) {
            return;
        }

        lock (Lock) {
            CurrentUpdatePacket.SetLostReliableData(lostPacket);
            DirectJoin?.NoteScheduledResend();
        }
    }

    /// <summary>
    /// Find an existing or create a new PlayerUpdate instance in the current update packet.
    /// </summary>
    /// <returns>The existing or new PlayerUpdate instance.</returns>
    private PlayerUpdate FindOrCreatePlayerUpdate() {
        if (!CurrentUpdatePacket.TryGetSendingPacketData(
                ServerUpdatePacketId.PlayerUpdate,
                out var packetData
            )) {
            packetData = new PlayerUpdate();
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerUpdate, packetData);
        }

        return (PlayerUpdate) packetData;
    }

    /// <summary>
    /// Get or create a packet data collection for the specified packet ID.
    /// </summary>
    private PacketDataCollection<T> GetOrCreateCollection<T>(ServerUpdatePacketId packetId)
        where T : IPacketData, new() {
        if (CurrentUpdatePacket.TryGetSendingPacketData(packetId, out var packetData)) {
            return (PacketDataCollection<T>) packetData;
        }

        var collection = new PacketDataCollection<T>();
        CurrentUpdatePacket.SetSendingPacketData(packetId, collection);
        return collection;
    }

    /// <summary>
    /// Send a slice packet immediately, bypassing the gameplay tick loop.
    /// </summary>
    /// <param name="chunkId">The ID of the chunk the slice belongs to.</param>
    /// <param name="sliceId">The ID of the slice within the chunk.</param>
    /// <param name="numSlices">The number of slices in the chunk.</param>
    /// <param name="data">The raw data in the slice as a byte array.</param>
    public void SetSliceData(byte chunkId, ushort sliceId, ushort numSlices, byte[] data) {
        var slicePacket = new ServerUpdatePacket();
        slicePacket.SetSendingPacketData(ServerUpdatePacketId.Slice, new SliceData {
            ChunkId = chunkId,
            SliceId = sliceId,
            NumSlices = numSlices,
            Data = data
        });
        SendSlicePacket(slicePacket);
    }

    /// <summary>
    /// Set slice acknowledgement data in the current packet.
    /// </summary>
    /// <param name="chunkId">The ID of the chunk the slice belongs to.</param>
    /// <param name="numSlices">The number of slices in the chunk.</param>
    /// <param name="acked">A boolean array containing whether a certain slice in the chunk was acknowledged.</param>
    public void SetSliceAckData(byte chunkId, ushort numSlices, bool[] acked) {
        var sliceAckData = new SliceAckData {
            ChunkId = chunkId,
            NumSlices = numSlices,
            Acked = acked
        };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.SliceAck, sliceAckData);
        }
    }

    /// <summary>
    /// Update the player position in the current packet.
    /// </summary>
    /// <param name="position">Vector2 representing the new position.</param>
    /// <param name="velocity">How fast the player goes there, in units a second.</param>
    public void UpdatePlayerPosition(Vector2 position, Vector2 velocity) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.AddUpdate(PlayerUpdateType.Position);
            playerUpdate.Position = position;
            playerUpdate.Velocity = velocity;
        }
    }

    /// <summary>
    /// Update the player scale in the current packet.
    /// </summary>
    /// <param name="scale">The boolean scale.</param>
    public void UpdatePlayerScale(bool scale) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.AddUpdate(PlayerUpdateType.Scale);
            playerUpdate.Scale = scale;
        }
    }

    /// <summary>
    /// Update the player map position in the current packet.
    /// </summary>
    /// <param name="mapPosition">Vector2 representing the new map position.</param>
    public void UpdatePlayerMapPosition(Vector2 mapPosition) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.AddUpdate(PlayerUpdateType.MapPosition);
            playerUpdate.MapPosition = mapPosition;
        }
    }

    /// <summary>
    /// Update whether the player has a map icon.
    /// </summary>
    /// <param name="hasIcon">Whether the player has a map icon.</param>
    public void UpdatePlayerMapIcon(bool hasIcon) {
        lock (Lock) {
            if (!CurrentUpdatePacket.TryGetSendingPacketData(
                    ServerUpdatePacketId.PlayerMapUpdate,
                    out var packetData
                )) {
                packetData = new PlayerMapUpdate();
                CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerMapUpdate, packetData);
            }

            ((PlayerMapUpdate) packetData).HasIcon = hasIcon;
        }
    }

    /// <summary>
    /// Update the player animation in the current packet.
    /// </summary>
    /// <param name="clip">The animation clip.</param>
    /// <param name="frame">The frame of the animation.</param>
    /// <param name="effectInfo">Byte array of effect info.</param>
    public void UpdatePlayerAnimation(AnimationClip clip, int frame = 0, byte[]? effectInfo = null) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.AddUpdate(PlayerUpdateType.Animation);
            playerUpdate.AnimationInfos.Add(
                new AnimationInfo {
                    ClipId = (ushort) clip,
                    Frame = (byte) frame,
                    EffectInfo = effectInfo
                }
            );
            RequestPromptSend();
        }
    }

    /// <summary>
    /// Update the player animation in the current packet for a clip change of the local player's character, with what
    /// the character plays from then on (see <see cref="PlayerUpdateType.ClipState"/>) in one go, so that the packet
    /// that carries the change also says that it is the newest.
    /// </summary>
    /// <param name="clip">The animation clip.</param>
    /// <param name="frame">The frame that the character starts it from.</param>
    /// <param name="effectInfo">Byte array of effect info.</param>
    /// <param name="clipChanges">How many clip changes were sent, this one included, counted round.</param>
    /// <param name="clipTime">How far into the clip that frame is, in milliseconds.</param>
    /// <param name="stateEffectInfo">The effect info said with what the character plays (see
    /// <see cref="PlayerUpdate.StateEffectInfo"/>).</param>
    public void UpdatePlayerClipChange(
        AnimationClip clip,
        byte frame,
        byte[]? effectInfo,
        ushort clipChanges,
        ushort clipTime,
        byte[]? stateEffectInfo
    ) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.AddUpdate(PlayerUpdateType.Animation);
            playerUpdate.AnimationInfos.Add(
                new AnimationInfo {
                    ClipId = (ushort) clip,
                    Frame = frame,
                    EffectInfo = effectInfo
                }
            );
            playerUpdate.SetClipState(clipChanges, (ushort) clip, clipTime, stateEffectInfo);
            RequestPromptSend();
        }
    }

    /// <summary>
    /// Says in the current packet what the local player's character plays now (see
    /// <see cref="PlayerUpdateType.ClipState"/>).
    /// </summary>
    /// <param name="clipChanges">How many clip changes were sent, counted round.</param>
    /// <param name="clip">The clip of the last of them.</param>
    /// <param name="clipTime">How far into it the character is, in milliseconds.</param>
    /// <param name="effectInfo">Its effect info, when what its effect sets holds while it plays.</param>
    public void UpdatePlayerClipState(ushort clipChanges, AnimationClip clip, ushort clipTime, byte[]? effectInfo) {
        lock (Lock) {
            FindOrCreatePlayerUpdate().SetClipState(clipChanges, (ushort) clip, clipTime, effectInfo);
        }
    }

    /// <summary>
    /// Set that the player has disconnected in the current packet.
    /// </summary>
    public void SetPlayerDisconnect() {
        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerDisconnect, new EmptyData());
        }
    }

    /// <summary>
    /// Set enter scene data in the current packet.
    /// </summary>
    /// <param name="sceneName">The name of the entered scene.</param>
    /// <param name="position">The position of the player.</param>
    /// <param name="scale">The scale of the player.</param>
    /// <param name="animationClipId">The animation clip ID of the player.</param>
    public void SetEnterSceneData(
        string sceneName,
        Vector2 position,
        bool scale,
        ushort animationClipId
    ) {
        var enterSceneData = new ServerPlayerEnterScene {
            NewSceneName = sceneName,
            Position = position,
            Scale = scale,
            AnimationClipId = animationClipId
        };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerEnterScene, enterSceneData);
        }
    }

    /// <summary>
    /// Set that the player has left the given scene in the current packet.
    /// </summary>
    /// <param name="sceneName">The name of the scene that the player left.</param>
    public void SetLeftScene(string sceneName) {
        var leaveSceneData = new ServerPlayerLeaveScene { SceneName = sceneName };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerLeaveScene, leaveSceneData);
        }
    }

    /// <summary>
    /// Asks to be told again who and what is in the room, in the current packet.
    /// </summary>
    public void SetSceneResyncRequest() {
        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(
                ServerUpdatePacketId.SceneResyncRequest,
                new ReliableEmptyData()
            );
        }
    }

    /// <summary>
    /// Set that the player rested at a bench or died, which respawns semi-persistent objects, in the current packet.
    /// </summary>
    public void SetSemiPersistentReset() {
        lock (Lock) {
            if (RestoringQuickWorld) {
                return;
            }
            CurrentUpdatePacket.SetSendingPacketData(
                ServerUpdatePacketId.SemiPersistentReset,
                new ReliableEmptyData()
            );
        }
    }

    /// <summary>
    /// Add the state of an arena in the current scene to the current packet.
    /// </summary>
    /// <param name="update">The state of the arena.</param>
    public void SetBattleSceneUpdate(BattleSceneUpdate update) {
        lock (Lock) {
            if (RestoringQuickWorld) {
                return;
            }
            var battleSceneUpdateCollection =
                GetOrCreateCollection<BattleSceneUpdate>(ServerUpdatePacketId.BattleSceneUpdate);
            battleSceneUpdateCollection.DataInstances.Add(update);
        }
    }

    /// <summary>
    /// Add something that happened in a room whose gates are closed by an FSM to the current packet.
    /// </summary>
    /// <param name="update">What happened in the room.</param>
    public void SetBossRoomUpdate(BossRoomUpdate update) {
        lock (Lock) {
            if (RestoringQuickWorld) {
                return;
            }
            var bossRoomUpdateCollection = GetOrCreateCollection<BossRoomUpdate>(ServerUpdatePacketId.BossRoomUpdate);
            bossRoomUpdateCollection.DataInstances.Add(update);
        }
    }

    /// <summary>
    /// How many updates of a two-player save were added to a packet, but for those that were taken back (see
    /// <see cref="TryTakeBackCoopSaveUpdates"/>).
    /// </summary>
    public int CoopSaveUpdatesSet { get; private set; }

    private uint _coopOrder;
    public uint CoopEventOrder => _coopOrder;

    /// <summary>
    /// Add an update of a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The update of the two-player save.</param>
    /// <param name="roomTargets">The room membership snapshot, or null for ordinary delivery.</param>
    public void SetCoopSaveUpdate(CoopSaveUpdate update, ushort[]? roomTargets = null) {
        lock (Lock) {
            if (RestoringQuickWorld && update.Kind != CoopSaveUpdateKind.QuickSession) {
                return;
            }
            CoopSaveUpdatesSet += QueueCoopEvent(ServerUpdatePacketId.CoopSaveUpdate, update, roomTargets);
        }
    }

    /// <summary>
    /// Takes the latest updates of a two-player save back, as a later one stands for them: those of them that are
    /// still in the current packet.
    /// </summary>
    /// <param name="count">How many of the latest.</param>
    /// <param name="expectedOrder">The event order before a replacement, including intervening hits.</param>
    public bool TryTakeBackCoopSaveUpdates(int count, uint expectedOrder) {
        lock (Lock) {
            if (_coopOrder != expectedOrder) {
                return false;
            }

            if (!CurrentUpdatePacket.TryGetSendingPacketData(ServerUpdatePacketId.CoopSaveUpdate, out var packetData)) {
                return true;
            }

            var updates = ((PacketDataCollection<CoopSaveUpdate>) packetData).DataInstances;
            var back = System.Math.Min(count, updates.Count);
            updates.RemoveRange(updates.Count - back, back);
            CoopSaveUpdatesSet -= back;
            return true;
        }
    }

    /// <summary>
    /// Add a hit in a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The hit.</param>
    /// <param name="roomTargets">The room membership snapshot, or null for ordinary delivery.</param>
    public void SetCoopHitUpdate(CoopHitUpdate update, ushort[]? roomTargets = null) {
        lock (Lock) {
            if (RestoringQuickWorld) {
                return;
            }
            QueueCoopEvent(ServerUpdatePacketId.CoopHitUpdate, update, roomTargets);
        }
    }

    private int QueueCoopEvent<T>(ServerUpdatePacketId id, T update, ushort[]? roomTargets) where T : CoopEvent, new() {
        if (roomTargets is { Length: 0 }) {
            return 0;
        }

        var collection = GetOrCreateCollection<T>(id).DataInstances;
        if (roomTargets == null) {
            update.Order = unchecked(++_coopOrder);
            collection.Add(update);
            return 1;
        }

        if (SupportsRoomTargets && roomTargets.Length > 1) {
            var routed = update.AddressedTo(roomTargets[0], roomTargets);
            routed.Order = unchecked(++_coopOrder);
            collection.Add(routed);
            return 1;
        }

        foreach (var target in roomTargets) {
            var routed = update.AddressedTo(target);
            routed.Order = unchecked(++_coopOrder);
            collection.Add(routed);
        }
        return roomTargets.Length;
    }

    /// <summary>
    /// Add a comparison of the state of the room in a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The comparison.</param>
    public void SetCoopCheckUpdate(CoopCheckUpdate update) {
        lock (Lock) {
            if (RestoringQuickWorld) {
                return;
            }
            var coopCheckUpdateCollection =
                GetOrCreateCollection<CoopCheckUpdate>(ServerUpdatePacketId.CoopCheckUpdate);
            coopCheckUpdateCollection.DataInstances.Add(update);
        }
    }

    /// <summary>
    /// Set a chat message in the current packet.
    /// </summary>
    /// <param name="message">The string message.</param>
    public void SetChatMessage(string message) {
        var chatMessage = new ChatMessage { Message = message };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.ChatMessage, chatMessage);
        }
    }

    /// <summary>
    /// Set server settings update.
    /// </summary>
    /// <param name="serverSettings">The server settings instance that contains the updated values.</param>
    public void SetServerSettingsUpdate(ServerSettings serverSettings) {
        var settingsUpdate = new ServerSettingsUpdate { ServerSettings = serverSettings };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.ServerSettings, settingsUpdate);
        }
    }

    /// <summary>
    /// Add a player setting update to the current packet.
    /// </summary>
    /// <param name="version">How many updates of the player's settings this game has sent, this one included.</param>
    /// <param name="skin">What the player wears through skin mods, as the text of a <c>SkinLook</c>, or null if
    /// that need not be sent.</param>
    /// <param name="crestType">The type of crest that the player has, or null if that need not be sent.</param>
    /// <param name="team">The team that the player would like to switch to, or null, if the team does not need to be
    /// updated.</param>
    public void AddPlayerSettingUpdate(
        ushort version,
        string? skin = null,
        CrestType? crestType = null,
        Team? team = null
    ) {
        if (!team.HasValue && skin == null && !crestType.HasValue) {
            return;
        }

        lock (Lock) {
            if (!CurrentUpdatePacket.TryGetSendingPacketData(
                    ServerUpdatePacketId.PlayerSetting,
                    out var packetData
                )) {
                packetData = new ServerPlayerSettingUpdate();
                CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerSetting, packetData);
            }

            var playerSettingUpdate = (ServerPlayerSettingUpdate) packetData;
            playerSettingUpdate.Version = version;

            if (team.HasValue) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Team);
                playerSettingUpdate.Team = team.Value;
            }

            if (skin != null) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Skin);
                playerSettingUpdate.Skin = skin;
            }

            if (crestType.HasValue) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Crest);
                playerSettingUpdate.CrestType = crestType.Value;
            }
        }
    }
}
