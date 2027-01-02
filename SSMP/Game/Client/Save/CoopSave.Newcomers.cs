using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What a member who comes into the room is told of how it stands in this game, and what a member whose room the local
/// player comes into is told of the local player: all of it at one moment, once the round of the save with them is
/// through and it is settled whose game runs the room.
///
/// A player who joins comes into the room of the scene host's player as their game loads the save, a moment before the
/// round with them is through (0.6 s and 0.7 s at both joins of the evening of 12-01), and a game that comes in hears
/// who is there before it hears whether it runs the room. What was told as they came in went untold then, and it was
/// mended for one kind of word at a time: the creatures once the role was settled (review of 6db4406), the creatures
/// once the round was through (the user's log of 12-01, 20:10:32.898 to 38.949: a flyer set off from the start in the
/// user's game, waited 6.0 s and was put 19.0 to where the scene host's was), and the starts of the beasts and the
/// clocks by a look at who was there in every frame. The plates of doors, what went off for good, the rings, the
/// lanterns, the maggots and the deliveries went untold until the room was loaded again: a door that was open for one
/// player was shut for the friend who had joined into that room.
///
/// With three or four players each game tells each member who comes in, once.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The players in the room whom this game has not told how it stands here yet, by ID, and whether they came into it
    /// while this game was in it, which their game loaded it for, rather than were there as this game came in. One who
    /// left the room and comes back is one of them again.
    /// </summary>
    private readonly Dictionary<ushort, bool> _newcomers = new();

    /// <summary>
    /// Called when another player comes into the room of the local player, or was in it as the local player came in.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="cameIn">Whether they just came in, which their game loaded the room for, rather than were here
    /// already as this game came in or without this game having heard of them.</param>
    internal void OnPlayerEnterScene(ClientPlayerData player, bool cameIn) {
        _newcomers[player.Id] = cameIn;

        // The heat lamps are whole in their game, which just loaded the room, whether or not the round of the save with
        // them is through (see CoopSave.HeatLamps)
        if (cameIn) {
            try {
                RestoreHeatLamps(player, true);
            } catch (Exception e) {
                Logger.Warn($"Could not bring back the heat lamps for {player.Username}, who came in: {e.Message}");
            }
        }

        TellNewcomers();
    }

    /// <summary>
    /// Tells each of <see cref="_newcomers"/> whose round of the save is through how the room stands here, once it is
    /// settled whose game runs it: as they come in, as the role of this game in the room is settled and as a round of
    /// the save is through, whichever comes last. Not while the local player is on the debug trip out of the room (see
    /// <see cref="IsLeavingOnDebugTrip"/>), in which a member came into the new load of the room first: on the trip
    /// before, the silk boss, won here, was told dead to them, died once more in their game, and as the local player
    /// came in, their game told it dead to them in turn, which made the fight won twice (the user's log of 11-22,
    /// 20:50:14.756 and 17.140; the user).
    /// </summary>
    internal void TellNewcomers() {
        if (OwnCreatures.SceneRole?.Invoke() == null) {
            return;
        }

        foreach (var member in GetCheckedMembers()) {
            if (!member.IsInLocalScene || !_newcomers.Remove(member.Id, out var cameIn)) {
                continue;
            }

            if (IsLeavingOnDebugTrip?.Invoke() == true) {
                Logger.Info(
                    $"[Newcomers] {member.Username} is told nothing of the room here: the local player is on the " +
                    "debug trip out of it, to the new load of it that they came into"
                );
                continue;
            }

            Logger.Info(
                $"[Newcomers] {member.Username}, who {(cameIn ? "came into the room" : "was in the room already")}, " +
                "is told how it stands here"
            );
            TellHowRoomStands(member, cameIn);
        }
    }

    /// <summary>
    /// Tells a member all that one who comes into the room is told.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <param name="cameIn">Whether their game just loaded the room, rather than had it before this one.</param>
    private void TellHowRoomStands(ClientPlayerData member, bool cameIn) {
        // Their game has the creatures that every game runs by itself where the room starts them, and let out of
        // their groups as their game picked, before what the creatures here do comes (see CoopSave.RoomPicks)
        PartSteps.Run($"tell {member.Username} the creatures of the room", () => SendOwnRoomTo(member));

        PartSteps.Run($"tell {member.Username} what the local player gives away", () => SendGiftInHandTo(member));

        // The people that the local player talks to are busy in their game too (see CoopSave.NpcTalks)
        PartSteps.Run($"tell {member.Username} who is busy in a talk", () => SendNpcTalksTo(member));

        // What went off here and stays so until the room loads again (see CoopSave.WorldTriggers)
        PartSteps.Run($"tell {member.Username} what went off here", () => SendGoneOffTo(member));

        // How often what rolls by the dice of the room rolled here, after what goes off there as they come in, which
        // rolls what it rolled here so
        PartSteps.Run($"tell {member.Username} how often the room's dice rolled", () => SendRoomCountsTo(member));
        PartSteps.Run($"tell {member.Username} the picks told", () => SendPicksByTellTo(member));

        // The rings that the local player holds here (see CoopSave.PullRings), and the plates of doors that are down
        // here (see SendDownDoorPlatesTo). The plates that the local player stands on feel the local player's body in
        // their game (see FigureBody)
        PartSteps.Run($"tell {member.Username} the rings held here", () => SendRingHoldsTo(member));
        PartSteps.Run($"tell {member.Username} the door plates down here", () => SendDownDoorPlatesTo(member));

        // What the blows of the players left of the things of the room (see CoopSave.StruckThings), which their game
        // loaded whole or from its own save. One who was here already is told what the local player had struck before
        PartSteps.Run($"tell {member.Username} how the struck things stand", () => SendStruckThingsTo(member));
        PartSteps.Run($"tell {member.Username} the grass cut here", () => SendCutGrassTo(member));

        // Where its carts and the leaves on its water have gone, which their game loaded where they start (see
        // CoopHits.Rolling)
        if (cameIn) {
            PartSteps.Run(
                $"tell {member.Username} where the carts and leaves are", () => CoopHits.SendRollingTo(member, Send)
            );
        }

        // Where the lifts of the room are (see CoopSave.Lifts)
        PartSteps.Run($"tell {member.Username} where the lifts are", () => SendLiftsTo(member));

        // Whether the beast of the station started awake for a player (see CoopSave.BeastStart)
        PartSteps.Run($"tell {member.Username} whether the beast started awake", () => SendBeastStartTo(member));

        // And the time of the room with the next frame (see CoopSave.RoomTime), rather than in up to the time between
        // two words of it
        _roomTimeDueAt = 0f;
    }
}
