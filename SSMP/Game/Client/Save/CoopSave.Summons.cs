using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The summons that hangs at a bench in the third act. As its player sits down at one of the ten benches that can have
/// it, a game throws dice for it, and it hangs there from then on. It is the same for every player: once it hangs in one
/// game, it hangs at that bench in all of them, and each player takes their own. Each game used to go by its own dice,
/// so one player took it at a bench where the other found none (the user's log of 01-02, 01:10:59).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The story flag that names the scene whose bench it hangs at. A bench looks at it as its room loads.
    /// </summary>
    private const string SummonsSceneName = "CrowSummonsAppearedScene";

    /// <summary>
    /// Has it come to the bench of this room, if it is the one, as the bench does itself once its own player has thrown
    /// the dice for it (its state 'Spawn Craw Summons').
    /// </summary>
    private void PinSummons(string scene) {
        if (scene != _activeSceneName) {
            return;
        }

        foreach (var fsm in RoomParts.Active<PlayMakerFSM>()) {
            if (fsm.FsmVariables.FindFsmGameObject("Craw Summons Pin")?.Value is { activeSelf: false } pin) {
                pin.SetActive(true);
                FSMUtility.SendEventToGameObject(pin, "APPEAR");
                Logger.Info($"The summons that a member's game hung at '{fsm.gameObject.name}' hangs there here too");
            }
        }
    }
}
