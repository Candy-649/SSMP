using System;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The deaths of creatures that the game brings back after a rest, in a checked two-player save. The game that runs a
/// room keeps the death of each of its creatures in its save as it dies, and leaves the creature out of the room while
/// it is kept, until a rest or a death of either player clears them all (BenchCoop). A creature that one player killed
/// while the partner was in another room was dead in one save only, and back in both games whenever the partner's game
/// ran the room next. So each such death goes into the partner's save too, wherever the partner is. So does the break
/// of a thing that breaks and that the game counts as a creature (see CoopSave.BreakingCreatures), which its room
/// saves as the player leaves it.
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Hook for the items of the world saving a yes or no, which is how the death of a creature goes into the save.
    /// </summary>
    private Hook? _boolItemSaveHook;

    /// <summary>
    /// Whether telling the partner of a death threw, which is only logged once.
    /// </summary>
    private bool _creatureDeathFailed;

    /// <summary>
    /// Registers the hook on the items of the world saving a yes or no.
    /// </summary>
    private void RegisterCreatureDeathHooks() {
        _boolItemSaveHook = CreateHook(
            typeof(PersistentBoolItem).GetMethod(
                "SaveValue", InstanceFlags, null, [typeof(PersistentItemData<bool>)], null
            ),
            new Action<Action<PersistentBoolItem, PersistentItemData<bool>>, PersistentBoolItem,
                PersistentItemData<bool>>(OnBoolItemSaveValue)
        );
    }

    /// <summary>
    /// Tells the partner of a creature that the game brings back after a rest and that died just now in this game: its
    /// item saves it as dead, and the save did not have it so yet. Of a creature that one game runs for all, only that
    /// game saves its item (Entity.KeepBoolSavesOfTheCopy). One that every game runs by itself dies in all of them at
    /// the word of its death (see Entity.OwnCreatures), and a member in another room hears of it here; one that each
    /// player has to themselves is theirs alone to kill. A thing that breaks and counts as a creature is one in every
    /// game, which counts the hits of all players on it (CoopHits).
    /// </summary>
    private void OnBoolItemSaveValue(
        Action<PersistentBoolItem, PersistentItemData<bool>> orig,
        PersistentBoolItem self,
        PersistentItemData<bool> data
    ) {
        var died = false;
        try {
            died = data is { Value: true, IsSemiPersistent: true } && _checkedMembers.Count > 0 &&
                   SceneData.instance is { } sceneData &&
                   !(sceneData.PersistentBools.TryGetValue(data.SceneName, data.ID, out var saved) && saved.Value) &&
                   (self.TryGetComponent<HealthManager>(out _) &&
                    (SSMP.Game.Client.Entity.Entity.IsRoomObjectOfAnEntity(self.gameObject) ||
                     Entity.OwnCreatures.Has(self.gameObject)) || CountsAsAKill(self));
        } catch (Exception e) {
            if (!_creatureDeathFailed) {
                _creatureDeathFailed = true;
                Logger.Error($"Could not tell whether '{self.name}' died:\n{e}");
            }
        }

        orig(self, data);

        if (died && _checkedMembers.Count > 0) {
            var update = new CoopSaveUpdate { Kind = CoopSaveUpdateKind.CreatureDeath };
            update.ItemScenes.Add(data.SceneName);
            update.ItemIds.Add(data.ID);
            SendToMembers(update);
            Logger.Info($"'{data.ID}' in {data.SceneName} died here, which goes into the saves of the members too");
        }
    }

    /// <summary>
    /// Keeps a creature that died in the partner's game dead in this save, until the next rest of either player. In a
    /// room this game has loaded, the copy dies here with the creature, and the room's own creature here does not save
    /// over it (Entity.KeepBoolSavesOfTheCopy).
    /// </summary>
    private void OnCreatureDeath(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player) ||
            SceneData.instance is not { } sceneData) {
            return;
        }

        for (var i = 0; i < update.ItemIds.Count && i < update.ItemScenes.Count; i++) {
            var scene = update.ItemScenes[i];
            var id = update.ItemIds[i];
            if (sceneData.PersistentBools.TryGetValue(scene, id, out var saved) && saved.Value) {
                continue;
            }

            sceneData.PersistentBools.SetValue(new PersistentItemData<bool> {
                ID = id,
                SceneName = scene,
                Value = true,
                IsSemiPersistent = true
            });
            Logger.Info($"'{id}' in {scene} died in the game of {player.Username}, so it is dead in this save too");
        }
    }
}
