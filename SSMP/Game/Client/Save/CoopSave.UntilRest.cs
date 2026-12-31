using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// What the game brings back after a rest, in the saves that are played together: the creatures that died, and the
/// things of the rooms that were broken, struck or set off. The game keeps each in the save as it is, a creature as it
/// dies and a thing as the player leaves its room, until a rest or a death of either player clears them all (see
/// BenchCoop). What one player killed or broke while the partner was in another room was so in one save only, and back
/// in both games whenever the partner's game ran the room next. So each goes into the saves of the other members too,
/// wherever they are: they find the room as it was left (the user, 12-23).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Registers the hooks on the items of the world saving a yes or no and a number.
    /// </summary>
    private void RegisterUntilRestHooks() {
        _hooks.Add(
            typeof(PersistentBoolItem).GetMethod(
                "SaveValue", InstanceFlags, null, [typeof(PersistentItemData<bool>)], null
            ),
            new Action<Action<PersistentBoolItem, PersistentItemData<bool>>, PersistentBoolItem,
                PersistentItemData<bool>>(OnBoolItemSaveValue)
        );
        _hooks.Add(
            typeof(PersistentIntItem).GetMethod(
                "SaveValue", InstanceFlags, null, [typeof(PersistentItemData<int>)], null
            ),
            new Action<Action<PersistentIntItem, PersistentItemData<int>>, PersistentIntItem,
                PersistentItemData<int>>(OnIntItemSaveValue)
        );
    }

    /// <summary>
    /// Tells the members of what the game brings back after a rest and is saved now as dead, broken or gone off, as the
    /// save did not have it so yet. A member in the room has a creature's death from this word before the creature dies
    /// there too (see OwnCreatures), and one in another room finds it dead as they come in. Nothing of what a rest saves
    /// on its way, just before it clears all of it.
    /// </summary>
    private void OnBoolItemSaveValue(
        Action<PersistentBoolItem, PersistentItemData<bool>> orig,
        PersistentBoolItem self,
        PersistentItemData<bool> data
    ) {
        var isNew = false;
        try {
            isNew = data is { Value: true, IsSemiPersistent: true } && !BenchCoop.Clears && _checkedMembers.Count > 0 &&
                    SceneData.instance is { } sceneData &&
                    !(sceneData.PersistentBools.TryGetValue(data.SceneName, data.ID, out var saved) && saved.Value) &&
                    IsKeptAsOne(self);
        } catch (Exception e) {
            PartSteps.Tell($"tell whether '{self.name}' is saved until the next rest", e);
        }

        orig(self, data);

        if (isNew) {
            TellUntilRest(data.SceneName, data.ID, null);
        }
    }

    /// <summary>
    /// Tells the members of a thing that the game brings back after a rest and is saved now with other blows on it than
    /// the save had it with, like a barrel that takes some. Of one that stays as it is for good and gives each player
    /// their own, it is saved without the blows that it was only shown with here (see
    /// <see cref="TakeButKeepOwnShare"/>).
    /// </summary>
    private void OnIntItemSaveValue(
        Action<PersistentIntItem, PersistentItemData<int>> orig,
        PersistentIntItem self,
        PersistentItemData<int> data
    ) {
        var isNew = false;
        try {
            isNew = data.IsSemiPersistent && !BenchCoop.Clears && _checkedMembers.Count > 0 &&
                    SceneData.instance is { } sceneData && IsStruck(self) &&
                    !(sceneData.PersistentInts.TryGetValue(data.SceneName, data.ID, out var saved) &&
                      saved.Value == data.Value) &&
                    IsKeptAsOne(self);
        } catch (Exception e) {
            PartSteps.Tell($"tell whether '{self.name}' is saved until the next rest", e);
        }

        data.Value += _shownStruck.GetValueOrDefault(self);
        orig(self, data);

        if (isNew) {
            TellUntilRest(data.SceneName, data.ID, data.Value);
        }
    }

    /// <summary>
    /// Whether what is saved until the next rest is the same one in every game: a creature that the games keep as one
    /// (see OwnCreatures), or a thing of the room that every player strikes and sets off in every game. One that each
    /// game has for itself is each player's own.
    /// </summary>
    private static bool IsKeptAsOne(UnityEngine.Component item) {
        return item.TryGetComponent<HealthManager>(out _)
            ? OwnCreatures.Has(item.gameObject)
            : CoopHits.IsOneForAll(item);
    }

    /// <summary>
    /// Tells the members of something that is so until the next rest.
    /// </summary>
    /// <param name="scene">The scene that its item saves it under.</param>
    /// <param name="id">The ID that its item saves it under.</param>
    /// <param name="number">The number that it is saved with, or null for one that is only set.</param>
    private void TellUntilRest(string scene, string id, int? number) {
        var update = new CoopSaveUpdate { Kind = CoopSaveUpdateKind.UntilRest };
        update.ItemScenes.Add(scene);
        update.ItemIds.Add(id);
        if (number is { } value) {
            update.Amounts.Add(value);
        }

        SendToMembers(update);
        Logger.Info(
            $"'{id}' in {scene} is saved as {(number is { } left ? $"{left}" : "dead or gone")} here until the next " +
            "rest, which goes into the saves of the members too"
        );
    }

    /// <summary>
    /// Tells every player that a rest or a death of the local player cleared the save of all that comes back after one,
    /// among the words of what is gone until the next one, in the order that this game made them. The game saves what
    /// stays as it is in the room of the bench once more as the rest is through. As a kind of packet of its own, the
    /// rest was taken a frame after all else that came with it, and cleared that again: two creatures whose cages the
    /// one had broken before they sat down beside them were out in the other's game alone (both logs of 12-31,
    /// 22:07:42 and 22:09:59).
    /// </summary>
    public void TellRested() {
        SendToMembers(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.Rested });
    }

    /// <summary>
    /// Brings back in this save what comes back after a rest or a death, as another player rested or died.
    /// </summary>
    private void OnRested(ClientPlayerData player) {
        if (global::GameManager.instance is not { } gameManager) {
            return;
        }

        BenchCoop.ResetSceneData(gameManager);
        Logger.Info($"What comes back after a rest is back in the other rooms, as {player.Username} rested or died");
    }

    /// <summary>
    /// Keeps what is so in the game of another member until the next rest of either player so in this save too. In a
    /// room that this game has loaded, it comes to be so by itself, and is saved the same.
    /// </summary>
    private void OnUntilRest(ClientPlayerData player, CoopSaveUpdate update) {
        if (!IsFromMemberInSave(player) || SceneData.instance is not { } sceneData) {
            return;
        }

        var scene = update.ItemScenes[0];
        var id = update.ItemIds[0];
        if (update.Amounts.Count > 0) {
            sceneData.PersistentInts.SetValue(new PersistentItemData<int> {
                ID = id,
                SceneName = scene,
                Value = update.Amounts[0],
                IsSemiPersistent = true
            });
        } else {
            sceneData.PersistentBools.SetValue(new PersistentItemData<bool> {
                ID = id,
                SceneName = scene,
                Value = true,
                IsSemiPersistent = true
            });
        }

        Logger.Info(
            $"'{id}' in {scene} is {(update.Amounts.Count > 0 ? $"{update.Amounts[0]}" : "dead or gone")} until the " +
            $"next rest in the save of {player.Username}, so it is in this one too"
        );
    }
}
