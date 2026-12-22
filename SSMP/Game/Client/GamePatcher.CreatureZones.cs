using System;
using System.Collections.Generic;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

// SSMP.Fsm hides the Fsm type of PlayMaker in this namespace
using Fsm = HutongGames.PlayMaker.Fsm;

/// <summary>
/// The zones by which a room goes by where its player is with its creatures: the groups of them that a wide room
/// switches on as its player comes to their part of it, a swarm that wakes as its player walks under it, one that is
/// only out while its player is near, and a mark that tells the creatures of a fort whether its player is above them.
/// They lie on a layer that meets the player of their game alone, as the zones of NPCs do (see NpcZones), so each game
/// had those creatures on by where its own player was: one player who went ahead met creatures that stood still, as
/// the same ones in the scene host's game, whose steps they take, were not on yet. Such a zone counts every player: it
/// is entered as anyone is in it, and left as the last one leaves.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The event with which a zone hears of a player in it.
    /// </summary>
    private const string ZoneEnterEvent = "ENTER";

    /// <summary>
    /// The event with which a zone hears that its player left it.
    /// </summary>
    private const string ZoneExitEvent = "EXIT";

    /// <summary>
    /// The zones, by the object of the room's that they are under, what the name of their own object starts with, and
    /// their state machine.
    /// </summary>
    private static readonly (string Root, string Zone, string Fsm)[] CreatureZoneKinds = [
        ("Enemy Folder", "Enemy Activator", "enemy_activator"),
        ("Gull Swarm", "Gull Swarm", "Control"),
        ("Masked Squid Control", "Activation Region", "Control"),
        ("Message Controller", "Detector", "Control")
    ];

    /// <summary>
    /// The zones of the room, by their state machine, each with whether another player was in it at the last look.
    /// </summary>
    private static readonly Dictionary<Fsm, CreatureZone> CreatureZones = new();

    /// <summary>
    /// Registers what has the zones of creatures count every player.
    /// </summary>
    private void RegisterCreatureZoneHooks() {
        _hooks.Add(typeof(Trigger2dEvent), "DoTriggerExit2D", OnZoneTriggerExit);
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnCreatureZonesUpdate;
        SceneManager.activeSceneChanged += OnCreatureZonesSceneChanged;
    }

    /// <summary>
    /// Stops counting every player in the zones of creatures.
    /// </summary>
    private void ForgetCreatureZones() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnCreatureZonesUpdate;
        SceneManager.activeSceneChanged -= OnCreatureZonesSceneChanged;
        CreatureZones.Clear();
    }

    /// <summary>
    /// Whether a state machine is one of the zones of the room that count every player (see FigureBodyRules, which
    /// keeps the bodies of other players out of them).
    /// </summary>
    internal static bool IsCreatureZone(Fsm fsm) => CreatureZones.ContainsKey(fsm);

    /// <summary>
    /// Finds the zones of the room that is entered.
    /// </summary>
    private static void OnCreatureZonesSceneChanged(Scene oldScene, Scene newScene) {
        CreatureZones.Clear();
        foreach (var root in newScene.GetRootGameObjects()) {
            foreach (var kind in CreatureZoneKinds) {
                if (root.name != kind.Root) {
                    continue;
                }

                foreach (var machine in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                    if (machine.FsmName == kind.Fsm && machine.name.StartsWith(kind.Zone, StringComparison.Ordinal)) {
                        CreatureZones[machine.Fsm] = new CreatureZone(machine);
                        Logger.Info($"[Zone] '{machine.name}' of '{root.name}' counts every player");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Keeps the local player's leaving a zone from being heard while another player is still in it.
    /// </summary>
    private static void OnZoneTriggerExit(
        Action<Trigger2dEvent, Collider2D> orig,
        Trigger2dEvent self,
        Collider2D other
    ) {
        if (CreatureZones.Count > 0 && CreatureZones.TryGetValue(self.Fsm, out var zone) && zone.PartnerInside) {
            return;
        }

        orig(self, other);
    }

    /// <summary>
    /// Tells the zones of the other players in them, and that they are left as the last of them leaves with the local
    /// player not in them either. Only a state that waits for the one or the other hears it.
    /// </summary>
    private static void OnCreatureZonesUpdate() {
        if (CreatureZones.Count == 0) {
            return;
        }

        var players = PlayerTargetRegistry.GetTrackedPlayers();
        foreach (var (_, zone) in CreatureZones) {
            zone.WasPartnerInside = zone.PartnerInside;
            zone.PartnerInside = false;
            foreach (var player in players) {
                if (player != null && !IsLocalHero(player) && IsPlayerInside(zone.Machine, player)) {
                    zone.PartnerInside = true;
                    break;
                }
            }
        }

        foreach (var (fsm, zone) in CreatureZones) {
            var heard = zone.PartnerInside ? ZoneEnterEvent :
                zone.WasPartnerInside && (HeroController.SilentInstance is not { } hero ||
                                          !IsPlayerInside(zone.Machine, hero.gameObject)) ? ZoneExitEvent : null;
            if (heard != null && fsm.ActiveState is { } state && FsmReader.FindTransition(fsm, state, heard) != null) {
                fsm.Event(heard);
            }
        }
    }

    /// <summary>
    /// A zone by which a room goes by where its player is with its creatures.
    /// </summary>
    /// <param name="machine">The state machine of the zone.</param>
    private sealed class CreatureZone(PlayMakerFSM machine) {
        /// <summary>
        /// The state machine of the zone.
        /// </summary>
        public PlayMakerFSM Machine { get; } = machine;

        /// <summary>
        /// Whether another player is in it.
        /// </summary>
        public bool PartnerInside { get; set; }

        /// <summary>
        /// Whether another player was in it the frame before.
        /// </summary>
        public bool WasPartnerInside { get; set; }
    }
}
