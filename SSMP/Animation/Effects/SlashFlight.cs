using System;
using System.Reflection;
using GlobalSettings;
using SSMP.Fsm;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Util;
using TeamCherry.SharedUtils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The flight of the slashes of the Shaman crest, whose blade flies out ahead of the player (the game's
/// NailSlashTravel), on the characters of other players: the copy of a slash flies there by itself (see
/// <see cref="FlyingSlash"/>). Where the player's own meets a creature or a wall it ends in a burst, which their game
/// tells the others, as the copy meets nothing: it flew on through both to the end of its way.
/// </summary>
internal class SlashFlight : AnimationEffect {
    /// <summary>
    /// The single instance, which <see cref="AnimationManager"/> plays for every player.
    /// </summary>
    public static readonly SlashFlight Instance = new();

    /// <summary>
    /// The hook that sees a flight of the local hero's slashes end at something, which stays for as long as the game
    /// runs.
    /// </summary>
    private static readonly HookSet Hooks = new();

    /// <summary>
    /// Whether the hook was made, or tried to be.
    /// </summary>
    private static bool _hooked;

    /// <summary>
    /// Tells the other players where a flight ended.
    /// </summary>
    private static Action<byte[]>? _send;

    /// <summary>
    /// Starts telling the other players where the flights of the local hero's slashes end. Only theirs end by the
    /// game's own way: the copies of other players' are kept off it.
    /// </summary>
    /// <param name="send">Sends the effect info to the other players.</param>
    public static void Watch(Action<byte[]> send) {
        _send = send;
        if (_hooked) {
            return;
        }

        _hooked = true;
        Hooks.Add(
            typeof(NailSlashTravel).GetMethod(
                "StopTravelImpact", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            ),
            new Action<Action<NailSlashTravel, Vector3>, NailSlashTravel, Vector3>(OnEnd),
            "the slashes of the Shaman crest will fly on through what they hit, for other players"
        );
    }

    /// <summary>
    /// A slash of the local hero's met something, and its flight ends there.
    /// </summary>
    private static void OnEnd(Action<NailSlashTravel, Vector3> orig, NailSlashTravel self, Vector3 at) {
        orig(self, at);
        _send!([.. BitConverter.GetBytes(at.x), .. BitConverter.GetBytes(at.y)]);
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        return null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        // Of two that are out at once, the newer one is after the other
        if (playerObject.GetComponentsInChildren<FlyingSlash>() is [.., var slash]) {
            slash.End(new Vector2(BitConverter.ToSingle(effectInfo!, 0), BitConverter.ToSingle(effectInfo!, 4)));
        }
    }
}

/// <summary>
/// The copy of a slash of the Shaman crest, as it flies out ahead of the player whose slash it is (see
/// <see cref="SlashFlight"/>). It goes by the measures of the game's own flight on it, which itself goes by the local
/// hero and is kept from starting.
///
/// The charged slash stood still until 12-29: what it wounds with is a part under it, which was looked for on the slash
/// itself, and the flight ended in that error before it began (the user's Player.log of 12-29; the user).
/// </summary>
internal class FlyingSlash : MonoBehaviour {
    /// <summary>
    /// How long the burst at the end of a flight is kept, in seconds.
    /// </summary>
    private const float BurstKeptFor = 2f;

    /// <summary>
    /// The game's own flight on the slash.
    /// </summary>
    private NailSlashTravel _travel = null!;

    /// <summary>
    /// The character of the player whose slash it is.
    /// </summary>
    private GameObject _character = null!;

    /// <summary>
    /// What the slash is in, which goes once the slash has flown and its particles are gone, or null for the charged
    /// slash, which ends by itself.
    /// </summary>
    private GameObject? _holder;

    /// <summary>
    /// How many times as far it flies each way, by the tool that lengthens slashes.
    /// </summary>
    private Vector2 _reach;

    /// <summary>
    /// Where it flies from.
    /// </summary>
    private Vector2 _from;

    /// <summary>
    /// How fast the player goes along with it, which has it fly further.
    /// </summary>
    private Vector2 _speed;

    /// <summary>
    /// The side that it flies to, to which it goes on where the player turns.
    /// </summary>
    private float _side;

    /// <summary>
    /// How long it has flown, in seconds.
    /// </summary>
    private float _flownFor;

    /// <summary>
    /// Has the copy of a slash fly, once it is switched on.
    /// </summary>
    /// <param name="slash">The copy, with the game's own flight on it.</param>
    /// <param name="character">The character of the player whose slash it is.</param>
    /// <param name="longclaw">Whether they wear the tool that lengthens slashes.</param>
    /// <param name="holder">What the slash is in, which goes with it, or null for one that ends by itself.</param>
    public static void Add(GameObject slash, GameObject character, bool longclaw, GameObject? holder = null) {
        var travel = slash.GetComponent<NailSlashTravel>();
        travel.hasStarted = true;
        travel.damager.HitResponded -= travel.OnDamaged;
        if (travel.particles) {
            travel.particles.Play(true);
        }

        var flying = slash.AddComponent<FlyingSlash>();
        flying._travel = travel;
        flying._character = character;
        flying._holder = holder;
        flying._reach = longclaw ? Gameplay.LongNeedleMultiplier : Vector2.one;
    }

    private void Start() {
        var going = _character.GetComponentInParent<PredictiveInterpolation>();
        _speed = going.Velocity;
        _from = transform.position;
        if (going.Stands) {
            _from.y += _travel.groundedYOffset;
        }

        _side = Mathf.Sign(transform.lossyScale.x);
        if (_travel.distanceFiller) {
            _travel.distanceFiller.gameObject.SetActive(true);
        }
    }

    /// <summary>
    /// Takes the slash further on its way as the game does (NailSlashTravel.Travel), after the character has moved and
    /// turned in this frame.
    /// </summary>
    private void LateUpdate() {
        if (_flownFor >= _travel.travelDuration) {
            if (_holder != null && (!_travel.particles || !_travel.particles.isPlaying)) {
                Object.Destroy(_holder);
            }

            return;
        }

        if (Mathf.Sign(transform.lossyScale.x) != _side) {
            transform.FlipLocalScale(true, false);
        }

        var way = _travel.travelDistance.MultiplyElements(new Vector2(_side, 1f));
        var ahead = way.normalized;
        _speed = Vector2.Dot(_speed, ahead) > 0f ? _speed.MultiplyElements(ahead.Abs()) : Vector2.zero;
        way = way.MultiplyElements(_reach) + _speed * (0.5f * _travel.travelDuration);
        var share = _travel.travelCurve.Evaluate(_flownFor / _travel.travelDuration);
        transform.SetPosition2D(_from + way * share);
        if (_travel.distanceFiller) {
            var length = Mathf.Abs(way.x) * share;
            _travel.distanceFiller.SetScaleX(length);
            _travel.distanceFiller.SetLocalPositionX(length * 0.5f);
        }

        _flownFor += Time.deltaTime;
    }

    /// <summary>
    /// Ends the slash in the game's burst where the player's own met something. The game hides a slash of the needle
    /// and lets its particles and its sound end by themselves, and switches the charged one off.
    /// </summary>
    /// <param name="at">Where it met it.</param>
    public void End(Vector2 at) {
        var burst = EffectUtils.SpawnQuietCopy(_travel.impactPrefab, at, _character, BurstKeptFor).transform;
        var size = transform.lossyScale;
        burst.rotation = transform.rotation;
        burst.localScale = Vector3.Scale(
            _travel.impactPrefab.transform.localScale,
            new Vector3(-Mathf.Sign(size.x) * _travel.impactScale.x, Mathf.Sign(size.y) * _travel.impactScale.y, 1f)
        );

        if (_holder == null) {
            gameObject.SetActive(false);
            return;
        }

        _flownFor = _travel.travelDuration;
        GetComponent<tk2dSpriteAnimator>().AnimationEventTriggered = null;
        GetComponent<MeshRenderer>().enabled = false;
        if (TryGetComponent<PolygonCollider2D>(out var polygon)) {
            polygon.enabled = false;
        }

        if (_travel.distanceFiller) {
            _travel.distanceFiller.gameObject.SetActive(false);
        }
    }
}
