using System;
using System.Collections;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

internal sealed class PauseManager(NetClient netClient) {
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Action<global::GameManager, bool> SetVanillaPausedState =
        (Action<global::GameManager, bool>) typeof(global::GameManager).GetMethod("SetPausedState", InstanceMembers)!
            .CreateDelegate(typeof(Action<global::GameManager, bool>));

    public static bool IsMultiplayerPauseMenuOpen => UIManager.instance != null &&
                                                      UIManager.instance.uiState == UIState.PAUSED;

    private readonly RoomMenuPause _remoteMenus = new();
    private readonly object _remoteInputBlocker = new();
    private Hook? _togglePauseHook;
    private Hook? _heroUpdateHook;
    private Hook? _transitionHook;
    private Hook? _dieFromHazardHook;
    private TimeManager.TimeControlInstance? _remoteTime;
    private static TimeManager.TimeControlInstance? _quickTime;
    private bool _sentMenuOpen;
    private ulong _sentEpoch;
    private ulong _sequence;

    public void RegisterHooks() {
        _togglePauseHook = new Hook(
            typeof(UIManager).GetMethod("TogglePauseGame", InstanceMembers)!, TogglePauseGame
        );
        _heroUpdateHook = new Hook(
            typeof(HeroController).GetMethod("Update", InstanceMembers)!, HeroUpdate
        );
        _transitionHook = new Hook(
            typeof(TransitionPoint).GetMethod("OnTriggerEnter2D", InstanceMembers)!, EnterTransition
        );
        _dieFromHazardHook = new Hook(
            typeof(HeroController).GetMethod("DieFromHazard", InstanceMembers)!, DieFromHazard
        );

        EventHooks.HeroControllerDie += HeroDied;
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Update;
        EventHooks.HeroControllerDie -= HeroDied;

        _togglePauseHook?.Dispose();
        _togglePauseHook = null;
        _heroUpdateHook?.Dispose();
        _heroUpdateHook = null;
        _transitionHook?.Dispose();
        _transitionHook = null;
        _dieFromHazardHook?.Dispose();
        _dieFromHazardHook = null;
        _remoteMenus.Clear();
        _remoteTime?.Release();
        _remoteTime = null;
        _sentMenuOpen = false;
        _sentEpoch = 0;
        _sequence = 0;
    }

    public void OnPlayerConnected(ushort id) {
        _remoteMenus.Connect(id);
        if (_sentMenuOpen && !netClient.UpdateManager.RestoringQuickWorld) {
            SendMenuState(id);
        }
    }

    public void OnPlayerDisconnected(ushort id) {
        _remoteMenus.Disconnect(id);
    }

    public void OnMenuUpdate(CoopSaveUpdate update) {
        if (update.Part is 0 or 1) {
            _remoteMenus.Receive(update.PlayerId, update.Sequence, update.Part == 1);
        }
    }

    private void Update() {
        var game = global::GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        var restoring = netClient.UpdateManager.RestoringQuickWorld;
        var playing = netClient.IsConnected && !restoring && game != null && hero != null &&
                      game.GameState is GameState.PLAYING or GameState.PAUSED && !game.IsInSceneTransition &&
                      !game.RespawningHero && !hero.cState.dead && !hero.cState.hazardDeath &&
                      !hero.cState.hazardRespawning;

        if (playing && _remoteMenus.AnyOpen) {
            _remoteTime ??= TimeManager.CreateTimeControl(0f, TimeManager.TimeControlInstance.Type.MinValue);
        } else if (_remoteTime != null) {
            _remoteTime.Release();
            _remoteTime = null;
        }

        if (Time.timeScale > 0f && (_quickTime ?? _remoteTime) is { } hold) {
            hold.TimeScale = 0f;
        }

        if (!netClient.IsConnected || restoring) return;
        var menuOpen = playing && (IsMultiplayerPauseMenuOpen || PlayerData.instance is { isInventoryOpen: true });
        var epoch = netClient.UpdateManager.QuickEpoch.Value;
        if (menuOpen != _sentMenuOpen || epoch != _sentEpoch) {
            _sentMenuOpen = menuOpen;
            _sentEpoch = epoch;
            SendMenuState(CoopTargets.Everyone);
        }
    }

    private void SendMenuState(ushort target) {
        netClient.UpdateManager.SetCoopSaveUpdate(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.MenuPause,
            TargetId = target,
            Part = _sentMenuOpen ? (ushort) 1 : (ushort) 0,
            Sequence = ++_sequence
        });
    }

    private static void TogglePauseGame(Action<UIManager> orig, UIManager self) {
        if (_quickTime == null) orig(self);
    }

    private void HeroUpdate(Action<HeroController> orig, HeroController self) {
        if (_remoteTime == null) {
            orig(self);
            return;
        }

        self.AddInputBlocker(_remoteInputBlocker);
        try {
            orig(self);
        } finally {
            self.RemoveInputBlocker(_remoteInputBlocker);
        }
    }

    private static void HeroDied(bool nonLethal, bool frostDeath) {
        ImmediateUnpauseIfPaused();
    }

    private static IEnumerator DieFromHazard(
        Func<HeroController, HazardType, float, IEnumerator> orig, HeroController self, HazardType hazardType, float angle
    ) {
        ImmediateUnpauseIfPaused();
        return orig(self, hazardType, angle);
    }

    private static void EnterTransition(Action<TransitionPoint, Collider2D> orig, TransitionPoint self, Collider2D obj) {
        if (!self.isADoor) {
            ImmediateUnpauseIfPaused();
        }

        orig(self, obj);
    }

    internal static void ImmediateUnpauseIfPaused() {
        if (!IsMultiplayerPauseMenuOpen) return;

        var game = global::GameManager.instance;
        game.inputHandler.PreventPause();
        game.isPaused = false;
        game.ui.SetState(UIState.PLAYING);
        SetVanillaPausedState(game, false);
        game.SetState(GameState.PLAYING);

        if (HeroController.instance != null) {
            HeroController.instance.UnPause();
        }

        MenuButtonList.ClearAllLastSelected();
        game.inputHandler.AllowPause();
    }

    public static void SetTimeScale(float timeScale) {
        TimeManager.TimeScale = timeScale > 0.01f ? timeScale : 0f;
    }

    internal static void HoldQuickTime() {
        _quickTime ??= TimeManager.CreateTimeControl(0f, TimeManager.TimeControlInstance.Type.MinValue);
    }

    internal static void ReleaseQuickTime() {
        _quickTime?.Release();
        _quickTime = null;
    }
}
