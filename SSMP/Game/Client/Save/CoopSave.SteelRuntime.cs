using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private SteelDeathGate? _steelDeath;
    private HeroController? _steelHero;
    private bool _steelFrost;
    private volatile int _steelProtectedSlot;
    private bool _leavingSteel;
    private int _steelFinishToken;
    private int _pendingSaveEncodings;
    private int _steelWriteFence;
    private bool _steelWritesDrained;
    private CoopSaveUpdate? _steelTeamWipe;
    private ulong _steelRescueKey;
    private readonly List<Hook> _steelSaveHooks = new();

    private bool HasLocalSteelDeath => _steelDeath != null;

    private bool SteelRuntimeSlotActive => global::GameManager.UnsafeInstance is { } gm &&
        gm.profileID > 0 && gm.profileID == _sessionSlot && GetCurrentMarker() != null &&
        HeroController.UnsafeInstance != null;

    private bool CanApplyTeamSteelRescue() => _netClient.IsConnected && SteelRuntimeSlotActive &&
        PlayerData.instance?.permadeathMode == PermadeathModes.On &&
        GetCheckedMembers().Count > 0;

    private void RegisterSteelRuntime() {
        EventHooks.InterceptSteelDeath = InterceptSteelDeath;
        var manager = typeof(global::GameManager);
        void HookSave(Type type, string name, Type[] signature, Delegate detour) {
            if (CreateHook(type.GetMethod(name, InstanceFlags, null, signature, null), detour) is { } hook) {
                _steelSaveHooks.Add(hook);
            }
        }
        HookSave(manager, "SaveGame", [typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName)],
            new Action<Action<global::GameManager, int, Action<bool>, bool, AutoSaveName>,
                global::GameManager, int, Action<bool>, bool, AutoSaveName>(OnSteelSave));
        HookSave(manager, "SaveGameData", [typeof(int), typeof(SaveGameData), typeof(bool), typeof(Action<bool>)],
            new Action<Action<global::GameManager, int, SaveGameData, bool, Action<bool>>,
                global::GameManager, int, SaveGameData, bool, Action<bool>>(OnSteelSaveData));
        var serialize = typeof(SaveDataUtility).GetMethod("AddTaskToAsyncQueue", [
            typeof(Action<System.Threading.Tasks.TaskCompletionSource<string>>), typeof(Action<bool, string>)
        ]);
        if (CreateHook(serialize, new Action<
                Action<Action<System.Threading.Tasks.TaskCompletionSource<string>>, Action<bool, string>>,
                Action<System.Threading.Tasks.TaskCompletionSource<string>>, Action<bool, string>>(TrackSlotSerialization)) is { } serialization) {
            _steelSaveHooks.Add(serialization);
        }
        HookSave(manager, "GetBytesForSaveJsonAsync", [typeof(string), typeof(Action<byte[]>)],
            new Action<Action<global::GameManager, string, Action<byte[]>>, global::GameManager, string,
                Action<byte[]>>(TrackSaveEncoding));
        HookSave(typeof(DesktopPlatform), "ReadSaveSlot", [typeof(int), typeof(Action<byte[]>)],
            new Action<Action<DesktopPlatform, int, Action<byte[]>>, DesktopPlatform, int, Action<byte[]>>(TrackPlatformRead));
        HookSave(typeof(DesktopPlatform), "WriteSaveSlot", [typeof(int), typeof(byte[]), typeof(Action<bool>)],
            new Action<Action<DesktopPlatform, int, byte[], Action<bool>>, DesktopPlatform, int, byte[],
                Action<bool>>(WriteUnifiedSlot));
        HookSave(typeof(Platform), "WriteSaveBackup", [typeof(int), typeof(byte[]), typeof(Action<bool>)],
            new Action<Action<Platform, int, byte[], Action<bool>>, Platform, int, byte[], Action<bool>>(OnSteelSlotWrite));
        HookSave(manager, "SetDeathRespawnSimple", [typeof(string), typeof(int), typeof(bool)],
            new Action<Action<global::GameManager, string, int, bool>, global::GameManager, string, int, bool>(
                (orig, gm, marker, type, scene) => {
                    orig(gm, marker, type, scene);
                    MarkUnifiedCheckpoint();
                }));
        HookSave(manager, "StartAct3", Type.EmptyTypes, new Action<Action<global::GameManager>, global::GameManager>(
            (orig, gm) => {
                MarkUnifiedCheckpoint();
                orig(gm);
            }));
        HookSave(typeof(PlayerData), "SetBenchRespawn", [typeof(RespawnMarker), typeof(string), typeof(int)],
            new Action<Action<PlayerData, RespawnMarker, string, int>, PlayerData, RespawnMarker, string, int>(
                (orig, data, marker, scene, type) => {
                    orig(data, marker, scene, type);
                    if (data == PlayerData.instance) MarkUnifiedCheckpoint();
                }));
        HookSave(typeof(PlayerData), "SetBenchRespawn", [typeof(string), typeof(string), typeof(bool)],
            new Action<Action<PlayerData, string, string, bool>, PlayerData, string, string, bool>(
                (orig, data, marker, scene, rest) => {
                    orig(data, marker, scene, rest);
                    if (data == PlayerData.instance) MarkUnifiedCheckpoint();
                }));
        HookSave(typeof(PlayerData), "SetBenchRespawn", [typeof(string), typeof(string), typeof(int), typeof(bool)],
            new Action<Action<PlayerData, string, string, int, bool>, PlayerData, string, string, int, bool>(
                (orig, data, marker, scene, type, rest) => {
                    orig(data, marker, scene, type, rest);
                    if (data == PlayerData.instance) MarkUnifiedCheckpoint();
                }));
        HookSave(manager, "DoSaveRestorePoint", [typeof(int), typeof(AutoSaveName), typeof(SaveGameData), typeof(Action<bool>)],
            new Action<Action<global::GameManager, int, AutoSaveName, SaveGameData, Action<bool>>,
                global::GameManager, int, AutoSaveName, SaveGameData, Action<bool>>(OnSteelRestorePoint));
    }

    private void TrackSaveEncoding(Action<global::GameManager, string, Action<byte[]>> orig,
        global::GameManager self, string json, Action<byte[]> result) {
        Interlocked.Increment(ref _pendingSaveEncodings);
        var pending = 1;
        void Completed() {
            if (Interlocked.Exchange(ref pending, 0) != 0) Interlocked.Decrement(ref _pendingSaveEncodings);
        }
        var ticket = _encodingTicket;
        try {
            orig(self, json, bytes => {
                try {
                    WithSlotTicket(ticket, () => result?.Invoke(bytes));
                } finally {
                    Completed();
                }
            });
        } catch {
            Completed();
            throw;
        }
    }

    private bool BlockSteelWrite(int slot) => slot > 0 && _steelProtectedSlot == slot;

    private void OnSteelSave(Action<global::GameManager, int, Action<bool>, bool, AutoSaveName> orig,
        global::GameManager self, int slot, Action<bool> result, bool auto, AutoSaveName name) {
        if (BlockSteelWrite(slot)) result?.Invoke(false);
        else TrackNativeSlotSave(slot, callback => orig(self, slot, callback, auto, name), result);
    }

    private void OnSteelSaveData(Action<global::GameManager, int, SaveGameData, bool, Action<bool>> orig,
        global::GameManager self, int slot, SaveGameData data, bool icon, Action<bool> result) {
        if (BlockSteelWrite(slot)) result?.Invoke(false);
        else TrackNativeSlotSave(slot, callback => orig(self, slot, data, icon, callback), result);
    }

    private void OnSteelSlotWrite<T>(Action<T, int, byte[], Action<bool>> orig, T self, int slot,
        byte[] bytes, Action<bool> result) where T : Platform {
        if (BlockSteelWrite(slot)) result?.Invoke(false);
        else orig(self, slot, bytes, result);
    }

    private void OnSteelRestorePoint(Action<global::GameManager, int, AutoSaveName, SaveGameData, Action<bool>> orig,
        global::GameManager self, int slot, AutoSaveName name, SaveGameData data, Action<bool> result) {
        if (BlockSteelWrite(slot)) result?.Invoke(false);
        else orig(self, slot, name, data, result);
    }

    private IEnumerator? InterceptSteelDeath(HeroController hero, IEnumerator death, bool nonLethal, bool frostDeath) {
        if (_steelDeath != null) {
            (death as IDisposable)?.Dispose();
            return Array.Empty<object>().GetEnumerator();
        }
        if (nonLethal || hero.cState.dead || !(CanInterceptSteelDeath || BlockSteelWrite(_sessionSlot)) ||
            _rescue != null || CanApplyTeamSteelRescue() || PlayerData.instance?.permadeathMode != PermadeathModes.On ||
            global::GameManager.instance.IsMemoryScene()) {
            return null;
        }
        return HoldSteelDeath(hero, death, frostDeath).Wait();
    }

    private SteelDeathGate HoldSteelDeath(HeroController hero, IEnumerator death, bool frostDeath) {
        var gate = _steelDeath = new SteelDeathGate(death);
        _steelHero = hero;
        _steelFrost = frostDeath;
        HoldSteelRuntime();
        try {
            ReportLocalSteelDeath();
        } catch (Exception ex) {
            SSMP.Logging.Logger.Error($"Could not announce the held Steel Soul death: {ex}");
        }
        return gate;
    }

    private IEnumerator StartSteelTeamWipe(HeroController hero, IEnumerator death, bool frostDeath,
        CoopSaveUpdate wipe, ulong rescueKey) {
        _steelTeamWipe = wipe;
        _steelRescueKey = rescueKey;
        if (CanInterceptSteelDeath) return HoldSteelDeath(hero, death, frostDeath).Wait();

        var gate = _steelDeath = new SteelDeathGate(death);
        _steelHero = hero;
        _steelFrost = frostDeath;
        FinishSteelRuntime(true);
        return gate.Wait();
    }

    private void LeaveUnresolvedSteelRescue(IEnumerator? death, HeroController? hero) {
        (death as IDisposable)?.Dispose();
        if (hero == null || hero != HeroController.UnsafeInstance ||
            global::GameManager.UnsafeInstance is not { } manager || manager.profileID != _sessionSlot) return;

        ProtectSteelSlotWrites();
        SSMP.Logging.Logger.Info("Leaving the Steel Soul rescue without saving because a team wipe was not confirmed.");
        _uiManager.LeaveTheGame();
        manager.ReturnToMainMenuNoSave();
    }

    private void ProtectSteelSlotWrites() {
        if (_steelProtectedSlot != 0 || global::GameManager.UnsafeInstance is not { profileID: > 0 } gm ||
            gm.profileID != _sessionSlot) return;
        _steelProtectedSlot = _sessionSlot;
        _steelWritesDrained = false;
        MonoBehaviourUtil.Instance.StartCoroutine(DrainSteelWrites(++_steelWriteFence));
    }

    private void ReleaseSteelWriteProtection() {
        _steelProtectedSlot = 0;
        _steelWriteFence++;
    }

    private void HoldSteelRuntime() {
        if (_leavingSteel) return;
        _steelFinishToken++;
        if (SteelRuntimeSlotActive) ProtectSteelSlotWrites();
        if (UIManager.instance?.uiState == UIState.PAUSED) PauseManager.ImmediateUnpauseIfPaused();
        _steelHeld = true;
        UpdateRuntimeHold();
    }

    private IEnumerator DrainSteelWrites(int fence) {
        while (SaveDataUtility._runningSaveTask != null || SaveDataUtility._saveTaskQueue is { Count: > 0 } ||
               Volatile.Read(ref _pendingSaveEncodings) != 0) {
            if (fence != _steelWriteFence) yield break;
            yield return null;
        }

        // The byte callback can enqueue a final restore-point write on the save worker.
        var drained = 0;
        SaveDataUtility.AddTaskToAsyncQueue(() => Volatile.Write(ref drained, 1));
        while (Volatile.Read(ref drained) == 0) {
            if (fence != _steelWriteFence) yield break;
            yield return null;
        }
        if (fence == _steelWriteFence) _steelWritesDrained = true;
    }

    private void FinishSteelRuntime(bool acceptDeath) {
        var token = ++_steelFinishToken;
        if (_steelProtectedSlot == 0 || _steelWritesDrained) {
            ReleaseSteelDecision(acceptDeath);
            return;
        }
        MonoBehaviourUtil.Instance.StartCoroutine(WaitForWrites());

        IEnumerator WaitForWrites() {
            while (!_steelWritesDrained) {
                if (token != _steelFinishToken) yield break;
                yield return null;
            }
            if (token == _steelFinishToken) ReleaseSteelDecision(acceptDeath);
        }
    }

    private void ReleaseSteelDecision(bool acceptDeath) {
        var gate = _steelDeath;
        var hero = _steelHero;
        var wipe = _steelTeamWipe;
        var rescueKey = _steelRescueKey;
        var canFinish = acceptDeath && hero != null && HeroController.UnsafeInstance == hero &&
                        global::GameManager.UnsafeInstance?.profileID == _steelProtectedSlot;
        _steelHero = null;
        _steelTeamWipe = null;
        _steelRescueKey = 0;
        ReleaseSteelWriteProtection();
        _steelHeld = false;
        _leavingSteel = false;
        UpdateRuntimeHold();
        try {
            if (canFinish && gate?.Confirm() is { } death) {
                if (wipe != null) {
                    SendToMembers(wipe);
                    RemoveRescueTargets(false);
                    _waitingMembers.Clear();
                } else {
                    EventHooks.AnnounceHeroDeath(false, _steelFrost);
                    TellNobodyIsComing(lethal: true);
                }
                MonoBehaviourUtil.Instance.StartCoroutine(death);
            } else {
                gate?.Cancel();
            }
            if (rescueKey != 0 && _netClient.IsConnected) {
                SendToMembers(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.RescueEnd, Key = rescueKey });
            }
        } finally {
            _steelDeath = null;
        }
    }

    internal void LeaveSteelWithoutSaving() {
        if (!SteelCanLeave || _leavingSteel || _steelProtectedSlot <= 0 ||
            global::GameManager.UnsafeInstance is not { } gm) return;
        _leavingSteel = true;
        _uiManager.LeaveTheGame();
        _steelHeld = false;
        UnholdQuickRuntime();
        gm.ReturnToMainMenuNoSave();
    }
}
