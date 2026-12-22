using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The things of the room that break, like sticks, poles, hanging signs and spools of silk: one breaks in every game
/// in the room as soon as it breaks in one. Each game counts the hits of every player on such a thing (see ReplayHit),
/// but not every break is a hit that goes between the games: the harpoon dash breaks what it runs through, some break
/// at a touch of the player, and the attacks of creatures and traps break them in each game by themselves. A tall pole
/// broke in the game of the player who dashed through it and stood in the other's (the user's log of 11-28,
/// 16:40:01), and so did two sticks of the shell wood (16:28:39). Nor do the counts always agree: a sign whose silk one
/// player's save had taken already took a hit fewer to break in that game (Luminary's log of 11-28, 16:40:36.874). The
/// game where one breaks tells the members in the room, whose games break it too if it still stands.
/// A saved one goes the same way. Left to the save, one that a rest brings back, as the spools of silk are, stood in the
/// other game for good, since the save tells nobody of those, and any other was shown broken up to half a second later,
/// without its break. The members in other rooms, and one whose room was still loading as it broke, have a saved one
/// from the save (see CoopSave.PartnerBreaks).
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
    private Breakable? _breakingAsTold;

    /// <summary>
    /// The breaks here of this frame, with what broke each, which go at its end, after the hit that broke one: told
    /// before the hit, which goes as it is made, the other game broke the thing as a touch does, its pieces flung
    /// straight up and without what a hit does with its break, like the body that some leave, and the hit then found it
    /// broken (review of 283def0).
    /// </summary>
    private readonly List<(CoopHitUpdate Update, string By)> _toldBreaks = [];

    /// <summary>
    /// Registers the hook that tells the others of a break here.
    /// </summary>
    private void RegisterBreakHooks() {
        _hooks.Add(
            BreakMethod,
            new Action<Action<Breakable, float, float, float>, Breakable, float, float, float>(OnBreak)
        );
        MonoBehaviourUtil.Instance.OnLateUpdateEvent += SendToldBreaks;
    }

    /// <summary>
    /// Stops telling the others of the breaks here.
    /// </summary>
    private void ForgetToldBreaks() {
        MonoBehaviourUtil.Instance.OnLateUpdateEvent -= SendToldBreaks;
        _toldBreaks.Clear();
    }

    /// <summary>
    /// Hook for a thing that breaks: one of the room, which broke here now, is told to the members in the room at the
    /// end of the frame (see <see cref="_toldBreaks"/>).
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
        if (wasBroken || !self.isBroken || self == _breakingAsTold || !HasMembers || !TellsBreak(self) ||
            !TryGetPlace(self.gameObject, out var scene, out var path)) {
            return;
        }

        var by = Blow.IsLocalPlayers ? "a hit of this player's"
            : Blow.IsReplayed ? "the replay of a hit of another player's"
            : "something of this game, not a hit: a breaker like the harpoon dash, a touch, a creature or a trap";
        _toldBreaks.Add((new CoopHitUpdate {
            Kind = CoopHitKind.ObjectBreak,
            Scene = scene,
            Path = path,
            Responder = nameof(Breakable),
            Index = (byte) Array.IndexOf(self.GetComponents<Breakable>(), self)
        }, by));
    }

    /// <summary>
    /// Tells the members in the room of the breaks here of this frame (see <see cref="_toldBreaks"/>).
    /// </summary>
    private void SendToldBreaks() {
        if (_toldBreaks.Count == 0) {
            return;
        }

        foreach (var (update, by) in _toldBreaks) {
            if (SendToRoomMembers(update)) {
                NoteTraffic(update.Scene, update.Path, $"broke here by {by}, which the others are told");
            }
        }

        _toldBreaks.Clear();
    }

    /// <summary>
    /// Whether a thing that breaks is one whose break the others are told: one of the room (see
    /// <see cref="IsRoomObject"/>), and not one that each player has to themselves.
    /// </summary>
    private static bool TellsBreak(Breakable breakable) {
        return IsRoomObject(breakable) && !PersonalPlaces.Contains(breakable.gameObject);
    }

    /// <summary>
    /// Breaks a thing that broke in the game of another member in the room, if it still stands here (see
    /// <see cref="OnBreak"/>).
    /// </summary>
    private void BreakAsTold(CoopHitUpdate update) {
        var target = FindPlace(update);
        if (target == null) {
            NotReplayed(update, "break", "the object is not here");
            return;
        }

        var breakables = target.GetComponents<Breakable>();
        if (update.Index >= breakables.Length) {
            NotReplayed(update, "break", $"the object has only {breakables.Length} breakable parts here");
            return;
        }

        var breakable = breakables[update.Index];
        var name = _playerData.TryGetValue(update.PlayerId, out var member) ? member.Username : "another player";
        if (breakable.isBroken) {
            NoteTraffic(update.Scene, update.Path, $"broke in {name}'s game, and was broken here already");
            return;
        }

        if (!breakable.isActiveAndEnabled) {
            NotReplayed(update, "break", "the object is switched off here");
            return;
        }

        if (!TellsBreak(breakable)) {
            NotReplayed(update, "break", "the object is not one of the room here whose breaks go between the games");
            return;
        }

        var left = $"{breakable.hitsLeft} of {breakable.hitsToBreak}";
        _breakingAsTold = breakable;
        try {
            breakable.BreakSelf();
        } finally {
            _breakingAsTold = null;
        }

        NoteTraffic(
            update.Scene, update.Path,
            $"broke in {name}'s game, and stood here with {left} hits left: broken here now"
        );
    }
}
