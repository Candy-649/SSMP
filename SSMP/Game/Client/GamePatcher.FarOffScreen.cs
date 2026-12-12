using System;
using SSMP.Game.Client.Entity;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// The creatures that go for good once they have been on screen and are two screens or more away from it, like those on
/// the flying ships that the players cross a room by (OffscreenCleanup). Each game asked its own player's screen, so a
/// creature that one player fought was gone in the game of another who had gone on. A creature that every game runs by
/// itself stays while it is as near as that to the screen of any player in the room, and it goes in the game of the
/// scene host, which tells the others.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// Tells the other players in the room that a creature that every game runs by itself is gone, as it was far off
    /// every player's screen; set by the CoopSave.
    /// </summary>
    public static Action<GameObject>? TellsGoneOffScreen { get; set; }

    /// <summary>
    /// Registers the hook on what goes once it is far off screen.
    /// </summary>
    private void RegisterFarOffScreenHooks() {
        AddHook(typeof(OffscreenCleanup), "BatchedUpdate", OnOffscreenCleanup);
    }

    /// <summary>
    /// Hook for a creature that goes once it is far off the screen of its player: one that every game runs by itself
    /// goes by the screens of all players in the room, as the scene host's game has it.
    /// </summary>
    private static void OnOffscreenCleanup(Action<OffscreenCleanup> orig, OffscreenCleanup self) {
        var creature = self.gameObject;
        var leads = OwnCreatures.Has(creature) ? OwnCreatures.SceneRole?.Invoke() : null;
        if (leads == false) {
            return;
        }

        if (leads == true) {
            var position = creature.transform.position;
            var far = self.offscreenDistance;
            self.hasBeenOnScreen |= IsOnAPartnersScreen(position, CameraHalfWidth, CameraHalfHeight);
            if (IsOnAPartnersScreen(
                    position, CameraHalfWidth * (1f + 2f * far.x), CameraHalfHeight * (1f + 2f * far.y)
                )) {
                return;
            }
        }

        orig(self);
        if (leads == true && !creature.activeSelf) {
            TellsGoneOffScreen?.Invoke(creature);
        }
    }
}
