using System;
using System.Reflection;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things of the room that break, like sticks, poles, hanging signs and spools of silk: one breaks in every game in
/// the room as soon as it breaks in one. Each game counts the hits of every player on such a thing (see ReplayHit), but
/// not every break is a hit that goes between the games: the harpoon dash breaks what it runs through, some break at a
/// touch of the player, and the attacks of creatures and traps break them in each game by themselves. A tall pole broke
/// in the game of the player who dashed through it and stood in the other's (the user's log of 11-28, 16:40:01), and so
/// did two sticks of the shell wood (16:28:39). Nor do the counts always agree: a sign whose silk one player's save had
/// taken already took a hit fewer to break in that game (the partner's log of 11-28, 16:40:36.874). The game where one
/// breaks tells the members in the room, whose games break it too if it still stands. A saved one goes the same way.
/// Left to the save, one that a rest brings back, as the spools of silk are, stood in the other game for good, since
/// the save tells nobody of those, and any other was shown broken up to half a second later, without its break. The
/// members in other rooms, and one whose room was still loading as it broke, have a saved one from the save (see
/// CoopSave.PartnerBreaks).
///
/// So does an egg that may burst at a touch (TouchBreak). A player's body has the same chance in every game (see
/// FigureBodyParts.RollTouch), but their needle touches it in their own game alone, in the moment before it strikes:
/// the strike then found it burst and was sent to nobody, and 11 of them were whole in one game and burst in the other
/// (both logs of 12-26).
/// </summary>
internal partial class CoopHits {
    /// <summary>
    /// The method in which a thing that breaks breaks, whatever broke it: a hit that took its last, a breaker that ran
    /// into it, or a touch.
    /// </summary>
    private static readonly MethodInfo? BreakMethod = typeof(Breakable).GetMethod(
        "Break", InstanceFlags, null, [typeof(float), typeof(float), typeof(float)], null
    );

    /// <summary>
    /// The thing that breaks here as another game told, which is not told back.
    /// </summary>
    private MonoBehaviour? _breakingAsTold;

    /// <summary>
    /// Registers the hooks that tell the others of a break here.
    /// </summary>
    private void RegisterBreakHooks() {
        _hooks.Add(
            BreakMethod,
            new Action<Action<Breakable, float, float, float>, Breakable, float, float, float>(OnBreak)
        );
        _hooks.Add(
            typeof(TouchBreak).GetMethod(nameof(TouchBreak.Break), InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<TouchBreak>, TouchBreak>((orig, self) => {
                orig(self);
                TellBreak(self);
            })
        );
    }

    /// <summary>
    /// Hook for a thing that breaks, which is told to the others if it broke now (see <see cref="TellBreak"/>).
    /// </summary>
    private void OnBreak(
        Action<Breakable, float, float, float> orig,
        Breakable self,
        float angleMin,
        float angleMax,
        float impactMultiplier
    ) {
        var wasBroken = self.isBroken;
        orig(self, angleMin, angleMax, impactMultiplier);
        if (!wasBroken && self.isBroken) {
            TellBreak(self);
        }
    }

    /// <summary>
    /// Tells the members in the room of a thing of it that broke here now, behind the hit that broke it, if one did
    /// (see ClientUpdateManager.KeepPlace): told before it, the other game broke the thing as a touch does, its pieces
    /// flung straight up and without what a hit does with its break, like the body that some leave, and the hit then
    /// found it broken (review of 283def0).
    /// </summary>
    private void TellBreak(MonoBehaviour thing) {
        if (thing == _breakingAsTold || !HasMembers || !IsOneForAll(thing) ||
            !TryGetPlace(thing.gameObject, out var scene, out var path)) {
            return;
        }

        var by = Blow.IsLocalPlayers ? "a hit of this player's"
            : Blow.IsReplayed ? "the replay of a hit of another player's"
            : "something of this game, not a hit: a breaker like the harpoon dash, a touch, a creature or a trap";
        if (SendToRoomMembers(new CoopHitUpdate {
                Kind = CoopHitKind.ObjectBreak,
                Scene = scene,
                Path = path,
                Responder = thing.GetType().Name,
                Index = (byte) Array.IndexOf(thing.GetComponents(thing.GetType()), thing)
            })) {
            NoteTraffic(scene, path, $"broke here by {by}, which the others are told");
        }
    }

    /// <summary>
    /// Whether a thing is one for every player, which takes the blows of all of them in every game: its break is
    /// told to the others, and how it stands to one who comes in (see CoopSave.StruckThings). One of the room (see
    /// <see cref="IsRoomObject"/>), and not one that each player has to themselves.
    /// </summary>
    internal static bool IsOneForAll(UnityEngine.Component thing) {
        return IsRoomObject(thing) && !PersonalPlaces.Contains(thing.gameObject);
    }

    /// <summary>
    /// Breaks a thing that broke in the game of another member in the room, if it still stands here (see
    /// <see cref="TellBreak"/>).
    /// </summary>
    private void BreakAsTold(CoopHitUpdate update) {
        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "break", "the object is not here");
            return;
        }

        var things = target.GetComponents(
            update.Responder == nameof(TouchBreak) ? typeof(TouchBreak) : typeof(Breakable)
        );
        if (update.Index >= things.Length) {
            NotReplayed(update, "break", $"the object has only {things.Length} breakable parts here");
            return;
        }

        var thing = (MonoBehaviour) things[update.Index];
        var breakable = thing as Breakable;
        var egg = thing as TouchBreak;
        var name = _playerData.TryGetValue(update.PlayerId, out var member) ? member.Username : "another player";
        if (breakable?.isBroken ?? egg!.isBroken) {
            NoteTraffic(update.Scene, update.Path, $"broke in {name}'s game, and was broken here already");
            return;
        }

        if (!thing.isActiveAndEnabled) {
            NotReplayed(update, "break", "the object is switched off here");
            return;
        }

        if (!IsOneForAll(thing)) {
            NotReplayed(update, "break", "the object is not one of the room here whose breaks go between the games");
            return;
        }

        var left = breakable != null ? $" with {breakable.hitsLeft} of {breakable.hitsToBreak} hits left" : "";
        _breakingAsTold = thing;
        try {
            breakable?.BreakSelf();
            egg?.Break();
        } finally {
            _breakingAsTold = null;
        }

        NoteTraffic(update.Scene, update.Path, $"broke in {name}'s game, and stood here{left}: broken here now");
    }
}
