using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The water that rises after the players (see <see cref="RisingWater"/>) waits for every player to be in the room, as
/// a boss does. A player who came through the door a few seconds after the one before came into it where it had risen
/// past the door. The one who waits can go on: it starts once the last of them is in, wherever the others are by then,
/// and in every game at once (see CoopSave.LavaChase).
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The state machine whose start of the water waits for the other players, or null.
    /// </summary>
    private Fsm? _heldWater;

    /// <summary>
    /// When the players next hear that the water waits.
    /// </summary>
    private float _nextWaterNoticeTime;

    /// <summary>
    /// Holds back the start of the water until every player is in the room.
    /// </summary>
    /// <returns>Whether the event is held back.</returns>
    private bool TryHoldWater(Fsm fsm, string eventName) {
        if (eventName != RisingWater.StartEventName || !RisingWater.WaitsToStart(fsm) || IsEveryoneInScene()) {
            return false;
        }

        if (_heldWater != fsm) {
            _heldWater = fsm;
            _nextWaterNoticeTime = Time.unscaledTime + StoryNoticeDelay;
            Logger.Info($"Holding back the water '{GetPath(fsm)}' until every player is in the room");
        }

        return true;
    }

    /// <summary>
    /// Starts the water that waited once every player is in the room, and tells the players while it waits.
    /// </summary>
    private void ReleaseHeldWater() {
        if (_heldWater is not { } fsm) {
            return;
        }

        if (fsm.GameObject == null || !RisingWater.WaitsToStart(fsm)) {
            _heldWater = null;
            return;
        }

        if (!IsEveryoneInScene()) {
            if (Time.unscaledTime >= _nextWaterNoticeTime) {
                _nextWaterNoticeTime = Time.unscaledTime + NoticeInterval;
                UiManager.InternalChatBox.AddMessage(WaitingMessage);
                Send(BossRoomUpdateKind.Waiting, "", "", "", "", "", to: CoopTargets.Everyone);
            }

            return;
        }

        _heldWater = null;
        Logger.Info($"Every player is in the room, so the water '{GetPath(fsm)}' starts");
        fsm.Event(RisingWater.StartEventName);
    }

    /// <summary>
    /// Whether every player is in the scene of the local player. The partner of a two-player save counts as not there
    /// while they aren't on the server.
    /// </summary>
    private bool IsEveryoneInScene() {
        return !IsHoldActive() || !_isPartnerMissing() && _playerData.Values.All(player => player.IsInLocalScene);
    }
}
