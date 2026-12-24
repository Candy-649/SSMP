using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The time of the room, which every game in it has alike: the clock of the scene host's game, which tells it every so
/// often. By it go the machines and things of the room that go round by a clock of their own, like spiked cogs, ships
/// and pendulums (see GamePatcher.RoomTimed), and by it the games of players near each other start the rounds of a
/// thing that sends creatures at them together (see GamePatcher.Senders). It goes on while a game stands still, for a
/// hurt or a save, after which what goes by it there gets level again.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// How often the scene host tells the time of its room while another player is in it, in seconds.
    /// </summary>
    private const float RoomTimeTellInterval = 2f;

    /// <summary>
    /// The least that the time of the room here is put on to the scene host's by, in seconds: less is no more than the
    /// error of the guess of how long the word took to arrive.
    /// </summary>
    private const float RoomTimeTolerance = 0.05f;

    /// <summary>
    /// When the scene host tells the time of its room next, by the unscaled time. A member who walks in, or is in the
    /// room as this game comes to run it, is told it at once rather than in up to <see cref="RoomTimeTellInterval"/>:
    /// it is 0 then.
    /// </summary>
    private float _roomTimeDueAt;

    /// <summary>
    /// How far the time of the room is ahead of this game's, in seconds, as the scene host last told it. A game that
    /// becomes the scene host's goes on with the time that it had.
    /// </summary>
    private float _roomTimeAhead;

    /// <summary>
    /// The time of the room in seconds (see GamePatcher.RoomTime).
    /// </summary>
    private float RoomTime => Time.unscaledTime + _roomTimeAhead;

    /// <summary>
    /// Tells the members in the room its time every so often in the scene host's game, and as one walks in (see
    /// CoopSave.Newcomers), if something in it goes by it.
    /// </summary>
    private void TellRoomTime() {
        if (IsSceneHost?.Invoke() != true) {
            _roomTimeDueAt = 0f;
            return;
        }

        if (Time.unscaledTime < _roomTimeDueAt || !IsMemberInRoom()) {
            return;
        }

        _roomTimeDueAt = Time.unscaledTime + RoomTimeTellInterval;
        if (GamePatcher.SendsCreatures || GamePatcher.HasRoomTimed) {
            SendToRoomMembers(new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.RoomTime,
                Values = [_netClient.UpdateManager.AverageRtt, RoomTime]
            });
        }
    }

    /// <summary>
    /// How long, in seconds, a word of another member's game took to arrive: half the time of each game to the server
    /// and back, the sender's as the word carries it (D49).
    /// </summary>
    /// <param name="senderRtt">The time of the sender's game to the server and back when it sent the word, in
    /// milliseconds.</param>
    private float WordAge(float senderRtt) {
        return (senderRtt + _netClient.UpdateManager.AverageRtt) / 2000f;
    }

    /// <summary>
    /// How old a word of a creature that every game runs by itself is, in seconds: the time since it came here, and not
    /// the time on the way, which every word of it takes alike (ruled 12-07, D149). By it a creature goes on as far as it
    /// would have since the word came: the dice of its flight about a place of its own, the timers of its state and the
    /// walk or rest of its walk. Not the lifts, the rising lava, the carriage and the time of the room, which go by
    /// <see cref="WordAge"/> as well.
    /// </summary>
    private static float AgeOf(CoopSaveUpdate update) {
        return Time.unscaledTime - update.CameAt;
    }

    /// <summary>
    /// Takes the scene host's word of the time of the room.
    /// </summary>
    /// <param name="player">The player the update came from.</param>
    /// <param name="update">The update: in <see cref="CoopSaveUpdate.Values"/> the time of the sender's game to the
    /// server and back in milliseconds, and the time of the room.</param>
    private void OnRoomTime(ClientPlayerData player, CoopSaveUpdate update) {
        // Also from a member who is in the save while this game still finishes the round (see CoopSave.Newcomers)
        if (!IsFromMemberInSave(player) || IsSceneHost?.Invoke() != false || !player.IsInLocalScene) {
            return;
        }

        var on = update.Values[1] + WordAge(update.Values[0]) - RoomTime;
        if (Mathf.Abs(on) >= RoomTimeTolerance) {
            _roomTimeAhead += on;
            Logger.Info($"[Room time] The time of the room goes {on:F2}s on here, to {player.Username}'s game's");
        }
    }
}
