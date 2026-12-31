using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The shaft at the top of the coral tower: once the last fight below it is won, spears drive the players up it, wave
/// after wave, and gates of coral shut behind each of them. Both are each player's own (see PersonalPlaces.Things), so
/// that one who is slower finds the way up open. But whoever is at the top cannot come back down for one who went down
/// below: the partner lay in their cocoon under the gates, and the user waited over them for seven minutes, until they
/// left the game (the user's log of 12-31, 23:14:39 to 23:21:31). So it goes as in the chase of a lava (see
/// CoopSave.LavaChase): whoever lies in a cocoon as the fight is won gets up (see <see cref="TakesEveryoneAlong"/>),
/// and whoever goes down while the spears come stands up beside a member on their feet a few seconds later, without a
/// cocoon.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The object of the spears, and its state machine.
    /// </summary>
    private const string SpearsObjectName = "End Scene", SpearsFsmName = "Control";

    /// <summary>
    /// The state in which the spears start, as the last fight below the shaft is won.
    /// </summary>
    private const string SpearsStartStateName = "Rumble Start";

    /// <summary>
    /// The states of the spears in which none come: before that fight is won, and once the player is at the top.
    /// </summary>
    private static readonly HashSet<string> NoSpearsStates = ["Init", "Idle", "Stop Audio Loop"];

    /// <summary>
    /// The state machine of a gate of the shaft.
    /// </summary>
    private const string ShaftGateFsmName = "BG Control";

    /// <summary>
    /// The event at which a gate is shut at once, and the one at which the game has the gates open again and the
    /// spears start over, as it puts back a player whom something of the room struck.
    /// </summary>
    private const string ShutAtOnceEvent = "BG QUICK CLOSE", StartOverEvent = "HAZARD FADE";

    /// <summary>
    /// The state machines of the shaft that are going: its gates and the spears.
    /// </summary>
    private static IEnumerable<PlayMakerFSM> ShaftMachines() => PlayMakerFSM.FsmList.Where(
        machine => machine != null && (machine.FsmName == ShaftGateFsmName || IsSpears(machine)) &&
                   PersonalPlaces.IsThingPart(machine.gameObject)
    );

    private static bool IsSpears(PlayMakerFSM machine) =>
        machine.FsmName == SpearsFsmName && machine.gameObject.name == SpearsObjectName;

    /// <summary>
    /// Whether the spears drive the local player up the shaft now.
    /// </summary>
    private static bool AreSpearsComing() =>
        ShaftMachines().Any(machine => IsSpears(machine) && !NoSpearsStates.Contains(machine.ActiveStateName));

    /// <summary>
    /// Has the shaft be as it is for a player who got to a place by themselves, for the local player, who stands up
    /// there: the gates below it shut, as behind one who climbed past them, the top one of which is the floor up there,
    /// those above it open, and the spears starting over.
    /// </summary>
    private static void SetTheShaftFor(Vector2 place) {
        foreach (var machine in ShaftMachines().ToList()) {
            machine.SendEvent(
                !IsSpears(machine) && machine.transform.position.y < place.y ? ShutAtOnceEvent : StartOverEvent
            );
        }
    }
}
