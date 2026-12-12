using System.Collections.Generic;
using System.Linq;
using SSMP.Animation;
using SSMP.Game;
using SSMP.Game.Client.Entity;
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
    public void UpdatePlayerPosition(Vector2 position) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Position);
            playerUpdate.Position = position;
        }
    }

    /// <summary>
    /// Update the player scale in the current packet.
    /// </summary>
    /// <param name="scale">The boolean scale.</param>
    public void UpdatePlayerScale(bool scale) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Scale);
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
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.MapPosition);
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
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Animation);
            playerUpdate.AnimationInfos.Add(
                new AnimationInfo {
                    ClipId = (ushort) clip,
                    Frame = (byte) frame,
                    EffectInfo = effectInfo
                }
            );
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
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Animation);
            playerUpdate.AnimationInfos.Add(
                new AnimationInfo {
                    ClipId = (ushort) clip,
                    Frame = frame,
                    EffectInfo = effectInfo
                }
            );
            playerUpdate.SetClipState(clipChanges, (ushort) clip, clipTime, stateEffectInfo);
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
    /// Set entity spawn data for an entity that spawned later in the scene.
    /// </summary>
    /// <param name="id">The ID of the entity.</param>
    /// <param name="spawningType">The type of the entity that spawned the new entity.</param>
    /// <param name="spawnedType">The type of the entity that was spawned.</param>
    /// <param name="position">Where it was made, or null for one that the room made (see EntitySpawn.Position).</param>
    public void SetEntitySpawn(ushort id, EntityType spawningType, EntityType spawnedType, Math.Vector3? position) {
        lock (Lock) {
            var entitySpawnCollection = GetOrCreateCollection<EntitySpawn>(ServerUpdatePacketId.EntitySpawn);
            entitySpawnCollection.DataInstances.Add(
                new EntitySpawn {
                    Id = id,
                    SpawningType = spawningType,
                    SpawnedType = spawnedType,
                    Position = position
                }
            );
        }
    }

    /// <summary>
    /// Find an existing or create a new EntityUpdate instance in the current update packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="packetId">The packet ID for the entity update type.</param>
    /// <typeparam name="T">The type of the entity update. Either <see cref="EntityUpdate"/> or
    /// <see cref="ReliableEntityUpdate"/>.</typeparam>
    /// <returns>The existing or new EntityUpdate instance.</returns>
    private T FindOrCreateEntityUpdate<T>(ushort entityId, ServerUpdatePacketId packetId)
        where T : BaseEntityUpdate, new() {
        var entityUpdateCollection = GetOrCreateCollection<T>(packetId);

        // Search for existing entity update, with a loop rather than a query: this runs for every creature that moves,
        // every frame, and the query made a closure and two iterators each time
        var dataInstances = entityUpdateCollection.DataInstances;
        for (var i = 0; i < dataInstances.Count; i++) {
            var existingUpdate = (T) dataInstances[i];
            if (existingUpdate.Id == entityId) {
                return existingUpdate;
            }
        }

        // Create new entity update
        var entityUpdate = new T { Id = entityId };
        entityUpdateCollection.DataInstances.Add(entityUpdate);
        return entityUpdate;
    }

    /// <summary>
    /// Update an entity's position in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="position">The new position of the entity.</param>
    public void UpdateEntityPosition(ushort entityId, Vector3 position) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Position);
            entityUpdate.Position = position;
        }
    }

    /// <summary>
    /// Update the angle of an entity as it turns in the current packet (see <see cref="EntityUpdateType.Rotation"/>).
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="rotation">The angle about its depth.</param>
    public void UpdateEntityRotation(ushort entityId, float rotation) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Rotation);
            entityUpdate.Rotation = rotation;
        }
    }

    /// <summary>
    /// Update how far the scene host has got through what the scene clients did to an entity before telling it.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="stamps">The number of the last thing the scene host has taken in of each scene client, and how far
    /// that client's knockbacks have pushed the entity, by the tag of that client's game.</param>
    public void UpdateEntityAnticipation(ushort entityId, IReadOnlyList<AnticipationReport> stamps) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Anticipation);
            entityUpdate.Anticipations.Clear();
            entityUpdate.Anticipations.AddRange(stamps);
        }
    }

    /// <summary>
    /// Update an entity's scale in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="scale">The scale data of the entity.</param>
    public void UpdateEntityScale(ushort entityId, EntityUpdate.ScaleData scale) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);

            // Added to a scale already waiting in this packet, not put in its place (ScaleData.TakeNewer), and into one
            // of the packet's own rather than the caller's
            if (entityUpdate.UpdateTypes.Add(EntityUpdateType.Scale)) {
                entityUpdate.Scale = new EntityUpdate.ScaleData();
            }

            entityUpdate.Scale.TakeNewer(scale);
        }
    }

    /// <summary>
    /// Update the clip that an entity started to play in the current packet, which goes reliably (see
    /// <see cref="ReliableEntityUpdate.AnimationId"/>).
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="animationId">The new animation ID of the entity.</param>
    /// <param name="animationWrapMode">The wrap mode of the animation of the entity.</param>
    public void UpdateEntityAnimation(ushort entityId, byte animationId, byte animationWrapMode) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Animation);
            entityUpdate.AnimationId = animationId;
            entityUpdate.AnimationWrapMode = animationWrapMode;
        }
    }

    /// <summary>
    /// Update whether an entity is active or not.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="isActive">Whether the entity is active or not.</param>
    public void UpdateEntityIsActive(ushort entityId, bool isActive) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Active);
            entityUpdate.IsActive = isActive;
        }
    }

    /// <summary>
    /// Add data to an entity's update in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="data">The entity network data to add.</param>
    public void AddEntityData(ushort entityId, EntityNetworkData data) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Data);
            entityUpdate.GenericData.Add(data);
        }
    }

    /// <summary>
    /// Add host entity FSM data to the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity.</param>
    /// <param name="data">The host FSM data to add.</param>
    public void AddEntityHostFsmData(ushort entityId, byte fsmIndex, EntityHostFsmData data) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.HostFsm);

            if (entityUpdate.HostFsmData.TryGetValue(fsmIndex, out var existingData)) {
                existingData.MergeData(data);
            } else {
                var pooledData = ObjectPool<EntityHostFsmData>.Get();
                pooledData.MergeData(data);
                entityUpdate.HostFsmData.Add(fsmIndex, pooledData);
            }
        }
    }

    /// <summary>
    /// Says in the current packet which looks show on the local player's character now (see
    /// <see cref="PlayerUpdateType.Looks"/>).
    /// </summary>
    /// <param name="stamp">Which update of the local player says them, counted round.</param>
    /// <param name="looks">The looks that show, or an empty list for none.</param>
    public void UpdatePlayerLooks(ushort stamp, List<LookInfo> looks) {
        lock (Lock) {
            FindOrCreatePlayerUpdate().SetLooks(stamp, looks);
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
    /// Set that the player rested at a bench or died, which respawns semi-persistent objects, in the current packet.
    /// </summary>
    public void SetSemiPersistentReset() {
        lock (Lock) {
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
            var bossRoomUpdateCollection = GetOrCreateCollection<BossRoomUpdate>(ServerUpdatePacketId.BossRoomUpdate);
            bossRoomUpdateCollection.DataInstances.Add(update);
        }
    }

    /// <summary>
    /// The number that the last update of a co-op save or hit that this game queued got (see
    /// <see cref="CoopSaveUpdate.Order"/>).
    /// </summary>
    private uint _coopOrder;

    /// <summary>
    /// How many updates of a two-player save were added to a packet, but for those that were taken back (see
    /// <see cref="TakeBackCoopSaveUpdates"/>).
    /// </summary>
    public int CoopSaveUpdatesSet { get; private set; }

    /// <summary>
    /// Add an update of a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The update of the two-player save.</param>
    public void SetCoopSaveUpdate(CoopSaveUpdate update) {
        lock (Lock) {
            var coopSaveUpdateCollection = GetOrCreateCollection<CoopSaveUpdate>(ServerUpdatePacketId.CoopSaveUpdate);
            update.Order = ++_coopOrder;
            coopSaveUpdateCollection.DataInstances.Add(update);
            CoopSaveUpdatesSet++;
        }
    }

    /// <summary>
    /// Takes the latest updates of a two-player save back, as a later one stands for them: those of them that are
    /// still in the current packet.
    /// </summary>
    /// <param name="count">How many of the latest.</param>
    public void TakeBackCoopSaveUpdates(int count) {
        lock (Lock) {
            if (!CurrentUpdatePacket.TryGetSendingPacketData(ServerUpdatePacketId.CoopSaveUpdate, out var packetData)) {
                return;
            }

            var updates = ((PacketDataCollection<CoopSaveUpdate>) packetData).DataInstances;
            var back = System.Math.Min(count, updates.Count);
            updates.RemoveRange(updates.Count - back, back);
            CoopSaveUpdatesSet -= back;
        }
    }

    /// <summary>
    /// Add a hit in a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The hit.</param>
    public void SetCoopHitUpdate(CoopHitUpdate update) {
        lock (Lock) {
            var coopHitUpdateCollection = GetOrCreateCollection<CoopHitUpdate>(ServerUpdatePacketId.CoopHitUpdate);
            update.Order = ++_coopOrder;
            coopHitUpdateCollection.DataInstances.Add(update);
        }
    }

    /// <summary>
    /// Add a comparison of the state of the room in a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The comparison.</param>
    public void SetCoopCheckUpdate(CoopCheckUpdate update) {
        lock (Lock) {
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
