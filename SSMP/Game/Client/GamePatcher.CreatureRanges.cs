using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

internal partial class GamePatcher {
    private static readonly Dictionary<ActivationRange, CreatureRange> CreatureRanges = new();

    private static readonly List<ActivationRange> CreatureRangesToLook = [];

    private void RegisterCreatureRangeHooks() {
        AddHook(typeof(ActivationRange), "Start", OnActivationRangeStart);
        AddHook(typeof(ActivationRange), "OnTriggerEnter2D", OnActivationRangeEnter);
        AddHook(typeof(ActivationRange), "OnTriggerExit2D", OnActivationRangeExit);
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnCreatureRangesUpdate;
    }

    private void DisposeCreatureRangeHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnCreatureRangesUpdate;
        CreatureRanges.Clear();
        CreatureRangesToLook.Clear();
    }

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

    private static void OnActivationRangeEnter(
        Action<ActivationRange, Collider2D> orig,
        ActivationRange self,
        Collider2D collision
    ) {
        orig(self, collision);
        if (!CreatureRanges.TryGetValue(self, out var range) || !IsLocalRangeCollision(collision) || range.LocalIn) {
            return;
        }

        range.LocalIn = true;
        Logger.Info(
            $"[Ranges] The local player came into '{RangePath(self.transform)}', which has its creatures out" +
            (range.PartnerIn ? $", as it had for {range.PartnerName}" : "")
        );
    }

    private static void OnActivationRangeExit(
        Action<ActivationRange, Collider2D> orig,
        ActivationRange self,
        Collider2D collision
    ) {
        if (!CreatureRanges.TryGetValue(self, out var range) || !IsLocalRangeCollision(collision)) {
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
            if (!CreatureRanges.TryGetValue(self, out var range)) {
                continue;
            }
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

    private static GameObject? PartnerInRange(CreatureRange range) {
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy || IsLocalHero(player)) {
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

    private static bool IsLocalRangeCollision(Collider2D collision) =>
        HeroController.SilentInstance is { } hero && hero != null &&
        collision.GetComponentInParent<HeroController>() == hero;

    private static bool AreOut(ActivationRange range) {
        foreach (Transform child in range.transform) {
            if (child.gameObject.activeSelf) {
                return true;
            }
        }

        return false;
    }

    private static string RangePath(Transform thing) {
        var path = thing.name;
        for (var parent = thing.parent; parent != null; parent = parent.parent) {
            path = $"{parent.name}/{path}";
        }

        return path;
    }

    private sealed class CreatureRange(Collider2D[] colliders) {
        public Collider2D[] Colliders { get; } = colliders;

        public bool LocalIn { get; set; }

        public bool PartnerIn { get; set; }

        public string PartnerName { get; set; } = "";
    }
}
