using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// How a creature that every game runs by itself flies about a place of its own at random, for a member who has just come
/// into the room: with where that place is, which way it speeds up now and its dice, it goes on in their game as in the
/// one that tells of it, by the same dice from then on, with no other word of it (see SharedDice.Buzz).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells a member who has just come in how it
    /// flies about here: in <see cref="CoopSaveUpdate.Values"/>, how long this game's word takes to the server and back,
    /// and what the actions of its state go by, and in <see cref="CoopSaveUpdate.Amounts"/> their dice.
    /// </summary>
    private const ushort OwnHoverPart = 32;

    /// <summary>
    /// Tells a member who has come into the room how a creature flies about a place of its own here, after which state
    /// it is in and where it is (see <see cref="TellOwnState"/>), if it does.
    /// </summary>
    private void TellHovers(ClientPlayerData player, PlayMakerFSM machine) {
        if (SharedDice.HoversOf(machine.Fsm) is not { } hovers) {
            return;
        }

        Send(new CoopSaveUpdate {
            TargetId = player.Id,
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = machine.gameObject.scene.name,
            ObjectPath = OwnCreatures.PlaceOf(machine.gameObject),
            PartCount = OwnHoverPart,
            FsmName = MachineKeys.Of(machine),
            StateName = machine.Fsm.ActiveStateName,
            Values = [_netClient.UpdateManager.AverageRtt, ..hovers.Fields],
            Amounts = hovers.Dice
        });
    }

    /// <summary>
    /// Has a creature that a member who has just come in finds fly about as in the game that tells of it (see
    /// <see cref="TellHovers"/>).
    /// </summary>
    private void TakeHovers(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        if (MachineKeys.FindOn(creature, update.FsmName) is not { } machine ||
            machine.Fsm.ActiveStateName != update.StateName) {
            return;
        }

        SharedDice.PutHovers(
            machine.Fsm, update.Values.Skip(1).ToList(), update.Amounts,
            WordAge(update.Values[0]) + Time.unscaledTime - update.CameAt
        );
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' flies about in '{update.StateName}' as in " +
            $"{player.Username}'s game, which this member has just come into"
        );
    }
}
