using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The words of what the picks at random of the parts of the room that a creature tells to go keep of their past picks
/// (see SharedDice.TellPicks): the game that runs the creature tells the others after each pick, and one who comes in
/// after the last.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Tells the members in the room what the picks of a part kept after a pick here, if this game runs what told it.
    /// </summary>
    /// <param name="machine">The state machine of the part.</param>
    /// <param name="name">The name of the tell that it picked by.</param>
    /// <param name="past">What its picks kept.</param>
    /// <returns>Whether this game runs what told it.</returns>
    private bool TellPickByTell(PlayMakerFSM machine, string name, byte[] past) {
        if (!RunsTellerOf(machine.gameObject)) {
            return false;
        }

        SendToRoomMembers(PicksByTellUpdate(machine, name, past));
        return true;
    }

    /// <summary>
    /// Whether this game runs what the tells that came to a part of the room started from: the creature, or the scene
    /// host's game if it is none.
    /// </summary>
    private static bool RunsTellerOf(GameObject part) {
        var teller = SharedDice.TellerOf(part);
        return (teller != null ? OwnCreatures.RoleOf(teller) : null) ?? OwnCreatures.SceneRole?.Invoke() == true;
    }

    /// <summary>
    /// Tells a member who came into the room what the picks of the parts whose teller this game runs kept after their
    /// last tell.
    /// </summary>
    private void SendPicksByTellTo(ClientPlayerData member) {
        foreach (var (machine, name, past) in SharedDice.LastPicksByTell()) {
            if (!RunsTellerOf(machine.gameObject)) {
                continue;
            }

            Logger.Info(
                $"[Told parts] {member.Username}, who came in, is told what the picks of " +
                $"'{ScenePath.Get(machine.transform)}' kept after '{name}'"
            );
            var update = PicksByTellUpdate(machine, name, past);
            update.TargetId = member.Id;
            Send(update);
        }
    }

    /// <summary>
    /// The word of what the picks of a part of the room kept after a pick by a tell.
    /// </summary>
    private static CoopSaveUpdate PicksByTellUpdate(PlayMakerFSM machine, string name, byte[] past) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.PicksByTell,
            Scene = machine.gameObject.scene.name,
            ObjectPath = ScenePath.Get(machine.transform),
            FsmName = MachineKeys.Of(machine),
            Names = [name],
            Bytes = past
        };
    }

    /// <summary>
    /// Takes the word of what the picks of a part of the room kept after a pick in the game that runs what told it, for
    /// the next tell of the part here.
    /// </summary>
    private static void OnPicksByTell(ClientPlayerData player, CoopSaveUpdate update) {
        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } part ||
            MachineKeys.FindOn(part, update.FsmName) is not { } machine) {
            Logger.Info($"[Told parts] '{update.ObjectPath}', which picked in {player.Username}'s game, is not here");
            return;
        }

        SharedDice.TakePicksByTell(machine, update.Names[0], update.Bytes);
    }
}
