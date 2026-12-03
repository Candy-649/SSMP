using GlobalEnums;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

internal enum NeedleTargetKind {
    Player,
    Exit,
    MapBearing
}

internal partial class MapManager {
    internal bool CanTrackPlayer(ushort id) {
        return _netClient.IsConnected && (_serverSettings.AlwaysShowMapIcons ||
               _serverSettings.OnlyBroadcastMapIconWithCompass) &&
               _mapEntries.TryGetValue(id, out var entry) && entry.HasMapIcon;
    }

    internal bool TryGetNeedleTarget(ClientPlayerData player, out NeedleTargetKind kind, out Vector2 target) {
        kind = default;
        target = default;
        var hero = HeroController.SilentInstance;
        var game = global::GameManager.SilentInstance;
        if (!CanTrackPlayer(player.Id) || (_displayingIcons && MapHeadPointer.IsQuickMap) || hero == null || game == null ||
            game.GameState != GameState.PLAYING || game.IsInSceneTransition || hero.cState.dead ||
            hero.cState.hazardDeath || hero.cState.hazardRespawning ||
            PlayerData.instance is not { isInventoryOpen: false } || string.IsNullOrEmpty(player.Room)) {
            return false;
        }

        var entry = _mapEntries[player.Id];
        var remotePosition = (Vector2) entry.Position;
        if (!entry.Sample.IsCurrent(player.LastRoomOrder, Time.unscaledTime) ||
            !NeedleMapSample.IsMapPosition(remotePosition.x, remotePosition.y)) {
            return false;
        }

        var scene = SceneManager.GetActiveScene();
        if (player.Room == game.sceneName) {
            if (!player.IsInLocalScene || player.PlayerContainer == null || !player.PlayerContainer.activeInHierarchy) {
                return false;
            }
            kind = NeedleTargetKind.Player;
            target = player.PlayerContainer.transform.position;
            return true;
        }

        if (NeedleExit.TryFind(scene, player.Room, hero.transform.position, out target)) {
            kind = NeedleTargetKind.Exit;
            return true;
        }

        if (!TryGetMapPosition(out var ownPosition) || !NeedleMapSample.IsMapPosition(ownPosition.x, ownPosition.y)) {
            return false;
        }
        kind = NeedleTargetKind.MapBearing;
        target = remotePosition - ownPosition;
        return target.sqrMagnitude > .000001f;
    }
}
