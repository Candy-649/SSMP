using System;
using HutongGames.PlayMaker;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// Fights that a player calls with something of their own, the first time that they are met: the boss of a lake comes
/// up as a player hooks it with their line, and the one in the garden of a memory as a player turns to leave it. A
/// machine of the room plays the intro of the fight then, the rumble, the water or the floor that breaks, and the arena
/// around it, and sends the boss in, and only the game of the player who called it hears of it. Such a call goes as a
/// challenge at a spot does (see BossRoomCoop.ChallengeSpots): one made before every player is in the room, where the
/// room did not wait for them before, is kept until they are, as any start of a fight is (see BossRoomCoop.HeldEvents),
/// while the one who made it may move in the room but not leave it, and goes on by itself as the last one comes in;
/// then the game that it is made in tells the others, whose room plays the intro too and takes their player into it as
/// it takes one who comes back to the fight later, whom the game takes in the same way without a call. One who lies in
/// their cocoon there is left as they are. Before, a call made too early was only refused with a word that the player
/// waits, and had to be made again once everyone was there (code tidy 12-24). The boss in the garden came down for both
/// as one turned to leave, but the floor broke under that one alone: the other stood on it for 11 s, over the fight,
/// until they turned to leave too (two test games, 12-24).
/// </summary>
internal partial class BossRoomCoop {
    /// <summary>
    /// The calls: the machine of the room that hears each, the state that it waits for it in, the state by which the
    /// intro takes in a player who comes back to the fight, or the intro itself, and what holds the one who calls until
    /// the intro lets go, if anything does.
    /// </summary>
    private static readonly FightCall[] FightCalls = [
        new(
            "bay_cave_10", "Boss Scene", "Intro Sequence", "Unencountered", "HOOKED BOSS", "Encounter Capture",
            "Tool Attacks", "Transition To Roar Lock"
        ),
        new("shellwood_11b_memory", "Boss Scene", "Control", "Enter 2", "TRY EXIT", "Scream")
    ];

    /// <summary>
    /// Holds back a call of a fight (see <see cref="FightCalls"/>) until every player is in the room, and has the
    /// intro of the fight play in the games of the others as it goes on here.
    /// </summary>
    /// <returns>Whether the call is held back.</returns>
    private bool TryHoldFightCall(Fsm fsm, FsmState state, string eventName) {
        if (FindFightCall(fsm.Name, state.Name, eventName) is not { } call || fsm.GameObject is not { } caller ||
            caller == null || caller.name != call.ObjectName ||
            !string.Equals(caller.scene.name, call.SceneName, StringComparison.OrdinalIgnoreCase) ||
            GetBossRoom(fsm) is not { } room) {
            return false;
        }

        // Told to the others already as it was let go (see ReleaseHeldEvents)
        if (_resentKept == fsm) {
            return false;
        }

        // The shape that it was kept with, while it is kept: it is asked again in every frame then
        var shape = FindHeld(fsm, state, eventName)?.Shape ?? GetRoomShape(room, GetLocalAnchor(room, fsm));
        if (!room.Started && !AreAllInRoom(shape)) {
            var held = KeepUntilAllInRoom(fsm, state, eventName, room, shape, "every player is in the room");

            // What calls has the hero stand through the roar of the intro too, which would never let go of them while
            // the call is kept: let go for as long as it is, also when they call again meanwhile
            if (call.HeroFsmName != null) {
                held.HeroHoldSwitch ??= HeroController.instance.gameObject.LocateMyFSM(call.HeroFsmName).FsmVariables
                    .GetFsmBool(call.HeroHold);
                held.HeroHoldSwitch.Value = false;
            }

            return true;
        }

        Logger.Info($"'{eventName}' at '{GetPath(fsm)}' starts the fight in every game: every player is in the room");
        Send(BossRoomUpdateKind.FightCalled, fsm, state.Name, call.ElsewhereState, eventName);
        OnBossFightStarting(room);
        return false;
    }

    /// <summary>
    /// The call of a fight (see <see cref="FightCalls"/>) that an event of a state of a machine could be, by their
    /// names alone, or null. Every event of every machine comes here.
    /// </summary>
    private static FightCall? FindFightCall(string fsmName, string stateName, string eventName) {
        foreach (var call in FightCalls) {
            if (call.EventName == eventName && call.StateName == stateName && call.FsmName == fsmName) {
                return call;
            }
        }

        return null;
    }

    /// <summary>
    /// Plays the intro of a fight that another player called (see <see cref="FightCalls"/>) here too, with the local
    /// player taken into it.
    /// </summary>
    private void OnFightCalled(BossRoomUpdate update) {
        if (FindFsm(update.Path, update.FsmName) is not { } fsm || fsm.ActiveStateName != update.FromState) {
            Logger.Info($"Another player called the fight at '{update.Path}', which waits for no call here");
            return;
        }

        Logger.Info(
            $"Another player called the fight at '{update.Path}' ('{update.EventName}'), which starts here too"
        );
        OnBossFightStarting(fsm);
        fsm.SetStateAsItRuns(
            PlayerTargetRegistry.IsPlayerDown(HeroController.instance.gameObject)
                ? GetTransition(fsm.ActiveState, update.EventName)!.ToState
                : update.ToState
        );
    }

    /// <summary>
    /// A call of a fight by a player (see <see cref="FightCalls"/>).
    /// </summary>
    /// <param name="SceneName">The scene that it is in.</param>
    /// <param name="ObjectName">The name of the object of the machine that hears it.</param>
    /// <param name="FsmName">The name of the machine.</param>
    /// <param name="StateName">The state in which it waits for the call.</param>
    /// <param name="EventName">The call.</param>
    /// <param name="ElsewhereState">The state that the machine goes into in the games of the other players.</param>
    /// <param name="HeroFsmName">The state machine of the hero that what calls has hold them through the intro, or null
    /// where it does not.</param>
    /// <param name="HeroHold">The switch of it that what calls sets for that, right before the call.</param>
    private record FightCall(
        string SceneName,
        string ObjectName,
        string FsmName,
        string StateName,
        string EventName,
        string ElsewhereState,
        string? HeroFsmName = null,
        string? HeroHold = null
    );
}
