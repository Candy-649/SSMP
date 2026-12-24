using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What another game told that a thing here cannot take yet: it waits, up to half a second, and is taken as soon as the
/// thing can. The same things are a moment apart in two games, and what was dropped where the thing here was not as far yet
/// went in one game alone:
/// - A thing that counts hits plays the last one that it took and does not wait for another. The hit counted in the
///   partner's game, so it counts here too, once the thing waits for hits again: two hits that came a moment apart there
///   arrive together here after a lost packet, or the partner's hit comes right after one of this player's own, and a
///   vine took the first and turned the second away in one game only. The same as <see cref="LetReplaysPastHitPause"/>
///   does for the game's own breakable things.
/// - A state machine is on its way to the state that theirs took it in (see <see cref="ComesToTake"/>), or a thing that
///   caught a player there is (see <see cref="CatchWaits"/>), or one that chases is still coming out (see
///   <see cref="ApplyThrownChase"/>).
/// - The creature here has not thrown the thing yet: the bubbles that her tool popped as they came out were still to
///   come, the strikes on all 15 were dropped, and they stayed whole here (12-01 22:11:29): since 12-04 such a strike
///   is kept for a moment and counts once the bubbles are out.
/// What comes while something earlier for the same thing waits, waits behind it, so that a thing takes everything in the
/// order in which it was done to it there. A strike on a creature that every game runs by itself waits in the line of
/// that creature instead, in its place among the steps of the game that runs it (see <see cref="LinesUp"/>).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// How long what another game told waits here at most, in seconds: the half second that a step of a creature waits
    /// for at the most, one number for both as chosen on 12-24. It was a second here until then, set by no measure, and
    /// a strike that waited in the line of a creature had half a second all the same. The walls and the vines are back
    /// within a few tenths of a second after a hit, and what is not by then won't be: it is told all the same then,
    /// where it is here.
    /// </summary>
    private const float WaitTime = CoopSave.MoveThroughWait;

    /// <summary>
    /// What waits, in the order it came.
    /// </summary>
    private readonly List<CoopHitUpdate> _waiting = [];

    /// <summary>
    /// The state machine of another object that counts the hits on an object, by that object (see
    /// <see cref="NoteCounter"/>).
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, PlayMakerFSM> CountersElsewhere = new();

    /// <summary>
    /// Every frame: takes what waited, in the order it came, each as soon as its thing can take it.
    /// </summary>
    private void TakeWaiting() {
        if (_waiting.Count == 0) {
            return;
        }

        var waiting = _waiting.ToArray();
        _waiting.Clear();
        foreach (var update in waiting) {
            TakeOrWait(update);
        }
    }

    /// <summary>
    /// Whether this game takes a strike now whether its thing can take it or not (see <see cref="TakeFromLine"/>).
    /// </summary>
    private static bool _takesNow;

    /// <summary>
    /// Takes what another game told, or has it wait.
    /// </summary>
    private void TakeOrWait(CoopHitUpdate update) {
        if (!WaitsInLine(update, false) && !Take(update) && !WaitsInLine(update, true)) {
            _waiting.Add(update);
        }
    }

    /// <summary>
    /// Has a strike on a creature that every game runs by itself wait in the line of that creature (see
    /// <see cref="LinesUp"/>), returning whether it does: behind what waits there that it waits behind, or, where its
    /// thing cannot take it yet, in any case.
    /// </summary>
    private static bool WaitsInLine(CoopHitUpdate update, bool cannotTakeIt) {
        return IsStrike(update) && FindPlace(update) is { } struck &&
               LinesUp?.Invoke(update, struck, cannotTakeIt) == true;
    }

    /// <summary>
    /// Takes a strike that waited in the line of its creature (see <see cref="TakesFromLine"/>).
    /// </summary>
    private bool TakeFromLine(CoopHitUpdate update, bool now) {
        var before = _takesNow;
        _takesNow = now;
        try {
            return Take(update);
        } finally {
            _takesNow = before;
        }
    }

    /// <summary>
    /// Whether what another game told is a strike on a thing: a hit, what a tink told of one, or a touch by which an
    /// attack came into the thing, not one of an attack that stays in it or goes out of it.
    /// </summary>
    private static bool IsStrike(CoopHitUpdate update) {
        return update.Kind is CoopHitKind.Object or CoopHitKind.ObjectEvents ||
               update.Kind == CoopHitKind.ObjectTouch &&
               (update.Responder == typeof(PlayMakerTriggerEnter2D).FullName ||
                update.Responder == $"{typeof(PlayMakerUnity2DProxy).FullName}.{ProxyEnter}");
    }

    /// <summary>
    /// Whether what another game told may still wait for its thing (see <see cref="WaitTime"/>).
    /// </summary>
    private static bool MayWait(CoopHitUpdate update) {
        return !_takesNow && Time.unscaledTime - update.CameAt < WaitTime;
    }

    /// <summary>
    /// How long what another game told waited here before it was taken, for the log, or "" for one taken as it came.
    /// </summary>
    private static string AfterWaiting(CoopHitUpdate update) {
        var waited = Time.unscaledTime - update.CameAt;
        return waited > 0f ? $" after it waited {waited:F2} s" : "";
    }

    /// <summary>
    /// Takes what another game told, unless its thing cannot take it yet. A strike on a creature that every game runs
    /// by itself that came to this game as the game that runs it (see SendBlow) goes on to the others once this game is
    /// through with it, taken or with nothing here to take it, before what it set off here (see PassOnBlow).
    ///
    /// Once this game is through with a blow or touch of another player on a creature that it runs, or ran as the blow
    /// began here, it tells that player so (see <see cref="ReplayedStrike"/>), whichever way it got through: played,
    /// left unplayed as the part is switched off or cannot be struck here, unreadable, or thrown in its replay. That
    /// game waits for the word: told only after a blow played to its end, it waited a second where any other way came,
    /// and then put the creature back into a step from before the blow. A game that ran the creature as the blow began
    /// and handed it on in it tells it too, as no other game takes the blow as the one that runs the creature; one that
    /// had handed it on before the blow came leaves the word to the game that it passes the blow on to, which runs it.
    /// A thing that is not here at all names no creature here, and no word goes.
    /// </summary>
    /// <returns>Whether this game is through with it: false for what waits.</returns>
    private bool Take(CoopHitUpdate update) {
        var struck = OwnCreatures.Count > 0 &&
                     update.Kind is CoopHitKind.Object or CoopHitKind.ObjectEvents or CoopHitKind.ObjectTouch
            ? FindPlace(update)
            : null;
        var ranIt = struck != null && OwnCreatures.RunsHere(struck);
        if (!update.ForRunner) {
            if (!Play(update)) {
                return false;
            }

            TellDone(update, struck, ranIt);
            return true;
        }

        using var kept = _netClient.UpdateManager.KeepPlace();
        if (!Play(update)) {
            return false;
        }

        TellDone(update, struck, ranIt);
        PassOnBlow(update, kept);
        return true;
    }

    /// <summary>
    /// Tells the player who struck that this game is through with their strike on a creature that it runs, or ran as
    /// the strike began here (see <see cref="Take"/>).
    /// </summary>
    private static void TellDone(CoopHitUpdate update, GameObject? struck, bool ranIt) {
        if (struck != null && (ranIt || OwnCreatures.RunsHere(struck))) {
            ReplayedStrike?.Invoke(struck, update.PlayerId, update.Strike);
        }
    }

    /// <summary>
    /// Plays what another game told here (see <see cref="Take"/>), returning whether this game is through with it.
    /// </summary>
    private bool Play(CoopHitUpdate update) {
        // What is shown on a creature, and what is about no one thing, waits for nothing
        if (update.Kind is not (CoopHitKind.EnemyTag or CoopHitKind.ObjectSignWalk or CoopHitKind.Freeze or
                CoopHitKind.Noise) && MayWait(update) && (WaitsBehindAnother(update) || IsStillToCome(update))) {
            return false;
        }

        switch (update.Kind) {
            case CoopHitKind.Object:
                return ReplayHit(update);
            case CoopHitKind.ObjectTouch:
                return ReplayTouch(update);
            case CoopHitKind.ObjectEvents:
                return ReplayObjectEvents(update);
            case CoopHitKind.ObjectHurtPlayer:
                return ReplayHurt(update);
            case CoopHitKind.ThrownCatch:
                return ShowThrownCatch(update);
            case CoopHitKind.ThrownChase:
                return ApplyThrownChase(update);
            case CoopHitKind.ObjectDirection:
                ReplayHitInDirection(update);
                break;
            case CoopHitKind.ObjectBreak:
                BreakAsTold(update);
                break;
            case CoopHitKind.ThrownHold:
                ShowThrownHold(update);
                break;
            case CoopHitKind.Push:
                PushAsTold(update);
                break;
            case CoopHitKind.EnemyTag:
                ShowTagPut(update);
                break;
            case CoopHitKind.ObjectSignWalk:
                WalkSignHere(update);
                break;
            case CoopHitKind.Freeze:
                FreezeAsTold(update);
                break;
            case CoopHitKind.Noise:
                NoiseAsTold(update);
                break;
        }

        return true;
    }

    /// <summary>
    /// Whether something that came earlier for the same thing waits: the same object, or any part of the same thing
    /// that a creature threw.
    /// </summary>
    private bool WaitsBehindAnother(CoopHitUpdate update) {
        var thing = ThrownThings.ThingOf(update.Path);
        return _waiting.Exists(
            other => ThrownThings.ThingOf(other.Path) == thing && other.Scene == update.Scene
        );
    }

    /// <summary>
    /// Whether what another game told is for a thing that a creature threw there and has not thrown here yet, or that
    /// came out here in this frame: a thing made anew starts its state machines before the Update of the next one, and
    /// until then drops what it is told (review of 3b9d621).
    /// </summary>
    private static bool IsStillToCome(CoopHitUpdate update) {
        return ThrownThings.IsPath(update.Path) &&
               (!ThrownThings.TryGetMark(ThrownThings.Find(update.Path), out var mark) ||
                mark.NamedIn == Time.frameCount);
    }

    /// <summary>
    /// Whether a state machine that counts the hits on an object, its own or one of another object (see
    /// <see cref="NoteCounter"/>), does not wait for one right now, but comes back to waiting by itself, as it does
    /// while it plays the last hit that it took.
    /// </summary>
    private static bool IsBetweenHits(GameObject target) {
        foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
            if (IsBetweenHits(fsm)) {
                return true;
            }
        }

        return CountersElsewhere.TryGetValue(target, out var counter) && IsBetweenHits(counter);
    }

    private static bool IsBetweenHits(PlayMakerFSM? fsm) {
        return fsm != null && fsm.isActiveAndEnabled && fsm.Fsm is { Started: true, ActiveState: { } state } &&
               !HitMachines.ListensForHits(state) && HitMachines.CountsHits(fsm) &&
               Entity.Action.FsmReader.StatesAfter(state).Any(HitMachines.ListensForHits);
    }

    /// <summary>
    /// Notes the state machine of another object that felt the hit just made on an object, so that the replays of hits
    /// on the object wait for that one too (see <see cref="IsBetweenHits(GameObject)"/>). A lump of metal counts the
    /// hits on a part of it, and the boss who sleeps in the snow on the peak those on her body, which lies loose in the
    /// room: a hit of the partner right after one of this player's was lost here, and counted there. Not a creature's
    /// own state machine, which answers a hit on a part of it with a move as it comes.
    /// </summary>
    private void NoteCounter(GameObject struck) {
        foreach (var (fsm, from, _) in _lastMoves) {
            if (from != null && fsm.GameObject != struck && HitMachines.ListensForHitsOn(from, struck) &&
                !fsm.GameObject.TryGetComponent<HealthManager>(out _)) {
                CountersElsewhere.Remove(struck);
                CountersElsewhere.Add(struck, fsm.FsmComponent);
            }
        }
    }
}
