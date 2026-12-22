using System.Collections.Generic;
using SSMP.Animation;
using SSMP.Game;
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
    /// <param name="carrier">What carries them along, which it is from (see PlayerUpdate.Carrier), or null for a
    /// position in the room.</param>
    public void UpdatePlayerPosition(Vector2 position, uint? carrier) {
        lock (Lock) {
            FindOrCreatePlayerUpdate().SetPosition(position, carrier);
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
    /// How many updates of a two-player save were added to a packet, but for those that were taken back (see
    /// <see cref="TakeBackCoopSaveUpdates"/>).
    /// </summary>
    public int CoopSaveUpdatesSet { get; private set; }

    /// <summary>
    /// The number that the last of what happens in the world of this game that it queued got (see
    /// <see cref="IMadeInOrder"/>).
    /// </summary>
    private uint _madeOrder;

    /// <summary>
    /// Keeps the next place in the order of what happens in the world of this game (see <see cref="IMadeInOrder"/>) for
    /// a word that is still to come, until it is disposed: what is queued meanwhile goes behind it, and in no packet
    /// before it. A blow is told once it is through, with what it took and what it rolled, and what it set off, its
    /// steps, its breaks and its death, is told as it comes: before, that went first, and each game took a blow after
    /// what the blow had done (USER 12-22 "改吧", of "先说'砍中了'，再说它做了什么").
    /// </summary>
    public PlaceInOrder KeepPlace() {
        lock (Lock) {
            HoldPacket();
            return new PlaceInOrder(this, ++_madeOrder);
        }
    }

    /// <summary>
    /// A place kept in the order of what happens in the world of this game (see <see cref="KeepPlace"/>).
    /// </summary>
    public sealed class PlaceInOrder : System.IDisposable {
        private readonly ClientUpdateManager _words;

        /// <summary>
        /// The number of the place.
        /// </summary>
        public uint Order { get; }

        public PlaceInOrder(ClientUpdateManager words, uint order) {
            _words = words;
            Order = order;
        }

        /// <inheritdoc />
        public void Dispose() => _words.LetGoOfPacket();
    }

    /// <summary>
    /// Adds what happens in the world of this game to the current packet, numbered among all of it that this game
    /// queued, whatever its kind (see <see cref="IMadeInOrder"/>).
    /// </summary>
    /// <param name="packetId">The ID of its kind.</param>
    /// <param name="update">What happens.</param>
    /// <param name="place">The place that was kept for it, or null for the next one.</param>
    public void QueueInOrder<T>(ServerUpdatePacketId packetId, T update, PlaceInOrder? place = null)
        where T : IMadeInOrder, new() {
        lock (Lock) {
            update.Order = place?.Order ?? ++_madeOrder;
            GetOrCreateCollection<T>(packetId).DataInstances.Add(update);
        }
    }

    /// <summary>
    /// Add an update of a two-player save for another player to the current packet.
    /// </summary>
    /// <param name="update">The update of the two-player save.</param>
    public void SetCoopSaveUpdate(CoopSaveUpdate update) {
        lock (Lock) {
            QueueInOrder(ServerUpdatePacketId.CoopSaveUpdate, update);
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
