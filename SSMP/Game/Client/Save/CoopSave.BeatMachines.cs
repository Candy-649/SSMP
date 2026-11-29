using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The machines of the room that every game runs by itself to a beat of its own, like the controller of the fight with
/// the two dancers, which tells the dancers where to go at each beat and picks the dance of each part of the fight at
/// random. It goes by none of the players, so nothing of it is the scene host's to give (USER 11-29 "那凭什么由房主给
/// 位置", "那不应该只有那几个和玩家有关的听房主的吗"): it rolls under a name that every game gives it (see
/// SharedDice.RollByName), what it tells a part of the room rolls under a name made from that (see ToldParts.PassOn),
/// and what it tells the dancers each game's dancers take from it at once (see <see cref="ToldByBeatMachine"/>).
///
/// The beat of each game is its own, and two beats never fall at the same moment (USER 11-29 "无论如何都不会同一时刻跳").
/// The dance is put right as a creature's place is, at the start of a move once the two are apart (USER 11-29 "拍子就简单
/// 校准就可以了，位置怎么简单校准，拍子就怎么简单校准", "还不如和位置一样一旦错开了就在下一招开头校准一下"): the scene host's game
/// tells each state that its beat takes the machine to, with how many times its actions had rolled, and a game that
/// follows, at its own next beat, goes on to that step where that game's steps went past the one it comes to, or
/// never had it.
///
/// Before, the other game followed the controller in every state at the scene host's word, with the scene host's dice,
/// and a blow of a player that stunned a dancer gave the controller of the scene host's game the name of the blow, under
/// which its picks rolled there, while here they waited for the scene host's dice, which never came: the dancers went to
/// other places in each game in the third part of the fight, and a dancer was snapped 14 units at its next move (USER
/// 11-29 "boss 40的第三波有点奇怪，位置瞬移"). And the beat here, a moment behind, cut the first move of a dancer short
/// in the air (USER "而且出场的时候有一只不在地上").
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// A machine of the room that every game runs to a beat of its own.
    /// </summary>
    /// <param name="ObjectName">The name of its object.</param>
    /// <param name="FsmName">The name of its state machine.</param>
    /// <param name="BeatEvent">The event that its beat sends it.</param>
    /// <param name="SceneNames">The scenes it is in.</param>
    private sealed record BeatMachine(string ObjectName, string FsmName, string BeatEvent, string[] SceneNames);

    /// <summary>
    /// The machines of the room that every game runs to a beat of its own: the controller of the fights with the two
    /// dancers, in their room and in the dream room of the garden.
    /// </summary>
    private static readonly BeatMachine[] BeatMachines = [
        new("Dancer Control", "Control", "BEAT", ["Cog_Dancers_boss", "Clover_10"])
    ];

    /// <summary>
    /// How many steps by its beat a machine of the room took in this game, and the steps of the scene host's that it is
    /// yet to come to, in a game that follows the scene host's.
    /// </summary>
    private sealed class BeatFollow {
        /// <summary>
        /// The last steps that it took here by its beat, the latest last.
        /// </summary>
        public readonly List<(string State, List<int> Counts)> Own = [];

        /// <summary>
        /// The steps of the scene host's that it took nowhere here yet, as they came.
        /// </summary>
        public readonly List<(string State, List<int> Counts)> Hosts = [];

        /// <summary>
        /// The number of the latest word of the scene host's, and whose game told it.
        /// </summary>
        public (ulong Sequence, ushort From) Latest;
    }

    /// <summary>
    /// How many own steps of a machine are kept to find a step of the scene host's among (see
    /// <see cref="BeatFollow.Own"/>): the scene host's word of a step comes a moment after it, while this game's beat may
    /// have gone on.
    /// </summary>
    private const int BeatStepsKept = 2;

    /// <summary>
    /// How many steps of the scene host's a machine that it is yet to come to are kept (see
    /// <see cref="BeatFollow.Hosts"/>): one whose fight has yet to start here, as its player has yet to walk in, goes to
    /// the latest at its first step, whatever came before.
    /// </summary>
    private const int BeatStepsAhead = 8;

    /// <summary>
    /// The machines of the room here that follow the scene host's beat steps (see <see cref="BeatFollow"/>).
    /// </summary>
    private readonly Dictionary<PlayMakerFSM, BeatFollow> _beatFollows = new();

    /// <summary>
    /// The events that the machines of the room here that every game runs to a beat of their own tell others (see
    /// <see cref="IsBeatTell"/>), with the machines whose events are in.
    /// </summary>
    private readonly HashSet<string> _beatTells = [];

    /// <inheritdoc cref="_beatTells"/>
    private readonly HashSet<PlayMakerFSM> _beatTellers = [];

    /// <summary>
    /// How many beat steps this game told, which numbers each word.
    /// </summary>
    private ulong _beatStepsTold;

    /// <summary>
    /// Whether a state machine is one that every game runs to a beat of its own (see <see cref="BeatMachines"/>).
    /// </summary>
    private static BeatMachine? BeatMachineOf(PlayMakerFSM machine) {
        foreach (var beat in BeatMachines) {
            if (machine.FsmName == beat.FsmName && machine.gameObject.name == beat.ObjectName &&
                beat.SceneNames.Any(
                    scene => string.Equals(scene, machine.gameObject.scene.name, StringComparison.OrdinalIgnoreCase)
                )) {
                return beat;
            }
        }

        return null;
    }

    /// <summary>
    /// The name that a machine of the room that every game runs to a beat of its own rolls under, the same in every
    /// game.
    /// </summary>
    private static string BeatRollName(PlayMakerFSM machine) {
        return "Beat " + ScenePath.Get(machine.transform);
    }

    /// <summary>
    /// Takes a switch of a state machine of the room as a step of a machine that every game runs to a beat of its own
    /// (see above): it rolls under its name, the scene host's game tells a step by its beat, and a game that follows
    /// goes on to the scene host's latest where it is apart from it. The state it goes to.
    /// </summary>
    private FsmState TakeBeatStep(Fsm fsm, FsmState toState) {
        if (fsm.FsmComponent is not { } machine || BeatMachineOf(machine) is not { } beat) {
            return toState;
        }

        SharedDice.RollByName(machine.gameObject, BeatRollName(machine));
        if (_beatTellers.Add(machine)) {
            NoteBeatTells(fsm);
        }

        // Only a way by its beat out of the state that it is in
        if (fsm.LastTransition is not { } way || way.EventName != beat.BeatEvent || way.ToState != toState.Name ||
            fsm.ActiveState is not { } from || Array.IndexOf(from.Transitions, way) < 0) {
            return toState;
        }

        var counts = SharedDice.MachineRollCounts(fsm);
        if (IsSceneHost?.Invoke() == true) {
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' goes from '{from.Name}' to '{toState.Name}' of '{fsm.Name}' by its " +
                $"beat, after {counts.Count / 2} kinds of rolls, as the members in the room are told"
            );
            SendToRoomMembers(new CoopSaveUpdate {
                Kind = CoopSaveUpdateKind.MachineBeat,
                Scene = machine.gameObject.scene.name,
                ObjectPath = ScenePath.Get(machine.transform),
                FsmName = fsm.Name,
                StateName = toState.Name,
                Amounts = counts,
                Sequence = ++_beatStepsTold
            });
            return toState;
        }

        if (!_beatFollows.TryGetValue(machine, out var follow)) {
            follow = new BeatFollow();
            _beatFollows[machine] = follow;
        }

        // The steps of the scene host's up to the one that it comes to now, which it comes to by itself. Steps of that
        // game past it, or none that it comes to, and it is apart from that game: it goes on to the latest of them, at
        // this start of its move
        var step = (State: toState.Name, Counts: counts);
        var at = follow.Hosts.FindIndex(host => SameBeatStep(host, step));
        if (at >= 0) {
            follow.Hosts.RemoveRange(0, at + 1);
        }

        if (follow.Hosts.Count > 0) {
            var latest = follow.Hosts[^1];
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' would go from '{from.Name}' to '{toState.Name}' of '{fsm.Name}' " +
                $"by its beat here, after {counts.Count / 2} kinds of rolls, apart from the scene host's game, which " +
                $"went to '{string.Join("', '", follow.Hosts.Select(host => host.State))}' since " +
                (at >= 0 ? "the step it comes to" : "a step that it took here") + ", and goes to the latest, " +
                $"'{latest.State}', after {latest.Counts.Count / 2} kinds of rolls"
            );
            follow.Hosts.Clear();
            SharedDice.SetMachineRollCounts(fsm, latest.Counts);
            toState = fsm.GetState(latest.State);
            step = latest;
        }

        follow.Own.Add(step);
        if (follow.Own.Count > BeatStepsKept) {
            follow.Own.RemoveAt(0);
        }

        return toState;
    }

    /// <summary>
    /// Whether two steps of a machine that every game runs to a beat of its own are the same: the state, and how many
    /// times its actions had rolled as it went there.
    /// </summary>
    private static bool SameBeatStep((string State, List<int> Counts) one, (string State, List<int> Counts) other) {
        return one.State == other.State && one.Counts.SequenceEqual(other.Counts);
    }

    /// <summary>
    /// Takes a step by its beat of a machine that every game runs to a beat of its own in the scene host's game (see
    /// <see cref="TakeBeatStep"/>): one that it took here already is through, and any other it is yet to come to.
    /// </summary>
    private void OnMachineBeat(ClientPlayerData player, CoopSaveUpdate update) {
        if (IsSceneHost?.Invoke() == true ||
            ScenePath.Find(update.ObjectPath, update.Scene) is not { } controller ||
            PlayMakerFSM.FindFsmOnGameObject(controller, update.FsmName) is not { } machine) {
            return;
        }

        if (!_beatFollows.TryGetValue(machine, out var follow)) {
            follow = new BeatFollow();
            _beatFollows[machine] = follow;
        }

        // A word that comes after a later one of the same game, as it was sent again
        if (follow.Latest.From == player.Id && update.Sequence <= follow.Latest.Sequence) {
            return;
        }

        follow.Latest = (update.Sequence, player.Id);
        var step = (update.StateName, update.Amounts);
        if (!follow.Own.Any(own => SameBeatStep(own, step))) {
            follow.Hosts.Add(step);
            if (follow.Hosts.Count > BeatStepsAhead) {
                follow.Hosts.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Notes the events that a machine that every game runs to a beat of its own tells others (see
    /// <see cref="IsBeatTell"/>).
    /// </summary>
    private void NoteBeatTells(Fsm fsm) {
        foreach (var state in fsm.States) {
            foreach (var action in state.Actions) {
                if (action is SendEventByName { sendEvent.Value: { Length: > 0 } sent } &&
                    sent != FsmEvent.Finished.Name) {
                    _beatTells.Add(sent);
                }
            }
        }
    }

    /// <summary>
    /// Whether an event is one that a machine of the room here that every game runs to a beat of its own tells others,
    /// which a creature that every game runs by itself takes in each game from that game's machine (see
    /// <see cref="ToldByBeatMachine"/>): a step of the scene host's that it goes to by such an event it gets to by itself
    /// here (see ReachesByItself).
    /// </summary>
    private bool IsBeatTell(string eventName) {
        return _beatTells.Count > 0 && _beatTells.Contains(eventName);
    }

    /// <summary>
    /// Whether a state machine of a creature that every game runs by itself goes to a state as a machine of the room that
    /// every game runs to a beat of its own tells it: each game's machine tells its own creature, which goes at once,
    /// waits for no step of the scene host's and tells no other game. Taken as a tell from outside the creature, which
    /// the game that has it first tells the scene host's (see CoopSave.OwnTells), the dance of a game whose beat came
    /// first would have put the scene host's dancers where its own were.
    /// </summary>
    private static bool ToldByBeatMachine(Fsm fsm, FsmState toState) {
        return Fsm.EventData?.SentByFsm is { } teller && teller != fsm && teller.FsmComponent is { } machine &&
               BeatMachineOf(machine) != null && fsm.LastTransition is { } way && way.ToState == toState.Name;
    }

    /// <summary>
    /// Forgets the machines that every game runs to a beat of their own, as the room is left.
    /// </summary>
    private void ForgetBeatMachines() {
        _beatFollows.Clear();
        _beatTells.Clear();
        _beatTellers.Clear();
    }
}
