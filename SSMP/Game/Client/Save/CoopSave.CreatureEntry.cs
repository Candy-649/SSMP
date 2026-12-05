using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private readonly CreatureEntryLooks _creatureEntryLooks = new();

    internal void HideUnplacedCreatures(Scene scene) {
        if (SceneUtil.IsNonGameplayScene(scene.name) || IsLeavingOnDebugTrip?.Invoke() == true ||
            global::GameManager.UnsafeInstance is not { } game || GetMarker(game.profileID) is not { } marker ||
            !_playerData.Values.Any(member => IsMember(member, marker))) {
            return;
        }

        var machines = new List<PlayMakerFSM>();
        var now = Time.unscaledTime;
        foreach (var (creature, _) in OwnCreatures.All) {
            if (creature == null || !creature.TryGetComponent<HealthManager>(out var health) || health.isDead ||
                ArenaCoop.WaitsForItsWave(creature) || !creature.TryGetComponent<Renderer>(out var renderer)) {
                continue;
            }

            creature.GetComponents(machines);
            if (machines.Any(machine => !OwnCreatures.RunsInEachGame(machine) && machine.Fsm.States.Length > 0 &&
                    MakesMoves(machine.Fsm))) {
                _creatureEntryLooks.Hold(creature, renderer, now);
            }
        }
    }

    internal void RevealRoomCreatureLooks() => _creatureEntryLooks.Clear();

    private void UpdateCreatureEntryLooks() => _creatureEntryLooks.Expire(Time.unscaledTime);

    private void FinishInitialCreatureLook(GameObject creature, CoopSaveUpdate update) {
        if (update.Values.Count > OwnShownValue) {
            _creatureEntryLooks.SnapshotApplied(creature, update.Values[OwnShownValue] > 0f);
        }
    }
}
