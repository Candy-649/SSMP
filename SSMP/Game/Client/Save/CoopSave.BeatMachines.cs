using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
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
/// tells each step that its beat takes the machine to, with how many times its actions had rolled and what it held as
/// it went there, and a game that follows looks at its own next step by its beat: behind that game's, it goes through
/// the steps that it missed, one a frame; elsewhere, it goes through that game's from where the two parted; a whole step
/// or more ahead of it, it waits for one beat. A dance goes from a step by the beat to the next break in it, like a
/// stun, which comes at a beat of its own in each game: only the scene host's steps of the same dance are looked at.
///
/// Where it chooses what comes next, it goes by the players in one thing: once one of them has played the needolin for
/// more than a second, the dancers sing along instead of dancing, for as long as the song lasts, up to some seconds.
/// Every player's song counts in every game (see GamePatcher.FightSongTimer), whose machine goes to it by itself. The
/// games look a moment apart how long a player played, and where one of them found more than a second and the other
/// not yet, what the scene host's found holds: it tells its song as a step by its beat, and the other goes after it at
/// once (see <see cref="OnMachineBeat"/>). Each game had gone by its own player's song: the dancers sang in the game of
/// the one who played, and fought on in the other's, and where that game was not the scene host's, they danced on apart
/// from there.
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
    /// <param name="SongState">The state in which it has the creatures sing to the song of a player, which it goes to
    /// by how long players played.</param>
    /// <param name="SceneNames">The scenes it is in.</param>
    private sealed record BeatMachine(
        string ObjectName,
        string FsmName,
        string BeatEvent,
        string SongState,
        string[] SceneNames
    );

    /// <summary>
    /// The machines of the room that every game runs to a beat of its own: the controller of the fights with the two
    /// dancers, in their room and in the dream room of the garden.
    /// </summary>
    private static readonly BeatMachine[] BeatMachines = [
        new("Dancer Control", "Control", "BEAT", "Sing", ["Cog_Dancers_boss", "Clover_10"])
    ];

    /// <summary>
    /// A step of a machine by its beat: the state it went to, how many times its actions had rolled as it went there
    /// (SharedDice.MachineRollCounts), and, of the scene host's, what it held as it went there (see
    /// <see cref="HeldBy"/>).
    /// </summary>
    private sealed record BeatStep(string State, List<int> Counts, byte[] Held) {
        /// <summary>
        /// Whether it is the same step as another: the same state, after as many rolls.
        /// </summary>
        public bool Is(BeatStep other) => State == other.State && Counts.SequenceEqual(other.Counts);

        /// <summary>
        /// What names the dance that a step starts, the same in every game.
        /// </summary>
        public string Key => State + "|" + string.Join(",", Counts);
    }

    /// <summary>
    /// Where a machine of the room that every game runs to a beat of its own is in its dance here, and, in a game that
    /// follows the scene host's, where that game's is.
    /// </summary>
    private sealed class BeatTrack {
        /// <summary>
        /// The frame of its last step by its beat, in which the states that the step goes through on its way are of it.
        /// </summary>
        public int BeatFrame = -1;

        /// <summary>
        /// Whether it went on otherwise than by its beat since its last step by it, in a later frame: its dance broke
        /// off, and its next step by its beat starts another.
        /// </summary>
        public bool Out = true;

        /// <summary>
        /// The dance it is in, by the step that started it (see <see cref="BeatStep.Key"/>), and the one before.
        /// </summary>
        public string Dance = "", LastDance = "";

        /// <summary>
        /// Its last steps by its beat here in its dance, the latest last, a song among them.
        /// </summary>
        public readonly List<BeatStep> Own = [];

        /// <summary>
        /// Its last steps here in the dance before.
        /// </summary>
        public List<BeatStep> LastOwn = [];

        /// <summary>
        /// The dance that the scene host's game is in, or was in last, and whether it broke off there since.
        /// </summary>
        public string HostDance = "";

        /// <inheritdoc cref="HostDance"/>
        public bool HostOut;

        /// <summary>
        /// The steps of the scene host's game in its dance, as they came, the latest last.
        /// </summary>
        public readonly List<BeatStep> Hosts = [];

        /// <summary>
        /// The steps of the scene host's that it goes through here, one a frame, after one that it went to instead of
        /// its own (see <see cref="UpdateBeatWalks"/>).
        /// </summary>
        public readonly Queue<BeatStep> Walk = new();

        /// <summary>
        /// The number of the latest word of the scene host's, and whose game told it.
        /// </summary>
        public (ulong Sequence, ushort From) Latest;
    }

    /// <summary>
    /// How many own steps of a machine are kept to find where it is among the scene host's (see
    /// <see cref="BeatTrack.Own"/>).
    /// </summary>
    private const int BeatStepsKept = 3;

    /// <summary>
    /// How many steps of the scene host's of a dance are kept (see <see cref="BeatTrack.Hosts"/>).
    /// </summary>
    private const int BeatStepsAhead = 8;

    /// <summary>
    /// The machines here that every game runs to a beat of its own, and where each is (see <see cref="BeatTrack"/>).
    /// </summary>
    private readonly Dictionary<PlayMakerFSM, BeatTrack> _beatTracks = new();

    /// <summary>
    /// The events that the machines here that every game runs to a beat of their own tell others (see
    /// <see cref="IsBeatTell"/>), with the machines whose events are in.
    /// </summary>
    private readonly HashSet<string> _beatTells = [];

    /// <inheritdoc cref="_beatTells"/>
    private readonly HashSet<PlayMakerFSM> _beatTellers = [];

    /// <summary>
    /// The variables of each machine that every game runs to a beat of its own that a step of the scene host's tells
    /// (see <see cref="HeldBy"/>).
    /// </summary>
    private readonly Dictionary<Fsm, string[]> _beatHeldNames = new();

    /// <summary>
    /// How many words of beat steps this game told, which numbers each.
    /// </summary>
    private ulong _beatWords;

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
    /// Takes a switch of a state machine of the room as one of a machine that every game runs to a beat of its own
    /// (see above). The state it goes to, or null for one that waits here for its next beat.
    /// </summary>
    private FsmState? TakeBeatStep(Fsm fsm, FsmState toState) {
        if (fsm.FsmComponent is not { } machine || BeatMachineOf(machine) is not { } beat) {
            return toState;
        }

        // Under the visit of the room too, so that the fight does not go the same at every visit (see RoomVisits)
        SharedDice.RollByName(
            machine.gameObject, "Beat " + VisitOf(machine.gameObject) + " " + ScenePath.Get(machine.transform)
        );
        if (_beatTellers.Add(machine)) {
            NoteBeatTells(fsm);
        }

        if (!_beatTracks.TryGetValue(machine, out var track)) {
            track = new BeatTrack();
            _beatTracks[machine] = track;
        }

        var host = IsSceneHost?.Invoke() == true;
        var from = fsm.ActiveState;
        var byBeat = fsm.LastTransition is { } way && way.EventName == beat.BeatEvent && way.ToState == toState.Name &&
                     from != null && Array.IndexOf(from.Transitions, way) >= 0;

        // A way on otherwise than by its beat, in a later frame than its last step by it, breaks its dance off, but for
        // the one into the song of a player, which is a step as one by its beat
        if (!byBeat && toState.Name != beat.SongState) {
            if (!track.Out && Time.frameCount != track.BeatFrame) {
                track.Out = true;
                if (host) {
                    SendToRoomMembers(BeatWord(machine, toState.Name, [], [], track.Dance, true));
                }
            }

            return toState;
        }

        var step = new BeatStep(toState.Name, SharedDice.MachineRollCounts(fsm), host ? HeldBy(fsm) : []);
        var starts = track.Out;
        track.Out = false;
        track.BeatFrame = Time.frameCount;
        if (starts) {
            track.LastDance = track.Dance;
            track.LastOwn = [..track.Own];
            track.Dance = step.Key;
            track.Own.Clear();
        }

        if (host) {
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' goes from '{from?.Name}' to '{toState.Name}' of '{fsm.Name}' " +
                $"{(byBeat ? "by its beat" : "to a song")}{(starts ? ", starting a dance" : "")}, after " +
                $"{step.Counts.Count / 2} kinds of rolls, as the members in the room are told " +
                $"({step.Held.Length} bytes of what it holds)"
            );
            SendToRoomMembers(BeatWord(machine, toState.Name, step.Counts, step.Held, track.Dance, false));
            return toState;
        }

        var walk = byBeat ? BeatWalkFor(track, step) : null;
        if (walk == null) {
            AddOwnBeatStep(track, step);
            return toState;
        }

        if (walk.Count == 0) {
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' would go from '{from?.Name}' to '{toState.Name}' of " +
                $"'{fsm.Name}' by its beat here, a whole step or more ahead of the scene host's game, at " +
                $"'{track.Hosts[^1].State}', and waits for its next beat"
            );
            return null;
        }

        Logger.Info(
            $"[Beat] '{machine.gameObject.name}' would go from '{from?.Name}' to '{toState.Name}' of '{fsm.Name}' by " +
            $"its beat here, apart from the scene host's game, and goes through its steps instead: " +
            $"'{string.Join("', '", walk.Select(each => each.State))}'"
        );
        track.Dance = track.HostDance;
        var first = walk[0];
        PutBeatStep(fsm, first);
        AddOwnBeatStep(track, first);
        foreach (var later in walk.Skip(1)) {
            track.Walk.Enqueue(later);
        }

        return fsm.GetState(first.State);
    }

    /// <summary>
    /// What a game that follows the scene host's does at a step of a machine by its beat (see above): null where it
    /// goes on by itself, none where it waits for its next beat, and otherwise the steps of the scene host's that it
    /// goes through instead.
    /// </summary>
    private static List<BeatStep>? BeatWalkFor(BeatTrack track, BeatStep step) {
        if (track.Hosts.Count == 0) {
            return null;
        }

        // In another dance than the scene host's game: broken off since, or still in the one that this game broke off,
        // that game is behind, unless it went on in that one by two steps and more, as where it did not sing to a song
        // that this game sang to; else this game takes up that game's dance from as far as it knows it
        var hosts = track.Hosts;
        if (track.HostDance != track.Dance) {
            if (track.HostOut) {
                return null;
            }

            var known = track.HostDance == track.LastDance
                ? hosts.FindLastIndex(each => track.LastOwn.Any(own => own.Is(each))) + 1
                : 0;
            return track.HostDance == track.LastDance && hosts.Count - known < 2
                ? null
                : hosts.GetRange(known, hosts.Count - known);
        }

        var at = hosts.FindLastIndex(each => each.Is(step));
        if (at == hosts.Count - 1) {
            return null;
        }

        if (at >= 0) {
            return hosts.GetRange(at, hosts.Count - at);
        }

        // A step that the scene host's game did not take: where this game was last is that game's latest, and this
        // game is a moment ahead; that game went on from there elsewhere; or this game is a whole step or more ahead
        if (track.Own.Count == 0) {
            return null;
        }

        var last = track.Own[^1];
        if (last.Is(hosts[^1])) {
            return null;
        }

        var parted = hosts.FindLastIndex(each => each.Is(last));
        if (parted >= 0) {
            return hosts.GetRange(parted + 1, hosts.Count - parted - 1);
        }

        return track.Own.Any(own => own.Is(hosts[^1])) ? [] : [hosts[^1]];
    }

    /// <summary>
    /// Notes a step by its beat that a machine took here, as the last of its dance, once: the song that it goes to as
    /// the scene host's did is noted as it is about to, and as it does.
    /// </summary>
    private static void AddOwnBeatStep(BeatTrack track, BeatStep step) {
        if (track.Own.Count > 0 && track.Own[^1].Is(step)) {
            return;
        }

        track.Own.Add(step);
        if (track.Own.Count > BeatStepsKept) {
            track.Own.RemoveAt(0);
        }
    }

    /// <summary>
    /// Has a machine hold, and roll on from, what the scene host's held and had rolled as it took a step (see
    /// <see cref="HeldBy"/>), as it is about to take the same step here.
    /// </summary>
    private static void PutBeatStep(Fsm fsm, BeatStep step) {
        using (var reader = new BinaryReader(new MemoryStream(step.Held))) {
            ToldValues.Read(reader).ApplyTo(fsm);
            SharedDice.PutPastPicks(reader, fsm);
        }

        SharedDice.SetMachineRollCounts(fsm, step.Counts);
    }

    /// <summary>
    /// Has each machine that every game runs to a beat of its own go on through the steps of the scene host's that it
    /// goes through, one a frame (see <see cref="TakeBeatStep"/>), each as it was there: what each tells the dancers,
    /// what it sets off of the room, like the music of the next part of the fight, and what it holds for later.
    /// </summary>
    private void UpdateBeatWalks() {
        foreach (var pair in _beatTracks) {
            if (pair.Value.Walk.Count == 0 || pair.Key == null) {
                continue;
            }

            TakeHostsBeatStep(pair.Key.Fsm, pair.Value, pair.Value.Walk.Dequeue());
        }
    }

    /// <summary>
    /// Has a machine go to a step of the scene host's, as it was there.
    /// </summary>
    private static void TakeHostsBeatStep(Fsm fsm, BeatTrack track, BeatStep step) {
        PutBeatStep(fsm, step);
        AddOwnBeatStep(track, step);
        track.BeatFrame = Time.frameCount;
        fsm.SetStateAsItRuns(step.State);
    }

    /// <summary>
    /// What a machine that every game runs to a beat of its own holds as it takes a step, which a game that follows
    /// takes, where it goes to that step instead of its own (see <see cref="PutBeatStep"/>): its values, but for the
    /// objects that it found once as it started (see <see cref="BeatHeldNames"/>), and what its picks at random kept of
    /// their past picks (SharedDice.WritePastPicks). The picks of the controller of the dancers keep that, and the
    /// controller which dancer leads, which part of the dive it last took, and the event that ends a dive.
    /// </summary>
    private byte[] HeldBy(Fsm fsm) {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) {
            ToldValues.Of(fsm, BeatHeldNames(fsm)).Write(writer);
            SharedDice.WritePastPicks(writer, fsm);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The variables of a machine that every game runs to a beat of its own that a step tells (see
    /// <see cref="HeldBy"/>): all but those that hold objects, which it finds as it starts and keeps, and of those the
    /// ones that a state of it after its first sets.
    /// </summary>
    private string[] BeatHeldNames(Fsm fsm) {
        if (_beatHeldNames.TryGetValue(fsm, out var known)) {
            return known;
        }

        var variables = fsm.Variables;
        var names = new List<string>();
        names.AddRange(variables.FloatVariables.Select(each => each.Name));
        names.AddRange(variables.IntVariables.Select(each => each.Name));
        names.AddRange(variables.BoolVariables.Select(each => each.Name));
        names.AddRange(variables.StringVariables.Select(each => each.Name));
        foreach (var state in fsm.States) {
            if (state.Name == fsm.StartState) {
                continue;
            }

            foreach (var action in state.Actions) {
                foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                    if (field.FieldType == typeof(FsmGameObject) &&
                        (field.Name.StartsWith("store", StringComparison.Ordinal) || field.Name == "variable") &&
                        field.GetValue(action) is FsmGameObject { UseVariable: true, Name: { Length: > 0 } name }) {
                        names.Add(name);
                    }
                }
            }
        }

        known = names.Distinct().ToArray();
        _beatHeldNames[fsm] = known;
        return known;
    }

    /// <summary>
    /// The word of a step by its beat of a machine that every game runs to a beat of its own in the scene host's game,
    /// or of its dance breaking off (see <see cref="CoopSaveUpdateKind.MachineBeat"/>).
    /// </summary>
    private CoopSaveUpdate BeatWord(
        PlayMakerFSM machine,
        string state,
        List<int> counts,
        byte[] held,
        string dance,
        bool breaksOff
    ) {
        return new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.MachineBeat,
            Scene = machine.gameObject.scene.name,
            ObjectPath = ScenePath.Get(machine.transform),
            FsmName = machine.FsmName,
            StateName = state,
            Amounts = counts,
            Bytes = held,
            Names = [dance],
            Key = breaksOff ? 1UL : 0UL,
            Sequence = ++_beatWords
        };
    }

    /// <summary>
    /// Takes the word of the scene host's game of a step by its beat of a machine that every game runs to a beat of
    /// its own, or of its dance breaking off (see <see cref="TakeBeatStep"/>), which this game looks at as it takes
    /// its own next step by its beat.
    /// </summary>
    private void OnMachineBeat(ClientPlayerData player, CoopSaveUpdate update) {
        if (IsSceneHost?.Invoke() == true ||
            ScenePath.Find(update.ObjectPath, update.Scene) is not { } controller ||
            PlayMakerFSM.FindFsmOnGameObject(controller, update.FsmName) is not { } machine) {
            return;
        }

        if (!_beatTracks.TryGetValue(machine, out var track)) {
            track = new BeatTrack();
            _beatTracks[machine] = track;
        }

        // A word that comes after a later one of the same game, as it was sent again
        if (track.Latest.From == player.Id && update.Sequence <= track.Latest.Sequence) {
            return;
        }

        track.Latest = (update.Sequence, player.Id);
        var dance = update.Names[0];
        if (update.Key == 1) {
            track.HostOut |= dance == track.HostDance;
            return;
        }

        if (dance != track.HostDance) {
            track.HostDance = dance;
            track.HostOut = false;
            track.Hosts.Clear();
        }

        var step = new BeatStep(update.StateName, update.Amounts, update.Bytes);
        track.Hosts.Add(step);
        if (track.Hosts.Count > BeatStepsAhead) {
            track.Hosts.RemoveAt(0);
        }

        // After a step of the same dance that both games took, the scene host's sang to a song and this one chose
        // another dance, or went on while this one sings: this one goes after it at once
        if (dance != track.Dance || track.Out || track.Hosts.Count < 2 ||
            track.Own.FindLastIndex(own => own.Is(track.Hosts[^2])) is not (>= 0 and var at)) {
            return;
        }

        var song = BeatMachineOf(machine)?.SongState;
        var sang = at + 1 < track.Own.Count && track.Own[at + 1].State == song;
        if (sang != (step.State == song)) {
            Logger.Info(
                $"[Beat] '{controller.name}' goes from '{machine.ActiveStateName}' to '{step.State}' of " +
                $"'{machine.FsmName}', as it did in {player.Username}'s game after '{track.Hosts[^2].State}', where it " +
                $"{(sang ? "sang" : "did not sing")} here"
            );
            TakeHostsBeatStep(machine.Fsm, track, step);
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
        _beatTracks.Clear();
        _beatTells.Clear();
        _beatTellers.Clear();
        _beatHeldNames.Clear();
    }
}
