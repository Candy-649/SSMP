using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Steps of the story that each game takes by itself and that end something for every save: they wait until every
/// player got to them, and are then taken by all together, as the talk before a fight waits (see TryHoldFightGate).
/// Taken in one game first, such a step ended it for the others before their players got there: the flea festival's
/// ending played for whoever talked to its host first, and the flag of its end, which reaches every save, took the
/// ending and its reward away from the others. Now the talk with the host that leads into the ending waits until every
/// player read to its end, as a wish does, and the end of the festival after the reward until every player took their
/// own (the user, 11-17). Whoever is through that talk first stays in it for as long as the others are in the room, as
/// at a wish (see SharedStep.StaysInTalk).
/// So does a fight wait that a talk with a character leads into, whose arena another player's game would start around
/// whoever still reads: each player goes through the talk and what comes of it by themselves, and whoever is through
/// first can move about, as before any fight.
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The steps that wait, each by the state that it goes into: every way into the state waits.
    /// </summary>
    private static readonly SharedStep[] SharedSteps = [
        new(
            "aqueduct_05_festival", "Caravan_States/Flea Festival/Flea Game - Juggling/Flea Games Host NPC", "Control",
            "Outro Control", StaysInTalk: true
        ),
        new("aqueduct_05_festival", "Caravan_States", "Conditions", "Festival Outro Finish"),
        new("bay_fort_12", "Bay Smeebug Scene/Alive/Bay Smeebug", "Dialogue", "Start Battle"),
        new("bone_steel_servant", "Steel Servant Scene", "Control", "Summon Start")
    ];

    /// <summary>
    /// The names of the FSMs of <see cref="SharedSteps"/>, which most FSMs are told apart by before anything else.
    /// </summary>
    private static readonly HashSet<string> SharedStepFsmNames = SharedSteps.Select(step => step.FsmName).ToHashSet();

    /// <summary>
    /// The step of the story that an FSM takes that waits for every player (see <see cref="SharedSteps"/>), or null.
    /// </summary>
    private static SharedStep? SharedStepOf(Fsm fsm) {
        if (!SharedStepFsmNames.Contains(fsm.Name) || fsm.GameObject is not { } gameObject || gameObject == null) {
            return null;
        }

        var sceneName = gameObject.scene.name;
        foreach (var step in SharedSteps) {
            if (step.FsmName == fsm.Name &&
                string.Equals(step.SceneName, sceneName, StringComparison.OrdinalIgnoreCase) &&
                step.Path == GetPath(fsm)) {
                return step;
            }
        }

        return null;
    }

    /// <summary>
    /// A step of the story that waits for every player (see <see cref="SharedSteps"/>).
    /// </summary>
    /// <param name="SceneName">The scene that it is in.</param>
    /// <param name="Path">The path in the scene of the object of its FSM.</param>
    /// <param name="FsmName">The name of its FSM.</param>
    /// <param name="StateName">The state that the step goes into.</param>
    /// <param name="StaysInTalk">Whether a player who is through the talk that leads into the step stays in it as they
    /// wait, the last words before them, as at a wish, for as long as all the others are in the room. Given back like
    /// one who waits for a fight, their character ran about under those words, and jumped at once, as the button that
    /// turns the last page is the one that jumps (the user, 12-30).</param>
    private record SharedStep(
        string SceneName, string Path, string FsmName, string StateName, bool StaysInTalk = false
    ) {
        /// <summary>
        /// Why it goes on, for the log.
        /// </summary>
        public readonly string Why = $"every player got to the step into '{StateName}'";
    }
}
