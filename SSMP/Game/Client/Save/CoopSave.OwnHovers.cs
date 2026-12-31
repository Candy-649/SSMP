using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// How a creature that every game runs by itself flies about at random, for a member who has just come into the room:
/// with where the place is that it flies about, which way it speeds up now and its dice, it goes on in their game as in
/// the one that tells of it, by the same dice from then on, with no other word of it (see SharedDice.Buzz). And how
/// many times it set out to fly so, or threw something, at the rolls that it is at, by which each game makes the dice
/// of the next time and the name of the next throw: a flying pilgrim whose patrol rolls nothing else went to and fro by
/// the dice of its first flight there for a member who had come in, up to 2.6 from where it was in the others' games,
/// for as long as they stayed (two test games, 2027-01-01).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What an update of a creature that every game runs by itself is when it tells a member who has just come in how it
    /// flies about here: in <see cref="CoopSaveUpdate.Values"/> what the actions of its state go by, and in
    /// <see cref="CoopSaveUpdate.Amounts"/> how many numbers their dice are, those, and then how many times each of its
    /// actions threw or set out so (see SharedDice.ThrowsOf).
    /// </summary>
    private const ushort OwnHoverPart = 32;

    /// <summary>
    /// Tells a member who has come into the room how a creature flies about here, if it does, and how many times it
    /// threw or set out so, after which state it is in and where it is (see <see cref="TellOwnState"/>).
    /// </summary>
    private void TellHovers(ClientPlayerData player, PlayMakerFSM machine) {
        var (fields, dice) = SharedDice.HoversOf(machine.Fsm) ?? ([], []);
        var throws = SharedDice.ThrowsOf(machine);
        if (dice.Count == 0 && throws.Count == 0) {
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
            Values = fields,
            Amounts = [dice.Count, ..dice, ..throws]
        });
    }

    /// <summary>
    /// Has a creature that a member who has just come in finds fly about as in the game that tells of it (see
    /// <see cref="TellHovers"/>), as far on as it would have got since the word came here (see <see cref="AgeOf"/>), as
    /// the timers of the state that it is in (see GoOnInStateAsThere), and go on from as many throws as there.
    /// </summary>
    private void TakeHovers(ClientPlayerData player, GameObject creature, CoopSaveUpdate update) {
        if (MachineKeys.FindOn(creature, update.FsmName) is not { } machine ||
            machine.Fsm.ActiveStateName != update.StateName) {
            return;
        }

        var dice = update.Amounts[0];
        SharedDice.PutHovers(machine.Fsm, update.Values, update.Amounts.GetRange(1, dice), AgeOf(update));
        SharedDice.SetThrows(machine, update.Amounts.GetRange(1 + dice, update.Amounts.Count - 1 - dice));
        Logger.Info(
            $"[Own creatures] '{OwnCreatures.PlaceOf(creature)}' " + (dice > 0 ? "flies about" : "goes on") +
            $" in '{update.StateName}' as in {player.Username}'s game, which told how it stands there"
        );
    }
}
