using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The strikes of other players on the creatures that every game runs by itself, in a game that follows the one that
/// runs the creature. That game tells each strike as it takes it, its own player's or another's (see
/// CoopHits.PassOnBlow), and behind it what the strike set off there: the steps, the word that the health came to none,
/// the death (see ClientUpdateManager.KeepPlace). It is taken here in that order. The strike plays as it does there, by
/// the same dice and at the one who struck (see CoopHits.HitRoomObject), and the steps of that game at it are found
/// among those that it set off here (see <see cref="TakeOwnStep"/>); from the last of them on, the creature goes by the
/// steps of that game again. A step that it did not set off here, as the creature was in another state, is taken as it
/// comes.
///
/// It sets off nothing here that it did not set off there, which the word of it says (see
/// <see cref="CoopHitUpdate.SetOff"/>, <see cref="WhyNotSetOff"/>): the creature here is a moment ahead of that one or
/// behind it, and can be in another state as the strike comes. The showman of the great stage had come to rest here,
/// where a strike has him leap away, and still came to rest there, where it does not: he leapt 7 away here, and was put
/// back as his next step came (two test games, 12-22). Nor does it set off a state machine that is behind that game's,
/// on its way to steps from before the strike: the step at it comes right behind, and takes the state machine there
/// through those.
///
/// Where a strike has to wait here, what that game told after it waits behind it, in the line of the creature (see
/// <see cref="LinesUp"/>): while the creature plays a move through that was over there, and while a thing that counts
/// strikes, like a crust wall, still plays the last one (see CoopHits.IsBetweenHits).
///
/// Until 12-22 a strike was told last of all, once it was through, as what it took and what it rolled is known only
/// then, and five rules made up for it, each after a bug: a step at a strike on a thing that counts them waited for the
/// strike (a crust wall waited for a step that never came, found 11-26); a strike set off no state machine that had
/// taken its steps (the count of a boss's stun went by two at each blow of the scene host's player, 207 times in the
/// user's log of 11-29); the word that the health came to none waited for the blow (the boss fell a blow early in the
/// other game, 11-22); the blow that a creature had died of was not played (creatures died up to three times, 11-29);
/// and a break was told at the end of the frame. A strike that waited for a move was played after the steps that had
/// come behind it there (USER 12-22 "改吧", of "先说'砍中了'，再说它做了什么").
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// What a word in the line of a creature that every game runs by itself is when it is a strike of another player
    /// on it (see <see cref="CoopSaveUpdate.Blow"/>), which comes as a hit and never as this.
    /// </summary>
    private const ushort OwnBlowPart = 30;

    /// <summary>
    /// Whether a step of the scene host's is at a blow of another player than this game's: of the scene host's player,
    /// or of a third one, whose blow comes here too. Not one that the scene host's game took at the word of another
    /// game, which has no number (see CoopHits.TakesAnothersBlow): no blow comes here for that.
    /// </summary>
    private static bool IsAtOthersBlow(ClientPlayerData sceneHost, CoopSaveUpdate update) {
        return update.PartCount == OwnHostStruckPart && update.Key > 0 ||
               update.PartCount == OwnStruckPart && !IsLocalPlayersBlow(sceneHost, update);
    }

    /// <summary>
    /// Why the blow of another player that plays here now does not set off a state machine of a creature, in a game that
    /// follows the one that runs the creature, as the end of a sentence for the log, or null where it does:
    /// - It did not set it off in the game that runs the creature that it struck (see
    ///   <see cref="CoopHitUpdate.SetOff"/>).
    /// - The state machine is behind that game's, on its way to a step from before the blow, which it gets to by itself
    ///   (see <see cref="KeepOwnStep"/>) or which waits in the line of the creature, and that game tells of its step at
    ///   the blow. Set off from where it is, it would leave the steps between out. One that plays a move here by itself,
    ///   like a leap at this game's player, is not behind, though the steps of that game wait for the end of the move
    ///   (see <see cref="PlaysOwnMove"/>): the blow ends the move here as it did there (review of 99a44067).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="tells">Whether that game would tell of its step out of the state that it is in here, for a blow
    /// whose word does not say.</param>
    private string? WhyNotSetOff(Fsm fsm, bool tells) {
        if (Blow.Now is not { Told: { } told, Number: > 0 } blow) {
            return null;
        }

        if (told.SetOff is { } setOff && OwnCreatures.Owning(fsm.GameObject) == blow.Creature &&
            !setOff.TryGetValue(MachineNumberOf(fsm), out tells)) {
            return "which did not set it off in the game that runs it";
        }

        return tells && !PlaysOwnMove(fsm) && (_keptOwnSteps.ContainsKey(fsm) ||
            LineOf(fsm.GameObject) is { } line && line.Steps.Exists(
                each => each.Player.Id == told.Teller && each.Step.Order < told.Order && FsmOf(each.Step) == fsm
            ))
            ? "as it is on its way to steps of that game's from before it"
            : null;
    }

    /// <summary>
    /// Notes, in the game that runs the creature that the blow made or played here now is done to, that the blow takes a
    /// state machine of it on, for the word of the blow (see <see cref="CoopHitUpdate.SetOff"/>).
    /// </summary>
    /// <param name="fsm">The state machine.</param>
    /// <param name="told">Whether the others are told of the step.</param>
    private static void NoteSetOff(Fsm fsm, bool told) {
        if (Blow.Now is not { Creature: { } struck, Number: > 0 } blow || !OwnCreatures.RunsHere(struck) ||
            OwnCreatures.Owning(fsm.GameObject) != struck) {
            return;
        }

        var machine = MachineNumberOf(fsm);
        blow.SetOff ??= new();
        blow.SetOff[machine] = told || blow.SetOff.TryGetValue(machine, out var before) && before;
    }

    /// <summary>
    /// The number by which every game knows a state machine of a creature that every game runs by itself, or of a part of
    /// one, in the word of a blow.
    /// </summary>
    private static uint MachineNumberOf(Fsm fsm) {
        return StableHash.Of($"{OwnCreatures.PlaceOf(fsm.GameObject)}|{MachineKeys.Of(fsm)}");
    }

    /// <summary>
    /// Has a strike of another player on a creature that every game runs by itself, or on a part of it, wait in the
    /// line of the creature (see <see cref="InLine"/>), in its place among the steps of the game that tells it, where
    /// it waits behind something there already (see <see cref="WaitsBehind"/>), or where its thing cannot take it yet.
    /// One on what is left of a creature that is gone waits in no line (see <see cref="TellStrikeDone"/>).
    /// </summary>
    /// <param name="blow">The strike.</param>
    /// <param name="struck">What it struck.</param>
    /// <param name="cannotTakeIt">Whether its thing cannot take it yet.</param>
    /// <returns>Whether it waits there.</returns>
    private bool LinesUp(CoopHitUpdate blow, GameObject struck, bool cannotTakeIt) {
        if (!OwnCreatures.FollowsSceneHost(struck) || OwnCreatures.Owning(struck) is not { } creature ||
            creature == null || !_playerData.TryGetValue(blow.Teller, out var teller) ||
            !cannotTakeIt && !(LineOf(creature) is { } before && WaitsBehind(before, teller, blow.Order))) {
            return false;
        }

        var place = OwnCreatures.PlaceOf(creature);
        var word = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.OwnCreature,
            Scene = creature.scene.name,
            ObjectPath = place,
            StateName = $"blow {blow.Strike} of the player {blow.PlayerId}",
            PartCount = OwnBlowPart,
            Order = blow.Order,
            CameAt = blow.CameAt,
            Blow = blow
        };
        var line = PutInLine(creature, [(teller, word)]);
        Logger.Info(
            $"[Own creatures] '{place}' has {word.StateName} on '{struck.name}' wait in line behind " +
            $"{line.Steps.FindIndex(each => each.Step == word)} word(s) of {teller.Username}'s game, " +
            (cannotTakeIt ? "as that cannot take it yet" : "as the creature here is not as far as they are")
        );
        return true;
    }

    /// <summary>
    /// Whether what a game tells of a creature waits behind what waits in its line already: in one that waits for a
    /// move that the creature plays through here (see <see cref="InLine.MoveThrough"/>), and behind a strike that that
    /// game told before it.
    /// </summary>
    private static bool WaitsBehind(InLine line, ClientPlayerData teller, uint order) {
        return line.MoveThrough != null || WaitsBehindBlow(line, teller, order);
    }

    /// <summary>
    /// Whether a strike that a game told before a word of it waits in the line of a creature.
    /// </summary>
    private static bool WaitsBehindBlow(InLine line, ClientPlayerData teller, uint order) {
        return line.Steps.Exists(
            each => each.Step.Blow != null && each.Player.Id == teller.Id && each.Step.Order < order
        );
    }

    /// <summary>
    /// Takes a word that waited in the line of a creature: a strike of another player as any strike (see
    /// CoopHits.TakesFromLine), anything else as it came.
    /// </summary>
    /// <param name="player">The player whose game told it.</param>
    /// <param name="word">The word.</param>
    /// <param name="now">Whether a strike is taken whether its thing can take it or not, as this game goes through the
    /// line in one go. One that waited for <see cref="MoveThroughWait"/> is taken so by itself, as any strike that
    /// waits for its thing (see CoopHits.WaitTime).</param>
    /// <returns>Whether this game is through with it: false for a strike whose thing cannot take it yet.</returns>
    private bool TakeWord(ClientPlayerData player, CoopSaveUpdate word, bool now = false) {
        if (word.Blow is not { } blow) {
            OnOwnCreature(player, word);
            return true;
        }

        return CoopHits.TakesFromLine?.Invoke(blow, now) != false;
    }

    /// <summary>
    /// Takes the strikes at the head of the line of a creature, each as soon as its thing can take it.
    /// </summary>
    /// <returns>Whether what is behind them can be taken now: false where one still waits, or nothing is behind them,
    /// and the line is no more.</returns>
    private bool TakeStrikesAtHead(GameObject creature, InLine line) {
        while (line.Steps.FirstOrDefault() is { Step.Blow: not null } first) {
            line.Steps.RemoveAt(0);
            if (!TakeWord(first.Player, first.Step)) {
                line.Steps.Insert(0, first);
                return false;
            }
        }

        if (line.Steps.Count > 0) {
            return true;
        }

        _stepsInLine.Remove(creature);
        return false;
    }
}
