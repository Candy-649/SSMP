using HutongGames.PlayMaker;
using UnityEngine;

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
    /// Holds back the start of the water until every player is in the room.
    /// </summary>
    /// <returns>Whether the event is held back.</returns>
    private bool TryHoldWater(Fsm fsm, FsmState state, string eventName) {
        if (eventName != RisingWater.StartEventName || !RisingWater.WaitsToStart(fsm) ||
            HaveOthersArrived(_ => true)) {
            return false;
        }

        // Said once a player who comes in with the local player would be in the room for this game (see
        // StoryNoticeDelay)
        if (Hold(fsm, state, eventName, "every player is in the room", true) is { } held) {
            held.NextNoticeTime = Time.unscaledTime + StoryNoticeDelay;
        }

        return true;
    }
}
