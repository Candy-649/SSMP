using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The ranges in which the game lets a group of creatures out while its player is in one, and takes them in as they
/// leave it (ActivationRange). Such a range lies on the layer that meets the body of the player of its game and never
/// the figure of another player, so each game had a group out only while its own player was in the range: in the
/// coral tower of a memory, Luminary went up into the range of the middle group and killed it in her game, while the
/// user, who stayed below, never had it out in theirs (the logs of 12-01, 22:04:08 to 22:04:30). Of the 13 such ranges
/// of the game only the three of that tower have creatures under them; the others hold sounds, and the triggers that
/// tell the creatures that walk through them where to go. A range with creatures under it has them out in each game
/// while any player of the room is in it, and takes them in once nobody is (USER 12-03 "做这个", to
/// "任何一个玩家走进范围，两边都放出来；所有人都离开了才收回去").
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The ranges of the room with creatures under them.
    /// </summary>
    private static readonly Dictionary<ActivationRange, CreatureRange> CreatureRanges = new();

    /// <summary>
    /// The ranges of <see cref="CreatureRanges"/>, as they are looked at in a frame.
    /// </summary>
    private static readonly List<ActivationRange> CreatureRangesToLook = [];

    /// <summary>
    /// Registers the hooks with which a range with creatures under it counts every player.
    /// </summary>
    private void RegisterCreatureRangeHooks() {
        _hooks.Add(typeof(ActivationRange), "Start", OnActivationRangeStart);
        _hooks.Add(typeof(ActivationRange), "OnTriggerEnter2D", OnActivationRangeEnter);
        _hooks.Add(typeof(ActivationRange), "OnTriggerExit2D", OnActivationRangeExit);
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnCreatureRangesUpdate;
    }

    /// <summary>
    /// Stops counting every player in the ranges with creatures under them.
    /// </summary>
    private void ForgetCreatureRanges() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnCreatureRangesUpdate;
        CreatureRanges.Clear();
    }

    /// <summary>
    /// Counts every player in a range with creatures under it from the start, which takes them in as the game has it,
    /// until a player comes into it.
    /// </summary>
    private static void OnActivationRangeStart(Action<ActivationRange> orig, ActivationRange self) {
        orig(self);
        if (self.reverseActivation) {
            return;
        }

        var creatures = self.GetComponentsInChildren<HealthManager>(true).Length;
        if (creatures == 0) {
            return;
        }

        CreatureRanges[self] = new CreatureRange(self.GetComponents<Collider2D>());
        Logger.Info(
            $"[Ranges] '{RangePath(self.transform)}' lets the {creatures} creature(s) under it out while any " +
            "player is in it, and takes them in once nobody is"
        );
    }

    /// <summary>
    /// Notes that the player of this game came into a range with creatures under it, which the game lets out.
    /// </summary>
    private static void OnActivationRangeEnter(
        Action<ActivationRange, Collider2D> orig,
        ActivationRange self,
        Collider2D collision
    ) {
        orig(self, collision);
        if (!CreatureRanges.TryGetValue(self, out var range) || range.LocalIn) {
            return;
        }

        range.LocalIn = true;
        Logger.Info(
            $"[Ranges] The local player came into '{RangePath(self.transform)}', which has its creatures out" +
            (range.PartnerIn ? $", as it had for {range.PartnerName}" : "")
        );
    }

    /// <summary>
    /// Keeps the creatures of a range out as the player of this game leaves it, while another player is in it.
    /// </summary>
    private static void OnActivationRangeExit(
        Action<ActivationRange, Collider2D> orig,
        ActivationRange self,
        Collider2D collision
    ) {
        if (!CreatureRanges.TryGetValue(self, out var range)) {
            orig(self, collision);
            return;
        }

        range.LocalIn = false;
        if (PartnerInRange(range) is { } partner) {
            range.PartnerIn = true;
            range.PartnerName = DescribePlayer(partner);
            Logger.Info(
                $"[Ranges] The local player left '{RangePath(self.transform)}', which keeps its creatures out, as " +
                $"{DescribePlayer(partner)} is in it"
            );
            return;
        }

        orig(self, collision);
        Logger.Info(
            $"[Ranges] The local player left '{RangePath(self.transform)}', which takes its creatures in, as nobody " +
            "is in it"
        );
    }

    /// <summary>
    /// Lets the creatures of a range out as another player comes into it, and takes them in as the last player in it
    /// leaves, if that is not the player of this game, whose leaving the game hears itself.
    /// </summary>
    private static void OnCreatureRangesUpdate() {
        if (CreatureRanges.Count == 0) {
            return;
        }

        if (global::GameManager.instance is { } gameManager && gameManager.IsInSceneTransition) {
            return;
        }

        CreatureRangesToLook.Clear();
        CreatureRangesToLook.AddRange(CreatureRanges.Keys);
        foreach (var self in CreatureRangesToLook) {
            if (self == null) {
                CreatureRanges.Remove(self!);
                continue;
            }

            if (!self.isActiveAndEnabled) {
                continue;
            }

            // A player who left the room, whose figure went with them, left the range too
            var range = CreatureRanges[self];
            var wasIn = range.PartnerIn;
            var partner = PartnerInRange(range);
            range.PartnerIn = partner != null;
            if (partner != null) {
                range.PartnerName = DescribePlayer(partner);
            }

            var areOut = AreOut(self);
            if (partner != null && !areOut) {
                self.ActivateChildren();
                Logger.Info(
                    $"[Ranges] '{RangePath(self.transform)}' lets its creatures out, as {range.PartnerName} is in it"
                );
            } else if (partner == null && wasIn && !range.LocalIn && areOut) {
                self.DeactivateChildren();
                Logger.Info(
                    $"[Ranges] '{RangePath(self.transform)}' takes its creatures in, as {range.PartnerName} left it " +
                    "and nobody is in it"
                );
            }
        }
    }

    /// <summary>
    /// Another player of the room who is in a range: whose body touches it, as the game asks of the body of its own
    /// player, or, for a figure with its body off, whose place is in it.
    /// </summary>
    private static GameObject? PartnerInRange(CreatureRange range) {
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || IsLocalHero(player)) {
                continue;
            }

            var body = GetBody(player);
            foreach (var collider in range.Colliders) {
                if (collider == null || !collider.enabled) {
                    continue;
                }

                var inside = body != null
                    ? collider.Distance(body).isOverlapped
                    : collider.OverlapPoint(player.transform.position);
                if (inside) {
                    return player;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the creatures under a range are out.
    /// </summary>
    private static bool AreOut(ActivationRange range) {
        foreach (Transform child in range.transform) {
            if (child.gameObject.activeSelf) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The path of a range in its room, for the log.
    /// </summary>
    private static string RangePath(Transform thing) {
        var path = thing.name;
        for (var parent = thing.parent; parent != null; parent = parent.parent) {
            path = $"{parent.name}/{path}";
        }

        return path;
    }

    /// <summary>
    /// A range with creatures under it.
    /// </summary>
    /// <param name="colliders">The colliders of the range.</param>
    private sealed class CreatureRange(Collider2D[] colliders) {
        /// <summary>
        /// The colliders of the range.
        /// </summary>
        public Collider2D[] Colliders { get; } = colliders;

        /// <summary>
        /// Whether the player of this game is in the range, as the game last heard.
        /// </summary>
        public bool LocalIn { get; set; }

        /// <summary>
        /// Whether another player was in the range at the last look.
        /// </summary>
        public bool PartnerIn { get; set; }

        /// <summary>
        /// The last other player who was in the range, for the log.
        /// </summary>
        public string PartnerName { get; set; } = "";
    }
}
