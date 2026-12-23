using System;
using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The summoner of the fights with the giant bone flyer, a machine of the room that sends out one of the creatures that
/// wait under it, picked by a roll, where a cage of the flyer landed or the flyer called them, every game runs by
/// itself, as the flyer or its cage tells it there (USER 12-10 "改吧", of "两边都有的东西叫怪，各叫各的"): it rolls under a name that
/// what told it gave it in every game alike (see ToldParts), picks from the creatures under it as from a line (see
/// CoopSave.OwnPicks), and the creature that it sends out comes out at once in every game, as the summoner there tells
/// it (see CoopSave.OwnTells). Before, a game that followed held it until the scene host's word of its round came, and
/// its creature waited for the scene host's step: the step could come before this game's cage landed, which sent the
/// creature out of the summoner here, and the summoner, one creature short, picked another, which waited for good.
///
/// The scene host's word of the step by which a creature is sent out there, and those after it, wait for this game's
/// summoner to send the creature out, a moment after the scene host's did, as the flyer or its cage came a moment later
/// here (see ComesOutAsThere), for <see cref="SummonWait"/> at most from when the first of them came. A creature that
/// lies in wait for a player as well, which the summoner here has sent out, waits for that word in its turn (see
/// CoopSave.IsWaitedFor), and gets it at once.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What the summoner is called.
    /// </summary>
    private const string OwnSummonerName = "Summon Enemies";

    /// <summary>
    /// The state machine of the summoner, which picks the creature and sends it out.
    /// </summary>
    private const string OwnSummonerFsmName = "Control";

    /// <summary>
    /// The event by which the summoner, or the flyer itself, sends out a creature that waits under the summoner.
    /// </summary>
    private const string OwnSummonEventName = "SUMMON";

    /// <summary>
    /// How long the scene host's words for a creature that waits under the summoner here wait for this game's summoner
    /// to send it out, in seconds, from when the first of them came: one that sends out another, as the creatures under
    /// it were otherwise here for a moment, never sends this one out, which then goes on as the scene host's.
    /// </summary>
    private const float SummonWait = 2f;

    /// <summary>
    /// Whether a state machine is that of the summoner.
    /// </summary>
    private static bool IsOwnSummoner(Fsm fsm) {
        return fsm.Name == OwnSummonerFsmName && fsm.GameObject is { } thing && thing != null &&
               thing.name == OwnSummonerName;
    }

    /// <summary>
    /// Whether a creature waits under the summoner here, which has not sent it out yet. The spitter of the fight in the
    /// lava looks for players around it as it lies there, and once it is sent out it waits for the scene host's step,
    /// while the word of that step waited for the summoner here: it came out 2 s after it did there each time, and not
    /// at all where it was handed over meanwhile (two test games, 12-23).
    /// </summary>
    private bool WaitsUnderOwnSummoner(GameObject creature) {
        return creature.transform.parent is { } folder && folder.name == OwnSummonerName &&
               folder.GetComponents<PlayMakerFSM>().Any(machine => machine.FsmName == OwnSummonerFsmName) &&
               !creature.GetComponents<PlayMakerFSM>().Any(
                   machine => _heldOwnSteps.TryGetValue(machine.Fsm, out var held) && held.Told &&
                              held.In == machine.ActiveStateName
               );
    }

    /// <summary>
    /// Whether the scene host's word of a step of a creature waits for the summoner here to send the creature out: the
    /// creature waits under it, the word came less than <see cref="SummonWait"/> ago, and the step is the one by which
    /// the creature is sent out from where it waits here. Steps that it takes as it comes back under the summoner, like
    /// the end of its death, go as they come: kept, they were taken later, as a summoner here sent it out once more
    /// (review of 78abd6ef).
    /// </summary>
    /// <param name="creature">The creature, or the part of it, whose state machine the word is of.</param>
    /// <param name="whole">The creature.</param>
    /// <param name="update">The word.</param>
    private bool WaitsForOwnSummoner(GameObject creature, GameObject whole, CoopSaveUpdate update) {
        return WaitsUnderOwnSummoner(whole) && Time.unscaledTime - update.CameAt < SummonWait &&
               MachineKeys.FindOn(creature, update.FsmName) is { Fsm.ActiveState: { } waiting } &&
               Array.Exists(
                   waiting.Transitions,
                   way => way.EventName == OwnSummonEventName && way.ToState == update.StateName
               );
    }
}
