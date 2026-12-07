using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The farm where a character grows grubs for the players, which follows the host (USER 12-06 "蛆和蛆的npc按房主那边来").
///
/// The game lets a grub grow there for every half hour that passes: as time passes (GameManager.TimePasses) it adds the
/// play time since it last passed to the farm's clock, and each 1800 s of it lets the next grub of the farm grow, from
/// none to growing and from growing to grown. Each game counts its own play time, so after the same deaths one game had
/// a grub grown that the other still had growing, and the farmer, who always tends a grub that grows and otherwise picks
/// by the dice of the room, was away in one game and stood by it in the other (12-05, after both players went down at
/// 21:36).
///
/// Only the game of the host lets the farm grow. In the others the farm stays as it was when time passes, and what the
/// host's grows comes to them as flags of the shared world (coop-story-flags.json, of tools/coop_story_flags.py), as
/// does a grub that any player breaks open and the size of the farm that the farmer's talks set. A joining save takes
/// the host's farm with its clock (coop-host-sync.json).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The farm of a save at one moment: whether its first grub grew, the grub in each of its three places, and its
    /// clock, the play time towards the next grub.
    /// </summary>
    /// <param name="playerData">The player data of the save.</param>
    private readonly struct GrubFarm(PlayerData playerData) {
        private readonly bool _grewFirstGrub = playerData.farmer_grewFirstGrub;
        private readonly bool _growing1 = playerData.farmer_grubGrowing_1;
        private readonly bool _grown1 = playerData.farmer_grubGrown_1;
        private readonly bool _growing2 = playerData.farmer_grubGrowing_2;
        private readonly bool _grown2 = playerData.farmer_grubGrown_2;
        private readonly bool _growing3 = playerData.farmer_grubGrowing_3;
        private readonly bool _grown3 = playerData.farmer_grubGrown_3;

        /// <summary>
        /// The clock of the farm, in seconds of play towards the next grub.
        /// </summary>
        public float Clock { get; } = playerData.grubFarmerTimer;

        /// <summary>
        /// The grubs of the farm as the log reads them.
        /// </summary>
        public string Grubs =>
            $"first grub {(_grewFirstGrub ? "grown" : "not grown")}, places {Place(_growing1, _grown1)}, " +
            $"{Place(_growing2, _grown2)}, {Place(_growing3, _grown3)}";

        /// <summary>
        /// Puts the farm back into the player data as it was.
        /// </summary>
        public void PutBack(PlayerData data) {
            data.farmer_grewFirstGrub = _grewFirstGrub;
            data.farmer_grubGrowing_1 = _growing1;
            data.farmer_grubGrown_1 = _grown1;
            data.farmer_grubGrowing_2 = _growing2;
            data.farmer_grubGrown_2 = _grown2;
            data.farmer_grubGrowing_3 = _growing3;
            data.farmer_grubGrown_3 = _grown3;
            data.grubFarmerTimer = Clock;
        }

        private static string Place(bool growing, bool grown) => grown ? "grown" : growing ? "growing" : "empty";
    }

    /// <summary>
    /// After time passed in a co-op save: the farm of a game that doesn't host goes back to how it was, as the host's
    /// game grows it, and a farm that grew is written down.
    /// </summary>
    /// <param name="slot">The slot of the loaded save.</param>
    /// <param name="playerData">The player data of the save.</param>
    /// <param name="before">The farm before time passed.</param>
    private void FollowTheHostsFarm(int slot, PlayerData playerData, GrubFarm before) {
        if (GetMarker(slot) == null) {
            return;
        }

        var after = new GrubFarm(playerData);
        var grew = after.Grubs != before.Grubs;
        if (IsHosting?.Invoke() == true) {
            if (grew) {
                Logger.Info(
                    $"[Grub farm] Time passed and the farm grew here, as the host's: {before.Grubs} -> {after.Grubs}, " +
                    $"clock {after.Clock:0} s, which every member gets"
                );
            }

            return;
        }

        before.PutBack(playerData);
        Logger.Info(
            $"[Grub farm] Time passed: the farm stays {before.Grubs}, clock {before.Clock:0} s, as the host's game grows " +
            (grew ? $"it (here it would have grown to {after.Grubs})" : "it")
        );
    }
}
