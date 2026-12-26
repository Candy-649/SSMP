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
/// (d355194 ran the worms in every game).
///
/// So every game picks at once, by the dice of the room, as every other part of the room that rolls does (see
/// GamePatcher.RoomDice), and the scene host's game tells the members in the room which of the group are out after each
/// pick of one that holds such a creature, and a member who comes in which are out of every such group, before what the
/// creatures here do (see <see cref="SendRoomPicksTo"/>): a game a moment behind, whose worm is still digging away, has
/// the next one out then, before the steps of it. Until 12-22 the scene host's game alone picked and the others waited
/// for the word (the user, 11-26, as the pick is made as each game loads the room, before any word of the scene host's
/// comes; the number of the visit, which every game knows by then, came four days later; the user, 12-22, to each game
/// picking by the same dice with nothing to wait for). With three or four players, each member is told so.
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
/// rosary_nest_piles: 4-6 of 13 in one room, 2 of 4 in another), of which each game had out others: it picks them at
/// random as the room loads, and keeps the pick in its save until its player rests at a bench. The game of the member
/// has them out as told and keeps that in its save (the user, 12-17). Four of the 13 lie deeper in their group than its
/// other children, under one that a test of the save switches on for all four, and were left out: two of them lay in
/// one game alone (both logs of 12-26, 20:32:22.868).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// A group of the room let one of its children out by the dice of the room (see GamePatcher.LetChildOut): of one that
    /// holds a creature that every game runs by itself, the scene host's game tells the members in the room which are
    /// out.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="round">The round of its dice.</param>
    private void OnChildLetOut(ActivateRandomChild group, int round) {
        if (!HoldsOwnCreature(group.transform)) {
            return;
        }

        var place = ScenePath.Get(group.transform);
        if (OwnCreatures.SceneRole?.Invoke() == true) {
            TellRoomPick(group.transform, place, null);
            return;
        }

        Logger.Info(
            $"[Room picks] '{place}' has out here {DescribeOut(OutOf(group.transform))}, by the dice of the room, " +
            $"round {round}"
        );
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
    /// Tells a member who came into the room what is told of the creatures here that every game runs by itself: which
    /// of them this game runs, whether it runs the room or not (see CoopSave.OwnRunners), and, if this game is the
    /// scene host's, which of the groups of the room are out, and then where the creatures are and what they do (see
    /// CoopSave.OwnCreatures).
    /// </summary>
    private void SendOwnRoomTo(ClientPlayerData player) {
        TellRunsTo(player);
        if (IsSceneHost?.Invoke() != true) {
            return;
        }

        SendBroughtBackTo(player);
        SendRoomPicksTo(player);
        SendOwnCreaturesTo(player);
    }

    /// <summary>
    /// Tells a member who came into the room which of the children of each group here that holds creatures that every
    /// game runs by itself are out, in the scene host's game (see <see cref="TellRoomPick"/>): their game, which picked
    /// as it loaded the room, has them out so too. A member who had out another pattern of the drillers of a room, and
    /// was not told, kept it all through the visit, as the group never picks again there (review of 6db4406).
    /// </summary>
    private void SendRoomPicksTo(ClientPlayerData player) {
        foreach (var piles in Object.FindObjectsByType<ActivateRandomObjectsPersistent>(FindObjectsSortMode.None)) {
            TellRoomPick(piles.transform, ScenePath.Get(piles.transform), player);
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

        foreach (var (scene, parts, next) in GamePatcher.RoomRollsToTell) {
            var update = RoomRolls(scene, parts, next, true);
            update.TargetId = player.Id;
            Send(update);
        }
    }

    /// <summary>
    /// Tells a member who came into the room how many times each action of the things of the room that roll under their
    /// place in it rolled here since it had loaded (see SharedDice.RollsSinceLoaded), one word for each scene of the
    /// room: what rolls here for the fifth time next does so there too, rather than for the first. Only the scene host's
    /// game tells it: what rolled in the game of one who has just come in would be taken by a member who follows the
    /// scene host too, and was here first (review of 84fc8f8b).
    /// </summary>
    private void SendRoomCountsTo(ClientPlayerData player) {
        if (OwnCreatures.SceneRole?.Invoke() != true) {
            return;
        }

        foreach (var scene in SharedDice.RollsSinceLoaded().GroupBy(rolls => rolls.Thing.scene.name)) {
            var rolls = scene.ToList();
            Logger.Info(
                $"[Room dice] {player.Username}, who came in, is told how often {rolls.Count} thing(s) of " +
                $"'{scene.Key}' rolled here"
            );
            Send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.RoomCounts,
                Scene = scene.Key,
                Names = GamePatcher.SharedPathParts(rolls.Select(each => ScenePath.Get(each.Thing.transform)).ToList()),
                Amounts = rolls.SelectMany(each => each.Counts.Prepend(each.Counts.Count)).ToList()
            });
        }
    }

    /// <summary>
    /// Takes the word of the scene host's game of how often the things of a scene of the room rolled there before the
    /// player of this game came in (see <see cref="SendRoomCountsTo"/>): those here roll on from there.
    /// </summary>
    private static void OnRoomCounts(ClientPlayerData player, CoopSaveUpdate update) {
        var paths = GamePatcher.PathsFromShared(update.Names);
        var taken = 0;
        var at = 0;
        foreach (var path in paths) {
            var count = update.Amounts[at];
            if (ScenePath.Find(path, update.Scene) is { } thing &&
                SharedDice.TakeRolls(thing, update.Amounts.GetRange(at + 1, count))) {
                taken++;
            }

            at += 1 + count;
        }

        Logger.Info(
            $"[Room dice] {taken} of {paths.Count} thing(s) of '{update.Scene}' that rolled in {player.Username}'s " +
            "game before this one came in go on from there"
        );
    }

    /// <summary>
    /// The word of the rounds that parts of a scene of the room that roll their own dice roll next in this game, the
    /// scene host's (see GamePatcher.RoomDice): the scene, the paths of the parts with what each rolls, by the part that
    /// they share first (see GamePatcher.SharedPathParts), and the round of each; and whether it is what they rolled
    /// before the player it is for came in, or what they rolled just now.
    /// </summary>
    private static CoopSaveUpdate RoomRolls(string scene, List<string> parts, List<int> rounds, bool cameIn) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RoomRolls,
            Key = cameIn ? 1UL : 0UL,
            Scene = scene,
            Names = GamePatcher.SharedPathParts(parts),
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
        var parts = GamePatcher.PathsFromShared(update.Names);
        if (cameIn) {
            Logger.Info(
                $"[Room dice] {parts.Count} part(s) of '{update.Scene}' rolled in {player.Username}'s game since the " +
                "room loaded there, before this game came in"
            );
            GamePatcher.TakeRoomRollsCameIn(update.Scene);
        }

        for (var i = 0; i < parts.Count; i++) {
            GamePatcher.TakeRoomRoll(update.Scene, parts[i], update.Amounts[i], cameIn);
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
    /// <see cref="TellRoomPick"/>): this game has them out so too.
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
    /// What a group of the room lets out: its children, and all the piles of rosaries of its list, wherever in it they
    /// lie.
    /// </summary>
    private static List<GameObject> LetOutBy(Transform group) {
        var children = group.Cast<Transform>().Select(child => child.gameObject);
        return group.TryGetComponent<ActivateRandomObjectsPersistent>(out var piles)
            ? children.Union(piles.objects).ToList()
            : children.ToList();
    }

    /// <summary>
    /// The name of each thing that a group of the room lets out, and whether it is out.
    /// </summary>
    private static List<(string Name, bool On)> OutOf(Transform group) {
        return LetOutBy(group).ConvertAll(thing => (thing.name, thing.activeSelf));
    }

    /// <summary>
    /// Has what a group of the room lets out be out as told, by the names: a thing that the word does not name stays as
    /// it is.
    /// </summary>
    private static void SetOut(Transform group, List<(string Name, bool On)> told) {
        foreach (var thing in LetOutBy(group)) {
            foreach (var (name, on) in told) {
                if (thing.name == name && thing.activeSelf != on) {
                    thing.SetActive(on);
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
