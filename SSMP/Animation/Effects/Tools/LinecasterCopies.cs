using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The lure of the linecaster, which the others see where the thrower's is (the user, 12-16). It flies, floats, is
/// nibbled at and is reeled in by what only the thrower's game has - their reel, their hold on the line, rolls of its
/// own - so a copy of it does nothing by itself and follows what the thrower's game sends, as the flier does: where it
/// is and how it moves, its picture, and which of its splashes play. The thrower's hero moves it by its place as it
/// reels it in, so how fast it moves is measured rather than read from its body (see <see cref="MotionMeter"/>).
/// </summary>
internal class LureState : FlierState {
    /// <summary>
    /// The single instance.
    /// </summary>
    public new static readonly LureState Instance = new();

    /// <inheritdoc/>
    public override void PrepareCopyPrefab(GameObject copyPrefab) {
        base.PrepareCopyPrefab(copyPrefab);

        // What would move it, sway it, make noise or take it back by itself
        foreach (var behaviour in copyPrefab.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (behaviour is AutoRecycleSelf or SurfaceWaterFloater or AmbientSway or JitterSelf or SpinSelfSimple
                or ObjectBounce or AirZoneResponder or NoiseMaker or LavaSurfaceSplasher) {
                behaviour.enabled = false;
            }
        }
    }

    /// <summary>
    /// The parts of the lure that show something: down each branch of it, the first that draws, as its splashes hang
    /// under a holder, each with what is under it.
    /// </summary>
    protected override List<GameObject> GetParts(GameObject thing) {
        var parts = new List<GameObject>();
        AddDrawingParts(thing.transform, parts);
        return parts;
    }

    /// <summary>
    /// Adds the first part that draws down each branch under a holder.
    /// </summary>
    private static void AddDrawingParts(Transform holder, List<GameObject> parts) {
        foreach (Transform part in holder) {
            if (parts.Count >= MaxParts) {
                return;
            }

            if (part.TryGetComponent<Renderer>(out _) || part.TryGetComponent<ParticleSystem>(out _)) {
                parts.Add(part.gameObject);
            } else {
                AddDrawingParts(part, parts);
            }
        }
    }

    /// <summary>
    /// Writes the picture of the lure, which its kind and the pouch of the thrower choose, by its name, how fast it
    /// moves, and whether it catches the Knight.
    /// </summary>
    protected override void WriteMore(BinaryWriter writer, GameObject thing) {
        var sprite = thing.GetComponent<tk2dBaseSprite>();
        writer.Write(sprite != null && sprite.CurrentSprite != null ? sprite.CurrentSprite.name : "");
        MotionMeter.Write(writer, thing);
        writer.Write(LinecasterPull.IsLoose(thing));
    }

    /// <inheritdoc/>
    protected override void ApplyMore(BinaryReader reader, GameObject copy) {
        var picture = reader.ReadString();
        if (picture.Length > 0 && copy.TryGetComponent<tk2dBaseSprite>(out var sprite) &&
            (sprite.CurrentSprite == null || sprite.CurrentSprite.name != picture)) {
            sprite.SetSprite(picture);
        }

        MotionMeter.Apply(reader, copy);
        copy.GetComponent<RemoteToolCopy>().IsLoose = reader.ReadBoolean();
    }
}

/// <summary>
/// What the lure of the linecaster reels in, which the others see. Caught, it is the catcher's alone: the copy shows it
/// and every move of it, but has no glow, can't be picked up and can't be struck (the user, 12-16; the money and the
/// items as well). Its state machines go by the thrower's game whole, as it struggles, hops and lands by rolls and is
/// struck and picked up by the thrower; what it drops - rosaries, shell shards, a lava rock - is followed by itself
/// (see ToolCopyRules.LetOutByTracked). A stone comes out in every game as the game's own as it is caught (the user,
/// 12-16; see <see cref="GoesOwnWay"/>). Where it is goes all the time, as the thrower reels it in with the lure.
/// </summary>
internal class ReelbugState : IToolState {
    /// <summary>
    /// The single instance.
    /// </summary>
    public static readonly ReelbugState Instance = new();

    /// <summary>
    /// The name of the prefab of what is caught.
    /// </summary>
    private const string PrefabName = "Reelbug Enemy";

    /// <summary>
    /// The name of its state machine that does what it does.
    /// </summary>
    private const string ControlName = "Control";

    /// <summary>
    /// The variable of that state machine that holds what kind of thing it is.
    /// </summary>
    private const string KindVariable = "Reelbug Reference";

    /// <summary>
    /// The variable of that state machine that says whether it came out of lava.
    /// </summary>
    private const string FromLavaVariable = "From Lava";

    /// <summary>
    /// The state that it goes to as it is caught, flung out of the water.
    /// </summary>
    private const string CaughtState = "Catch";

    /// <summary>
    /// The state that starts the reeling in, from which it reads what kind of thing it is and takes the look of its
    /// kind state by state.
    /// </summary>
    private const string ReelState = "Start Reel";

    /// <summary>
    /// The variable of that state machine that holds how a thing of its kind behaves, read as it is reeled in.
    /// </summary>
    private const string BehaviourVariable = "Behaviour";

    /// <summary>
    /// The event that the lure sends as it catches what it reeled in.
    /// </summary>
    private const string CatchEvent = "CATCH";

    /// <summary>
    /// The event that the lure sends as it starts to reel in what bit.
    /// </summary>
    private const string ReelEvent = "REEL";

    /// <summary>
    /// The kind of the things that are no catch to keep but a stone or the like (Reelbug.GetBehaviour).
    /// </summary>
    private const string StoneKind = "Junk";

    /// <summary>
    /// The parts that make it something to pick up, with its glow, and something to strike.
    /// </summary>
    private static readonly string[] TakenParts = ["Reelbug Pickup", "Hit Detector"];

    /// <summary>
    /// The kinds of what is caught, by their name, once found.
    /// </summary>
    private static readonly Dictionary<string, Reelbug> Kinds = new();

    /// <inheritdoc/>
    public void PrepareCopyPrefab(GameObject copyPrefab) {
        foreach (var name in TakenParts) {
            var part = copyPrefab.transform.Find(name);
            if (part != null) {
                Object.DestroyImmediate(part.gameObject);
            }
        }

        // What counts it among the catches of this game, limits how many of them are out, breaks it on a hazard or
        // takes it back by itself: it goes when the thrower's goes
        foreach (var behaviour in copyPrefab.GetComponents<MonoBehaviour>()) {
            if (behaviour is ReelbugEnemy or GenericItemLimiter or BreakOnHazard or AutoRecycleSelf) {
                Object.DestroyImmediate(behaviour);
            }
        }
    }

    /// <inheritdoc/>
    public void PrepareCopy(GameObject copy, GameObject character, bool poisoned) {
        // What it drops is the thrower's, followed by itself, and what it tells the room happens in the thrower's
        // world: the item that it snagged comes out there
        foreach (var fsm in copy.GetComponents<PlayMakerFSM>()) {
            if (fsm.Fsm?.States == null) {
                continue;
            }

            foreach (var state in fsm.Fsm.States) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    var name = action?.GetType().Name ?? "";
                    if (name.StartsWith("SpawnObjectFromGlobalPool", System.StringComparison.Ordinal) ||
                        name.StartsWith("FlingObjectsFromGlobalPool", System.StringComparison.Ordinal) ||
                        name.StartsWith("SendEventToRegister", System.StringComparison.Ordinal)) {
                        action!.Enabled = false;
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public bool IsSettled(GameObject thing) {
        return true;
    }

    /// <summary>
    /// Writes what kind of thing it is, the state that it is in, whether it came out of lava, and how fast it moves.
    /// </summary>
    public byte[] Write(GameObject thing) {
        var control = thing.LocateMyFSM(ControlName);
        var kind = KindOf(control);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(kind != null ? kind.name : "");
        writer.Write(control != null ? control.ActiveStateName ?? "" : "");
        writer.Write(control != null && control.FsmVariables.FindFsmBool(FromLavaVariable) is { Value: true });
        MotionMeter.Write(writer, thing);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Has the copy be of the kind of the thrower's, catches up with the thrower's if it missed how that came out (see
    /// <see cref="CatchUp"/>), and moves it as fast as the thrower's.
    /// </summary>
    public void Apply(GameObject copy, byte[] state) {
        using var reader = new BinaryReader(new MemoryStream(state));
        var kindName = reader.ReadString();
        var throwerState = reader.ReadString();
        var fromLava = reader.ReadBoolean();

        var control = copy.LocateMyFSM(ControlName);
        if (control != null && kindName.Length > 0) {
            var kind = KindOf(control);
            if ((kind == null || kind.name != kindName) && FindKind(kindName) is { } found) {
                control.FsmVariables.FindFsmObject(KindVariable).Value = found;
                Logger.Info($"[Tools] The copy of the partner's catch is a '{kindName}'");
                kind = found;
            }

            if (kind != null) {
                CatchUp(control, kind, throwerState, fromLava);
            }
        }

        MotionMeter.Apply(reader, copy);
    }

    /// <inheritdoc/>
    public void Break(GameObject copy, byte how) {
    }

    /// <summary>
    /// Has a copy that missed how the thrower's came out, as the local player came into the room after it did, take
    /// its look by the game's own steps as the thrower's took it: reeled in, and caught if the thrower's was, each
    /// state going on to the next by itself; and then go to the state that the thrower's is in. Which picture it shows,
    /// which body it has and whether it lies as an item are set on that way. A copy that took the steps from the
    /// thrower's game read its kind on the way, as did one that caught up before, and needs none.
    /// </summary>
    private static void CatchUp(PlayMakerFSM control, Reelbug kind, string throwerState, bool fromLava) {
        if (!control.Fsm.Started || throwerState.Length == 0 || throwerState == control.Fsm.StartState ||
            control.FsmVariables.FindFsmString(BehaviourVariable)?.Value == kind.GetBehaviour()) {
            return;
        }

        ToolCopies.LetThrough(control.Fsm, () => {
            ThrownTool.EnterAsCopy(control.Fsm, ReelState);
            if (control.ActiveStateName != throwerState) {
                control.FsmVariables.FindFsmBool(FromLavaVariable).Value = fromLava;
                control.SendEvent(CatchEvent);
            }
        });

        if (control.ActiveStateName != throwerState) {
            ThrownTool.EnterAsCopy(control.Fsm, throwerState);
        }

        Logger.Info(
            $"[Tools] The copy of the partner's catch, a '{kind.name}', missed how theirs came out, takes its look " +
            $"by the game's own steps and goes to '{throwerState}' as theirs is in"
        );
    }

    /// <summary>
    /// Whether a thing, of the local player's or a copy of another player's, goes its own way in every game from the
    /// state that it goes to: a stone that the lure reeled in comes out in every game as the game's own as it is
    /// caught, which every player can strike about and break, as nothing of it is anyone's to keep.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="prefabName">The name of its prefab.</param>
    /// <param name="fsmName">The name of the state machine that changes state.</param>
    /// <param name="state">The state that it goes to.</param>
    public static bool GoesOwnWay(GameObject thing, string prefabName, string fsmName, string state) {
        return IsCatch(prefabName, fsmName, state) &&
               KindOf(thing.LocateMyFSM(ControlName)) is { } kind && kind.GetBehaviour() == StoneKind;
    }

    /// <summary>
    /// Whether a change of state of a thing is what the lure reeled in being caught.
    /// </summary>
    /// <param name="prefabName">The name of the prefab of the thing.</param>
    /// <param name="fsmName">The name of the state machine that changes state.</param>
    /// <param name="state">The state that it goes to.</param>
    public static bool IsCatch(string prefabName, string fsmName, string state) {
        return prefabName == PrefabName && fsmName == ControlName && state == CaughtState;
    }

    /// <summary>
    /// Says what the local player caught.
    /// </summary>
    /// <param name="thing">What was caught.</param>
    /// <param name="id">The number the others know it by.</param>
    /// <param name="ownWay">Whether it comes out in every game as the game's own (see
    /// <see cref="GoesOwnWay"/>).</param>
    public static void SayCaught(GameObject thing, byte id, bool ownWay) {
        var kind = KindOf(thing.LocateMyFSM(ControlName));
        Logger.Info(
            $"[Tools] This player caught a '{(kind != null ? kind.name : "?")}' ('{PrefabName}' {id})" +
            (ownWay ? ", which comes out in every game as that game's own" : ", which the others see as theirs")
        );
    }

    /// <summary>
    /// Has what the partner caught, which goes its own way from here, come out in this game as its own: the game's own
    /// thing of the kind of the copy, reeled in and caught as the lure does it, where the thrower's was and flying as
    /// it flew.
    /// </summary>
    /// <param name="copy">The copy of the partner's.</param>
    /// <param name="snapshot">Where the partner's was and how it moved as it was caught.</param>
    /// <param name="id">The number the partner gave it.</param>
    public static void LetOut(GameObject copy, ToolSnapshot snapshot, byte id) {
        var control = copy.LocateMyFSM(ControlName);
        var kind = KindOf(control);
        var prefab = ToolCopies.FindLetOutPrefab(PrefabName);
        if (control == null || kind == null || prefab == null) {
            Logger.Warn($"[Tools] The partner's catch ({id}) can't come out here: its kind or its prefab is not known");
            return;
        }

        var thing = prefab.Spawn(snapshot.Position, Quaternion.Euler(0f, 0f, snapshot.Rotation));
        var own = thing.LocateMyFSM(ControlName);
        if (!own.Fsm.Started) {
            own.Fsm.Start();
        }

        // The catch shakes the screen and the pad of the one who caught it, and here the stone only comes out: what
        // shakes, flashes or freezes this game is off while it is reeled in and caught (review of 4c45edd5)
        var quieted = new List<HutongGames.PlayMaker.FsmStateAction>();
        foreach (var state in own.Fsm.States) {
            foreach (var action in state.Actions) {
                if (action.Enabled && ToolCopies.IsQuieted(action)) {
                    action.Enabled = false;
                    quieted.Add(action);
                }
            }
        }

        try {
            own.FsmVariables.FindFsmObject(KindVariable).Value = kind;
            own.SendEvent(ReelEvent);
            own.FsmVariables.FindFsmBool(FromLavaVariable).Value =
                control.FsmVariables.FindFsmBool(FromLavaVariable).Value;
            own.SendEvent(CatchEvent);
        } finally {
            foreach (var action in quieted) {
                action.Enabled = true;
            }
        }

        snapshot.ApplyTo(thing);
        var scale = thing.transform.localScale;
        thing.transform.localScale = new Vector3(
            Mathf.Abs(scale.x) * (snapshot.FacesLeft ? -1f : 1f), scale.y, scale.z
        );
        Logger.Info(
            $"[Tools] The partner caught a '{kind.name}' ({id}), which comes out here as this game's own at " +
            $"({snapshot.Position.x:0.00}, {snapshot.Position.y:0.00}), in '{own.ActiveStateName}'"
        );
    }

    /// <summary>
    /// The kind of thing that what is caught is, by its state machine, or null before it is told.
    /// </summary>
    private static Reelbug? KindOf(PlayMakerFSM? control) {
        return control != null ? control.FsmVariables.FindFsmObject(KindVariable)?.Value as Reelbug : null;
    }

    /// <summary>
    /// The kind of thing that can be caught of the given name, from what the game has loaded, or null.
    /// </summary>
    private static Reelbug? FindKind(string name) {
        if (Kinds.TryGetValue(name, out var kind) && kind != null) {
            return kind;
        }

        foreach (var each in Resources.FindObjectsOfTypeAll<Reelbug>()) {
            Kinds[each.name] = each;
        }

        return Kinds.TryGetValue(name, out kind) ? kind : null;
    }
}

/// <summary>
/// Measures how fast a thing of the local player's moves, which its own code may move by its place rather than by the
/// speed of its body: the hero reels the lure in, and what hangs on it with it. A copy, which moves by itself only by
/// its speed, goes on at that speed until the next word comes.
/// </summary>
internal class MotionMeter : MonoBehaviour {
    /// <summary>
    /// Where the thing was at the end of the last frame, if it was out then.
    /// </summary>
    private Vector2? _last;

    /// <summary>
    /// How fast it moved over the last frame.
    /// </summary>
    private Vector2 _velocity;

    private void LateUpdate() {
        Vector2 now = transform.position;
        if (_last is { } last && Time.deltaTime > 0f) {
            _velocity = (now - last) / Time.deltaTime;
        }

        _last = now;
    }

    private void OnDisable() {
        _last = null;
        _velocity = Vector2.zero;
    }

    /// <summary>
    /// Writes how fast a thing moves: by the speed of its body while the world moves it, and as measured while its
    /// own code moves it by its place.
    /// </summary>
    public static void Write(BinaryWriter writer, GameObject thing) {
        var meter = thing.AddComponentIfNotPresent<MotionMeter>();
        var velocity = thing.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic
            ? body.linearVelocity
            : meter._velocity;
        writer.Write(velocity.x);
        writer.Write(velocity.y);
    }

    /// <summary>
    /// Has a copy that the world does not move go on at the speed that came with it.
    /// </summary>
    public static void Apply(BinaryReader reader, GameObject copy) {
        var velocity = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        if (copy.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Kinematic) {
            body.linearVelocity = velocity;
        }
    }
}
