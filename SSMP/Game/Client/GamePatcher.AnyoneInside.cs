using System;
using System.Collections.Generic;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// The parts of a room that stay as they are while a player is in what they watch (TrackTriggerObjects), which the
/// game watched for its own player alone. Each game now looks by itself whether any player of the room is in there,
/// with nothing sent between the games (USER 12-17 "机关桥也是，这种其实都不需要另一边发来，自己本机判断一下对方在不在
/// 桥上就行", of the grass "任何人靠近都算这样同步，本机判断"):
/// - The bridges that a lever or plate opens (TrapBridge, and its kinds that stretch out or flip over), which stay open
///   while a player stands on them and a moment after. Opening is the same in every game, as what opens them is; but in
///   the game of a player who was off the bridge it closed under the other, who still stood on it in their own (census
///   of 12-17: 4 bridges).
/// - The grass that crackles with sparks around a player in it (ZapGrassCluster, 62 in 3 rooms), which hurts nobody:
///   a partner stood in quiet grass.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// What the parts of the room watch that are kept as they are in this game only for another player in there, for
    /// the log.
    /// </summary>
    private static readonly HashSet<TrackTriggerObjects> HeldByOthers = [];

    /// <summary>
    /// The hook on the bridges.
    /// </summary>
    private ILHook? _trapBridgeHook;

    /// <summary>
    /// Registers the hooks on the parts of the room that watch for a player.
    /// </summary>
    private void RegisterAnyoneInsideHooks() {
        _trapBridgeHook = CreateRoutineHook(typeof(TrapBridge), "OpenBehaviour", ILAnyoneOnBridge);
        AddHook(typeof(ZapGrassCluster), "Update", OnZapGrassUpdate);
    }

    /// <summary>
    /// Disposes the hook on the bridges.
    /// </summary>
    private void DisposeAnyoneInsideHooks() {
        _trapBridgeHook?.Dispose();
        _trapBridgeHook = null;
        HeldByOthers.Clear();
    }

    /// <summary>
    /// IL hook for the coroutine of a bridge that holds it open: each time it asks whether its player stands on it
    /// (TrackTriggerObjects.IsInside), it is told whether any player does (see <see cref="IsAnyoneInside"/>).
    /// </summary>
    private static void ILAnyoneOnBridge(ILContext il, Type routine) {
        try {
            var c = new ILCursor(il);
            if (!c.TryGotoNext(MoveType.AfterLabel, i => i.MatchCallvirt(typeof(TrackTriggerObjects), "get_IsInside"))) {
                Logger.Warn("TrapBridge#OpenBehaviour no longer asks who stands on the bridge");
                return;
            }

            // The tracker it asks stays under the answer, for the delegate
            c.Emit(OpCodes.Dup);
            c.Index++;
            c.EmitDelegate<Func<TrackTriggerObjects, bool, bool>>(IsAnyoneInside);
        } catch (Exception e) {
            Logger.Error($"Could not change TrapBridge#OpenBehaviour IL:\n{e}");
        }
    }

    /// <summary>
    /// Hook for a frame of grass that crackles around a player in it: another player of the room in it has it crackle
    /// here as well, as the game has it for its own (see <see cref="IsAnyoneInside"/>).
    /// </summary>
    private static void OnZapGrassUpdate(Action<ZapGrassCluster> orig, ZapGrassCluster self) {
        var tracker = self.collisionTracker;
        var local = tracker.InsideCount > 0;
        var heldBefore = HeldByOthers.Contains(tracker);
        var anyone = IsAnyoneInside(tracker, local);
        if (anyone != local || heldBefore) {
            self.inRange = anyone;
        }

        orig(self);
    }

    /// <summary>
    /// Whether any player is in what a part of the room watches, given whether the game found its own player there:
    /// another player in the room (PlayerTargetRegistry.GetTrackedPlayers) by their body (see
    /// <see cref="IsInTracker"/>).
    /// </summary>
    private static bool IsAnyoneInside(TrackTriggerObjects watched, bool localInside) {
        if (!localInside) {
            foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
                if (IsLocalHero(player) || !IsInTracker(watched, player)) {
                    continue;
                }

                if (HeldByOthers.Add(watched)) {
                    Logger.Info($"[Inside] '{ScenePath.Get(watched.transform)}' sees {DescribePlayer(player)} in it");
                }

                return true;
            }
        }

        if (HeldByOthers.Remove(watched)) {
            Logger.Info(
                $"[Inside] '{ScenePath.Get(watched.transform)}' sees " +
                (localInside ? "this game's player in it" : "no player in it any more")
            );
        }

        return localInside;
    }
}
