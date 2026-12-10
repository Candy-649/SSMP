using System.Collections.Generic;
using System.Linq;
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
/// The scene host's words for a creature that still waits under its summoner here wait for this game's summoner to
/// send it out, a moment after the scene host's did, as the flyer or its cage came a moment later here (see
/// ComesOutAsThere), for <see cref="SummonWait"/> at most.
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
    /// How long the scene host's words for a creature that waits under its summoner here wait for this game's summoner
    /// to send it out, in seconds, from the first of them: one that sends out another, as the creatures under it were
    /// otherwise here for a moment, never sends this one out, which then goes on as the scene host's.
    /// </summary>
    private const float SummonWait = 2f;

    /// <summary>
    /// Since when the scene host's words for each creature that waits under the summoner here have waited for it to be
    /// sent out here, by Time.unscaledTime (see <see cref="WaitsForOwnSummoner"/>).
    /// </summary>
    private readonly Dictionary<GameObject, float> _summonWaits = new();

    /// <summary>
    /// Whether a state machine is that of the summoner.
    /// </summary>
    private static bool IsOwnSummoner(Fsm fsm) {
        return fsm.Name == OwnSummonerFsmName && fsm.GameObject is { } thing && thing != null &&
               thing.name == OwnSummonerName;
    }

    /// <summary>
    /// Whether the scene host's words for a creature wait for the summoner here to send it out: it waits under it, and
    /// has not for <see cref="SummonWait"/> since the first of them. One that is out is forgotten, so that its words
    /// wait again once it is back under the summoner.
    /// </summary>
    private bool WaitsForOwnSummoner(GameObject creature) {
        if (creature.transform.parent is not { } folder || folder.name != OwnSummonerName ||
            !folder.GetComponents<PlayMakerFSM>().Any(machine => machine.FsmName == OwnSummonerFsmName)) {
            _summonWaits.Remove(creature);
            return false;
        }

        if (!_summonWaits.TryGetValue(creature, out var since)) {
            since = Time.unscaledTime;
            _summonWaits[creature] = since;
        }

        return Time.unscaledTime - since < SummonWait;
    }
}
