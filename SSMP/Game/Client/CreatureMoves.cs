using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using RunFSM = HutongGames.PlayMaker.Actions.RunFSM;

namespace SSMP.Game.Client;

/// <summary>
/// The [Creatures] lines of the log: every state that a state machine of a creature goes through in this game, one line
/// as it leaves a state that it was in for a while, with how long that was, where the creature (or the part of it with
/// the state machine) was as it came into it and as it left, how far beyond both it went meanwhile, how fast it went,
/// and where it went on to in that frame, through how many states ever, each with what took it there (the user, 11-25).
/// The lines of two games side by side show where a creature went otherwise.
///
/// These lines and those of the steps that the games tell each other were 85 of the 104 MB that an evening of 4.5 h
/// wrote, half of them of a room of flies that went to and fro (12-27, 12-28). A line leaves out, so, what goes without
/// saying: the event of a way that a state went on by as it was done (FINISHED), and the speed of what stands still.
/// What the step was to the other games stands with it (see <see cref="Mark"/>). And a round that a creature goes by
/// itself, out of a fight, is written once: from then on its steps are counted, and told once a minute and before the
/// next line of anything else that it does (see <see cref="IsRound"/>).
/// </summary>
internal static class CreatureMoves {
    /// <summary>
    /// The most lines a second, past which the rest of that second's are counted rather than written: a state machine
    /// that goes round its states every frame would fill the log.
    /// </summary>
    private const int MaxLinesPerSecond = 400;

    /// <summary>
    /// How long, in seconds, a state machine found to be of no creature is taken as such, before it is looked at again:
    /// an object can be taken as a creature once the room settles.
    /// </summary>
    private const float NotCreatureTime = 2f;

    /// <summary>
    /// How long, in seconds, the steps of a round that a creature goes by itself are counted at most before a line
    /// tells how many there were.
    /// </summary>
    private const float RoundLineTime = 60f;

    /// <summary>
    /// Whether a step of a creature into a state is one of a round that it goes by itself, out of a fight (see
    /// CoopSave.GoesRound and CoopSave.FoughtLately).
    /// </summary>
    internal static Func<HutongGames.PlayMaker.Fsm, FsmState, bool>? IsRound;

    /// <summary>
    /// What the next step of each of these state machines is to the other games (see <see cref="Mark"/>).
    /// </summary>
    private static readonly Dictionary<HutongGames.PlayMaker.Fsm, string> Marks = new();

    /// <summary>
    /// The state machines that went on in this frame, whose lines are written at its end.
    /// </summary>
    private static readonly List<Track> Unwritten = [];

    /// <summary>
    /// The state machines of creatures seen in this room, each with the state it is in and where it went in it.
    /// </summary>
    private static readonly Dictionary<HutongGames.PlayMaker.Fsm, Track> Tracks = new();

    /// <summary>
    /// The state machines found to be of no creature since <see cref="_notCreaturesSince"/>.
    /// </summary>
    private static readonly HashSet<HutongGames.PlayMaker.Fsm> NotCreatures = [];

    /// <summary>
    /// Since when, by Time.unscaledTime, <see cref="NotCreatures"/> holds what it holds.
    /// </summary>
    private static float _notCreaturesSince;

    /// <summary>
    /// The hook on states being entered.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the frames are watched for where the creatures go (see <see cref="OnUpdate"/>).
    /// </summary>
    private static bool _watching;

    /// <summary>
    /// The second, by Time.unscaledTime cut down to whole seconds, that <see cref="_lines"/> counts the lines of.
    /// </summary>
    private static int _second;

    /// <summary>
    /// How many lines were written in <see cref="_second"/>, and how many were left out past the most.
    /// </summary>
    private static int _lines, _leftOut;

    /// <summary>
    /// Hooks states being entered, and forgets the creatures of a room as it is left.
    /// </summary>
    internal static void Initialize() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Hooks.Add(
            typeof(FsmState).GetMethod("OnEnter", flags, null, Type.EmptyTypes, null),
            new Action<Action<FsmState>, FsmState>(OnEnter)
        );
        SceneManager.activeSceneChanged += (_, _) => {
            WriteLines();
            foreach (var track in Tracks.Values) {
                WriteRound(track);
            }

            Tracks.Clear();
            NotCreatures.Clear();
            Marks.Clear();
        };
    }

    /// <summary>
    /// Says what the step that a state machine takes now is to the other games, which the line of the step has in
    /// brackets: that they are told it, or that it took it by itself in a game that follows another's, and how long
    /// after the word of it came.
    /// </summary>
    internal static void Mark(HutongGames.PlayMaker.Fsm fsm, string mark) {
        Marks[fsm] = mark;
    }

    /// <summary>
    /// Hook for a state being entered, which has the state that a creature's state machine leaves in the log.
    /// </summary>
    private static void OnEnter(Action<FsmState> orig, FsmState self) {
        try {
            if (self.Fsm is { } fsm) {
                Note(fsm, self);
            }
        } catch (Exception e) {
            Failed(e);
        }

        orig(self);
    }

    /// <summary>
    /// Says once that a line failed to be made.
    /// </summary>
    private static void Failed(Exception e) {
        PartSteps.Tell("write where a creature went", e);
    }

    /// <summary>
    /// Notes that a state machine goes into a state, and has the state that it leaves on the line of the frame, if it
    /// is a creature's, with what took it there.
    /// </summary>
    private static void Note(HutongGames.PlayMaker.Fsm fsm, FsmState state) {
        var now = Time.time;
        var mark = Marks.Remove(fsm, out var said) ? $" ({said})" : "";
        if (!Tracks.TryGetValue(fsm, out var track)) {
            if (Time.unscaledTime - _notCreaturesSince > NotCreatureTime) {
                NotCreatures.Clear();
                _notCreaturesSince = Time.unscaledTime;
            }

            if (NotCreatures.Contains(fsm) || fsm.GameObject is not { } body || Find(body) is not { } found) {
                NotCreatures.Add(fsm);
                return;
            }

            track = found;
            track.Machine = MachineName(fsm);
            Tracks[fsm] = track;
            WatchFrames();
            Start(track, state.Name, now);
            WriteRound(track);
            Begin(track, $" is first seen at {Shown(track.From)} in '{state.Name}'{CauseOf(fsm, state)}{mark}");
            track.Repeats = false;
            return;
        }

        if (track.Body == null) {
            return;
        }

        var at = (Vector2) track.Body.transform.position;
        Grow(track, at);
        if (track.Line != null && now > track.Since) {
            WriteLines();
        }

        // One that searches goes round some states up to thousands of times within a frame, each of which is on its
        // line once
        var step = (track.State, state.Name, fsm.LastTransition?.EventName);
        if (track.Line == null) {
            Begin(track, $": '{track.State}' {now - track.Since:F2} s{WayOf(track, at)}{SpeedOf(track)}; then ");
        } else if (track.InLine.Contains(step)) {
            track.More++;
        } else {
            track.Line.Append(MoreOf(track)).Append(DoneBy(track, at)).Append(" > ");
        }

        if (track.InLine.Add(step)) {
            track.Line!.Append($"'{state.Name}'{CauseOf(fsm, state)}{mark}");
        }

        track.Steps++;
        var round = IsRound?.Invoke(fsm, state) == true;
        if (!round) {
            track.Round.Clear();
        }

        track.Repeats &= round && !track.Round.Add(step);
        Start(track, state.Name, now);
    }

    /// <summary>
    /// How many steps that are on its line already a state machine took again after the last one written, for the log,
    /// and the state that they took it to, if any; from there on they are counted anew.
    /// </summary>
    private static string MoreOf(Track track) {
        var more = track.More > 0 ? $" > {track.More} more of these, to '{track.State}'" : "";
        track.More = 0;
        return more;
    }

    /// <summary>
    /// Begins the line of a state machine for this frame, which is written at its end.
    /// </summary>
    private static void Begin(Track track, string line) {
        track.Line = new StringBuilder(line);
        track.InLine.Clear();
        track.Steps = 0;
        track.Repeats = true;
        Unwritten.Add(track);
    }

    /// <summary>
    /// Writes the lines of the state machines that went on in this frame, in the order that they did.
    /// </summary>
    private static void WriteLines() {
        foreach (var track in Unwritten) {
            var about = About(track);
            if (track.Repeats && about == track.About) {
                track.RoundSteps += track.Steps;
                if (Time.time - track.RoundSince > RoundLineTime) {
                    WriteRound(track);
                }
            } else {
                WriteRound(track);
                Write($"[Creatures] '{track.Name}' '{track.Machine}'{track.Line}{MoreOf(track)}{about}");
                track.About = about;
            }

            track.Line = null;
            track.More = 0;
        }

        Unwritten.Clear();
    }

    /// <summary>
    /// Writes how many steps of a round that it goes by itself a state machine took since its last line, if any (see
    /// <see cref="IsRound"/>), and begins to count anew.
    /// </summary>
    private static void WriteRound(Track track) {
        if (track.RoundSteps > 0) {
            Write(
                $"[Creatures] '{track.Name}' '{track.Machine}' went on round by itself for " +
                $"{Time.time - track.RoundSince:F1} s, {track.RoundSteps} steps, x {track.RoundMin.x:F1}.." +
                $"{track.RoundMax.x:F1}, y {track.RoundMin.y:F1}..{track.RoundMax.y:F1}; now in '{track.State}' for " +
                $"{Time.time - track.Since:F2} s, from {Shown(track.From)}"
            );
        }

        track.RoundSteps = 0;
        track.RoundSince = Time.time;
        track.RoundMin = track.Min;
        track.RoundMax = track.Max;
    }

    /// <summary>
    /// A place or a speed, for the log.
    /// </summary>
    private static string Shown(Vector2 value) {
        return $"({value.x:F1}, {value.y:F1})";
    }

    /// <summary>
    /// Where a state machine was as it came into its state and as it leaves it, for the log, and how far beyond both it
    /// went meanwhile, if it did.
    /// </summary>
    private static string WayOf(Track track, Vector2 at) {
        var beyond = Beyond("x", track.Min.x, track.Max.x, track.From.x, at.x) +
                     Beyond("y", track.Min.y, track.Max.y, track.From.y, at.y);
        return beyond == "" && Shown(track.From) == Shown(at)
            ? $" at {Shown(at)}"
            : $", {Shown(track.From)} to {Shown(at)}{beyond}";
    }

    /// <summary>
    /// How far something went one way, for the log, if that was beyond where it began and where it ended.
    /// </summary>
    private static string Beyond(string way, float least, float most, float from, float to) {
        var went = $"{least:F1}..{most:F1}";
        return went == $"{Mathf.Min(from, to):F1}..{Mathf.Max(from, to):F1}" ? "" : $", {way} {went}";
    }

    /// <summary>
    /// How fast the body of a state machine went as it came into its state and as it leaves it, for the log, if it has
    /// a body that physics moves, and it moved (the user, 12-05: how fast a drifting lily pad went as it set off, which
    /// decided where it turned, was not logged).
    /// </summary>
    private static string SpeedOf(Track track) {
        if (track.Rigidbody == null) {
            return "";
        }

        var (from, to) = (Shown(track.FromSpeed), Shown(track.Rigidbody.linearVelocity));
        return from != to ? $", speed {from} to {to}" : from != Shown(Vector2.zero) ? $", speed {from}" : "";
    }

    /// <summary>
    /// Where a state that a state machine went through within a frame put it, and how fast it set it going, for the
    /// log, if it did.
    /// </summary>
    private static string DoneBy(Track track, Vector2 at) {
        var put = Shown(track.From) != Shown(at) ? $" at {Shown(at)}" : "";
        var going = track.Rigidbody != null ? Shown(track.Rigidbody.linearVelocity) : "";
        return put + (going != "" && going != Shown(track.FromSpeed) ? $" going {going}" : "");
    }

    /// <summary>
    /// The track of a state machine on an object if the object is a creature or a part of one, named by its place in
    /// the room, or a part of the room that each game runs alone (see OwnCreatures.IsAlone), like a needle or a rock
    /// that a machine of the room lets out, or null.
    /// </summary>
    private static Track? Find(GameObject body) {
        if (OwnCreatures.IsAlone(body)) {
            return new Track(body, ScenePath.Get(body.transform), null, null);
        }

        if (OwnCreatures.Owning(body) is not { } own) {
            return null;
        }

        var name = OwnCreatures.Has(body) || OwnCreatures.IsPart(body)
            ? OwnCreatures.PlaceOf(body)
            : $"{OwnCreatures.PlaceOf(own)}/{body.name}";
        // The creature may be gone, like the one whose corpse goes on after it, which threw here (the partner's log of
        // 11-29, 14:31:36.983)
        return new Track(body, name, own, own != null ? own.GetComponent<HealthManager>() : null);
    }

    /// <summary>
    /// The name of a state machine for the log. One that a state of another runs as a part of it (RunFSM) is named by
    /// that state machine, the state and the template that it is made of: its states are none of the one that runs
    /// it, though some have the same names, like 'Grab Start' of the grab with which a creature's grab hurts and holds
    /// the player, and were written as that one's.
    /// </summary>
    private static string MachineName(HutongGames.PlayMaker.Fsm fsm) {
        if (fsm.Host is not { } host) {
            return fsm.Name;
        }

        foreach (var state in host.States) {
            foreach (var action in state.Actions) {
                if (action is RunFSM { fsmTemplateControl.fsmTemplate: { } template } run &&
                    Entity.Action.FsmReader.SubFsmOf(run) == fsm) {
                    return $"{host.Name}' > '{state.Name}' > '{template.name}";
                }
            }
        }

        return $"{host.Name}' > '{fsm.Name}";
    }

    /// <summary>
    /// Begins the track of a state.
    /// </summary>
    private static void Start(Track track, string state, float now) {
        var at = (Vector2) track.Body.transform.position;
        track.State = state;
        track.Since = now;
        track.From = at;
        track.Min = at;
        track.Max = at;
        track.FromSpeed = track.Rigidbody != null ? track.Rigidbody.linearVelocity : Vector2.zero;
    }

    /// <summary>
    /// Takes a place of a creature into how far it went each way in its state, and since the last line of its round.
    /// </summary>
    private static void Grow(Track track, Vector2 at) {
        track.Min = Vector2.Min(track.Min, at);
        track.Max = Vector2.Max(track.Max, at);
        track.RoundMin = Vector2.Min(track.RoundMin, at);
        track.RoundMax = Vector2.Max(track.RoundMax, at);
    }

    /// <summary>
    /// What took a state machine into a state, for the log: the event, unless the state before was done, what sent it
    /// if another state machine did, and a blow that it came at.
    /// </summary>
    private static string CauseOf(HutongGames.PlayMaker.Fsm fsm, FsmState state) {
        var way = fsm.LastTransition is { } last && last.ToState == state.Name
            ? last.EventName == FsmEvent.Finished.Name ? "" : $" by '{last.EventName}'"
            : " set straight there";
        var teller = HutongGames.PlayMaker.Fsm.EventData?.SentByFsm;
        var told = teller != null && teller != fsm
            ? $" from '{teller.Name}' of '{(teller.GameObject != null ? teller.GameObject.name : "?")}'"
            : "";
        var blow = Blow.Now switch {
            null => "",
            { Told: null, ByNoPlayer: false } => ", at a blow of the local player",
            { Told: null } => ", at a blow by no player",
            { ByNoPlayer: true } => ", at a blow by no player in another game",
            { Number: 0 } => ", at the word of another game",
            _ => ", at a blow of another player"
        };
        return way + told + blow;
    }

    /// <summary>
    /// The health of a creature and whom it goes after, for the log.
    /// </summary>
    private static string About(Track track) {
        var health = track.Health != null ? $"; hp {track.Health.hp}" : "";
        var target = track.Own != null && GamePatcher.TargetOf(track.Own) is { } player
            ? player == (HeroController.SilentInstance is { } hero ? hero.gameObject : null)
                ? ", after the local player"
                : $", after {player.name}"
            : "";
        return health + target;
    }

    /// <summary>
    /// Has the frames watched for where the creatures go between their steps, once there is one.
    /// </summary>
    private static void WatchFrames() {
        if (_watching || MonoBehaviourUtil.Instance == null) {
            return;
        }

        _watching = true;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += WriteLines;
    }

    /// <summary>
    /// Takes where each creature of the room is now into how far it went each way in its state.
    /// </summary>
    private static void OnUpdate() {
        foreach (var track in Tracks.Values) {
            if (track.Body != null) {
                Grow(track, track.Body.transform.position);
            }
        }
    }

    /// <summary>
    /// Writes a line, unless the lines of this second are many already, which are counted and told once the second
    /// is over.
    /// </summary>
    private static void Write(string line) {
        var second = (int) Time.unscaledTime;
        if (second != _second) {
            if (_leftOut > 0) {
                Logger.Info($"[Creatures] {_leftOut} lines left out in the second before, past {MaxLinesPerSecond}");
            }

            _second = second;
            _lines = 0;
            _leftOut = 0;
        }

        if (++_lines > MaxLinesPerSecond) {
            _leftOut++;
            return;
        }

        Logger.Info(line);
    }

    /// <summary>
    /// A state machine of a creature: where it is in it, and how it went.
    /// </summary>
    private sealed class Track(GameObject body, string name, GameObject? own, HealthManager? health) {
        /// <summary>
        /// The object of the state machine, whose place is followed.
        /// </summary>
        public readonly GameObject Body = body;

        /// <summary>
        /// The name of the creature, or of the part, for the log.
        /// </summary>
        public readonly string Name = name;

        /// <summary>
        /// The creature that every game runs by itself that it is, or is a part of, or null for any other.
        /// </summary>
        public readonly GameObject? Own = own;

        /// <summary>
        /// The health of the creature, or null for one with none.
        /// </summary>
        public readonly HealthManager? Health = health;

        /// <summary>
        /// The body of the object that physics moves, or null if it has none.
        /// </summary>
        public readonly Rigidbody2D? Rigidbody = body.GetComponent<Rigidbody2D>();

        /// <summary>
        /// The name of the state machine, for the log (see <see cref="MachineName"/>).
        /// </summary>
        public string Machine = "";

        /// <summary>
        /// The state it is in.
        /// </summary>
        public string State = "";

        /// <summary>
        /// When it came into the state, by Time.time.
        /// </summary>
        public float Since;

        /// <summary>
        /// Where it was as it came into the state, and how far it went each way since.
        /// </summary>
        public Vector2 From, Min, Max;

        /// <summary>
        /// How fast its body went as it came into the state (see <see cref="Rigidbody"/>).
        /// </summary>
        public Vector2 FromSpeed;

        /// <summary>
        /// What its line of this frame says so far, or null while it took no step in it, and how many steps it has.
        /// </summary>
        public StringBuilder? Line;

        /// <inheritdoc cref="Line"/>
        public int Steps;

        /// <summary>
        /// The steps that are on that line, each by the state it left, the one it went to and the event, and how many
        /// of them it took again since the last one written.
        /// </summary>
        public readonly HashSet<(string From, string To, string? Way)> InLine = [];

        /// <inheritdoc cref="InLine"/>
        public int More;

        /// <summary>
        /// Whether all steps of that line are of the round that it goes by itself, and it took them before in it.
        /// </summary>
        public bool Repeats;

        /// <summary>
        /// The creature's health and whom it went after, as its last line had them (see <see cref="About"/>).
        /// </summary>
        public string About = "";

        /// <summary>
        /// The steps that it took of the round that it goes by itself, since its last step of anything else (see
        /// <see cref="IsRound"/>).
        /// </summary>
        public readonly HashSet<(string From, string To, string? Way)> Round = [];

        /// <summary>
        /// How many of them were counted rather than written since its last line, since when, by Time.time, and how far
        /// it went each way since.
        /// </summary>
        public int RoundSteps;

        /// <inheritdoc cref="RoundSteps"/>
        public float RoundSince;

        /// <inheritdoc cref="RoundSteps"/>
        public Vector2 RoundMin, RoundMax;
    }
}
