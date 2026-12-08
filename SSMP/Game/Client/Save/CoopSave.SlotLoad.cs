using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MonoMod.RuntimeDetour;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private sealed class SlotLoad {
        public string Player { get; set; } = "";
        public long Generation { get; set; }
        public JObject? HostGame { get; set; }
        public bool CapturedHostFields { get; set; }
        public QuickMember? Anchor { get; set; }
    }

    private const string SlotEntryProperty = "ssmpJoiningPosition";
    private Hook? _slotEntranceHook;
    private QuickSaveRecord? _hostEntry;
    private QuickMember? _startingAnchor;
    private long _startingGeneration;
    private bool _restoreStartingFields;
    private HeroController? _startingHero;

    private SlotLoad? GetJoiningAnchor(ushort id) {
        if (_hostEntry is not { } anchor || _everChecked || !_playerData.TryGetValue(id, out var player) ||
            SlotContinuation.ForTeam(anchor, _playerData.Values.Select(p => p.SaveKey).Append(LocalKey), false) == null ||
            ReadUnifiedAnchor(QuickSlot)?.SavedUtc != anchor.SavedUtc) return null;
        return new SlotLoad { Anchor = DecodeAnchor(anchor, player.SaveKey), Generation = anchor.SavedUtc.Ticks };
    }

    private void ClearSlotEntry() {
        if (_startingHero != null) _startingHero.preHeroInPosition -= PlaceStartingHero;
        _startingHero = null;
        _startingAnchor = null;
        _startingGeneration = 0;
        _restoreStartingFields = false;
        _hostEntry = null;
    }

    private bool BeginSlotEntry(global::GameManager gm) {
        if (_startingAnchor is not { } member || member.Slot != gm.profileID || !_netClient.IsConnected ||
            gm.hero_ctrl == null) return false;
        _startingHero = gm.hero_ctrl;
        _startingHero.preHeroInPosition += PlaceStartingHero;
        RestoreAnchorLayout(member);
        gm.needFirstFadeIn = false;
        gm.RespawningHero = false;
        gm.BeginSceneTransition(new QuickSceneLoadInfo(gm) {
            SceneName = member.Scene, EntryGateName = "dreamGate", PreventCameraFadeOut = true,
            WaitForSceneTransitionCameraFade = false, AlwaysUnloadUnusedAssets = true, IsFirstLevelForPlayer = true,
            Visualization = (global::GameManager.SceneLoadVisualizations) 1
        });
        return true;
    }

    private void PositionStartingHero(Action<global::GameManager> orig, global::GameManager gm) {
        if (_startingHero == null || _startingHero != gm.hero_ctrl || !IsAnchorEntrance(gm, _startingAnchor)) {
            orig(gm);
            return;
        }
        PlaceAtAnchor(_startingHero, _startingAnchor!);
    }

    private static bool IsAnchorEntrance(global::GameManager gm, QuickMember? member) =>
        member != null && gm.profileID == member.Slot && gm.GetEntryGateName() == "dreamGate" &&
        SceneUtil.GetCurrentSceneName() == member.Scene;

    private void PlaceStartingHero(bool _) {
        var hero = _startingHero;
        var member = _startingAnchor;
        if (hero != null) hero.preHeroInPosition -= PlaceStartingHero;
        _startingHero = null;
        _startingAnchor = null;
        var gm = global::GameManager.UnsafeInstance;
        if (hero != null && gm != null && IsAnchorEntrance(gm, member)) PlaceAtAnchor(hero, member!);
    }

    private delegate void GetGameWake(global::GameManager game, out string scene, out string gate);
    private static readonly GetGameWake ResolveGameWake = (GetGameWake) typeof(global::GameManager)
        .GetMethod("GetRespawnInfo", InstanceFlags)!.CreateDelegate(typeof(GetGameWake));

    private static (string Scene, string Gate) ResolveSlotWake(SaveGameData save) {
        var gm = global::GameManager.instance;
        var previous = gm.playerData;
        try {
            gm.playerData = save.playerData;
            ResolveGameWake(gm, out var scene, out var gate);
            return (scene, gate);
        } finally {
            gm.playerData = previous;
        }
    }

    private QuickSaveRecord? ReadMatchingAnchor(int slot, IEnumerable<string> keys) {
        try {
            return SlotContinuation.ForTeam(ReadUnifiedAnchor(slot), keys, SteelPending);
        } catch (Exception ex) when (!SteelPending && ex is InvalidDataException or FormatException) {
            Logger.Warn($"Cannot use the saved position for slot {slot}: {ex.Message}");
            return null;
        }
    }

    private static SaveGameData ReadGameData(JObject game) =>
        SaveDataUtility.DeserializeSaveData<SaveGameData>(game.ToString(Formatting.None));

    private const string ActOpening = "Opening_Sequence_Act3";

    private static string ResumeScene(SaveGameData data, QuickSaveRecord? anchor) =>
        data.playerData.IsAct3IntroQueued ? ActOpening : anchor?.Scene ?? ResolveSlotWake(data).Scene;

    private QuickSaveLocation? DescribeUnifiedLoad(int slot, IEnumerable<string> keys) {
        var host = ReadUnifiedGame(slot);
        if (host == null) return null;
        var scene = ResumeScene(ReadGameData(host), ReadMatchingAnchor(slot, keys));
        var ticks = GetUnifiedStamp(slot).Written;
        return ticks > 0 ? new QuickSaveLocation(scene, new DateTime(ticks, DateTimeKind.Utc)) : null;
    }

    private QuickSaveRecord? PrepareUnifiedLoad(int slot, IReadOnlyCollection<string> keys) {
        var host = ReadUnifiedGame(slot);
        if (host == null) return null;
        var anchor = ReadMatchingAnchor(slot, keys);
        var scene = ResumeScene(ReadGameData(host), anchor);
        if (scene == ActOpening) anchor = null;
        var players = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var key in keys) {
            var load = new SlotLoad { Player = key, HostGame = host, Generation = anchor?.SavedUtc.Ticks ?? 0 };
            if (anchor != null) {
                var member = DecodeAnchor(anchor, key);
                load.Anchor = member;
                load.CapturedHostFields = JToken.DeepEquals(member.Game, host);
                if (key == LocalKey || load.CapturedHostFields) member.Game = null;
            }
            players.Add(key, QuickSaveTransfer.Pack(JsonConvert.SerializeObject(load)));
        }
        return new QuickSaveRecord(scene, new DateTime(GetUnifiedStamp(slot).Written, DateTimeKind.Utc), players);
    }

    private static QuickMember DecodeAnchor(QuickSaveRecord record, string player) {
        var member = JsonConvert.DeserializeObject<QuickMember>(QuickSaveTransfer.Unpack(record.Players[player]));
        if (member == null || member.Player != player || member.Scene != record.Scene || !ValidAnchor(member)) {
            throw new InvalidDataException(Lang.Pick("Invalid saved player position.", "存档中玩家的位置无效。"));
        }
        return member;
    }

    private static bool ValidAnchor(QuickMember member) =>
        member.Version == 1 && member.Slot > 0 && !IsSceneWithoutRoom(member.Scene) &&
        !float.IsNaN(member.X) && !float.IsInfinity(member.X) && !float.IsNaN(member.Y) && !float.IsInfinity(member.Y) &&
        member.Marker != null && member.Game?["playerData"] is JObject && member.Game["sceneData"] is JObject &&
        member.Transient != null &&
        (!IsLayoutScene(member.Scene) || member.Layout is { Rolls: not null, Doors: not null, Decider.Length: > 0 });

    private JObject MergeSlotProgress(JObject host, JObject own) {
        var rules = GetHostSyncData() ?? throw new InvalidDataException("Missing co-op save rules.");
        var (version, revision) = GetGameSaveVersion();
        return CoopHostSync.Merge(host, own, rules, out _, version, revision) ??
               throw new InvalidDataException(Lang.Pick("The saves cannot be aligned.", "当前存档无法对齐。"));
    }

    private (QuickMember Member, SaveGameData Game, string? RespawnGate) ResolveSlotLoad(string json, string scene) {
        var load = JsonConvert.DeserializeObject<SlotLoad>(json);
        if (load?.Anchor is { Game: null } same && (QuickIsHost || load.CapturedHostFields)) same.Game = load.HostGame;
        if (load?.HostGame?["playerData"] is not JObject || load.HostGame["sceneData"] is not JObject ||
            load.Player != LocalKey || load.Anchor != null && (load.Anchor.Player != LocalKey ||
                load.Anchor.Slot != _sessionSlot || load.Anchor.Scene != scene || !ValidAnchor(load.Anchor))) {
            throw new InvalidDataException(Lang.Pick("The save does not match this player or slot.", "存档与当前玩家或槽位不符。"));
        }

        var anchor = load.Anchor;
        var local = QuickIsHost ? load.HostGame : anchor != null
            ? SlotContinuation.MemberProgress(_sessionSlot, anchor.Slot, LocalKey, anchor.Player, GetCurrentMarker() != null,
                ReadUnifiedGame(_sessionSlot), anchor.Game!, TryReadUnifiedProgress(_sessionSlot, load.Generation))
            : ReadUnifiedGame(_sessionSlot);
        if (local == null) throw new InvalidDataException(Lang.Pick("The local save is missing.", "缺少队员的本地存档。"));
        var game = QuickIsHost ? local : MergeSlotProgress(load.HostGame, local);
        var data = ReadGameData(game);
        if (data?.playerData == null || data.sceneData == null || data.playerData.health <= 0) {
            throw new InvalidDataException(Lang.Pick("The save is incomplete.", "存档不完整。"));
        }

        if (anchor == null) {
            var wake = scene == ActOpening ? (Scene: ActOpening, Gate: "") : ResolveSlotWake(data);
            return (new QuickMember { Slot = _sessionSlot, Scene = wake.Scene, Marker = GetCurrentMarker() },
                data, wake.Gate);
        }

        if (QuickIsHost ? load.CapturedHostFields : JToken.DeepEquals(local, anchor.Game)) RestoreAnchorFields(data.playerData, anchor);
        else anchor.Marker = GetCurrentMarker();
        data.playerData.atBench = false;
        return (anchor, data, null);
    }

    private static void RestoreAnchorFields(PlayerData data, QuickMember member) {
        foreach (var field in QuickTransientFields) {
            if (member.Transient == null || !member.Transient.TryGetValue(field.Name, out var token)) {
                throw new InvalidDataException(Lang.Pick("The save is incomplete.", "存档不完整。"));
            }
            field.SetValue(data, token.ToObject(field.FieldType));
        }
    }

    private static void PlaceAtAnchor(HeroController hero, QuickMember member) {
        var position = new Vector3(member.X, member.Y, hero.transform.position.z);
        hero.rb2d.position = position;
        hero.transform.position = position;
        hero.rb2d.linearVelocity = Vector2.zero;
        if (member.FacingRight) hero.FaceRight();
        else hero.FaceLeft();
        hero.EnableRenderer();
    }

    private void RestoreAnchorLayout(QuickMember member) {
        if (member.Layout is not { } layout) return;
        var saved = new LayoutRecord(member.Scene, layout.Decider);
        foreach (var roll in layout.Rolls) saved.Rolls.Add(roll.Key, roll.Value);
        foreach (var door in layout.Doors) saved.Doors.Add(door.Key, door.Value);
        _layouts[member.Scene] = saved;
        if (layout.Taken != null) _takenDoors[member.Scene] = layout.Taken;
    }
}
