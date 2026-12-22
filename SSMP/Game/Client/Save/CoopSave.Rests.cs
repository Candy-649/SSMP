using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Where the things of a room that a strike sends one way or the other come to rest, in a checked two-player save: the
/// platforms that slide along their rails (HitSlidePlatform), and the dial that levers turn a way through a room with
/// (DialDoorBridge, one in the game). Each game moves its own for a hit of either player (see CoopHits) and saves where
/// its own came to rest. A platform struck while the partner was in another room stood where it had been in the partner's
/// save, and two hits a moment apart, each refused by the other game's platform while it was still sliding, left the two
/// games' platforms at different ends (USER 10-10, "有个打一下会随着轨道滑动过去的方块没有同步"). They walked into a room
/// whose dial stood the other way, and from then on every lever turned both dials and kept them apart (USER 10-17,
/// "应该是我进房间之前她转了一次，然后我们的状态就不一样了"). So each time one comes to rest, the game that runs the room
/// says where, and with the partner in another room the game it moved in says so, for the partner's save.
///
/// The changes of the world leave dials out: they only go from not set to set, and the partner's game locked a loaded
/// dial to save as turned whichever way it then stood. In co-op saves, a dial turned in either is still turned in both,
/// and a loaded one is put that way (see <see cref="PutToRest"/>).
/// </summary>
internal partial class CoopSave {
    /// <summary>
    /// Where the game that runs the room said a thing came to rest while this game's own was still on its way, by the
    /// thing, to be put there once it stops.
    /// </summary>
    private readonly Dictionary<Component, int> _restsHeld = new();

    /// <summary>
    /// The keys of the dials that were loaded here or that the partner said came to rest, which the changes of the
    /// world that the save shows leave out.
    /// </summary>
    private readonly HashSet<string> _dialKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether telling the partner where a thing came to rest threw, which is only logged once.
    /// </summary>
    private bool _restFailed;

    /// <summary>
    /// Registers the hooks on such things coming to rest. The dial says so by the event that it fires itself as its
    /// doors open again at the end of a turn.
    /// </summary>
    private void RegisterRestHooks() {
        _hooks.Add(
            typeof(HitSlidePlatform).GetMethod(nameof(HitSlidePlatform.OnMoveEnd), InstanceFlags, null, [], null),
            new Action<Action<HitSlidePlatform>, HitSlidePlatform>((orig, self) => {
                orig(self);
                OnCameToRest(self, self.currentNodeIndex, self.persistent);
            })
        );
        _hooks.Add(
            typeof(DialDoorBridge).GetMethod("Awake", InstanceFlags, null, Type.EmptyTypes, null),
            new Action<Action<DialDoorBridge>, DialDoorBridge>((orig, self) => {
                orig(self);
                self.OnDoorsOpen?.AddListener(() => OnCameToRest(self, self.isRotated ? 1 : 0, self.persistent));
            })
        );
    }

    /// <summary>
    /// Tells the partner where a thing came to rest: with the partner in this room, only from the game that runs it,
    /// which the other game's thing follows; with the partner elsewhere, from this game, for the partner's save. A thing
    /// that the game running the room said where to stop while it was still on its way here is put there.
    /// </summary>
    /// <param name="thing">The thing.</param>
    /// <param name="at">Where it came to rest: the place on its rails, or 1 for a dial that is turned.</param>
    /// <param name="item">What saves that, or null for one that is not saved.</param>
    private void OnCameToRest<T>(Component thing, int at, PersistentItem<T>? item) where T : IEquatable<T> {
        try {
            if (_restsHeld.Remove(thing, out var held)) {
                StandAt(thing, held);
                return;
            }

            // With a member in the room, the game that runs the room says where its own came to rest
            if (_checkedMembers.Count == 0 || item == null || IsMemberInRoom() && IsSceneHost?.Invoke() != true) {
                return;
            }

            GetItemSceneAndId(item, out var scene, out var id);
            Send(new CoopSaveUpdate {
                TargetId = CoopTargets.Everyone,
                Kind = CoopSaveUpdateKind.CameToRest,
                ItemScenes = [scene],
                ItemIds = [id],
                Amounts = [at, item is PersistentBoolItem ? 1 : 0]
            });
        } catch (Exception e) {
            if (!_restFailed) {
                _restFailed = true;
                Logger.Error($"Could not tell the partner where '{thing.name}' came to rest:\n{e}");
            }
        }
    }

    /// <summary>
    /// Keeps a thing where it came to rest in the partner's game, in this save and, where this game has it loaded, on
    /// the thing here - unless this game runs the room with the partner in it, whose own follows this one.
    /// </summary>
    private void OnCameToRest(ClientPlayerData player, CoopSaveUpdate update) {
        if (GetCurrentMarker() is not { } marker || !IsMember(player, marker) || !IsFromMemberInSave(player) ||
            SceneData.instance is not { } sceneData || update.ItemScenes.Count < 1 || update.ItemIds.Count < 1 ||
            update.Amounts.Count < 2) {
            return;
        }

        var scene = update.ItemScenes[0];
        var id = update.ItemIds[0];
        var at = update.Amounts[0];

        // Whether the save has it as a flag, as it has a dial, or as a number: where it is not loaded, only the word
        // says which
        var isDial = update.Amounts[1] != 0;
        if (isDial) {
            _dialKeys.Add(GetItemKey(scene, id));
        }

        if (player.IsInLocalScene && IsSceneHost?.Invoke() == true) {
            return;
        }

        if (isDial) {
            sceneData.PersistentBools.SetValue(
                new PersistentItemData<bool> { ID = id, SceneName = scene, Value = at != 0 }
            );
            foreach (var dial in UnityEngine.Object.FindObjectsByType<DialDoorBridge>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None
                     )) {
                PutIfNamed(dial, dial.persistent);
            }
        } else {
            sceneData.PersistentInts.SetValue(new PersistentItemData<int> { ID = id, SceneName = scene, Value = at });
            foreach (var platform in UnityEngine.Object.FindObjectsByType<HitSlidePlatform>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None
                     )) {
                PutIfNamed(platform, platform.persistent);
            }
        }

        Logger.Info(
            $"'{id}' in {scene} came to rest {(!isDial ? $"at {at}" : at != 0 ? "turned" : "not turned")} in the game " +
            $"of {player.Username}"
        );
        return;

        void PutIfNamed<T>(Component thing, PersistentItem<T>? item) where T : IEquatable<T> {
            if (item == null) {
                return;
            }

            GetItemSceneAndId(item, out var itemScene, out var itemId);
            if (itemId == id && string.Equals(itemScene, scene, StringComparison.OrdinalIgnoreCase)) {
                PutToRest(thing, at);
            }
        }
    }

    /// <summary>
    /// Puts a loaded thing where the partner's game or the co-op saves have it: at once if it stands still, or once it
    /// comes to rest if it is still on its way. It then saves that itself, as it would after a move.
    /// </summary>
    private void PutToRest(Component thing, int at) {
        var move = thing switch {
            HitSlidePlatform platform => platform.moveRoutine,
            DialDoorBridge dial => dial.rotateRoutine,
            _ => null
        };
        if (move == null) {
            StandAt(thing, at);
            return;
        }

        // Those of things that went with their room on their way are let go here
        foreach (var gone in _restsHeld.Keys.Where(held => held == null).ToList()) {
            _restsHeld.Remove(gone);
        }

        _restsHeld[thing] = at;
    }

    /// <summary>
    /// Has a thing stand somewhere, as its item does with what is saved as the room loads.
    /// </summary>
    private static void StandAt(Component thing, int at) {
        switch (thing) {
            case DialDoorBridge dial when dial.isRotated != (at != 0):
                dial.SetInitialRotation(at != 0);
                break;
            case HitSlidePlatform platform when platform.currentNodeIndex != at && at < platform.nodes.Count:
                if (at < 0 && platform.initialNode != null) {
                    platform.SetAtNode(platform.initialNode);
                    platform.currentNodeIndex = -1;
                } else {
                    platform.SetAtNode(at);
                }

                break;
        }
    }
}
