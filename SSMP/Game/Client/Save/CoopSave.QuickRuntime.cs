using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private sealed class QuickMember {
        public int Version { get; set; }
        public int Slot { get; set; }
        public string Player { get; set; } = "";
        public string Scene { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public bool FacingRight { get; set; }
        public JObject? Transient { get; set; }
        public QuickLayout? Layout { get; set; }
        public string[] SettledGifts { get; set; } = [];
        public CoopSaveMarker? Marker { get; set; }
        public JObject? Game { get; set; }
    }

    private sealed record QuickLayout(string Decider, Dictionary<string, List<int>> Rolls,
        Dictionary<string, LayoutDoor> Doors, Dictionary<string, TakenDoor>? Taken);

    private sealed class QuickRestore {
        public QuickMember Member { get; }
        public SaveGameData Data { get; }
        public bool Released;
        public bool Committed;

        public QuickRestore(QuickMember member, SaveGameData data) {
            Member = member;
            Data = data;
        }
    }

    private sealed class QuickSceneLoadInfo(global::GameManager manager) : global::GameManager.SceneLoadInfo {
        public bool FadeRequested { get; private set; }

        public override void NotifyFinished() {
            manager.FadeSceneIn();
            FadeRequested = true;
        }
    }

    private string? _quickFightScene;
    private QuickRestore? _quickRuntime;
    private HeroController? _quickInputOwner;
    private string? _quickFrozenScene;
    private static readonly FieldInfo[] QuickPlayerFields = SaveFields(typeof(PlayerData));
    private static readonly FieldInfo[] QuickTransientFields = typeof(PlayerData).GetFields(InstanceFlags)
        .Where(f => f.IsNotSerialized && !f.IsInitOnly && (f.FieldType.IsPrimitive || f.FieldType == typeof(string) ||
            f.Name == "toolAmountsOverride")).ToArray();
    private static readonly FieldInfo[] QuickSceneFields = SaveFields(typeof(SceneData));

    private static FieldInfo[] SaveFields(Type type) =>
        type.GetFields(InstanceFlags).Where(f => !f.IsInitOnly && !f.IsNotSerialized && f.DeclaringType == type)
            .ToArray();

    private bool _quickHeld;
    private bool _steelHeld;
    private bool _runtimeHeld;

    private void HoldQuickRuntime() {
        _quickHeld = true;
        UpdateRuntimeHold();
    }

    private void UnholdQuickRuntime() {
        _quickHeld = false;
        UpdateRuntimeHold();
    }

    private void UpdateRuntimeHold() {
        var finishingReleasedLoad = _quickRuntime is { Committed: true, Released: true };
        var hold = _quickHeld || (_steelHeld && !finishingReleasedLoad);
        if (_runtimeHeld == hold) return;
        _runtimeHeld = hold;
        if (!hold) {
            PauseManager.ReleaseQuickTime();
            if (_quickInputOwner != null && !_quickInputOwner.cState.dead && !_quickInputOwner.controlReqlinquished) {
                _quickInputOwner.AcceptInput();
            }
            _quickInputOwner = null;
            return;
        }
        var hero = HeroController.UnsafeInstance;
        if (hero != null && hero.CanInput()) {
            _quickInputOwner = hero;
            hero.IgnoreInputWithoutReset();
        }
        PauseManager.HoldQuickTime();
    }

    private void FreezeQuickMember(string scene) {
        var gm = global::GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (gm == null || hero == null || gm.profileID != _sessionSlot || _sessionSlot < 1 ||
            GetCurrentMarker() == null || GetHostSaveWait() != HostSaveWait.None ||
            IsSceneWithoutRoom(scene) || SceneUtil.GetCurrentSceneName() != scene) {
            throw new InvalidOperationException(Lang.Pick("Wait for everyone to enter the same room.", "请等全队进入同一个房间。"));
        }
        if (_quickFightScene == scene || IsInBossFight() || hero.cState.dead || _rescue != null) {
            throw new InvalidOperationException(Lang.Pick("Save outside the boss fight with everyone standing.", "请在 Boss 战外、全员存活时存档。"));
        }
        if (UIManager.instance?.uiState == UIState.PAUSED) PauseManager.ImmediateUnpauseIfPaused();
        if (_held || !hero.CanInspect() || hero.controlReqlinquished || PlayerData.instance.disablePause ||
            Mathf.Abs(hero.rb2d.linearVelocity.x) > 0.1f || Mathf.Abs(hero.rb2d.linearVelocity.y) > 0.1f) {
            throw new InvalidOperationException(Lang.Pick("Stand still on safe ground to save.", "请站稳并恢复角色控制后再存档。"));
        }
        if (IsLayoutScene(scene) && !_layouts.ContainsKey(scene)) {
            throw new InvalidOperationException(Lang.Pick("Wait for the maze room to finish loading.", "请等迷宫房间生成完毕。"));
        }
        if (_savingLoan || _loanSnapshotDirty || CurrencyIsSettling || _askedLoans.Count != 0 ||
            _incomingLoans.Count != 0 || _loanWallet?.Accounts.Values.Any(a => a.Pending != null) == true) {
            throw new InvalidOperationException(Lang.Pick("Wait for the rosary transfer to finish.", "请等念珠结算结束。"));
        }

        HoldQuickRuntime();
        _quickFrozenScene = scene;
    }

    private string CaptureQuickMember(string scene) {
        var gm = global::GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (_quickFrozenScene != scene || SceneUtil.GetCurrentSceneName() != scene || gm == null ||
            hero == null || gm.profileID != _sessionSlot || GetCurrentMarker() is not { } marker ||
            GetHostSaveWait() != HostSaveWait.None || _rescue != null || hero.cState.dead || gm.playerData.health <= 0) {
            throw new InvalidOperationException(Lang.Pick("The room changed while saving. Try again.", "房间状态已变化，请重新快速存档。"));
        }
        try {
            var position = hero.transform.position;
            QuickLayout? layout = null;
            if (_layouts.TryGetValue(scene, out var savedLayout)) {
                _takenDoors.TryGetValue(scene, out var taken);
                layout = new QuickLayout(savedLayout.DeciderKey, savedLayout.Rolls, savedLayout.Doors, taken);
            }
            var transient = new JObject();
            foreach (var field in QuickTransientFields) {
                var value = field.GetValue(gm.playerData);
                transient[field.Name] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            }
            return JsonConvert.SerializeObject(new QuickMember {
                Version = 1, Player = LocalKey, Slot = _sessionSlot, Scene = scene,
                X = position.x, Y = position.y, FacingRight = hero.cState.facingRight,
                Transient = transient, Layout = layout, Marker = marker, SettledGifts = _settledTalkGifts.ToArray(),
                Game = JObject.Parse(TakeHostSave())
            });
        } catch {
            UnholdQuickRuntime();
            throw;
        }
    }

    private void PrepareQuickRestore(string json, string scene) {
        var gm = global::GameManager.UnsafeInstance;
        if (_quickRuntime != null || gm == null || gm.profileID != _sessionSlot || _sessionSlot <= 0 ||
            HeroController.UnsafeInstance == null || GetCurrentMarker() == null || IsSceneWithoutRoom(scene)) {
            throw new InvalidOperationException(Lang.Pick("Load the matching co-op slot first.", "请先进入对应的联机档位。"));
        }
        var member = JsonConvert.DeserializeObject<QuickMember>(json);
        if (member?.Version != 1 || member.Slot != _sessionSlot || member.Player != LocalKey ||
            member.Scene != scene || member.Marker == null || float.IsNaN(member.X) || float.IsInfinity(member.X) ||
            float.IsNaN(member.Y) || float.IsInfinity(member.Y) || member.Game?["playerData"] is not JObject ||
            member.Game["sceneData"] is not JObject || member.Transient == null ||
            IsLayoutScene(scene) && member.Layout is not { Rolls: not null, Doors: not null, Decider.Length: > 0 }) {
            throw new InvalidOperationException(Lang.Pick("This quick save does not match your player or slot.", "快速档与当前角色或档位不匹配。"));
        }
        var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(member.Game.ToString(Formatting.None));
        if (data?.playerData == null || data.sceneData == null || data.playerData.health <= 0) {
            throw new InvalidOperationException(Lang.Pick("The quick save is incomplete.", "快速档不完整。"));
        }

        if (_steelProtectedSlot > 0 && data.playerData.permadeathMode != gm.playerData.permadeathMode) {
            throw new InvalidOperationException(Lang.Pick("The checkpoint was saved in a different mode.", "这个快速档与当前存档的游戏模式不同。"));
        }
        foreach (var field in QuickTransientFields) {
            if (!member.Transient.TryGetValue(field.Name, out var token)) {
                throw new InvalidOperationException(Lang.Pick("The quick save is incomplete.", "快速档不完整。"));
            }
            field.SetValue(data.playerData, token.ToObject(field.FieldType));
        }

        if (UIManager.instance?.uiState == UIState.PAUSED) PauseManager.ImmediateUnpauseIfPaused();
        _quickRuntime = new QuickRestore(member, data);
        HoldQuickRuntime();
    }

    private void CommitQuickRestore(Action<bool> done) {
        var restore = _quickRuntime ?? throw new InvalidOperationException("No prepared quick save.");
        if (restore.Committed) return;
        restore.Committed = true;
        _steelHeld = false;
        UnholdQuickRuntime();
        var routine = ReloadQuickScene(restore);
        MonoBehaviourUtil.Instance.StartCoroutine(Run());

        IEnumerator Run() {
            var success = false;
            try {
                while (true) {
                    object? next;
                    try {
                        if (!routine.MoveNext()) {
                            success = true;
                            break;
                        }
                        next = routine.Current;
                    } catch (Exception ex) {
                        Logger.Error($"Could not restore the quick save: {ex}");
                        break;
                    }
                    yield return next;
                }
            } finally {
                (routine as IDisposable)?.Dispose();
                restore.Committed = false;
                if (restore.Released) {
                    if (ReferenceEquals(_quickRuntime, restore)) _quickRuntime = null;
                    UpdateRuntimeHold();
                } else if (success) HoldQuickRuntime();
                done(success);
            }
        }
    }

    private IEnumerator ReloadQuickScene(QuickRestore restore) {
        var gm = global::GameManager.instance;
        var member = restore.Member;
        var originalPlayer = gm.playerData;
        bool SameSlot() => gm != null && gm.profileID == member.Slot && _sessionSlot == member.Slot &&
            ReferenceEquals(originalPlayer, gm.playerData);
        bool StillActive() => SameSlot() && !restore.Released && _netClient.IsConnected;
        bool InLoadedRoom() => SameSlot() && gm == global::GameManager.UnsafeInstance &&
            !gm.IsInSceneTransition && SceneUtil.GetCurrentSceneName() == member.Scene;
        if (_rescue is { Outcome: RescueOutcome.Waiting } lying) lying.Outcome = RescueOutcome.Rescued;
        var deadline = Time.realtimeSinceStartup + 45f;
        while (gm.IsInSceneTransition || IsGameSaving() || _rescue != null ||
               HeroController.UnsafeInstance is not { } ready || ready.cState.dead || ready.cState.hazardDeath ||
               ready.cState.hazardRespawning) {
            if (Time.realtimeSinceStartup >= deadline || !StillActive()) {
                throw new InvalidOperationException("The current respawn or scene did not finish.");
            }
            yield return null;
        }

        if (!StillActive()) throw new InvalidOperationException("Quick load cancelled before scene transition.");
        var hero = HeroController.instance;
        var installed = false;
        var positioned = false;
        Exception? installError = null;
        void Install() {
            gm.NextSceneWillActivate -= Install;
            try {
                if (!StillActive()) throw new InvalidOperationException("The quick-load slot is no longer active.");
                ClearQuickWorldState();
                // The outgoing room has saved its objects. Install the checkpoint before the new room reads them.
                // Keep the singletons themselves: the hero and persistent HUD objects still refer to them.
                foreach (var field in QuickPlayerFields) field.SetValue(gm.playerData, field.GetValue(restore.Data.playerData));
                foreach (var field in QuickSceneFields) field.SetValue(gm.sceneData, field.GetValue(restore.Data.sceneData));
                foreach (var field in QuickTransientFields) field.SetValue(gm.playerData, field.GetValue(restore.Data.playerData));
                GetMarkers().Slots[GetSlotKey(member.Slot)] = member.Marker!;
                _settledTalkGifts.UnionWith(member.SettledGifts);
                _roundState = null;
                _agreedStoryValues = null;
                _sentWorldItems = GetWorldItems();
                foreach (var (scene, id) in _sentWorldItems) _knownWorldItems.Add(GetItemKey(scene, id));
                _sentWishEntries = GetWishEntries();
                foreach (var (name, value) in _sentWishEntries) RememberWish(name, value);
                RememberStoryFlags();
                installed = true;
            } catch (Exception ex) {
                installError = ex;
            }
        }
        void Place(bool _) {
            if (!SameSlot() || HeroController.UnsafeInstance != hero || gm.GetEntryGateName() != "dreamGate" ||
                SceneUtil.GetCurrentSceneName() != member.Scene) return;
            var position = new Vector3(member.X, member.Y, hero.transform.position.z);
            hero.rb2d.position = position;
            hero.transform.position = position;
            hero.rb2d.linearVelocity = Vector2.zero;
            if (member.FacingRight) hero.FaceRight();
            else hero.FaceLeft();
            hero.EnableRenderer();
            positioned = true;
        }

        using var entry = new Hook(
            typeof(global::GameManager).GetMethod("PositionHeroAtSceneEntrance", InstanceFlags)!,
            new Action<Action<global::GameManager>, global::GameManager>((orig, self) => {
                if (self == gm && SameSlot() && SceneUtil.GetCurrentSceneName() == member.Scene &&
                    gm.GetEntryGateName() == "dreamGate") {
                    hero.transform.position = new Vector3(member.X, member.Y, hero.transform.position.z);
                } else {
                    orig(self);
                }
            }));
        gm.NextSceneWillActivate += Install;
        hero.preHeroInPosition += Place;
        try {
            ResetRoomLayouts();
            ForgetLocalLayout();
            if (member.Layout is { } layout) {
                var saved = new LayoutRecord(member.Scene, layout.Decider);
                foreach (var roll in layout.Rolls) saved.Rolls.Add(roll.Key, roll.Value);
                foreach (var door in layout.Doors) saved.Doors.Add(door.Key, door.Value);
                _layouts[member.Scene] = saved;
                if (layout.Taken != null) _takenDoors[member.Scene] = layout.Taken;
            }
            var load = new QuickSceneLoadInfo(gm) {
                SceneName = member.Scene, EntryGateName = "dreamGate", WaitForSceneTransitionCameraFade = true
            };
            if (!BeginMove(hero, load)) {
                throw new InvalidOperationException("The game declined the quick-load scene transition.");
            }
            while (gm.IsInSceneTransition || !restore.Released && (!positioned || !gm.HasFinishedEnteringScene)) {
                if (Time.realtimeSinceStartup >= deadline || !SameSlot()) {
                    throw new TimeoutException("The quick-load scene did not become ready.");
                }
                yield return null;
            }

            if (load.FadeRequested && InLoadedRoom()) {
                var fadeDeadline = Time.realtimeSinceStartup + 2f;
                hero.AddInputBlocker(restore);
                try {
                    while (InLoadedRoom() && ScreenFaderUtils.GetColour().a > .001f) {
                        if (Time.realtimeSinceStartup >= fadeDeadline) {
                            ScreenFaderUtils.SetColour(Color.clear);
                            Logger.Warn($"Cleared the quick-load fade that did not finish in '{member.Scene}'.");
                            break;
                        }
                        yield return null;
                    }
                } finally {
                    if (hero != null) hero.RemoveInputBlocker(restore);
                }
            }

            if (installError != null) throw installError;
            if (!installed || !load.FadeRequested || !InLoadedRoom() || !StillActive()) {
                throw new InvalidOperationException("The quick load was cancelled.");
            }
            ToolItemManager.SendEquippedChangedEvent(true);
            EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
            EventRegister.SendEvent(EventRegisterEvents.UpdateBlueHealth);
            CurrencyCounter.RefreshStartCount(CurrencyType.Money);
            CurrencyCounter.RefreshStartCount(CurrencyType.Shard);
            SaveMarkers();
            Logger.Info($"Quick load entered '{member.Scene}' and restored the screen.");
        } finally {
            gm.NextSceneWillActivate -= Install;
            hero.preHeroInPosition -= Place;
        }
    }

    private void ClearQuickWorldState() {
        _worldStateSends.Clear();
        _mergedWishKeys.Clear();
        _giftedWishKeys.Clear();
        _flagSequences.Clear();
        _wishSequences.Clear();
        _heldBeastLocation = null;
        ResetWishProgress();
        ResetTrapdoors();
        ResetTollBenches();
        _updatesOutOfRoom.Clear();
        _questShopChanges.Clear();
        EndHeldStep(null, false);
        ResetWishConfirm();
        ResetCheckpointSession();
        ResetWorldChanges();
        ResetInteractionSession();
        ResetWishes();
        ResetStoryFlags();
        ResetWishTalk();
        ResetLifts();
        ResetDeliveries();
        ResetStoryItems();
        ResetRescue();
        ResetRaces();
        ResetPrisonCapture();
        ResetClothesGrab();
        ResetLoanWallet();
    }

    private void ReleaseQuickRuntime() {
        _netClient.UpdateManager.RestoringQuickWorld = false;
        _quickFrozenScene = null;
        if (_quickRuntime is { Committed: true } restore) restore.Released = true;
        else _quickRuntime = null;
        UnholdQuickRuntime();
    }
}
