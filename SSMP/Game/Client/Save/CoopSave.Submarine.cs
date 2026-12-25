using System;
using System.Linq;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The submarine takes everyone who is in it along to the place that one of them picks on its map (the user, 12-22).
/// Before, each player went where they picked themselves, alone.
///
/// The game of the player who picked tells the others in the submarine where it goes as its hatch closes for the way.
/// Each of theirs puts its own player at the wheel then, by the steps of the game that talking to it takes, with the
/// place picked already: it opens no map, asks its player what the game asks about a place before it goes there, and
/// closes the hatch, fades, saves and shows the film of the way as for a pick of their own. So it is left to each game
/// whether its player can go there, and nobody answers for them.
///
/// One who sits on a bench there is stood up first, by the bench, one who lies waiting to be pulled up gets up, and one
/// who has the map open has the place picked on it. One with a menu open or in a talk goes as soon as that is over, and
/// one who came aboard at the very place picked stays: its hatch leads there for them. Of two who pick at the same
/// moment, every game takes the place that comes first in the game's list of them.
///
/// At the flying ships, where everyone goes on by them, the submarine lies as long as anyone is on its deck (see
/// <see cref="KeepBerth"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The scene of the inside of the submarine.
    /// </summary>
    private const string SubmarineScene = "Bay_Submersible";

    /// <summary>
    /// The path of the wheel of the submarine in its scene, and the name of the FSM that runs it.
    /// </summary>
    private const string SubmarineWheelPath = "Submersible Interior Control/Machine";

    private const string SubmarineWheelFsmName = "Sub Map";

    /// <summary>
    /// The states of the wheel that wait for a player, the second one with something that can be put in there.
    /// </summary>
    private static readonly string[] SubmarineWaitingStates = ["Idle", "Shells Inspect Idle"];

    /// <summary>
    /// The state of the wheel that has the map open.
    /// </summary>
    private const string SubmarineMapState = "Open map";

    /// <summary>
    /// The state of the wheel that closes the hatch, once a place is picked and the player said yes to it.
    /// </summary>
    private const string SubmarineLeavesState = "Fade Start";

    /// <summary>
    /// The state of the wheel that tells its player that the submarine goes nowhere from where they came aboard.
    /// </summary>
    private const string SubmarineStaysState = "Can't Travel Dlg";

    /// <summary>
    /// The variables of the wheel that hold the place that it goes to and the name of the scene of that place.
    /// </summary>
    private const string SubmarinePlaceVariable = "Target Location";

    private const string SubmarineSceneVariable = "To Scene";

    /// <summary>
    /// The state machine that has the submarine lie at the first of the flying ships, by its object and its name, the
    /// states of it that have the submarine leave and lie there again, and the variable that holds the submarine.
    /// </summary>
    private const string BerthObjectName = "Armada Scene State Control", BerthFsmName = "FSM", BerthLeftState = "Leave",
        BerthTakenState = "Here", BerthSubmarineVariable = "Submersible";

    /// <summary>
    /// The state of a bench that a player sits on, and the event that stands them up from it.
    /// </summary>
    private const string BenchRestingState = "Resting";

    private const string BenchGetUpEvent = "GET UP";

    /// <summary>
    /// Where the submarine goes: the place, and the way that the film shows it going (see FastTravelCutscene).
    /// </summary>
    private readonly record struct SubmarineTrip(BaySubTravelLocations Place, float Direction);

    /// <summary>
    /// The wheel of the submarine that the local player is in, which goes with its scene.
    /// </summary>
    private sealed class SubmarineWheel(PlayMakerFSM machine) {
        public readonly PlayMakerFSM Machine = machine;

        /// <summary>
        /// Where another player's pick takes the submarine, until the wheel here has that.
        /// </summary>
        public SubmarineTrip? Told;

        /// <summary>
        /// Whether the place that the wheel has here is another player's pick.
        /// </summary>
        public bool IsAnothers;

        /// <summary>
        /// Where the submarine is leaving for here, once its hatch closes.
        /// </summary>
        public SubmarineTrip? Leaving;
    }

    /// <summary>
    /// The wheel of the submarine as it was last found (see <see cref="FindSubmarineWheel"/>).
    /// </summary>
    private SubmarineWheel? _submarineWheel;

    /// <summary>
    /// The state machine of the berth at the flying ships, once the submarine left it here, and whether it lies there
    /// again for a member who is on it.
    /// </summary>
    private Fsm? _berth;
    private bool _berthKept;

    /// <summary>
    /// Registers the hook of the submarine.
    /// </summary>
    private void RegisterSubmarineHooks() {
        _hooks.Add(
            typeof(OpenBaySubTravelMap).GetMethod("OnEnter", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<OpenBaySubTravelMap>, OpenBaySubTravelMap>(OnOpenSubmarineMap)
        );
    }

    /// <summary>
    /// The wheel of the submarine that the local player is in, or null in every other room.
    /// </summary>
    private SubmarineWheel? FindSubmarineWheel() {
        if (_submarineWheel is { } known && known.Machine != null) {
            return known;
        }

        var found = ScenePath.Find(SubmarineWheelPath, SubmarineScene);
        var machine = found == null
            ? null
            : found.GetComponents<PlayMakerFSM>().FirstOrDefault(each => each.FsmName == SubmarineWheelFsmName);
        return _submarineWheel = machine == null ? null : new SubmarineWheel(machine);
    }

    /// <summary>
    /// Tells the others in the submarine where it goes as its hatch closes here for the way, unless it goes there by the
    /// pick of one of them.
    /// </summary>
    private void NoteSubmarineLeaves(Fsm fsm, FsmState toState) {
        if (toState.Name is not (SubmarineLeavesState or SubmarineStaysState) || fsm.Name != SubmarineWheelFsmName ||
            FindSubmarineWheel() is not { } wheel || wheel.Machine.Fsm != fsm) {
            return;
        }

        if (toState.Name == SubmarineStaysState) {
            wheel.Told = null;
            return;
        }

        // Picked here while another player's pick, by which the submarine left already, waited for the local player
        if (wheel.Told is { } told) {
            TakeSubmarineTrip(wheel, told);
            TurnSubmarine(wheel, told);
        }

        var trip = new SubmarineTrip(
            (BaySubTravelLocations) fsm.Variables.FindFsmEnum(SubmarinePlaceVariable).Value,
            FastTravelCutscene.TravelDirection
        );
        wheel.Leaving = trip;
        if (wheel.IsAnothers) {
            // The one who picked is at the wheel, not the local player, who may stand anywhere
            foreach (var action in toState.Actions) {
                if (action is Tk2dPlayAnimationWithEvents or PlayRandomAudioClipTable) {
                    action.Enabled = false;
                }
            }

            Logger.Info($"[Submarine] The submarine leaves for '{trip.Place}' here too");
            return;
        }

        Logger.Info($"[Submarine] The local player takes the submarine to '{trip.Place}', with everyone who is in it");
        SendToRoomMembers(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.SubmarineLeaves,
            Scene = SubmarineScene,
            Amounts = [(int) trip.Place],
            Values = [trip.Direction]
        });
    }

    /// <summary>
    /// Takes the word of another player's game that the submarine leaves for the place that they picked: the local player
    /// goes along (see <see cref="UpdateSubmarine"/>).
    /// </summary>
    private void OnSubmarineLeaves(ClientPlayerData player, CoopSaveUpdate update) {
        if (FindSubmarineWheel() is not { } wheel) {
            Logger.Info($"[Submarine] {player.Username} left with the submarine, which the local player is not in");
            return;
        }

        var trip = new SubmarineTrip((BaySubTravelLocations) update.Amounts[0], update.Values[0]);
        if ((wheel.Leaving ?? wheel.Told) is { } other && OrderOf(other) <= OrderOf(trip)) {
            Logger.Info(
                $"[Submarine] {player.Username} picked '{trip.Place}' at the same moment, and the submarine goes to " +
                $"'{other.Place}'"
            );
            return;
        }

        // Each player's submarine is at the island where they came aboard
        if (wheel.Leaving == null && PlayerData.instance.BaySubmersibleLocation == trip.Place) {
            Logger.Info(
                $"[Submarine] {player.Username} takes the submarine to '{trip.Place}', where the local player came " +
                "aboard, so they stay"
            );
            wheel.Told = null;
            return;
        }

        Logger.Info($"[Submarine] {player.Username} takes the submarine to '{trip.Place}', the local player with them");
        if (wheel.Leaving != null) {
            TurnSubmarine(wheel, trip);
            wheel.Leaving = trip;
            return;
        }

        wheel.Told = trip;
        Chat(Lang.Pick(
            $"{player.Username} picked where to go, and the submarine takes you along.",
            $"{player.Username} 选好了目的地，潜艇带你一起过去。"
        ));
    }

    /// <summary>
    /// The order in which places come before others for players who pick at the same moment: as the game lists them, but
    /// the one that it asks about before it goes there last, so that nobody is taken there who was not asked.
    /// </summary>
    private static int OrderOf(SubmarineTrip trip) {
        return trip.Place == BaySubTravelLocations.Armada ? int.MaxValue : (int) trip.Place;
    }

    /// <summary>
    /// Has a submarine that is leaving here go to another place than the one it was leaving for: what the wheel set for
    /// that place before its film is set anew.
    /// </summary>
    private static void TurnSubmarine(SubmarineWheel wheel, SubmarineTrip trip) {
        var variables = wheel.Machine.FsmVariables;
        variables.FindFsmEnum(SubmarinePlaceVariable).Value = trip.Place;
        variables.FindFsmString(SubmarineSceneVariable).Value = FastTravelScenes.GetSceneName(trip.Place);
        PlayerData.instance.BaySubmersibleLocation = trip.Place;
        FastTravelCutscene.TravelDirection = trip.Direction;
    }

    /// <summary>
    /// Notes that the wheel here has the pick of another player.
    /// </summary>
    private static void TakeSubmarineTrip(SubmarineWheel wheel, SubmarineTrip trip) {
        wheel.Told = null;
        wheel.IsAnothers = true;
        FastTravelCutscene.TravelDirection = trip.Direction;
    }

    /// <summary>
    /// Hook for the wheel opening the map of the places: with the pick of another player, it has its place already, and
    /// goes on as if it had been picked on the map.
    /// </summary>
    private void OnOpenSubmarineMap(Action<OpenBaySubTravelMap> orig, OpenBaySubTravelMap self) {
        if (_submarineWheel is not { } wheel || wheel.Machine == null || wheel.Machine.Fsm != self.Fsm) {
            orig(self);
            return;
        }

        if (wheel.Told is not { } trip) {
            wheel.IsAnothers = false;
            orig(self);
            return;
        }

        TakeSubmarineTrip(wheel, trip);
        self.StoreLocation.Value = trip.Place;
        GameCameras.instance.HUDOut();
        self.Fsm.Event(self.ClosedEvent);
        self.Finish();
    }

    /// <summary>
    /// Takes the local player along as the submarine leaves by the pick of another player, as soon as they can go.
    /// </summary>
    private void UpdateSubmarine() {
        if (_submarineWheel is not { Told: { } trip } wheel || wheel.Machine == null) {
            return;
        }

        // They have the map open: the place is picked on it, and the map closes
        var machine = wheel.Machine;
        if (machine.ActiveStateName == SubmarineMapState) {
            var action = machine.Fsm.ActiveState.Actions.OfType<OpenBaySubTravelMap>().First();
            TakeSubmarineTrip(wheel, trip);
            action.StoreLocation.Value = trip.Place;
            action.SpawnedMap.Value.GetComponent<BaySubTravelMap>().ConfirmLocation(trip.Place);
            FastTravelCutscene.TravelDirection = trip.Direction;
            return;
        }

        if (HeroController.instance is not { } hero ||
            global::GameManager.instance is not { } gameManager || PlayerData.instance is not { } playerData) {
            return;
        }

        StandUpTakenAlong(
            "The submarine",
            Lang.Pick("The submarine leaves. You are back on your feet.", "潜艇要开了，你站起来了。")
        );

        if (playerData.atBench && !playerData.isInventoryOpen && !gameManager.IsGamePaused()) {
            var bench = PlayMakerFSM.FsmList.Find(
                each => each != null && each.FsmName == BenchFsmName && each.ActiveStateName == BenchRestingState &&
                        each.FsmVariables.FindFsmBool(AtThisBenchVariable) is { Value: true }
            );
            if (bench != null) {
                Logger.Info("[Submarine] The local player gets up from the bench, as the submarine takes them along");
                bench.SendEvent(BenchGetUpEvent);
            }

            return;
        }

        if (!CanMoveHeroNow(gameManager, hero) || !SubmarineWaitingStates.Contains(machine.ActiveStateName)) {
            return;
        }

        machine.GetComponent<PlayMakerNPC>().StartDialogueImmediately();
    }

    /// <summary>
    /// Notes that the submarine leaves the flying ships here, as the local player went aboard the first of them.
    /// </summary>
    private void NoteBerthLeft(Fsm fsm, FsmState toState) {
        if (toState.Name == BerthLeftState && fsm.Name == BerthFsmName && fsm.GameObjectName == BerthObjectName) {
            _berth = fsm;
            _berthKept = false;
        }
    }

    /// <summary>
    /// Has the submarine lie at the flying ships as long as anyone is on its deck, as a ship that a member is on stays
    /// (see CoopSave.BroughtBack). Each game has it leave as its own player goes aboard the first ship, and lie there
    /// again as they fall and stand up on it: a member who still stood on it went off with it here, 19 from where they
    /// were (two test games, 12-25).
    /// </summary>
    private void KeepBerth() {
        if (_berth is not { } berth || berth.FsmComponent == null) {
            return;
        }

        var submarine = berth.Variables.FindFsmGameObject(BerthSubmarineVariable).Value.transform;
        var member = GetRoomMemberBodies().Find(each => each.Floor != null && each.Floor.IsChildOf(submarine));
        if (berth.ActiveStateName == BerthLeftState) {
            if (member != null) {
                Logger.Info($"[Submarine] {member.Username} is on the submarine that left the ships here: it is back");
                berth.SetStateAsItRuns(BerthTakenState);
                _berthKept = true;
            }

            return;
        }

        if (_berthKept && berth.ActiveStateName == BerthTakenState && member == null &&
            CarryingFloor.Under(HeroController.instance)?.Transform.IsChildOf(submarine) != true) {
            Logger.Info("[Submarine] Nobody is on the submarine any more, so it leaves the ships");
            berth.SetStateAsItRuns(BerthLeftState);
        }
    }
}
