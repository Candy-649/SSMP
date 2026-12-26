using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Fsm;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Has the lure of the linecaster that the local player throws come down on a teammate who plays the Knight, in front
/// of them and below, wherever he is there as far as the line goes, for him to be pulled up (see
/// <see cref="LinecasterPull"/>; the user, 12-26). The game throws it in one of three ways, by how long the throw was
/// charged, and each of them comes down at one distance alone, so that it missed him who stood a little off. It goes as
/// high up now as it does then, or as near to that as the ground lets it past, and as fast across as takes it to him,
/// after whom it goes until it is down. With nobody there to throw it at, or no way there, it goes as the game throws
/// it.
/// </summary>
internal static class LinecasterAim {
    /// <summary>
    /// The state of the hero's tools in which her arm goes back for the throw, and those in which the lure flies after.
    /// </summary>
    private const string ThrowingState = "Caster Throw Antic";
    private static readonly string[] FlyingStates = ["Caster Throw", "Wait For Lure Landed"];

    /// <summary>
    /// The variables of that state machine that say where the lure is thrown from, and how fast: up, and across as by a
    /// hero who faces left.
    /// </summary>
    private const string HandVariable = "Throw Point C", UpVariable = "Throw Velocity Y",
        AcrossVariable = "Throw Velocity X";

    /// <summary>
    /// How far in front of that place the lure comes out.
    /// </summary>
    private const float InFrontOfHand = 1.73f;

    /// <summary>
    /// How far the lure may get from the hero, and how far down from her, before the game gives it up.
    /// </summary>
    private const float Reach = 30f, Depth = 15f;

    /// <summary>
    /// How fast across the lure goes at the most for each unit a second up: as in the farthest throw of the game (19 by
    /// 17.5), so that it is seen to fly an arc however far he is.
    /// </summary>
    private const float Flattest = 19f / 17.5f;

    /// <summary>
    /// The slowest and the fastest throw up that is tried, and how far apart they are.
    /// </summary>
    private const int SlowestUp = 8, FastestUp = 44, UpStep = 2;

    /// <summary>
    /// How long before it is down the lure goes on as it flies then: with less time left, a step of his to the side
    /// would have it jump there.
    /// </summary>
    private const float LastTurn = 0.15f;

    /// <summary>
    /// Into how many straight pieces an arc is cut to see whether the ground is in its way, and how thick the lure is.
    /// </summary>
    private const int Pieces = 16;
    private const float LureRadius = 0.3f;

    /// <summary>
    /// The layers of the ground and the walls (8), and of the platforms that let through what comes from below (25).
    /// </summary>
    private const int Ground = 1 << 8, Platforms = 1 << 25;

    /// <summary>
    /// A teammate who plays the Knight in front of the hero and wholly below her, within reach of the line.
    /// </summary>
    /// <param name="Character">Their character.</param>
    /// <param name="Place">Where the middle of their body is.</param>
    /// <param name="Speed">How fast they go across.</param>
    /// <param name="Late">How much later than here the lure comes to them in their own game, which has it catch them:
    /// by the way there and back, and by how seldom it hears where the lure is.</param>
    private readonly record struct Knight(GameObject Character, Vector2 Place, float Speed, float Late);

    /// <summary>
    /// The character of the teammate whom the lure is thrown at, or null for as the game throws it.
    /// </summary>
    private static GameObject? _target;

    /// <summary>
    /// Aims the throw that the hero of the local player makes, again in each frame until the lure flies, as the one
    /// whom it is for goes on meanwhile, and has the lure go after them then.
    /// </summary>
    public static void Tick() {
        if (HeroController.SilentInstance is not { } hero) {
            return;
        }

        var tools = hero.toolsFSM;
        if (tools.ActiveStateName == ThrowingState) {
            Aim(hero, tools.FsmVariables);
        } else if (_target != null && FlyingStates.Contains(tools.ActiveStateName)) {
            GoAfterTarget(hero, tools.FsmVariables.FindFsmGameObject(LinecasterPull.LureVariable).Value);
        } else {
            _target = null;
        }
    }

    /// <summary>
    /// Has the lure be thrown at the nearest teammate to whom there is a way. Where there is none now, it stays as it
    /// was: as the game throws it, or as it was aimed a moment ago.
    /// </summary>
    private static void Aim(HeroController hero, FsmVariables numbers) {
        var across = numbers.FindFsmFloat(AcrossVariable);
        var up = numbers.FindFsmFloat(UpVariable);
        var from = ThrownFrom(hero);
        var found = KnightsBelow(hero)
            .OrderBy(knight => Vector2.Distance(from, knight.Place))
            .Select(knight => (knight.Character, Speed: FindThrow(hero, knight, up.Value)))
            .FirstOrDefault(way => way.Speed != null);
        if (found.Speed is not { } speed) {
            return;
        }

        if (_target == null) {
            var at = (Vector2) found.Character.transform.position;
            var own = new Vector2(across.Value, up.Value);
            Logger.Info($"[Line] This player throws the line at the teammate at {at}: {speed}, not {own}");
        }

        _target = found.Character;
        across.Value = -Ahead(hero) * speed.x;
        up.Value = speed.y;
    }

    /// <summary>
    /// Has the lure that flies come down where the teammate whom it is for will be by then.
    /// </summary>
    private static void GoAfterTarget(HeroController hero, GameObject lure) {
        var at = (Vector2) lure.transform.position;
        var knight = KnightsBelow(hero).FirstOrDefault(each => each.Character == _target);
        if (knight.Character == null || !LinecasterPull.IsInAir(lure) || at.y <= knight.Place.y) {
            return;
        }

        var body = lure.GetComponent<Rigidbody2D>();
        var time = TimeDown(body.linearVelocityY, at.y - knight.Place.y);
        if (time > LastTurn) {
            body.linearVelocityX = (ComesDownAt(hero, knight, time) - at.x) / time;
        }
    }

    /// <summary>
    /// Which way across the hero looks.
    /// </summary>
    private static float Ahead(HeroController hero) => -Mathf.Sign(hero.transform.localScale.x);

    /// <summary>
    /// Where the lure comes out as she throws it.
    /// </summary>
    private static Vector2 ThrownFrom(HeroController hero) {
        var hand = hero.toolsFSM.FsmVariables.FindFsmGameObject(HandVariable).Value.transform;
        return hand.position + new Vector3(Ahead(hero) * InFrontOfHand, 0f);
    }

    /// <summary>
    /// The teammates who play the Knight in front of the hero and wholly below her, within reach of the line.
    /// </summary>
    private static IEnumerable<Knight> KnightsBelow(HeroController hero) {
        var feet = hero.GetComponent<BoxCollider2D>().bounds.min.y;
        var at = (Vector2) hero.transform.position;
        var seldom = ToolCopyRules.GetStreamInterval(LinecasterPull.LureName);
        foreach (var player in ThrownTool.Players!.Values) {
            if (player.PlayerObject is not { activeInHierarchy: true } character ||
                !character.TryGetComponent<KnightShown>(out var shown) || !shown.IsOn) {
                continue;
            }

            var place = (Vector2) character.transform.position + LinecasterPull.BodyMiddle;
            if (place.y + LinecasterPull.HalfBody <= feet && (place.x - at.x) * Ahead(hero) > 0f &&
                at.y - place.y < Depth && Vector2.Distance(at, place) < Reach) {
                var moves = character.GetComponentInParent<PredictiveInterpolation>();
                yield return new Knight(character, place, moves.Velocity.x, moves.RoundTrip + seldom);
            }
        }
    }

    /// <summary>
    /// Where across the lure has to come down for a teammate: where they are by then if they go on as now, and in front
    /// of the hero for one who goes past below her, as she throws nothing behind her.
    /// </summary>
    /// <param name="hero">The hero.</param>
    /// <param name="knight">The teammate.</param>
    /// <param name="time">How long it takes to come down.</param>
    private static float ComesDownAt(HeroController hero, Knight knight, float time) {
        var ahead = Ahead(hero);
        var now = knight.Place.x * ahead;
        var then = now + knight.Speed * ahead * (time + knight.Late);
        return ahead * Mathf.Max(then, Mathf.Min(now, ThrownFrom(hero).x * ahead));
    }

    /// <summary>
    /// How fast the lure has to be thrown to come down on a teammate, or null if there is no way to them.
    /// </summary>
    /// <param name="hero">The hero.</param>
    /// <param name="knight">The teammate.</param>
    /// <param name="up">How fast up the game would throw it.</param>
    private static Vector2? FindThrow(HeroController hero, Knight knight, float up) {
        var from = ThrownFrom(hero);
        return Enumerable.Range(0, (FastestUp - SlowestUp) / UpStep + 1)
            .Select(step => (float) SlowestUp + step * UpStep)
            .OrderBy(tried => Mathf.Abs(tried - up))
            .Select(tried => {
                var time = TimeDown(tried, from.y - knight.Place.y);
                return (Speed: new Vector2((ComesDownAt(hero, knight, time) - from.x) / time, tried), Time: time);
            })
            .Where(way => Mathf.Abs(way.Speed.x) <= Flattest * way.Speed.y && IsFree(from, way.Speed, way.Time))
            .Select(way => (Vector2?) way.Speed)
            .FirstOrDefault();
    }

    /// <summary>
    /// How long the lure takes to come down to somewhere below it.
    /// </summary>
    /// <param name="up">How fast it goes up now.</param>
    /// <param name="down">How far down that is.</param>
    private static float TimeDown(float up, float down) {
        var fall = -Physics2D.gravity.y;
        return (up + Mathf.Sqrt(up * up + 2f * fall * down)) / fall;
    }

    /// <summary>
    /// Whether nothing of the room is in the way of a lure that is thrown so.
    /// </summary>
    /// <param name="from">Where it is thrown from.</param>
    /// <param name="speed">How fast it is thrown.</param>
    /// <param name="time">How long it flies until it is there.</param>
    private static bool IsFree(Vector2 from, Vector2 speed, float time) {
        var at = from;
        for (var piece = 1; piece <= Pieces; piece++) {
            var since = time * piece / Pieces;
            var next = from + speed * since + Physics2D.gravity * (since * since / 2f);
            var way = next - at;
            if (Physics2D.CircleCast(at, LureRadius, way, way.magnitude, way.y < 0f ? Ground | Platforms : Ground)) {
                return false;
            }

            at = next;
        }

        return true;
    }
}
