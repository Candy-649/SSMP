using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client;

/// <summary>
/// Parts of the room that roll their own dice as they start or move, with no player in it, which every game rolled by
/// itself, so that the same part did a different thing in each. Each rolls now by dice that every game has alike: those
/// of its place in the room, the visit of the room, what it rolls, and how many times it rolled that before in the
/// visit (USER 12-17 "长矛为啥随机延迟不同步，不就是同步个骰子的事？", of the gates "随即延迟。。。同步一下种子"):
/// - What a part switches on a moment after it is switched on itself (ActivateObjectRandomDelay): the spears that each
///   wave of a fight in a dream brings up, 0-0.05 s or 0-0.5 s apart, came up at another moment in each game.
/// - How far a part is turned as it starts (RandomRotationRange): those same spears, by up to 3 degrees, and the many
///   things of the rooms that are only to look at.
/// - How long a gate waits before it opens (Gate.Open): the 16 spiked gates of a room, 0-0.15 s each, and the bridges
///   that flip in another, 0-0.3 s.
/// - Where along its sway a floating platform starts (FloatingPlatform.Start), which sways by the time of the room as
///   well (see GamePatcher.RoomTimed).
/// - Where around its place a mine of a boss's room comes up, each time it does (MegaJellyZap.OnEnable,
///   up to half a unit each way): the same mine was up to a unit off in another game (USER 12-17 "那就同步骰子").
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// How many times each part of the room rolled each thing in this visit of the room.
    /// </summary>
    private static readonly Dictionary<(Component Part, string What), int> RoomRolls = new();

    /// <summary>
    /// Registers the hooks on the parts of the room that roll their own dice.
    /// </summary>
    private void RegisterRoomDiceHooks() {
        AddHook(typeof(ActivateObjectRandomDelay), "OnEnable", OnDelayedSwitchOn);
        AddHook(typeof(RandomRotationRange), "RandomRotate", OnRandomTurn);
        AddHook(typeof(Gate), "Open", OnGateOpen);
        AddHook(typeof(FloatingPlatform), "Start", OnFloatingPlatformStart);
        AddHook(typeof(MegaJellyZap), "OnEnable", OnMineComesUp);
    }

    /// <summary>
    /// Forgets the rolls of the room.
    /// </summary>
    private void DisposeRoomDiceHooks() {
        RoomRolls.Clear();
    }

    /// <summary>
    /// Forgets the rolls of the room that is left.
    /// </summary>
    private static void ClearRoomRolls() {
        RoomRolls.Clear();
    }

    /// <summary>
    /// Hook for a part that switches something on a moment after it is switched on, which waits by the dice of the room.
    /// </summary>
    private static void OnDelayedSwitchOn(Action<ActivateObjectRandomDelay> orig, ActivateObjectRandomDelay self) {
        RollAsRoom(self, "delay", () => orig(self));
    }

    /// <summary>
    /// Hook for a part that turns itself as it starts, which turns by the dice of the room.
    /// </summary>
    private static void OnRandomTurn(Action<RandomRotationRange> orig, RandomRotationRange self) {
        RollAsRoom(self, "turn", () => orig(self));
    }

    /// <summary>
    /// Hook for a gate that opens, which waits before it does by the dice of the room.
    /// </summary>
    private static void OnGateOpen(Action<Gate> orig, Gate self) {
        var wasOpening = self.activated;
        var round = RollAsRoom(self, "open", () => orig(self));
        if (wasOpening || !self.activated) {
            return;
        }

        Logger.Info(
            $"[Room dice] Gate '{ScenePath.Get(self.transform)}' opens after {self.openDelay.Start:0.###}-" +
            $"{self.openDelay.End:0.###} s by the dice of the room, round {round}"
        );
    }

    /// <summary>
    /// Hook for a mine that comes up, which comes up around its place by the dice of the room.
    /// </summary>
    private static void OnMineComesUp(Action<MegaJellyZap> orig, MegaJellyZap self) {
        RollAsRoom(self, "place", () => orig(self));
    }

    /// <summary>
    /// Hook for the start of a floating platform, which starts along its sway by the dice of the room.
    /// </summary>
    private static void OnFloatingPlatformStart(Action<FloatingPlatform> orig, FloatingPlatform self) {
        RollAsRoom(self, "sway", () => orig(self));
        Logger.Info(
            $"[Room dice] Floating platform '{ScenePath.Get(self.transform)}' sways from {self.overallSinOffset:0.###} " +
            "by the dice of the room"
        );
    }

    /// <summary>
    /// Rolls what a part of the room rolls by dice that every game has alike: those of its place in the room and the
    /// visit of the room (see OwnCreatures.RoomRollName), what it rolls and how many times it rolled that before in the
    /// visit, then gives the game its own dice back. A part that is not one of the room, such as one taken from the
    /// pool, rolls as the game does. Which roll of the visit it was.
    /// </summary>
    private static int RollAsRoom(Component part, string what, Action roll) {
        if (!IsOfTheRoom(part)) {
            roll();
            return 0;
        }

        var key = (part, what);
        var round = RoomRolls.GetValueOrDefault(key);
        RoomRolls[key] = round + 1;
        var own = Random.state;
        Random.InitState(SeedOf($"{OwnCreatures.RoomRollName(part.gameObject)} {what} {round}"));
        try {
            roll();
        } finally {
            Random.state = own;
        }

        return round;
    }
}
