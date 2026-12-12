using System;
using HutongGames.PlayMaker;
using SSMP.Util;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The water that rises after the players in the rooms of a sinking ship and up an island in a storm. A state machine
/// raises it, as one raises the lava that chases them, whose rules it goes by (see CoopSave.LavaChase): it is one water
/// for all players, after the lowest of them. Each game starts it as its own player gets to where it starts, or as the
/// room starts. It starts once every player is in the room (see BossRoomCoop.RisingWaters), and then in every game,
/// wherever its own player is: a player who came in a moment after another would have come into the water.
/// </summary>
internal static class RisingWater {
    /// <summary>
    /// The event with which it starts.
    /// </summary>
    public const string StartEventName = "ENTER";

    /// <summary>
    /// What the names of the objects of the water start with.
    /// </summary>
    private const string ObjectNameStart = "Ocean Parent";

    /// <summary>
    /// The names of the state machines that raise it, and the state in which they do, which tells them apart from
    /// others of those names.
    /// </summary>
    private static readonly string[] FsmNames = ["Control", "Rise Control Custom"];

    private const string RisingStateName = "Rise";

    /// <summary>
    /// The state in which a state machine waits for the start.
    /// </summary>
    private const string WaitingStateName = "Idle";

    /// <summary>
    /// What switches on the water of the storm as a player comes to it, and what both are under.
    /// </summary>
    private const string StarterName = "Start Range", StarterParentName = "Ocean Rise Control";

    /// <summary>
    /// Whether a state machine raises such water.
    /// </summary>
    public static bool Is(PlayMakerFSM fsm) {
        return Array.IndexOf(FsmNames, fsm.FsmName) >= 0 &&
               fsm.gameObject.name.StartsWith(ObjectNameStart, StringComparison.Ordinal) &&
               Array.Exists(fsm.FsmStates, state => state.Name == RisingStateName);
    }

    /// <summary>
    /// Whether a state machine waits for the start of such water: the one that raises it, or that of the range that
    /// switches it on.
    /// </summary>
    public static bool WaitsToStart(Fsm fsm) {
        return fsm.ActiveStateName == WaitingStateName && fsm.FsmComponent is { } machine && machine != null &&
               (Is(machine) || machine.name == StarterName && machine.transform.parent is { } parent &&
                   parent != null && parent.name == StarterParentName);
    }

    /// <summary>
    /// Starts such water where it waits for a player, the way that the player would (see <see cref="StartEventName"/>).
    /// </summary>
    /// <param name="water">The state machine that raises it.</param>
    /// <returns>Whether it waited.</returns>
    public static bool Start(PlayMakerFSM water) {
        var starter = water.Fsm;
        if (water.transform.parent is { } parent && parent != null && parent.name == StarterParentName &&
            parent.Find(StarterName) is { } range && range != null) {
            starter = range.GetComponent<PlayMakerFSM>().Fsm;
        }

        if (!WaitsToStart(starter)) {
            return false;
        }

        var start = Array.Find(starter.ActiveState.Transitions, way => way.EventName == StartEventName);
        starter.SetStateAsItRuns(start.ToState);
        return true;
    }
}
