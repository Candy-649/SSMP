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
/// random. It goes by none of the players, so nothing of it is the scene host's to give (the user, 11-29): it rolls
/// under a name that every game gives it (see SharedDice.RollByName), what it tells a part of the room rolls under a
/// name made from that (see ToldParts.PassOn), and so do the dancers, under the step that they dance (see
/// <see cref="BeatOf"/>). So is the whole dance of the dancers each game's own (see <see cref="DancesTo"/>): they wait
/// for no step of the scene host's, and that game tells none of them, but for what a blow sets off, a death, their
/// health, and where they are as a member comes in. They waited for the scene host's steps wherever one of them chose
/// its way or was told by the other, up to 1.1 s a time, while their controller here danced on (the user, 12-01).
///
/// The beat of each game is its own, and two beats never fall at the same moment (the user, 11-29). The beat is put
/// right as a creature's place is, at the next step once the two are apart (the user, 11-29): the scene host's game
/// tells each step that its beat takes the machine to, with how many times its actions had rolled and what it held as
/// it went there, and a game that follows, which takes the same step a while before or after it comes, has its next
/// beat come that much later or sooner, a part of a beat at a time (see <see cref="PutBeatRight"/>). It never leaves
/// out a step, and never waits for one: only where that game went on elsewhere does it go there at its next beat. A
/// dance goes from a step by the beat to the next break in it, like a stun, which comes at a beat of its own in each
/// game: only the scene host's steps of the same dance are looked at. What it rolls is counted anew in each part of the
/// fight, as the break into it may come a beat sooner in one game than in the other.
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
/// and a blow of a player that stunned a dancer gave the controller of the scene host's game the name of the blow,
/// under which its picks rolled there, while here they waited for the scene host's dice, which never came: the dancers
/// went to other places in each game in the third part of the fight, and a dancer was snapped 14 units at its next move
/// (the user, 11-29). And the beat here, a moment behind, cut the first move of a dancer short in the air (the user).
/// After that, a game a step or more behind went through the steps that it missed, one a frame, and one a step ahead
/// waited for a beat: 1.3 s late at the start of a fight, or 0.7 s early at that of another, the dancers jumped on or
/// stood still (the user, 12-01).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// A machine of the room that every game runs to a beat of its own.
    /// </summary>
    /// <param name="ObjectName">The name of its object.</param>
    /// <param name="FsmName">The name of its state machine.</param>
    /// <param name="ClockName">The name of the state machine beside it that beats, and waits between two.</param>
    /// <param name="BeatEvent">The event that its beat sends it.</param>
    /// <param name="PartVariable">The variable in which it counts the parts of the fight.</param>
    /// <param name="SongState">The state in which it has the creatures sing to the song of a player, which it goes to
    /// by how long players played.</param>
    /// <param name="SceneNames">The scenes it is in.</param>
    private sealed record BeatMachine(
        string ObjectName,
        string FsmName,
        string ClockName,
        string BeatEvent,
        string PartVariable,
        string SongState,
        string[] SceneNames
    );

    /// <summary>
    /// The machines of the room that every game runs to a beat of its own: the controller of the fights with the two
    /// dancers, in their room and in the dream room of the garden.
    /// </summary>
    private static readonly BeatMachine[] BeatMachines = [
        new("Dancer Control", "Control", "Beat Control", "BEAT", "Phase", "Sing", ["Cog_Dancers_boss", "Clover_10"])
    ];

    /// <summary>
    /// A step of a machine by its beat: the state it went to, how many times its actions had rolled, and it had told,
    /// as it went there (SharedDice.OwnRollCounts), and, of the scene host's, what it held as it went there (see
    /// <see cref="HeldBy"/>).
    /// </summary>
    private sealed record BeatStep(string State, List<int> Counts, byte[] Held) {
        /// <summary>
        /// When it was taken here, or came here from the scene host's game, by Time.unscaledTime.
        /// </summary>
        public float At { get; } = Time.unscaledTime;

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
        /// Its latest step by its beat here (see <see cref="BeatStep.Key"/>).
        /// </summary>
        public string Step = "";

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
        /// How much later, in seconds, it took its latest step here than that step came from the scene host's game, or
        /// less than none for one that it took sooner, which its next beat is to make up for (see
        /// <see cref="PutBeatRight"/>). None where the two are not apart.
        /// </summary>
        public float Behind;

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
    /// The machine that every game runs to a beat of its own that each creature dances to, or null for one that dances
    /// to none (see <see cref="DancesTo"/>), as they are asked for.
    /// </summary>
    private readonly Dictionary<GameObject, PlayMakerFSM?> _dancesTo = new();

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
    /// The machine that every game runs to a beat of its own that a creature that every game runs by itself, or a part
    /// of it, dances to, which its object lies under (see above), or null for one that dances to none.
    /// </summary>
    private PlayMakerFSM? DancesTo(GameObject creature) {
        if (!_dancesTo.TryGetValue(creature, out var machine)) {
            machine = creature.GetComponentsInParent<PlayMakerFSM>(true)
                .FirstOrDefault(each => BeatMachineOf(each) != null);
            _dancesTo[creature] = machine;
        }

        return machine;
    }

    /// <summary>
    /// What a creature that every game runs by itself rolls under besides its place, the same in every game: the step
    /// of the dance that it dances (see <see cref="DancesTo"/>), which it rolls a few times in at the most. Counted
    /// through the whole fight, what one game's dancer rolled more than the other's, as a stun cut a step of it short
    /// there, would have the two roll otherwise from there on.
    /// </summary>
    private string? BeatOf(GameObject creature) {
        return DancesTo(creature) is { } machine && _beatTracks.TryGetValue(machine, out var track)
            ? " " + track.Step
            : null;
    }

    /// <summary>
    /// Takes a switch of a state machine of the room as one of a machine that every game runs to a beat of its own
    /// (see above). The state it goes to.
    /// </summary>
    private FsmState TakeBeatStep(Fsm fsm, FsmState toState) {
        if (fsm.FsmComponent is not { } machine || BeatMachineOf(machine) is not { } beat) {
            return toState;
        }

        RollBeatByName(machine, beat);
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
                track.Behind = 0f;
                if (host) {
                    SendToRoomMembers(BeatWord(machine, toState.Name, [], [], track.Dance, true));
                }
            }

            return toState;
        }

        var step = new BeatStep(toState.Name, SharedDice.OwnRollCounts(fsm), host ? HeldBy(fsm) : []);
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
            track.Step = step.Key;
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' goes from '{from?.Name}' to '{toState.Name}' of '{fsm.Name}' " +
                $"{(byBeat ? "by its beat" : "to a song")}{(starts ? ", starting a dance" : "")}, after " +
                $"{step.Counts.Count / 2} kinds of rolls, as the members in the room are told " +
                $"({step.Held.Length} bytes of what it holds)"
            );
            SendToRoomMembers(BeatWord(machine, toState.Name, step.Counts, step.Held, track.Dance, false));
            return toState;
        }

        if (!byBeat || HostsBeatStepFor(track, step) is not { } instead) {
            AddOwnBeatStep(machine, track, step);
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' goes from '{from?.Name}' to '{toState.Name}' of '{fsm.Name}' " +
                $"{(byBeat ? "by its beat" : "to a song")} here{(starts ? ", starting a dance" : "")}, after " +
                $"{step.Counts.Count / 2} kinds of rolls"
            );
            return toState;
        }

        Logger.Info(
            $"[Beat] '{machine.gameObject.name}' would go from '{from?.Name}' to '{toState.Name}' of '{fsm.Name}' by " +
            $"its beat here, and goes to '{instead.State}' as the scene host's game did, at '{track.Hosts[^1].State}'"
        );
        track.Dance = track.HostDance;
        PutBeatStep(machine, beat, instead);
        AddOwnBeatStep(machine, track, instead);
        return fsm.GetState(instead.State);
    }

    /// <summary>
    /// Has a machine roll under a name that every game gives it: under the visit of the room too, so that the fight
    /// does not go the same at every visit (see RoomVisits), and under the part of the fight (see above).
    /// </summary>
    private void RollBeatByName(PlayMakerFSM machine, BeatMachine beat) {
        SharedDice.RollByName(
            machine.gameObject,
            "Beat " + VisitOf(machine.gameObject) + " " + ScenePath.Get(machine.transform) + " " +
            machine.Fsm.Variables.FindFsmInt(beat.PartVariable).Value
        );
    }

    /// <summary>
    /// The step of the scene host's that a machine of a game that follows goes to instead of its own step by its beat
    /// (see above), or null where it goes on by itself.
    /// </summary>
    private static BeatStep? HostsBeatStepFor(BeatTrack track, BeatStep step) {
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
            return track.HostDance == track.LastDance && hosts.Count - known < 2 ? null : hosts[known];
        }

        // A step that the scene host's game took too, however long before, or may still take: where this game was last
        // is that game's latest, or a step that it has not come to yet
        if (track.Own.Count == 0 || hosts.Exists(each => each.Is(step)) || track.Own.Any(own => own.Is(hosts[^1]))) {
            return null;
        }

        // Elsewhere: that game went on from where this game was last, or is where this game never was
        var parted = hosts.FindLastIndex(each => each.Is(track.Own[^1]));
        return hosts[parted >= 0 ? parted + 1 : ^1];
    }

    /// <summary>
    /// Notes a step by its beat that a machine took here, as the last of its dance, once, the song that it goes to as
    /// the scene host's did being noted as it is about to, and as it does, and how far it is from the same step of the
    /// scene host's, where that came already.
    /// </summary>
    private void AddOwnBeatStep(PlayMakerFSM machine, BeatTrack track, BeatStep step) {
        track.Step = step.Key;
        if (track.Own.Count > 0 && track.Own[^1].Is(step)) {
            return;
        }

        track.Own.Add(new BeatStep(step.State, step.Counts, step.Held));
        if (track.Own.Count > BeatStepsKept) {
            track.Own.RemoveAt(0);
        }

        if (track.HostDance == track.Dance && track.Hosts.FindLast(each => each.Is(step)) is { } hosts) {
            NoteBeatApart(machine, track, track.Own[^1], hosts);
        }
    }

    /// <summary>
    /// Notes how far apart a step here and the same step of the scene host's are (see <see cref="BeatTrack.Behind"/>,
    /// <see cref="TimeApart"/>).
    /// </summary>
    private void NoteBeatApart(PlayMakerFSM machine, BeatTrack track, BeatStep own, BeatStep hosts) {
        track.Behind = TimeApart(track.Latest.From, machine.Fsm, own.At - hosts.At);
    }

    /// <summary>
    /// Has the next beat of each machine that every game runs to a beat of its own come sooner or later by as much as
    /// the machine is behind or ahead of the scene host's (see <see cref="BeatTrack.Behind"/>), once its clock waits
    /// for the next beat: by half a beat at most, or a quarter of one sooner, as the dancers are to be seen to aim. It
    /// comes at once where the scene host's started a dance that this game starts at its next beat: that game came to
    /// wait for a beat just before one, and this one, a moment later, just after its own, so that the dance began a
    /// whole beat later here, when a dancer that still roared there had done roaring here and took its first step (two
    /// test games, 2027-01-01).
    /// </summary>
    private void PutBeatRight() {
        foreach (var pair in _beatTracks) {
            var (machine, track) = (pair.Key, pair.Value);
            var hostsStarted = track.Out && !track.HostOut && track.HostDance != track.Dance && track.Hosts.Count > 0;
            if (track.Behind == 0f && !hostsStarted || machine == null || BeatMachineOf(machine) is not { } beat) {
                continue;
            }

            var wait = PlayMakerFSM.FindFsmOnGameObject(machine.gameObject, beat.ClockName).FsmStates
                .SelectMany(state => state.Actions).OfType<Wait>().First();
            if (wait.Fsm.ActiveState != wait.State) {
                continue;
            }

            if (hostsStarted) {
                if (wait.timer < wait.time.Value && Array.Exists(
                        machine.Fsm.ActiveState.Transitions,
                        way => way.EventName == beat.BeatEvent && way.ToState == track.Hosts[0].State
                    )) {
                    Logger.Info(
                        $"[Beat] '{machine.gameObject.name}' waits in '{machine.ActiveStateName}' for the beat that " +
                        $"starts the dance which the scene host's started with '{track.Hosts[0].State}' " +
                        $"{Time.unscaledTime - track.Hosts[0].At:F2} s ago, and that beat comes at once"
                    );
                    RunOnBy(wait, wait.time.Value);
                }

                continue;
            }

            var by = Mathf.Clamp(track.Behind, -wait.time.Value / 2f, wait.time.Value / 4f);
            Logger.Info(
                $"[Beat] '{machine.gameObject.name}' is {Mathf.Abs(track.Behind):F2} s " +
                $"{(track.Behind > 0f ? "behind" : "ahead of")} the scene host's at '{machine.ActiveStateName}', and " +
                $"its next beat comes {Mathf.Abs(by):F2} s {(by > 0f ? "sooner" : "later")}"
            );
            RunOnBy(wait, by);
            track.Behind = 0f;
        }
    }

    /// <summary>
    /// Has a machine hold, and roll on from, what the scene host's held and had rolled as it took a step (see
    /// <see cref="HeldBy"/>), as it is about to take the same step here.
    /// </summary>
    private void PutBeatStep(PlayMakerFSM machine, BeatMachine beat, BeatStep step) {
        using (var reader = new BinaryReader(new MemoryStream(step.Held))) {
            ToldValues.Read(reader).ApplyTo(machine.Fsm);
            SharedDice.PutPastPicks(reader, machine.Fsm);
        }

        RollBeatByName(machine, beat);
        SharedDice.SetRollCountsOf(machine.gameObject, machine.Fsm, step.Counts);
    }

    /// <summary>
    /// Has a machine go to a step of the scene host's, as it was there.
    /// </summary>
    private void TakeHostsBeatStep(PlayMakerFSM machine, BeatMachine beat, BeatTrack track, BeatStep step) {
        PutBeatStep(machine, beat, step);
        AddOwnBeatStep(machine, track, step);
        track.BeatFrame = Time.frameCount;
        machine.Fsm.SetStateAsItRuns(step.State);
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

        if (dance == track.Dance && track.Own.FindLast(own => own.Is(step)) is { } taken) {
            NoteBeatApart(machine, track, taken, step);
        }

        // After a step of the same dance that both games took, the scene host's sang to a song and this one chose
        // another dance, or went on while this one sings: this one goes after it at once
        if (dance != track.Dance || track.Out || track.Hosts.Count < 2 ||
            track.Own.FindLastIndex(own => own.Is(track.Hosts[^2])) is not (>= 0 and var at)) {
            return;
        }

        var beat = BeatMachineOf(machine)!;
        var sang = at + 1 < track.Own.Count && track.Own[at + 1].State == beat.SongState;
        if (sang != (step.State == beat.SongState)) {
            Logger.Info(
                $"[Beat] '{controller.name}' goes from '{machine.ActiveStateName}' to '{step.State}' of " +
                $"'{machine.FsmName}', as it did in {player.Username}'s game after '{track.Hosts[^2].State}', where it " +
                $"{(sang ? "sang" : "did not sing")} here"
            );
            TakeHostsBeatStep(machine, beat, track, step);
        }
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
        _dancesTo.Clear();
        _beatHeldNames.Clear();
    }
}
