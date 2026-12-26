using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Fsm;
using SSMP.Game.Client;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// How far a player is with being pulled up by the line of a teammate, as their own game says it.
/// </summary>
internal enum LinePhase : byte {
    /// <summary>
    /// The lure caught them: the line is tied to them, and they go about as before until it is pulled.
    /// </summary>
    Caught,

    /// <summary>
    /// The line pulls them up, wrapped in silk.
    /// </summary>
    Pulled,

    /// <summary>
    /// They went over the head of the one who pulls, and cut themselves free as they fall.
    /// </summary>
    Cutting,

    /// <summary>
    /// They are off the line, and go about by themselves.
    /// </summary>
    Free
}

/// <summary>
/// Has a player pull up a teammate who plays the Knight with the line of the linecaster, by the game's own steps of a
/// catch (the user, 12-25). The lure, which is thrown at him (see <see cref="LinecasterAim"/>), catches the Knight who
/// is by it, below the one who fishes, and the line goes taut. One pull, and he goes the way that the game has a catch
/// go, up in front of the one who pulls and over their head, wrapped in silk, with no lure to be seen on him; as he
/// falls behind them he cuts himself free, and comes down where a catch does, or as far behind them as there is ground.
///
/// Whether the lure caught him is for his own game to say, as is anything that happens to a player: it sees the lure
/// by him, says so for as long as he is on the line, moves him once it hears of the pull, and gives him back. The
/// game of the one who pulls ties its lure to his character, has its hero hold and pull the line, and tells his game of
/// the way that he goes. The others only show it.
/// </summary>
internal static class LinecasterPull {
    /// <summary>
    /// The name of the lure and of its state machine, with the states of it in which it flies or lies about, and so
    /// catches the Knight, and the one that it lies in.
    /// </summary>
    internal const string LureName = "Linecaster Lure";
    private const string LureFsmName = "Control", AirState = "Air", LyingState = "Bounced";
    private static readonly string[] LooseStates = [AirState, "Dmg Bounce", LyingState];

    /// <summary>
    /// The state of the lure that shows that something bit, whose sound is played as it catches the Knight, and the
    /// variable that holds the flash of it.
    /// </summary>
    private const string BiteState = "Hooked", BiteEffectVariable = "Hook Effect";

    /// <summary>
    /// The variable of the lure that holds how far it may be from the one who fishes.
    /// </summary>
    private const string LineLengthVariable = "Max Distance From Hero";

    /// <summary>
    /// What the state machine of the hero's tools goes through with a catch: it waits for a bite, holds the line taut
    /// at one, pulls at it at a press until the catch gives in, and reels it in. A catch that comes off the taut line
    /// has it wait again, and one that gets away reel in the empty lure.
    /// </summary>
    private const string FishingState = "Caster Fishing", TautState = "Caster Hook", PullState = "Caster Attack",
        ReelState = "Reel In";
    private const string BiteEvent = "HOOK", LostEvent = "UNHOOK", GivesInEvent = "ATTACK WIN",
        GotAwayEvent = "HOOK FAIL";

    /// <summary>
    /// The variables of that state machine: its lure, whether something is on it, which has the hero reel it in with a
    /// yank and over the head, and what the state that reels in worked out as it started: how far behind the hand of
    /// the hero a catch comes down and at which height, how high it goes and how long it takes.
    /// </summary>
    internal const string LureVariable = "Linecaster Lure";
    private const string CaughtVariable = "Linecaster Hooked", BehindVariable = "Reel Catch Offset",
        EndYVariable = "Reel Point Y", TopVariable = "Reel Apex Y", TimeVariable = "Travel Time";

    /// <summary>
    /// The hand of the hero that the line comes in to, by its path under her.
    /// </summary>
    private const string HandPath = "Tool Effects/Linecaster Reel Point";

    /// <summary>
    /// How far from a wall the game has a catch come down, which is as far as the Knight fits in.
    /// </summary>
    private const float FromWall = 0.3f;

    /// <summary>
    /// The middle of the Knight's body from his place: that of his box in the first game. The line is tied to it.
    /// </summary>
    internal static readonly Vector2 BodyMiddle = new(0f, -0.76f);

    /// <summary>
    /// From the middle of the Knight's body to the top of his box, in units.
    /// </summary>
    internal const float HalfBody = 0.64f;

    /// <summary>
    /// How near to the Knight the lure catches him: as far as he runs between two words of where it is, ten a second,
    /// so that one that comes down a little off him has him still (the user, 12-26).
    /// </summary>
    private const float Near = 0.8f;

    /// <summary>
    /// The layer of the ground and the walls (8).
    /// </summary>
    private const int TerrainMask = 1 << 8;

    /// <summary>
    /// How long the word of a player that they are on a line holds, in seconds, which their game says again ten times a
    /// second.
    /// </summary>
    private const float WordHolds = 1f;

    /// <summary>
    /// How many times as long as a catch takes for its whole way the Knight takes to come up and over the one who
    /// pulls: as fast as a catch was too fast to see what happens (the user, 12-25).
    /// </summary>
    private const float Slowness = 3f;

    /// <summary>
    /// The way of the Knight on the line: straight up at first and more and more across, a quarter of an ellipse that
    /// ends over the one who pulls, and from there down as he falls by himself, onto the ground behind them. The pull
    /// is what takes its time, and not the fall (the user, 12-25). Every game that shows it goes along it by itself, so
    /// that nobody on it waits for word from another.
    /// </summary>
    private sealed class Way(Vector2 from, Vector2 to, float top, float over, float time) {
        /// <summary>
        /// How fast the Knight falls, in units a second a second: the gravity of the game times that of his body.
        /// </summary>
        private const float Gravity = 60f * 0.79f;

        /// <summary>
        /// Where he comes from.
        /// </summary>
        private readonly Vector2 _from = from;

        /// <summary>
        /// Where across he falls from: over the one who pulls, or straight over where he was if he was behind them.
        /// </summary>
        private readonly float _over = Mathf.Clamp(over, Mathf.Min(from.x, to.x), Mathf.Max(from.x, to.x));

        /// <summary>
        /// How long he takes to fall from there.
        /// </summary>
        private readonly float _falls = Mathf.Sqrt(2f * Mathf.Max(top - to.y, 0f) / Gravity);

        /// <summary>
        /// How long he has been on it.
        /// </summary>
        private float _since;

        /// <summary>
        /// Where the middle of his body is on it now.
        /// </summary>
        public Vector2 Place { get; private set; } = from;

        /// <summary>
        /// Whether he goes to the right.
        /// </summary>
        public bool ToTheRight => to.x > _from.x;

        /// <summary>
        /// Whether he cuts himself free by now: he went over the head of the one who pulls, and fell by his own height
        /// since, which is well behind them (the user, 12-25: right over the head was too early).
        /// </summary>
        public bool IsCutting => _since >= time && top - Place.y >= 2f * HalfBody || IsDown;

        /// <summary>
        /// Whether he is down.
        /// </summary>
        public bool IsDown => _since >= time + _falls;

        /// <summary>
        /// Goes on along it.
        /// </summary>
        public void GoOn(float seconds) {
            _since += seconds;
            if (_since < time) {
                var angle = _since / time * Mathf.PI / 2f;
                Place = new Vector2(
                    Mathf.Lerp(_from.x, _over, 1f - Mathf.Cos(angle)), Mathf.Lerp(_from.y, top, Mathf.Sin(angle))
                );
                return;
            }

            // Slower and slower across, so that the swing over the head ends in a fall
            var fallen = Mathf.InverseLerp(0f, _falls, _since - time);
            Place = new Vector2(
                Mathf.Lerp(_over, to.x, fallen * (2f - fallen)), Mathf.Lerp(top, to.y, fallen * fallen)
            );
        }
    }

    /// <summary>
    /// The line of a teammate that the local player, the Knight, is on.
    /// </summary>
    private sealed class OwnLine {
        /// <summary>
        /// The character of the teammate, their number, and the number that they gave the lure.
        /// </summary>
        public required GameObject Fisher;
        public required ushort Number;
        public required byte Lure;

        /// <summary>
        /// How far they are with it, and when their game said so last.
        /// </summary>
        public LinePhase Phase;
        public float SaidAt;

        /// <summary>
        /// When the lure last flew or lay about in the game of the one who fishes, so that it could have caught them
        /// there.
        /// </summary>
        public float LooseAt = Time.unscaledTime;

        /// <summary>
        /// The way that they go once the line is pulled, and what they look like on it.
        /// </summary>
        public Way? Way;
        public WebbedKnight? Look;
    }

    /// <summary>
    /// The teammate on the line of the local player.
    /// </summary>
    private sealed class OwnCatch {
        /// <summary>
        /// Their character, the lure and the number that it goes by.
        /// </summary>
        public required GameObject Character;
        public required TrackedTool Lure;
        public required byte Id;

        /// <summary>
        /// How far they are with it by the last word of their game, and when that came.
        /// </summary>
        public LinePhase Phase;
        public float HeardAt;

        /// <summary>
        /// The way that they go once the line is pulled, what tells their game of it and when it last did, and what
        /// they look like on it.
        /// </summary>
        public Way? Way;
        public byte[] PullMessage = [];
        public float ToldAt;
        public WebbedKnight? Look;
    }

    /// <summary>
    /// The line that the local player is on, or null for none, and the last that pulled them up, which does not catch
    /// them again on its way back.
    /// </summary>
    private static OwnLine? _line;
    private static (ushort Fisher, byte Lure)? _lastLine;

    /// <summary>
    /// Who is on the line of the local player, or null for nobody.
    /// </summary>
    private static OwnCatch? _catch;

    /// <summary>
    /// The players whom a third player pulls up, by their character: the character of the one who pulls, what they look
    /// like, and when their game was last heard of it.
    /// </summary>
    private static readonly Dictionary<GameObject, (GameObject Fisher, WebbedKnight Look, float HeardAt)> Others = [];

    /// <summary>
    /// The hold on the hero of the local player while the line moves them.
    /// </summary>
    private static readonly HeroHold Hold = new(true);

    /// <summary>
    /// The characters that are not drawn as such while they are wrapped in silk, and the lures that pull them.
    /// </summary>
    private static readonly KeptFromDrawing Wrapped = new();

    /// <summary>
    /// The hook on the player changing between Hornet and the Knight.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Has the lines go on in each frame, and registers the hook, in a game that runs the Knight's mod.
    /// </summary>
    public static void RegisterHooks() {
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += Tick;
        if (KnightMod.IsLoaded) {
            Hooks.Add(
                Type.GetType("KIS.KnightInSilksong, KIS"), "ToggleKnight", new Action<Action<object>, object>(OnChange)
            );
        }
    }

    /// <summary>
    /// Has nobody be on a line any more, as the player leaves the others, and takes the hook off.
    /// </summary>
    public static void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= Tick;
        Hooks.TakeOff();
        _lastLine = null;
        if (_line != null) {
            EndLine(_line, "the connection ended");
        }

        if (_catch != null) {
            EndCatch(_catch, "the connection ended");
        }

        foreach (var other in Others.Values) {
            other.Look.End();
        }

        Others.Clear();
        Wrapped.ShowEverything();
    }

    /// <summary>
    /// Hook for the player changing between Hornet and the Knight, which that mod lets them do at any time: off the
    /// line first, as what the pull took from him comes back to him only while they play him.
    /// </summary>
    private static void OnChange(Action<object> orig, object self) {
        if (_line != null) {
            EndLine(_line, "they change to Hornet");
        }

        orig(self);
    }

    /// <summary>
    /// Whether the lure of the local player flies or lies about, so that it catches the Knight who is by it.
    /// </summary>
    public static bool IsLoose(GameObject lure) {
        return LooseStates.Contains(lure.LocateMyFSM(LureFsmName).ActiveStateName);
    }

    /// <summary>
    /// Whether the lure of the local player flies as it was thrown, and has met with nothing yet.
    /// </summary>
    public static bool IsInAir(GameObject lure) => lure.LocateMyFSM(LureFsmName).ActiveStateName == AirState;

    /// <summary>
    /// Goes on with all of it, at the end of each frame, when everybody has moved.
    /// </summary>
    private static void Tick() {
        LinecasterAim.Tick();
        Wrapped.Gather();
        if (_line != null) {
            GoOnWithLine(_line);
        } else if (LocalKnight.IsSteered) {
            LookForLure();
        }

        if (_catch != null) {
            GoOnWithCatch(_catch);
        }

        foreach (var (character, other) in Others.ToArray()) {
            if (character == null || !character.activeInHierarchy || other.Look.IsFree ||
                Time.unscaledTime - other.HeardAt > WordHolds) {
                other.Look.End();
                Others.Remove(character!);
                continue;
            }

            Show(other.Look, character);
            if (ThrownTool.CopyOf(other.Fisher, LureName) is { } lure) {
                Wrapped.KeepOff(lure, true);
            }
        }

        Wrapped.Apply();
    }

    /// <summary>
    /// Shows a player as the Knight wrapped in silk where their character is, which is not drawn itself meanwhile.
    /// </summary>
    private static void Show(WebbedKnight look, GameObject character) {
        Wrapped.KeepOff(character, true);
        look.ShowAt(character.transform.position);
    }

    #region The Knight's own game

    /// <summary>
    /// Has the lure of a teammate catch the local player's Knight if it comes to him and he is wholly below them.
    /// </summary>
    private static void LookForLure() {
        var box = LocalKnight.Body!.GetComponent<BoxCollider2D>().bounds;
        foreach (var player in ThrownTool.Players!.Values) {
            if (player.PlayerObject == null || ThrownTool.CopyOf(player.PlayerObject, LureName) is not { } lure) {
                continue;
            }

            var copy = lure.GetComponent<RemoteToolCopy>();
            var seen = lure.GetComponent<Renderer>().bounds;
            seen.Expand(new Vector3(2f * Near, 2f * Near, float.MaxValue));
            if (!copy.IsLoose || _lastLine == (player.Id, copy.Id) || !seen.Intersects(box) ||
                player.PlayerObject.GetComponent<BoxCollider2D>().bounds.min.y < box.max.y ||
                IsTooFar(player.PlayerObject, lure)) {
                continue;
            }

            _line = new OwnLine { Fisher = player.PlayerObject, Number = player.Id, Lure = copy.Id };
            Say(_line);
            Logger.Info(
                $"[Line] The lure ({copy.Id}) of {player.Username}, who is at " +
                $"{(Vector2) player.PlayerObject.transform.position}, catches this player's Knight at " +
                $"{(Vector2) box.center}"
            );
            return;
        }
    }

    /// <summary>
    /// Whether the local player's Knight is farther from the one who fishes than their line is long.
    /// </summary>
    private static bool IsTooFar(GameObject fisher, GameObject lure) {
        return Vector2.Distance(fisher.transform.position, LocalKnight.Body!.transform.position) >
               lure.LocateMyFSM(LureFsmName).FsmVariables.FindFsmFloat(LineLengthVariable).Value;
    }

    /// <summary>
    /// Goes on with the line that the local player is on: tied to them until it is pulled, then up along the way of a
    /// catch, and down again free.
    /// </summary>
    private static void GoOnWithLine(OwnLine line) {
        if (Time.unscaledTime - line.SaidAt >= ToolCopyRules.GetStreamInterval(LureName)) {
            Say(line);
        }

        var lure = line.Fisher.activeInHierarchy ? ThrownTool.CopyOf(line.Fisher, LureName) : null;
        if (line.Phase == LinePhase.Caught) {
            if (lure == null || lure.GetComponent<RemoteToolCopy>().Id != line.Lure) {
                EndLine(line, "the lure is gone");
                return;
            }

            // One that fell into water there before the word of the catch came is not on them, and stays as it is. The
            // word of a pull, which has it lie about no more either, comes within that time
            if (lure.GetComponent<RemoteToolCopy>().IsLoose) {
                line.LooseAt = Time.unscaledTime;
            }

            if (Time.unscaledTime - line.LooseAt > WordHolds) {
                EndLine(line, "the lure is not on them there");
            } else if (!LocalKnight.IsSteered) {
                EndLine(line, "something else has them");
            } else if (IsTooFar(line.Fisher, lure)) {
                EndLine(line, "the line is too short");
            } else {
                Tie(lure, LocalKnight.Body!);
            }

            return;
        }

        if (HeroHold.IsTakenByGame(HeroController.instance)) {
            EndLine(line, "the game has them");
            return;
        }

        // Said again in each frame, as the end of a hit that they took just before has them hurt as usual again
        LocalKnight.SetSafe(true);
        var knight = LocalKnight.Body!;
        line.Way!.GoOn(Time.deltaTime);
        MoveTo(knight.transform, line.Way.Place - BodyMiddle);
        if (lure != null) {
            Tie(lure, knight);
            Wrapped.KeepOff(lure, true);
        }

        if (line.Way.IsCutting && line.Phase == LinePhase.Pulled) {
            line.Look!.Cut();
            line.Phase = LinePhase.Cutting;
            Say(line);
            Logger.Info(
                $"[Line] This player went over the one who pulls, and cuts themselves free at {line.Way.Place}"
            );
        }

        if (line.Way.IsDown && line.Look!.IsFree) {
            EndLine(line, "they are free");
            return;
        }

        Wrapped.KeepOff(knight, false);
        line.Look!.ShowAt(knight.transform.position);
    }

    /// <summary>
    /// Hears from the game of the one who fishes that they pull at the line that the local player is on, and which way
    /// it goes: takes the player along it, wrapped in silk. Said again until this game's own word of it is back there.
    /// </summary>
    /// <param name="fisher">The character of the one who fishes.</param>
    /// <param name="lure">The number of their lure.</param>
    /// <param name="reader">The rest of the message.</param>
    public static void HearPull(GameObject fisher, byte lure, BinaryReader reader) {
        if (!ThrownTool.IsOwnNumber(reader.ReadUInt16()) || _line is not { Phase: LinePhase.Caught } line ||
            line.Fisher != fisher || line.Lure != lure || !LocalKnight.IsSteered) {
            return;
        }

        var knight = LocalKnight.Body!;
        var from = (Vector2) knight.transform.position + BodyMiddle;
        var to = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var top = reader.ReadSingle();
        var over = reader.ReadSingle();
        var time = reader.ReadSingle();
        line.Way = new Way(from, to, top, over, time);
        line.Look = new WebbedKnight(line.Way.ToTheRight);
        line.Phase = LinePhase.Pulled;
        _lastLine = (line.Number, line.Lure);

        var hero = HeroController.instance;
        Hold.Take(hero);
        hero.StopAnimationControl();
        hero.AffectedByGravity(true);
        LocalKnight.Face(line.Way.ToTheRight);
        var body = knight.GetComponent<Rigidbody2D>();
        body.linearVelocity = Vector2.zero;
        body.bodyType = RigidbodyType2D.Kinematic;
        Say(line);
        Logger.Info(
            $"[Line] The line ({lure}) pulls this player up from {from} over {over:0.00} at a height of {top:0.00} " +
            $"to {to} in {time:0.00} s"
        );
    }

    /// <summary>
    /// Has the local player be off the line, and gives them back if it moved them.
    /// </summary>
    private static void EndLine(OwnLine line, string why) {
        _line = null;
        if (line.Look != null) {
            line.Look.End();
            LocalKnight.Body!.GetComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Dynamic;
            LocalKnight.SetSafe(false);
            HeroController.instance.StartAnimationControl();
            Hold.LetGo();
        }

        Logger.Info($"[Line] This player is off the line ({line.Lure}) from '{line.Phase}', as {why}");
        line.Phase = LinePhase.Free;
        Say(line);
    }

    /// <summary>
    /// Tells every game how far the local player is with the line that they are on.
    /// </summary>
    private static void Say(OwnLine line) {
        line.SaidAt = Time.unscaledTime;
        ToolCopies.Send(ToolMessages.WriteOnLine(line.Lure, line.Number, line.Phase));
    }

    #endregion

    #region The game of the one who fishes

    /// <summary>
    /// Hears from the game of a player how far they are with a line.
    /// </summary>
    /// <param name="character">Their character.</param>
    /// <param name="lure">The number of the lure.</param>
    /// <param name="fisher">The number of the one who fishes.</param>
    /// <param name="phase">How far they are.</param>
    public static void Hear(GameObject character, byte lure, ushort fisher, LinePhase phase) {
        if (!ThrownTool.IsOwnNumber(fisher)) {
            HearOfOther(character, fisher, phase);
            return;
        }

        if (_catch == null && phase == LinePhase.Caught) {
            TakeCatch(character, lure);
        }

        if (_catch is { } own && own.Character == character && own.Id == lure) {
            own.Phase = phase;
            own.HeardAt = Time.unscaledTime;
        }
    }

    /// <summary>
    /// Shows a player whom a third player pulls up as their own game has them.
    /// </summary>
    private static void HearOfOther(GameObject character, ushort fisher, LinePhase phase) {
        if (phase is LinePhase.Caught or LinePhase.Free) {
            return;
        }

        if (!Others.TryGetValue(character, out var other)) {
            // They go over the head of the one who fishes, from in front of them to behind: to the right over one who
            // faces left, whose size across is as it is drawn
            if (phase == LinePhase.Cutting ||
                ThrownTool.Players?.GetValueOrDefault(fisher)?.PlayerObject is not { } by) {
                return;
            }

            other.Fisher = by;
            other.Look = new WebbedKnight(by.transform.lossyScale.x > 0f);
        }

        if (phase == LinePhase.Cutting) {
            other.Look.Cut();
        }

        other.HeardAt = Time.unscaledTime;
        Others[character] = other;
    }

    /// <summary>
    /// Ties the lure of the local player to a teammate whom it caught in their game, if it still flies or lies about
    /// here, and has the hero take it for a bite: she stops waiting for one, and what is on the line comes in with a
    /// yank and over her head.
    /// </summary>
    private static void TakeCatch(GameObject character, byte id) {
        var tools = HeroController.instance.toolsFSM;
        var thing = tools.FsmVariables.FindFsmGameObject(LureVariable).Value;
        if (thing == null || !thing.TryGetComponent<TrackedTool>(out var lure) || !lure.Live || lure.Id != id ||
            !IsLoose(thing)) {
            return;
        }

        var control = thing.LocateMyFSM(LureFsmName);
        control.SetStateAsItRuns(LyingState);
        var body = thing.GetComponent<Rigidbody2D>();
        body.bodyType = RigidbodyType2D.Kinematic;
        body.linearVelocity = Vector2.zero;
        tools.FsmVariables.FindFsmBool(CaughtVariable).Value = true;

        control.FsmVariables.FindFsmGameObject(BiteEffectVariable).Value.SetActive(true);
        var bite = control.Fsm.GetState(BiteState).Actions.OfType<AudioPlaySimple>().First();
        thing.GetComponent<AudioSource>().PlayOneShot((AudioClip) bite.oneShotClip.Value);

        _catch = new OwnCatch { Character = character, Lure = lure, Id = id };
        Logger.Info(
            $"[Line] This player's lure ({id}) caught a teammate at {(Vector2) character.transform.position}, " +
            $"{HeroController.instance.transform.position.y - character.transform.position.y:0.0} below"
        );
    }

    /// <summary>
    /// Goes on with the teammate on the line of the local player: the lure is tied to them, the hero holds the line
    /// taut and pulls at a press, and they go up along the way of a catch, over her head and down behind her, where
    /// they stay until their own game has them free there, too.
    /// </summary>
    private static void GoOnWithCatch(OwnCatch own) {
        if (!own.Character.activeInHierarchy || Time.unscaledTime - own.HeardAt > WordHolds) {
            EndCatch(own, "nothing is heard of them");
            return;
        }

        if (own.Phase == LinePhase.Free) {
            EndCatch(own, "their game has them off it");
            return;
        }

        if (own.Way == null) {
            var tools = HeroController.instance.toolsFSM;
            if (!own.Lure.Live || own.Lure.Id != own.Id) {
                EndCatch(own, "the lure is gone");
                return;
            }

            Tie(own.Lure.gameObject, own.Character);
            if (tools.ActiveStateName == FishingState) {
                tools.SendEvent(BiteEvent);
            } else if (tools.ActiveStateName == PullState) {
                // A teammate doesn't fight the line as a catch does: one pull is enough (the user, 12-25)
                tools.SendEvent(GivesInEvent);
            }

            if (tools.ActiveStateName != ReelState) {
                return;
            }

            Pull(own, tools);
        }

        if (own.Phase == LinePhase.Caught &&
            Time.unscaledTime - own.ToldAt >= ToolCopyRules.GetStreamInterval(LureName)) {
            own.ToldAt = Time.unscaledTime;
            ToolCopies.Send(own.PullMessage);
        }

        own.Way!.GoOn(Time.deltaTime);
        own.Character.GetComponentInParent<PredictiveInterpolation>().TakeTo(own.Way.Place - BodyMiddle);

        // One who was hurt as she pulled has her lure back early, and may throw it again before they are free
        if (own.Lure.Live && own.Lure.Id == own.Id) {
            Tie(own.Lure.gameObject, own.Character);
            Wrapped.KeepOff(own.Lure.gameObject, true);
        }

        if (own.Way.IsCutting) {
            own.Look!.Cut();
        }

        if (!own.Look!.IsFree) {
            Show(own.Look, own.Character);
        }
    }

    /// <summary>
    /// Has the teammate on the line go the way that the hero reels it in, which her state machine just worked out, but
    /// no higher than there is room for them over her head, and down onto the ground behind her: as far back as a catch
    /// comes down, or as there is ground no lower than hers by more than their height, and in front of a wall or a way
    /// out. The game takes anything at all behind her for a wall, a thing on her own back as well, and has the catch
    /// come down on her then.
    /// </summary>
    private static void Pull(OwnCatch own, PlayMakerFSM tools) {
        var numbers = tools.FsmVariables;
        var top = numbers.FindFsmFloat(TopVariable).Value;

        // The hero reels in for as long, as her state waits for what this says
        var time = numbers.FindFsmFloat(TimeVariable).Value *= Slowness;
        var character = HeroController.instance.transform;
        var hero = (Vector2) character.position;
        top = hero.y + RoomFor(hero, Vector2.up, top + HalfBody - hero.y) - HalfBody;

        var behind = numbers.FindFsmFloat(BehindVariable).Value;
        var side = Mathf.Sign(behind);
        var to = new Vector2(character.Find(HandPath).position.x + behind, numbers.FindFsmFloat(EndYVariable).Value);
        var room = RoomFor(hero, new Vector2(side, 0f), Mathf.Abs(to.x - hero.x) + FromWall) - FromWall;
        to.x = hero.x;
        for (var back = room; back > 0f; back -= FromWall) {
            var place = hero.x + side * back;
            var ground = Physics2D.Raycast(
                new Vector2(place, hero.y), Vector2.down, hero.y - to.y + 3f * HalfBody, TerrainMask
            );
            to.x = place;
            if (ground.collider != null) {
                to.y = ground.point.y + HalfBody;
                break;
            }
        }

        var from = (Vector2) own.Character.transform.position + BodyMiddle;
        own.Way = new Way(from, to, top, hero.x, time);
        own.Look = new WebbedKnight(own.Way.ToTheRight);
        var number = ThrownTool.NumberOf(own.Character)!.Value;
        own.PullMessage = ToolMessages.WritePull(own.Id, number, to, top, hero.x, time);
        Logger.Info(
            $"[Line] This player pulls the teammate on the line ({own.Id}) up from {from} over {hero.x:0.00} at a " +
            $"height of {top:0.00} to {to} in {time:0.00} s"
        );
    }

    /// <summary>
    /// How far from the hero there is room for a teammate one way, up to a length: to the ground or a wall, or to a way
    /// out of the room, which would take them to the next one by themselves.
    /// </summary>
    private static float RoomFor(Vector2 hero, Vector2 way, float length) {
        var wall = Physics2D.Raycast(hero, way, length, TerrainMask);
        var room = wall.collider != null ? wall.distance : length;
        foreach (var exit in TransitionPoint.TransitionPoints) {
            // A door takes them through at a press alone
            if (exit.isADoor || !exit.TryGetComponent<Collider2D>(out var area)) {
                continue;
            }

            var box = area.bounds;
            box.Expand(Vector3.forward);
            if (box.IntersectRay(new Ray((Vector3) hero + Vector3.forward * box.center.z, way), out var distance)) {
                room = Mathf.Clamp(distance, 0f, room);
            }
        }

        return room;
    }

    /// <summary>
    /// Has nobody be on the line of the local player any more. One who came off before it was pulled leaves the lure
    /// lying where they are, and the hero waiting for a bite again. One who comes off as she pulls, or as they are
    /// farther away than the line is long, got away.
    /// </summary>
    private static void EndCatch(OwnCatch own, string why) {
        _catch = null;
        own.Look?.End();
        if (own.Way == null && own.Lure.Live && own.Lure.Id == own.Id) {
            own.Lure.GetComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Dynamic;
            var tools = HeroController.instance.toolsFSM;
            tools.FsmVariables.FindFsmBool(CaughtVariable).Value = false;
            var waitsAgain = tools.ActiveStateName == TautState && IsLoose(own.Lure.gameObject);
            tools.SendEvent(waitsAgain ? LostEvent : GotAwayEvent);
        }

        Logger.Info($"[Line] The teammate is off this player's line ({own.Id}) from '{own.Phase}', as {why}");
    }

    #endregion

    /// <summary>
    /// Puts a lure at the middle of the body of the character that it is tied to.
    /// </summary>
    private static void Tie(GameObject lure, GameObject character) {
        MoveTo(lure.transform, (Vector2) character.transform.position + BodyMiddle);
    }

    /// <summary>
    /// Puts something at a place, as far in front of or behind the rest as it is.
    /// </summary>
    private static void MoveTo(Transform thing, Vector2 place) {
        thing.position = new Vector3(place.x, place.y, thing.position.z);
    }
}
