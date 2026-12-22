using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// How the beast of a bellway station starts as the room loads: awake, or one time in five asleep, by the dice of the
/// room, alike in every game, as everything of the room rolls (see <see cref="RoomRollNameOf"/>). Each game picked for
/// itself, so on about one visit in three the players saw it asleep in one game and awake in the other (USER 11-04
/// "我们坐电梯切换房间的时候有时候看到钟道兽的形态不一致").
///
/// But the beast starts awake without a pick for the player that it carried in, or who came by teleport. The game of
/// that player tells the others in the room that it is awake, and every game that knows so tells whoever walks in later.
/// Where it sleeps, as it picked, it wakes as the game wakes it; one that hasn't picked yet starts awake. Before, only
/// the scene host's game told the others, how its own beast started, and they waited for the word where they picked, for
/// up to 3 s (USER 11-30 "钟道兽载着人进来有什么特殊的？不都是进房间？"). With three or four players too, the game of
/// whoever it carried in tells. Only the start: what a player does to the beast later, the way they wake it, each game
/// has as it comes.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// The name of the beast, and of its state machine that picks how it starts.
    /// </summary>
    private const string BeastName = "Bone Beast NPC";

    private const string BeastFsmName = "Interaction";

    /// <summary>
    /// The state in which it picks, those that its pick goes into, the first of which it also goes into for a player who
    /// came by teleport, and the one that it goes into for the player that it carried in, from where it wakes up.
    /// </summary>
    private const string BeastPicks = "Start State";

    private const string BeastAwake = "Wake Up";

    private const string BeastAsleep = "Start Asleep";

    private const string BeastWithPlayer = "Wait Finished Entering";

    /// <summary>
    /// The event that wakes it where it sleeps.
    /// </summary>
    private const string BeastWakes = "WAKE";

    /// <summary>
    /// How the beast of the room started here, awake or asleep, or null before it did.
    /// </summary>
    private string? _beastStart;

    /// <summary>
    /// The beast of the room, by its scene and its path there, once this game knows that it started awake for a player,
    /// here or in another game, which it tells whoever walks in; or null.
    /// </summary>
    private (string Scene, string Path)? _beastAwakeFor;

    /// <summary>
    /// What the beast of the room goes into from where it picks how it starts: where it is awake for a player in another
    /// game, it is here too. That it is for the local player, the others in the room are told.
    /// </summary>
    /// <param name="fsm">The state machine that changes state.</param>
    /// <param name="toState">The state it changes into.</param>
    /// <returns>The state it goes into, which may be another one.</returns>
    private FsmState TakeBeastStart(Fsm fsm, FsmState toState) {
        if (!StartsBeast(fsm, toState)) {
            return toState;
        }

        if (IsForLocalPlayer(toState)) {
            NoteBeastForLocalPlayer(fsm, toState, "which the others in the room are told");
            SendToRoomMembers(BeastWord(_beastAwakeFor!.Value));
            return toState;
        }

        _beastStart = toState.Name;
        if (_beastAwakeFor == null || _beastStart == BeastAwake) {
            Logger.Info($"The beast of '{fsm.GameObject.scene.name}' goes into '{_beastStart}' here, by the dice of the room");
            return toState;
        }

        _beastStart = BeastAwake;
        Logger.Info(
            $"The beast of '{fsm.GameObject.scene.name}' goes into '{BeastAwake}' here as it was told, rather than into " +
            $"'{toState.Name}' as it picked"
        );
        return fsm.GetState(BeastAwake);
    }

    /// <summary>
    /// Notes that the beast of the room starts awake for the local player, where the saves were not checked with a member
    /// yet, for one who comes later (see <see cref="TakeBeastStart"/>, which notes it from then on).
    /// </summary>
    /// <param name="fsm">The state machine that changes state.</param>
    /// <param name="toState">The state it changes into.</param>
    private void NoteBeastBeforeCheck(Fsm fsm, FsmState toState) {
        if (StartsBeast(fsm, toState) && IsForLocalPlayer(toState) && GetCurrentMarker() != null) {
            NoteBeastForLocalPlayer(fsm, toState, "before the saves were checked with a member");
        }
    }

    /// <summary>
    /// Notes that the beast of the room starts awake for the local player.
    /// </summary>
    private void NoteBeastForLocalPlayer(Fsm fsm, FsmState toState, string what) {
        var beast = fsm.GameObject;
        _beastStart = BeastAwake;
        _beastAwakeFor = (beast.scene.name, ScenePath.Get(beast.transform));
        Logger.Info($"The beast of '{beast.scene.name}' goes into '{toState.Name}' here for the local player, {what}");
    }

    /// <summary>
    /// Whether a change of state is the beast of a station going from where it picks how it starts.
    /// </summary>
    private static bool StartsBeast(Fsm fsm, FsmState toState) {
        return fsm.Name == BeastFsmName && fsm.ActiveStateName == BeastPicks &&
               toState.Name is BeastAwake or BeastAsleep or BeastWithPlayer &&
               fsm.GameObject is { } beast && beast.name == BeastName;
    }

    /// <summary>
    /// Whether the beast goes into a state from where it picks how it starts for the local player, without a pick.
    /// </summary>
    private static bool IsForLocalPlayer(FsmState toState) {
        return toState.Name == BeastWithPlayer || PlayerData.instance.IsTeleporting;
    }

    /// <summary>
    /// Tells a member who walked into the room that its beast started awake for a player, as every game in the room does
    /// that knows so. A member who left and comes back walks in anew.
    /// </summary>
    private void SendBeastStartTo(ClientPlayerData player) {
        if (_beastAwakeFor is { } beast) {
            Logger.Info($"Telling {player.Username}, who came in, that the beast of '{beast.Scene}' started awake for a player");
            SendToMember(player.Id, BeastWord(beast));
        }
    }

    /// <summary>
    /// The word that the beast of a room started awake for a player.
    /// </summary>
    private static CoopSaveUpdate BeastWord((string Scene, string Path) beast) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.BeastAwake,
            Scene = beast.Scene,
            ObjectPath = beast.Path
        };
    }

    /// <summary>
    /// Takes another game's word that the beast of the room started awake for a player there. One here that sleeps, as it
    /// picked, wakes as the game wakes it, and one that hasn't picked yet starts awake (see
    /// <see cref="TakeBeastStart"/>). This game tells whoever walks in after of it too.
    /// </summary>
    private void OnBeastAwake(ClientPlayerData player, CoopSaveUpdate update) {
        // Also from a member who is in the save while this game still finishes the round (see CoopSave.Newcomers)
        if (!IsFromMemberInSave(player) || !player.IsInLocalScene) {
            return;
        }

        _beastAwakeFor = (update.Scene, update.ObjectPath);
        var said = $"The beast of '{update.Scene}' started awake for a player in {player.Username}'s game";
        var sleeper = ScenePath.Find(update.ObjectPath, update.Scene) is { } beast
            ? beast.GetComponents<PlayMakerFSM>()
                .FirstOrDefault(machine => machine.FsmName == BeastFsmName && machine.ActiveStateName == BeastAsleep)
            : null;
        if (sleeper == null) {
            Logger.Info(
                said + (_beastStart == null ? ", where the one here has not picked yet" : ", and does not sleep here either")
            );
            return;
        }

        Logger.Info($"{said}, so the one here wakes from where it sleeps");
        _beastStart = BeastAwake;
        sleeper.SendEvent(BeastWakes);
    }

    /// <summary>
    /// Forgets how the beast of the room started, for a new room.
    /// </summary>
    private void ResetBeastStart() {
        _beastStart = null;
        _beastAwakeFor = null;
    }
}
