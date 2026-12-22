using System;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Arenas that count as bosses (<see cref="BossArenaScenes"/>), which the players fight together: their fight waits for
/// every player as that of a boss room does (see BossRoomCoop.Arenas), and the two-player save hears how it starts and
/// ends.
/// </summary>
internal partial class ArenaCoop {
    /// <summary>
    /// Holds back the battle of a boss arena that the local player's way into its trigger starts, while not every player
    /// is in the arena, and starts it once they are: whether it is held back (see BossRoomCoop.HoldsBattle).
    /// </summary>
    private readonly Func<BattleScene, bool> _holdsBossBattle;

    /// <summary>
    /// Whether a point lies in a boss arena (see BossRoomCoop.IsInArena).
    /// </summary>
    private readonly Func<BattleScene, Vector2, bool> _isInBossArena;

    /// <summary>
    /// Whether the battle of an arena started in this game, for the local player or for another player.
    /// </summary>
    public bool HasStarted(BattleScene battleScene) {
        return GetState(battleScene).Started;
    }

    /// <summary>
    /// Whether an arena is not fought in this game, which follows the scene host's, as that one won it already or has no
    /// battle in it (see <see cref="OnStartBattle"/>).
    /// </summary>
    public bool IsOverForSceneHost(BattleScene battleScene) {
        return IsFollower() && GetState(battleScene).HostUpdate is {
            Status: BattleSceneStatus.AlreadyWon or BattleSceneStatus.Unavailable
        };
    }

    /// <summary>
    /// Whether an arena counts as a boss.
    /// </summary>
    private static bool IsBossArena(BattleScene battleScene) {
        return BossArenaScenes.Contains(battleScene.gameObject.scene.name);
    }

    /// <summary>
    /// Event raised when the fight of an arena that counts as a boss starts, which may happen more than once for a
    /// visit of its room. A two-player save gives it the checkpoint of a boss fight then, as it does for a boss room
    /// (BossRoomCoop.BossFightStartedEvent): a member dropping out takes both back to the door.
    /// </summary>
    public event Action? BossFightStartedEvent;

    /// <summary>
    /// Event raised when an arena that counts as a boss is won in this game, or by the scene host while the local
    /// player won it before in their own save, which ends its fight the way a boss that fell ends its own.
    /// </summary>
    public event Action? BossArenaWonEvent;

    /// <summary>
    /// Tells the two-player save that the fight of an arena started, if the arena counts as a boss. The save ignores
    /// a report that comes too early, like one without every member in the room.
    /// </summary>
    private void ReportBossArenaStarted(BattleScene battleScene, ArenaState state) {
        if (!IsBossArena(battleScene)) {
            return;
        }

        Ui.EnemyHealthBars.NoteFightStarted($"the arena '{state.Path}' starts its fight");

        try {
            BossFightStartedEvent?.Invoke();
        } catch (Exception e) {
            Logger.Error($"Could not report the start of boss arena '{state.Path}':\n{e}");
        }
    }

    /// <summary>
    /// Tells the two-player save that an arena was won, if the arena counts as a boss.
    /// </summary>
    private void ReportBossArenaWon(BattleScene battleScene, ArenaState state) {
        if (!IsBossArena(battleScene)) {
            return;
        }

        try {
            BossArenaWonEvent?.Invoke();
        } catch (Exception e) {
            Logger.Error($"Could not report the win of boss arena '{state.Path}':\n{e}");
        }
    }

    /// <summary>
    /// Locks in the local player when they stand in a boss arena whose fight just started for another player, the
    /// scene host as well as a player who follows it. A boss arena starts once every player is in it, which the arena's
    /// own trigger doesn't see: a player can be in the arena without having gone through the trigger, which locks in
    /// those who walk in, and some of the fights start without it.
    ///
    /// It used to be done for a player who follows the scene host only. The scene host stood between the gates of a
    /// boss arena, short of its trigger, when their partner walked in and the fight started for the partner; their own
    /// gates stayed open for the whole fight, and the creatures followed them out through gates that were shut in the
    /// partner's game (the user's report of 10-17).
    /// </summary>
    private void LockInIfInBossArena(BattleScene battleScene, ArenaState state) {
        var heroController = HeroController.instance;
        if (state.LockedIn || !IsBossArena(battleScene) || heroController == null ||
            !_isInBossArena(battleScene, heroController.transform.position)) {
            return;
        }

        Logger.Info($"The fight of boss arena '{state.Path}' started with the local player in it, locking them in");
        LockIn(battleScene, state);
    }
}
