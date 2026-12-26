using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Fsm;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The body of the character of another player, by which the room's mechanisms feel that player in every game as they
/// feel the player's own hero (D137: the user, 12-06, built on the user, 12-20).
///
/// The character itself is on a layer that nothing in the game looks at (see <see cref="PlayerManager.PlayerObjectLayer"/>),
/// so a plate, a wire or a floor that gives way went off only in the game of the player who stood on it, and the mod
/// played it again in the other games, kind by kind. The body is a box the size of the hero's own, on the hero's layer
/// with the hero's tag, standing where the player was last heard to stand - never where their character is guessed to
/// have gone on to while nothing is heard - so the mechanisms of every game feel them there themselves.
///
/// The ranges of the room and of its creatures, which the mod asks who is in them, go by the body too (see
/// GamePatcher.IsPlayerInside): while nothing was heard, the character went on by itself into the range of spikes that
/// drop, which fell in this game, though the player had stopped before it. One place answers whatever asks whether
/// they are in there; what looks at them, aims at them or measures how far they are goes by the character.
///
/// Nothing may feel the body but what is listed as a mechanism of the room (<see cref="FigureBodyRules"/>): before each
/// step of the physics, each collider that the body comes near is looked at once, and unless the scripts that hear its
/// touches are such mechanisms, the two are set to ignore each other. What changes the local player's own things - a
/// bench, a door, the camera, the place to come back to after a fall - never feels it, and whatever nobody listed stays
/// as it is without bodies. Nor does the game find the body where it looks for its own player: by the hero's tag, in
/// the places that count who is in them as they switch on (TrackTriggerObjects, which count only bodies in a
/// mechanism's), and along the lines that the hero's own state machines cast through every layer, which hit no body.
/// The doors, the prompts and the place to come back to after a fall ask for no body besides, whatever gets past.
///
/// It steps after every other script, so that what they switch on or move in their own steps is judged before the
/// physics runs.
/// </summary>
[DefaultExecutionOrder(32000)]
internal class FigureBody : MonoBehaviour {
    /// <summary>
    /// The layer of the player's own hero (9), whose touches the room's mechanisms answer.
    /// </summary>
    private const int PlayerLayer = (int) GlobalEnums.PhysLayers.PLAYER;

    /// <summary>
    /// The tag of the player's own hero, which some mechanisms ask for besides the layer, such as plates.
    /// </summary>
    private const string PlayerTag = "Player";

    /// <summary>
    /// The name of the object of a body.
    /// </summary>
    private const string BodyName = "Player Body";

    /// <summary>
    /// How far, in units, a body is put straight where it goes rather than moved there: a step of the physics at 50 a
    /// second takes a player at their fastest less far, so more is the player being put somewhere, as on entering a
    /// room or coming back after a fall, and nothing between the two places may feel them pass.
    /// </summary>
    private const float PutStraightDistance = 2f;

    /// <summary>
    /// The bit of the hero's layer in a mask of layers.
    /// </summary>
    private const int PlayerLayerBit = 1 << PlayerLayer;

    /// <summary>
    /// The colliders of the bodies there are, with their bodies.
    /// </summary>
    private static readonly Dictionary<Collider2D, FigureBody> Bodies = new();

    /// <summary>
    /// The objects of the bodies there are, for telling them apart from the player's own hero in what the game finds by
    /// the hero's tag.
    /// </summary>
    private static readonly HashSet<GameObject> BodyObjects = [];

    /// <summary>
    /// The hooks of the bodies.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// The name of the local player, which the local hero's touches roll under as the bodies of the local player in
    /// other games roll under it (see FigureBodyParts).
    /// </summary>
    internal static string LocalName = "";

    /// <summary>
    /// The name of the player whose body this is.
    /// </summary>
    internal string Owner = "";

    /// <summary>
    /// The object of the body, which stands apart from the character so that it can be where the player was heard to be
    /// while the character goes on by itself.
    /// </summary>
    private GameObject _body = null!;

    /// <summary>
    /// The rigidbody of the body, moved by the physics so that what it walks into feels it.
    /// </summary>
    private Rigidbody2D _rigidbody = null!;

    /// <summary>
    /// The box of the body.
    /// </summary>
    private BoxCollider2D _box = null!;

    /// <summary>
    /// The character, whose way of facing the box faces.
    /// </summary>
    private Transform _figure = null!;

    /// <summary>
    /// What moves the character, which knows where the player was last heard to be.
    /// </summary>
    private PredictiveInterpolation _interpolation = null!;

    /// <summary>
    /// Where the box sits on the body while the character faces as it was made, like the hero's own box on the hero.
    /// </summary>
    private Vector2 _offset;

    /// <summary>
    /// Which way the box faces now, 1 or -1. It is turned only as the character turns: a box that changes is made anew,
    /// and every touch of it ends and starts again.
    /// </summary>
    private float _facing = 1f;

    /// <summary>
    /// Whether this collider is the body of another player's character.
    /// </summary>
    internal static bool IsBody(Collider2D? collider) => collider != null && Bodies.ContainsKey(collider);

    /// <summary>
    /// Whether this object is the body of another player's character.
    /// </summary>
    internal static bool IsBody(GameObject? gameObject) => gameObject != null && BodyObjects.Contains(gameObject);

    /// <summary>
    /// Whether a player, the local hero or a body, touches a collider of the room besides the one whose collider is
    /// given.
    /// </summary>
    internal static bool AnotherTouches(Collider2D part, Collider2D than) {
        return Bodies.Keys.Append(HeroController.instance.col2d).Any(each => each != than && each.IsTouching(part));
    }

    /// <summary>
    /// The body of the player whose character, or what holds it, this is, or null for the local hero.
    /// </summary>
    internal static FigureBody? Of(GameObject player) => player.GetComponentInParent<FigureBody>(true);

    /// <summary>
    /// The box of the body.
    /// </summary>
    internal Collider2D Box => _box;

    /// <summary>
    /// Where the player was last heard to be.
    /// </summary>
    internal Vector2 HeardAt => _interpolation.LastHeard;

    /// <summary>
    /// The player whose touch this is, the same in every game: the local player's for the local hero, the owner's for a
    /// body, or null for anything else.
    /// </summary>
    internal static string? PlayerOf(Collider2D other) {
        if (Bodies.TryGetValue(other, out var body)) {
            return body.Owner;
        }

        var hero = HeroController.SilentInstance;
        return hero != null && other.gameObject == hero.gameObject ? LocalName : null;
    }

    /// <summary>
    /// Puts in place what the game must not take a body for, and what makes the mechanisms that feel bodies bear them
    /// (see FigureBodyParts).
    /// </summary>
    internal static void RegisterHooks() {
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.sceneUnloaded += OnSceneUnloaded;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Hooks.Add(
            typeof(GameObject).GetMethod(nameof(GameObject.FindGameObjectWithTag), [typeof(string)]),
            new Func<Func<string, GameObject?>, string, GameObject?>(OnFindGameObjectWithTag)
        );
        Hooks.Add(
            typeof(GameObject).GetMethod(nameof(GameObject.FindGameObjectsWithTag), [typeof(string)]),
            new Func<Func<string, GameObject[]>, string, GameObject[]>(OnFindGameObjectsWithTag)
        );
        Hooks.Add(
            typeof(GameObject).GetMethod(
                nameof(GameObject.FindGameObjectsWithTag), [typeof(string), typeof(List<GameObject>)]
            ),
            new Action<Action<string, List<GameObject>>, string, List<GameObject>>(OnFindGameObjectsWithTagInto)
        );
        Hooks.Add(
            typeof(HazardRespawnTrigger).GetMethod("OnTriggerEnter2D", flags, null, [typeof(Collider2D)], null),
            new Action<Action<HazardRespawnTrigger, Collider2D>, HazardRespawnTrigger, Collider2D>(
                (orig, self, other) => {
                    if (!IsBody(other)) {
                        orig(self, other);
                    }
                }
            )
        );
        Hooks.Add(
            typeof(global::GameManager).GetMethod("SimulateSceneStartPhysics", flags, null, Type.EmptyTypes, null),
            new Action<Action<global::GameManager>, global::GameManager>(OnSimulateSceneStartPhysics)
        );
        Hooks.Add(
            typeof(TrackTriggerObjects).GetMethod("IsIgnored", flags, null, [typeof(GameObject)], null),
            new Func<Func<TrackTriggerObjects, GameObject, bool>, TrackTriggerObjects, GameObject, bool>(
                OnTrackerIsIgnored
            )
        );
        Hooks.Add(
            typeof(ActionHelpers).GetMethod(
                nameof(ActionHelpers.LayerArrayToLayerMask), BindingFlags.Static | BindingFlags.Public, null,
                [typeof(FsmInt[]), typeof(bool)], null
            ),
            new Func<Func<FsmInt[], bool, int>, FsmInt[], bool, int>(OnLayerArrayToLayerMask)
        );
        foreach (var (method, detour) in FigureBodyParts.GetHooks()) {
            Hooks.Add(method, detour);
        }
    }

    /// <summary>
    /// Takes away what <see cref="RegisterHooks"/> put in place.
    /// </summary>
    internal static void DeregisterHooks() {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        Hooks.TakeOff();
        FigureBodyGate.Forget();
        FigureBodyRules.Forget();
        FigureBodyParts.Forget();
    }

    /// <summary>
    /// As a room starts, the game runs three seconds of its physics at once, with no step of the bodies between: a body
    /// in it would go on at its last speed through the room, past colliders that nothing judged yet. The bodies sit that
    /// out, and come back where they are, judged, before the next step.
    /// </summary>
    private static void OnSimulateSceneStartPhysics(Action<global::GameManager> orig, global::GameManager self) {
        var away = new List<FigureBody>();
        foreach (var body in Bodies.Values) {
            if (body != null && body._body != null && body._body.activeSelf) {
                body._body.SetActive(false);
                away.Add(body);
            }
        }

        try {
            orig(self);
        } finally {
            foreach (var body in away) {
                if (body != null && body.isActiveAndEnabled) {
                    body.PutWhereHeard();
                }
            }
        }
    }

    /// <summary>
    /// A place of the room that counts who is in it, as it switches on or looks again, counts a body only if it is the
    /// eyes of a mechanism: it looks for what is in it then by itself, past the colliders that ignore the body, and
    /// would count a partner standing there as the local player, for good, as their leaving it is never told.
    /// </summary>
    private static bool OnTrackerIsIgnored(
        Func<TrackTriggerObjects, GameObject, bool> orig,
        TrackTriggerObjects self,
        GameObject other
    ) {
        if (BodyObjects.Contains(other) && !FigureBodyRules.IsAllowedTracker(self)) {
            return true;
        }

        return orig(self, other);
    }

    /// <summary>
    /// A line that a state machine of the local hero casts with no layers named goes through every layer but one, and
    /// hit the body of a partner as a wall: the hero clung to them, bounced off them in a dash or reeled the line in at
    /// them. Such a line of the hero's goes through the bodies, as it goes through the hero, where it starts.
    /// </summary>
    private static int OnLayerArrayToLayerMask(Func<FsmInt[], bool, int> orig, FsmInt[] layers, bool invert) {
        var mask = orig(layers, invert);
        if ((mask & PlayerLayerBit) == 0 || Bodies.Count == 0 ||
            FsmExecutionStack.ExecutingFsm?.GameObject is not { } owner || !LocalKnight.IsPlayerPart(owner.transform)) {
            return mask;
        }

        // One that names the hero's layer itself looks for what is on it
        if (!invert && layers.Any(layer => (layer.Value & 31) == PlayerLayer)) {
            return mask;
        }

        return mask & ~PlayerLayerBit;
    }

    /// <summary>
    /// The game looking for the player's own hero by its tag, as the benches do, finds the hero and never a body.
    /// </summary>
    private static GameObject? OnFindGameObjectWithTag(Func<string, GameObject?> orig, string tag) {
        var found = orig(tag);
        if (found == null || !BodyObjects.Contains(found)) {
            return found;
        }

        var hero = HeroController.SilentInstance;
        return hero != null ? hero.gameObject : null;
    }

    /// <summary>
    /// The objects with the hero's tag that the game counts or looks through are those without the bodies.
    /// </summary>
    private static GameObject[] OnFindGameObjectsWithTag(Func<string, GameObject[]> orig, string tag) {
        var found = orig(tag);
        return BodyObjects.Count == 0 || tag != PlayerTag ? found : found.Where(each => !BodyObjects.Contains(each)).ToArray();
    }

    /// <summary>
    /// The same, for the list that the game fills with the objects that have a tag.
    /// </summary>
    private static void OnFindGameObjectsWithTagInto(
        Action<string, List<GameObject>> orig,
        string tag,
        List<GameObject> results
    ) {
        orig(tag, results);
        if (BodyObjects.Count > 0 && tag == PlayerTag) {
            results.RemoveAll(each => BodyObjects.Contains(each));
        }
    }

    /// <summary>
    /// A room that comes has its colliders judged anew and its trackers found; one that goes takes what was judged of
    /// its colliders along, and what stood on its parts.
    /// </summary>
    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        FigureBodyGate.Forget();
        FigureBodyRules.Forget();
    }

    private static void OnSceneUnloaded(Scene scene) {
        FigureBodyGate.Forget();
        FigureBodyRules.Forget();
        FigureBodyParts.ForgetGone();
    }

    private void Awake() {
        _interpolation = GetComponent<PredictiveInterpolation>();
        _figure = transform.Find(PlayerManager.PlayerObjectPrefabName);
        var figureBox = _figure.GetComponent<BoxCollider2D>();
        _offset = figureBox.offset;

        _body = new GameObject(BodyName) { layer = PlayerLayer, tag = PlayerTag };
        _body.SetActive(false);
        DontDestroyOnLoad(_body);

        _rigidbody = _body.AddComponent<Rigidbody2D>();
        _rigidbody.bodyType = RigidbodyType2D.Kinematic;
        _rigidbody.useFullKinematicContacts = true;
        _rigidbody.collisionDetectionMode = CollisionDetectionMode2D.Discrete;
        _rigidbody.interpolation = RigidbodyInterpolation2D.None;
        _rigidbody.constraints = RigidbodyConstraints2D.FreezeRotation;

        _box = _body.AddComponent<BoxCollider2D>();
        _box.size = figureBox.size;
        _box.offset = _offset;

        _body.AddComponent<FigureBodyTouches>().Body = this;
        Bodies[_box] = this;
        BodyObjects.Add(_body);
    }

    private void OnEnable() => PutWhereHeard();

    /// <summary>
    /// Puts the body, still, where the player was last heard to be, and judges what is around it before the first step
    /// of the physics that it is in, as in every step after.
    /// </summary>
    private void PutWhereHeard() {
        var place = (Vector2) _interpolation.LastHeard;
        _body.transform.position = place;
        _rigidbody.position = place;
        _rigidbody.linearVelocity = Vector2.zero;
        TurnLikeTheFigure();
        _body.SetActive(true);
        FigureBodyGate.KeepAway(_box, place, place);
    }

    private void OnDisable() {
        if (_body != null) {
            _body.SetActive(false);
        }
    }

    private void OnDestroy() {
        Bodies.Remove(_box);
        BodyObjects.Remove(_body);
        if (_body != null) {
            Destroy(_body);
        }
    }

    /// <summary>
    /// Moves the body to where the player was last heard to be in the coming step of the physics, by a speed rather
    /// than by being put there, so that what reads how fast a toucher goes, like grass that bends away from it, reads
    /// the player's.
    /// </summary>
    private void FixedUpdate() {
        TurnLikeTheFigure();

        var from = _rigidbody.position;
        var to = (Vector2) _interpolation.LastHeard;
        FigureBodyGate.KeepAway(_box, from, to);
        if ((to - from).sqrMagnitude > PutStraightDistance * PutStraightDistance) {
            _rigidbody.position = to;
            _rigidbody.linearVelocity = Vector2.zero;
        } else {
            _rigidbody.linearVelocity = (to - from) / Time.fixedDeltaTime;
        }
    }

    /// <summary>
    /// Faces the box the way the character faces, as the hero's own box faces with the hero.
    /// </summary>
    private void TurnLikeTheFigure() {
        var facing = _figure.localScale.x < 0f ? -1f : 1f;
        if (facing == _facing || _offset.x == 0f) {
            _facing = facing;
            return;
        }

        _facing = facing;
        _box.offset = new Vector2(_offset.x * facing, _offset.y);
    }

    /// <summary>
    /// Writes down that a mechanism of the room felt the body.
    /// </summary>
    internal void SayTouched(Collider2D other) {
        Logger.Info($"[Bodies] {Owner}'s body touched '{ScenePath.Get(other.transform)}'");
    }
}

/// <summary>
/// Tells the body of each touch that the physics let happen, which are those of the room's mechanisms alone.
/// </summary>
internal class FigureBodyTouches : MonoBehaviour {
    /// <summary>
    /// The body, which writes down what touched it.
    /// </summary>
    internal FigureBody Body = null!;

    private void OnTriggerEnter2D(Collider2D other) => Body.SayTouched(other);

    private void OnCollisionEnter2D(Collision2D collision) => Body.SayTouched(collision.collider);
}

/// <summary>
/// Keeps the bodies of other players' characters away from every collider whose touches go to anything but the room's
/// mechanisms (see <see cref="FigureBody"/>, <see cref="FigureBodyRules"/>).
/// </summary>
internal static class FigureBodyGate {
    /// <summary>
    /// The layers that the hero's layer meets, on which a body can touch anything.
    /// </summary>
    private static ContactFilter2D _near;

    /// <summary>
    /// Whether <see cref="_near"/> has been made: the game's layers are read once it runs.
    /// </summary>
    private static bool _nearMade;

    /// <summary>
    /// The colliders of the room that have been judged, by their instance, with whether a body may touch them.
    /// </summary>
    private static readonly Dictionary<int, bool> Judged = new();

    /// <summary>
    /// The colliders found near a body, filled anew before each step.
    /// </summary>
    private static readonly List<Collider2D> Found = [];

    /// <summary>
    /// What heard touches and was kept from the bodies in this room, by what it is, for writing each down once.
    /// </summary>
    private static readonly HashSet<string> KeptAway = [];

    /// <summary>
    /// The colliders that may feel the bodies kept from one while their person is in a talk with a player (see
    /// BusyPeople), which it may touch again once the person is free.
    /// </summary>
    private static readonly List<(BoxCollider2D Box, Collider2D Other)> KeptWhileBusy = [];

    /// <summary>
    /// The colliders kept from a body for now, as a state machine that hears their touches had not started (see
    /// FigureBodyRules.MayFeel), which it may touch once they are found to feel it.
    /// </summary>
    private static readonly HashSet<(BoxCollider2D Box, Collider2D Other)> KeptForNow = [];

    /// <summary>
    /// Sets the body to ignore every collider near where it is and where it goes that may not feel it, before the
    /// step of the physics in which it could touch them.
    /// </summary>
    /// <param name="box">The box of the body.</param>
    /// <param name="from">Where the body is.</param>
    /// <param name="to">Where it goes in this step.</param>
    internal static void KeepAway(BoxCollider2D box, Vector2 from, Vector2 to) {
        if (!_nearMade) {
            _near = new ContactFilter2D {
                useLayerMask = true,
                layerMask = Physics2D.GetLayerCollisionMask(box.gameObject.layer),
                useTriggers = true
            };
            _nearMade = true;
        }

        FreeKeptWhileBusy();
        var size = box.size + new Vector2(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y)) +
                   Vector2.one * (2f * LookAround);
        Physics2D.OverlapBox((from + to) / 2f + box.offset, size, 0f, _near, Found);
        foreach (var other in Found) {
            if (other == null || FigureBody.IsBody(other)) {
                continue;
            }

            if (!MayFeel(other, out var settled)) {
                if (!Physics2D.GetIgnoreCollision(box, other)) {
                    Physics2D.IgnoreCollision(box, other, true);
                }

                if (!settled) {
                    KeptForNow.Add((box, other));
                }

                continue;
            }

            if (KeptForNow.Count > 0 && KeptForNow.Remove((box, other))) {
                Physics2D.IgnoreCollision(box, other, false);
            }

            // A person in a talk with a player is busy, and nothing of a body startles them (see BusyPeople)
            if (BusyPeople.Any && BusyPeople.IsBusy(other.gameObject) && !Physics2D.GetIgnoreCollision(box, other)) {
                Physics2D.IgnoreCollision(box, other, true);
                KeptWhileBusy.Add((box, other));
                Logger.Info($"[Bodies] '{ScenePath.Get(other.transform)}' feels no body while they are in a talk");
            }
        }
    }

    /// <summary>
    /// Lets each body touch again what it was kept from while its person was in a talk, once the person is free.
    /// </summary>
    private static void FreeKeptWhileBusy() {
        for (var i = KeptWhileBusy.Count - 1; i >= 0; i--) {
            var (box, other) = KeptWhileBusy[i];
            if (box != null && other != null && BusyPeople.IsBusy(other.gameObject)) {
                continue;
            }

            KeptWhileBusy.RemoveAt(i);
            if (box != null && other != null) {
                Physics2D.IgnoreCollision(box, other, false);
            }
        }
    }

    /// <summary>
    /// How far around the body and the way it goes in a step, in units, the colliders are looked at before the step: a
    /// collider that comes this near is judged before it can touch the body, and a thing that moves this far in a step
    /// at 50 steps a second goes 50 units a second, faster than the lifts and platforms of the game.
    /// </summary>
    private const float LookAround = 1f;

    /// <summary>
    /// Whether a collider may feel a body, judged once it is so for good; a collider whose judging throws is kept.
    /// </summary>
    private static bool MayFeel(Collider2D collider, out bool settled) {
        settled = true;
        var id = collider.GetInstanceID();
        if (Judged.TryGetValue(id, out var verdict)) {
            return verdict;
        }

        string? listener;
        try {
            verdict = FigureBodyRules.MayFeel(collider, out listener, out settled);
        } catch (Exception e) {
            verdict = false;
            listener = null;
            settled = true;
            PartSteps.Tell($"judge whether '{ScenePath.Get(collider.transform)}' feels the bodies", e);
        }

        if (settled) {
            Judged[id] = verdict;
        }

        if (verdict) {
            Logger.Info($"[Bodies] '{ScenePath.Get(collider.transform)}' feels the bodies of other players ({listener})");
        } else if (listener != null && KeptAway.Add(listener)) {
            Logger.Info(
                $"[Bodies] Kept from the bodies of other players: {listener} (first '{ScenePath.Get(collider.transform)}')"
            );
        }

        return verdict;
    }

    /// <summary>
    /// Forgets the colliders judged, as their room goes.
    /// </summary>
    internal static void Forget() {
        Judged.Clear();
        KeptAway.Clear();
        KeptWhileBusy.Clear();
        KeptForNow.Clear();
    }
}
