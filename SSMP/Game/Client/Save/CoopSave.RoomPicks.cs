using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The groups of the room that let some of their children out at random (ActivateRandomChild), where they hold
/// creatures that every game runs by itself: the burrowing worms, of which a group lets out one at a time and picks
/// again each time one has dug back into the ground, and the conch drillers of a room, which are laid out by one of
/// two patterns as the room loads. Each game picked by itself, and ran the creatures that it had let out: the worm
/// that came out at the scene host's player was not out in another game, where the scene host's steps of it went
/// nowhere, and the worm that game had let out waited underground there for steps of the scene host's that never came
/// (d355194 ran the worms in every game; see EntityManager.OnPickRandomChild).
///
/// So the scene host's game picks, as the game does, and tells the members in the room which of the group are out after
/// each pick of it, and a member who comes in which are out of every group, before what the creatures here do (see
/// <see cref="SendRoomPicksTo"/>). A game that follows the scene host's picks nothing once it knows that it does, and
/// has the group out as the scene host's game told, as the word comes and as the group picks again here. A game that
/// does not know yet whether it runs the room, as it loads the room, picks as the game does, and is told as its player
/// comes in (USER 11-26 "做吧", on the scene host's pick told rather than dice shared: the pick is made as each game
/// loads the room, before any word of the scene host's comes). With three or four players, each member is told so.
///
/// A member who comes in is told so too of the part of the room that an ally stands in and the one that is there
/// without it, of which a test of each player's own save switches one on as the room loads (TestGameObjectActivator):
/// whether they met the ally there, or anywhere, since time passed last. A player who had met it there before, alone,
/// or who came back in while another was still there, had the room without it and with other creatures, and the other
/// had it with it (see HoldsAlly; review of 8941c6d).
///
/// The scene host's game tells too which round of their dice the larvae of a room are at (see
/// GamePatcher.PlainCreatures): the members in the room as it begins and as the larvae roll for it, and a member who
/// comes in.
///
/// And a member who comes in is told which of the piles of rosaries of a room are out (ActivateRandomObjectsPersistent,
/// rosary_nest_piles: 4-6 of 13 in one room, 2 of 4 in another), of which each game had out others: it picks them
/// at random as the room loads, and keeps the pick in its save until its player rests at a bench. The game of the
/// member has them out as told and keeps that in its save (USER 12-17 "这个也同步").
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Which of the children of each group of the room that holds creatures that every game runs by itself are out in
    /// the scene host's game, as it told this one last, by the scene and the place of the group: the name of each
    /// child, and whether it is out.
    /// </summary>
    private readonly Dictionary<(string Scene, string Place), List<(string Name, bool On)>> _roomPicksTold = new();

    /// <summary>
    /// Takes the pick of a group of the room that lets some of its children out at random, if it holds a creature that
    /// every game runs by itself (see EntityManager.PicksOwnGroup): the scene host's game picks as the game does and
    /// tells the members in the room which are out, a game that follows it picks nothing and has out what the scene
    /// host's game told it last, and a game that does not know yet which it is picks as the game does. Whether it took
    /// the pick.
    /// </summary>
    private bool PickOwnGroup(Action<ActivateRandomChild> orig, ActivateRandomChild group) {
        if (!HoldsOwnCreature(group.transform)) {
            return false;
        }

        var place = ScenePath.Get(group.transform);
        switch (OwnCreatures.SceneRole?.Invoke()) {
            case true:
                orig(group);
                TellRoomPick(group.transform, place, null);
                break;
            case false when _roomPicksTold.TryGetValue((group.gameObject.scene.name, place), out var told):
                Logger.Info(
                    $"[Room picks] '{place}' would pick here, and has out what the scene host's game picked last: " +
                    DescribeOut(told)
                );
                SetOut(group.transform, told);
                break;
            case false:
                Logger.Info(
                    $"[Room picks] '{place}' would pick here, and picks nothing: the scene host's game picks and " +
                    "tells this one"
                );
                break;
            default:
                orig(group);
                Logger.Info(
                    $"[Room picks] '{place}' picked here before it is known who runs the room, and has out " +
                    DescribeOut(OutOf(group.transform))
                );
                break;
        }

        return true;
    }

    /// <summary>
    /// Whether a creature that every game runs by itself is under an object of the room.
    /// </summary>
    private static bool HoldsOwnCreature(Transform group) {
        if (OwnCreatures.Count == 0) {
            return false;
        }

        foreach (var pair in OwnCreatures.All) {
            if (pair.Key != null && pair.Key.transform.IsChildOf(group)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The members who came into the room before the round of the save with them was through, which they are told
    /// nothing of the creatures here before (see SendOwnCreaturesTo), and are told once it is (see
    /// <see cref="TellComersBeforeCheck"/>).
    /// </summary>
    private readonly HashSet<ushort> _comersBeforeCheck = [];

    /// <summary>
    /// Tells a member who came into the room what is told of the creatures here that every game runs by itself, if
    /// this game is the scene host's: which of the groups of the room are out, and then where the creatures are and
    /// what they do (see CoopSave.OwnCreatures). A member who comes in before this game knows whether it runs the room
    /// is told so once it knows that it does (see <see cref="TellEarlyComers"/>), and one who comes in before the round
    /// of the save with them is through, once it is (see <see cref="TellComersBeforeCheck"/>).
    /// </summary>
    private void SendOwnRoomTo(ClientPlayerData player) {
        if (!_checkedMembers.Contains(player.Id)) {
            _comersBeforeCheck.Add(player.Id);
        }

        // Which creatures this game runs, whether it runs the room or not (see CoopSave.OwnRunners)
        TellRunsTo(player);
        if (OwnCreatures.SceneRole?.Invoke() == null) {
            return;
        }

        SendBroughtBackTo(player);
        SendRoomPicksTo(player);
        SendOwnCreaturesTo(player);
    }

    /// <summary>
    /// Tells the members of a round of the save that just finished who came into the room while it ran what a member who
    /// comes in is told of the creatures here (see <see cref="SendOwnRoomTo"/>). A player who joins comes into the room
    /// of the scene host's player as their game loads the save, a moment before the round with them is through: their
    /// game had every creature here where the room starts it, and ran it from there by itself. The flyer of the bone
    /// town that patrols up high set off on its round from the start there, ahead of the scene host's, whose steps the
    /// user's game then took for the ones it had taken by itself already: it waited 6.0 s for one it had not, and was
    /// put 19.0 to where the scene host's was (the user's log of 12-01, 20:10:32.898 to 38.949; both joins of that
    /// evening came in 0.6 s and 0.7 s before the round was through, and were told nothing).
    /// </summary>
    private void TellComersBeforeCheck(List<ClientPlayerData> members) {
        foreach (var member in members) {
            if (!_comersBeforeCheck.Remove(member.Id) || !member.IsInLocalScene) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] {member.Username} came in before the round of the save with them was through, and " +
                "is told now what a member who comes in is told"
            );
            SendOwnRoomTo(member);
        }
    }

    /// <summary>
    /// Tells the members in the room what is told of the creatures here that every game runs by itself, once this
    /// game is settled as the one that runs the room after they came in (EntityManager.SettledAsHostWithOthersIn):
    /// as a game is told who is in the room as it comes in, before it is told that it runs it, the members in the
    /// room went untold, and one whose game had out another pattern of the drillers of a room kept it all through the
    /// visit, as the group never picks again there (review of 6db4406). They were not told either where the creatures
    /// are, which the creatures' next steps mend, nor of a creature dead here, which no step mends.
    /// </summary>
    public void TellEarlyComers() {
        foreach (var member in GetCheckedMembers()) {
            if (!member.IsInLocalScene) {
                continue;
            }

            Logger.Info(
                $"[Own creatures] {member.Username} came in before this game knew that it runs the room, and is told " +
                "now what a member who comes in is told"
            );
            SendBroughtBackTo(member);
            SendRoomPicksTo(member);
            SendOwnCreaturesTo(member);
        }
    }

    /// <summary>
    /// Tells a member who came into the room which of the children of each group here that holds creatures that every
    /// game runs by itself are out, if this game is the scene host's (see <see cref="TellRoomPick"/>): their game,
    /// which picked as it loaded the room, has them out so too.
    /// </summary>
    private void SendRoomPicksTo(ClientPlayerData player) {
        if (!_checkedMembers.Contains(player.Id) || IsSceneHost?.Invoke() != true ||
            IsLeavingOnDebugTrip?.Invoke() == true) {
            return;
        }

        foreach (var piles in Object.FindObjectsByType<ActivateRandomObjectsPersistent>(FindObjectsSortMode.None)) {
            TellRoomPick(piles.transform, ScenePath.Get(piles.transform), player);
        }

        if (OwnCreatures.Count == 0) {
            return;
        }

        foreach (var group in Object.FindObjectsByType<ActivateRandomChild>(FindObjectsSortMode.None)) {
            if (HoldsOwnCreature(group.transform)) {
                TellRoomPick(group.transform, ScenePath.Get(group.transform), player);
            }
        }

        foreach (var test in Object.FindObjectsByType<TestGameObjectActivator>(FindObjectsSortMode.None)) {
            if (HoldsAlly(test.transform)) {
                TellRoomPick(test.transform, ScenePath.Get(test.transform), player);
            }
        }

        foreach (var (range, round, holds) in GamePatcher.LarvaRounds) {
            var update = LarvaRound(range, round, holds);
            update.TargetId = player.Id;
            Send(update);
        }

        foreach (var (scene, parts) in GamePatcher.RoomRollsToTell) {
            var update = RoomRolls(
                scene,
                parts.Select(roll => roll.Path).ToList(),
                parts.SelectMany(roll => new[] { roll.Kind, roll.Next }).ToList(),
                true
            );
            update.TargetId = player.Id;
            Send(update);
        }
    }

    /// <summary>
    /// The word of the rounds that parts of a scene of the room that roll their own dice roll next in this game, the
    /// scene host's (see GamePatcher.RoomDice): the scene, the paths of the parts, by the part that they share first
    /// (see GamePatcher.SharedPathParts), and for each what it rolls and the round; and whether it is what they rolled
    /// before the player it is for came in, or what they rolled just now.
    /// </summary>
    private static CoopSaveUpdate RoomRolls(string scene, List<string> paths, List<int> rounds, bool cameIn) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomRolls,
            Key = cameIn ? 1UL : 0UL,
            Scene = scene,
            Names = GamePatcher.SharedPathParts(paths),
            Amounts = rounds
        };
    }

    /// <summary>
    /// Takes the word of the scene host's game of the rounds that parts of the room that roll their own dice roll next
    /// there (see <see cref="RoomRolls"/>). The word as the player of this game came in tells it too that what it rolled
    /// in that scene so far gets no word of its own (see GamePatcher.TakeRoomRollsCameIn).
    /// </summary>
    private static void OnRoomRolls(ClientPlayerData player, CoopSaveUpdate update) {
        var cameIn = update.Key == 1;
        var paths = GamePatcher.PathsFromShared(update.Names);
        if (cameIn) {
            Logger.Info(
                $"[Room dice] {paths.Count} part(s) of '{update.Scene}' rolled more than once in " +
                $"{player.Username}'s game before this game came in"
            );
            GamePatcher.TakeRoomRollsCameIn(update.Scene);
        }

        for (var i = 0; i < paths.Count && 2 * i + 1 < update.Amounts.Count; i++) {
            if (ScenePath.Find(paths[i], update.Scene) is { } thing) {
                GamePatcher.TakeRoomRoll(thing, update.Amounts[2 * i], update.Amounts[2 * i + 1], cameIn);
            }
        }
    }

    /// <summary>
    /// The word of which round of their dice the larvae of a range are at here, and of whether a player is in it (see
    /// GamePatcher.PlainCreatures).
    /// </summary>
    private static CoopSaveUpdate LarvaRound(GameObject range, int round, bool holds) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.LarvaRound,
            Scene = range.scene.name,
            ObjectPath = ScenePath.Get(range.transform),
            Amounts = [round, holds ? 1 : 0]
        };
    }

    /// <summary>
    /// Takes the word of the scene host's game of which round of their dice the larvae of a range are at there, and of
    /// whether a player is in it (see <see cref="LarvaRound"/>).
    /// </summary>
    private static void OnLarvaRound(ClientPlayerData player, CoopSaveUpdate update) {
        var round = update.Amounts[0];
        var holds = update.Amounts[1] != 0;
        Logger.Info(
            $"[Larvae] The larvae of '{update.ObjectPath}' are at round {round} in {player.Username}'s game, with " +
            (holds ? "a player in there" : "nobody in there")
        );
        if (ScenePath.Find(update.ObjectPath, update.Scene) is { } range &&
            range.TryGetComponent<TrackTriggerObjects>(out var trigger)) {
            GamePatcher.TakeLarvaRound(trigger, round, holds);
        }
    }

    /// <summary>
    /// The word of which children a timer of the room that looks at players switched on in this game, the scene
    /// host's, by their numbers under it (see GamePatcher.TimedPicks).
    /// </summary>
    private static CoopSaveUpdate TimedPick(GameObject timer, List<int> children) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.TimedPick,
            Scene = timer.scene.name,
            ObjectPath = ScenePath.Get(timer.transform),
            Amounts = children
        };
    }

    /// <summary>
    /// Takes the word of the scene host's game of which children a timer of the room that looks at players switched on
    /// there (see <see cref="TimedPick"/>): this game, which picks none by itself, switches them on too.
    /// </summary>
    private static void OnTimedPick(ClientPlayerData player, CoopSaveUpdate update) {
        if (OwnCreatures.SceneRole?.Invoke() == true) {
            Logger.Info(
                $"[Timed picks] '{update.ObjectPath}' struck in {player.Username}'s game, which this game, the scene " +
                "host's, picks by itself"
            );
            return;
        }

        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } timer) {
            Logger.Info($"[Timed picks] '{update.ObjectPath}' struck in {player.Username}'s game, and is not here");
            return;
        }

        GamePatcher.TakeTimedPick(timer, update.Amounts, player.Username);
    }

    /// <summary>
    /// Whether a creature that fights the room's creatures beside the players (see CoopSave.OwnFighters) stands in a
    /// part of the room that is right under an object.
    /// </summary>
    private static bool HoldsAlly(Transform test) {
        foreach (var pair in OwnCreatures.All) {
            if (pair.Key != null && OwnCreatures.FightsCreatures(pair.Key) &&
                pair.Key.transform.parent is { } stand && stand.parent == test) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tells which of the children of a group of the room are out here: to a member who came in, or to the members in
    /// the room, after the scene host's game picked.
    /// </summary>
    private void TellRoomPick(Transform group, string place, ClientPlayerData? to) {
        var outs = OutOf(group);
        var update = new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomPick,
            Scene = group.gameObject.scene.name,
            ObjectPath = place,
            Names = outs.Select(child => child.Name).ToList(),
            Amounts = outs.Select(child => child.On ? 1 : 0).ToList()
        };
        Logger.Info(
            $"[Room picks] '{place}' has out here {DescribeOut(outs)}, as " +
            (to != null
                ? $"{to.Username}, who came in, is told"
                : "the scene host's game picked, which the members in the room are told")
        );
        if (to == null) {
            SendToRoomMembers(update);
            return;
        }

        update.TargetId = to.Id;
        Send(update);
    }

    /// <summary>
    /// Takes the word of the scene host's game of which of the children of a group of the room are out there (see
    /// <see cref="TellRoomPick"/>): this game has them out so too, and keeps it for the picks of the group here.
    /// </summary>
    private void OnRoomPick(ClientPlayerData player, CoopSaveUpdate update) {
        var place = update.ObjectPath;
        var told = update.Names.Zip(update.Amounts, (name, on) => (name, on != 0)).ToList();
        if (OwnCreatures.SceneRole?.Invoke() == true) {
            Logger.Info(
                $"[Room picks] '{place}' has out in {player.Username}'s game {DescribeOut(told)}, which this game, " +
                "the scene host's, picks by itself"
            );
            return;
        }

        _roomPicksTold[(update.Scene, place)] = told;
        if (ScenePath.Find(place, update.Scene) is not { } group) {
            Logger.Info(
                $"[Room picks] '{place}' has out in {player.Username}'s game {DescribeOut(told)}, and is not here"
            );
            return;
        }

        Logger.Info(
            $"[Room picks] '{place}' has out in {player.Username}'s game {DescribeOut(told)}, and here " +
            $"{DescribeOut(OutOf(group.transform))}, which goes as there"
        );
        SetOut(group.transform, told);
        if (group.GetComponent<ActivateRandomObjectsPersistent>() is { } piles) {
            KeepPilesAsOut(piles);
        }
    }

    /// <summary>
    /// Has the piles of a room keep in the save which of them are out, as the game keeps its own pick of them: a bit
    /// for each of its piles, in their order.
    /// </summary>
    private static void KeepPilesAsOut(ActivateRandomObjectsPersistent piles) {
        var kept = 0;
        for (var i = 0; i < piles.objects.Count; i++) {
            if (piles.objects[i].activeSelf) {
                kept = kept.SetBitAtIndex(i);
            }
        }

        piles.bitmaskValue = kept;
    }

    /// <summary>
    /// The name of each child of a group of the room, and whether it is out.
    /// </summary>
    private static List<(string Name, bool On)> OutOf(Transform group) {
        var outs = new List<(string Name, bool On)>();
        foreach (Transform child in group) {
            outs.Add((child.name, child.gameObject.activeSelf));
        }

        return outs;
    }

    /// <summary>
    /// Has the children of a group of the room out as told, by their names: a child that the word does not name stays
    /// as it is.
    /// </summary>
    private static void SetOut(Transform group, List<(string Name, bool On)> told) {
        foreach (Transform child in group) {
            foreach (var (name, on) in told) {
                if (child.name == name && child.gameObject.activeSelf != on) {
                    child.gameObject.SetActive(on);
                }
            }
        }
    }

    /// <summary>
    /// The children of a group of the room that are out, for the log.
    /// </summary>
    private static string DescribeOut(List<(string Name, bool On)> outs) {
        var on = outs.Where(child => child.On).Select(child => $"'{child.Name}'").ToList();
        return on.Count > 0 ? string.Join(", ", on) : "none of them";
    }
}
