using System;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things that break and that the game counts as creatures it killed, though they have no health: the lanterns
/// that summon fireballs, whose break the game writes into the journal as a kill. They go as the creatures go (USER
/// 11-14 "火灯就按照小怪来"). A player who walks into a room that others are in sees each of them as it stands there
/// now, broken or with the hits it took, as they see a creature: a lantern that the partner broke stood whole in the
/// game of a player who had rested elsewhere and came back while the partner was still in the room, and took three
/// more hits there (the friend's game on 11-13 at 21:24:39, "Wisp Flame Lantern/lamp/Active|Breakable: here "on,
/// isBroken=false, hitsLeft=4", partner "on, isBroken=true, hitsLeft=0""). And its break goes into the save of every
/// member, as the death of a creature does (see CoopSave.CreatureDeaths), so that once everyone has left, the room
/// brings it back as the game does, at the next rest, for everyone alike.
///
/// So does every other thing of the room whose break goes between the games (see CoopHits.TellsBreak), like barrels,
/// lamps, plants and spools of silk, as long as someone is in the room: whole again for one who went out and came back,
/// they lay broken for the one who had stayed (13 of them in the bay's basement, both logs of 12-22, 21:53:26). One that
/// gives something as it breaks is no other (USER 12-23 "会掉东西的为啥是完好的，会掉丝的丝轴？其实我们是同步的，所以规则应该是同步的东西
/// 都要看到的就是那个样子"), and the silk that is left on a spool goes with it. A wall or a window that breaks for good is
/// broken in the save of every member already as they come in (see CoopSave.WorldChanges).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Whether a saved object is a thing that the game counts as a creature it killed though it has no health: a state
    /// machine on it writes the kill into the journal. Only machines that have started are looked at, as asking for the
    /// actions of one that has not breaks it; a thing has started by the time it breaks.
    /// </summary>
    private static bool CountsAsAKill(PersistentBoolItem item) {
        foreach (var fsm in item.GetComponents<PlayMakerFSM>()) {
            if (fsm.Fsm is not { Started: true }) {
                continue;
            }

            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action is global::RecordJournalKill or global::RecordJournalKillV2) {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Tells a member who just walked into the room how each thing here stands whose break they would have been told of,
    /// for each that does not stand as its room loads it: broken, which switches some of them off, or with hits or the
    /// silk on it taken.
    /// </summary>
    /// <param name="player">The member.</param>
    private void SendBreakingCreaturesTo(ClientPlayerData player) {
        foreach (var breakable in Object.FindObjectsByType<Breakable>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (!breakable.isBroken && (!breakable.isActiveAndEnabled ||
                                        breakable.hitsLeft >= breakable.hitsToBreak &&
                                        breakable.silkHits >= breakable.startSilkHits) ||
                !CoopHits.TellsBreak(breakable)) {
                continue;
            }

            var path = ScenePath.Get(breakable.transform);
            Send(new CoopSaveUpdate {
                TargetId = player.Id,
                Kind = CoopSaveUpdateKind.BreakingCreature,
                Scene = breakable.gameObject.scene.name,
                ObjectPath = path,
                Part = (ushort) Array.IndexOf(breakable.GetComponents<Breakable>(), breakable),
                PartCount = (ushort) (breakable.isBroken ? 1 : 0),
                Amounts = [breakable.hitsLeft, breakable.silkHits]
            });
            Logger.Info(
                $"[Breaks] {player.Username}, who came in, is told how '{path}' stands here: " +
                (breakable.isBroken
                    ? "broken"
                    : $"{breakable.hitsLeft} of {breakable.hitsToBreak} hits left, {breakable.silkHits} of silk")
            );
        }
    }

    /// <summary>
    /// Has a thing that breaks stand as it does in the game of a member who was in the room as the local player came in:
    /// broken, the way its room loads it when it is, or with as few hits and as little silk left as there. One that is
    /// broken here already, or has no more left, stays as it is, so that the most broken goes when more members are in the
    /// room.
    /// </summary>
    /// <param name="player">The member.</param>
    /// <param name="update">How the thing stands in their game.</param>
    private void OnBreakingCreature(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player) ||
            update.Amounts.Count < 2) {
            return;
        }

        if (ScenePath.Find(update.ObjectPath, update.Scene) is not { } found ||
            found.GetComponents<Breakable>() is not { } parts || update.Part >= parts.Length) {
            Logger.Info($"[Breaks] '{update.ObjectPath}' of the room of {player.Username} is not here");
            return;
        }

        var breakable = parts[update.Part];

        var broken = update.PartCount != 0;
        var hitsLeft = update.Amounts[0];
        var silkLeft = update.Amounts[1];
        var there = broken ? "broken" : $"{hitsLeft} of {breakable.hitsToBreak} hits left, {silkLeft} of silk";
        var here = $"{breakable.hitsLeft} of {breakable.hitsToBreak} hits left, {breakable.silkHits} of silk";
        if (breakable.isBroken || !broken && hitsLeft >= breakable.hitsLeft && silkLeft >= breakable.silkHits) {
            Logger.Info(
                $"[Breaks] '{update.ObjectPath}' is {there} in the game of {player.Username}, and here " +
                (breakable.isBroken ? "broken" : here) + " already: kept"
            );
            return;
        }

        // The silk on it goes as the hits of the others took it (Breakable.Hit)
        if (broken || silkLeft < breakable.silkHits) {
            breakable.silkHits = broken ? 0 : silkLeft;
            if (breakable.silkDropsCondition != null) {
                breakable.silkDropsCondition.SetActive(false);
            }

            if (breakable.threadThinObject != null) {
                breakable.threadThinObject.SetActive(breakable.silkHits == 1);
            }
        }

        if (broken) {
            // What its saved value does to it when its room loads it broken (Breakable.Awake)
            breakable.isBroken = true;
            breakable.SetAlreadyBroken();
        } else {
            breakable.hitsLeft = Mathf.Min(breakable.hitsLeft, hitsLeft);
        }

        Logger.Info(
            $"[Breaks] '{update.ObjectPath}' is {there} in the game of {player.Username}, who was in the room as the " +
            $"local player came in, and stood here with {here}: so here too"
        );
    }
}
