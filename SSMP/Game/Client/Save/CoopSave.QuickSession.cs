using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private enum QuickPhase { Freezing, Capturing, Preparing, Applying }

    private sealed class QuickRound(ulong id, string scene, int slot, QuickPhase phase, ushort host, ulong steelCase = 0) {
        internal readonly ulong SteelCase = steelCase;
        internal readonly ulong Id = id;
        internal readonly string Scene = scene;
        internal readonly int Slot = slot;
        internal readonly ushort Host = host;
        internal QuickPhase Phase = phase;
        internal readonly Dictionary<ushort, string> Members = new();
        internal readonly Dictionary<string, byte[]> Snapshots = new(StringComparer.Ordinal);
        internal readonly Dictionary<ushort, QuickSaveTransfer> Receivers = new();
        internal readonly HashSet<ushort> Acknowledged = new();
        internal readonly Queue<QuickStream> Streams = new();
        internal long Allocated;
        internal DateTime SavedUtc;
        internal bool LocalReady;
        internal float Deadline = Time.realtimeSinceStartup + 90f;
        internal float NextSend;
        internal float NextHeartbeat;
        internal readonly float Expires = Time.realtimeSinceStartup + 1200f;
    }

    private sealed class QuickStream(ushort target, QuickAction action, byte[] packed) {
        internal readonly ushort Target = target;
        internal readonly QuickAction Action = action;
        internal readonly byte[] Packed = packed;
        internal readonly string Digest = QuickSaveTransfer.Digest(packed);
        internal int Index;
    }

    private QuickRound? _quick;
    private ulong _quickLastRound;
    private ulong _quickLastCatalog;
    private int _quickCatalogSlot = -1;
    private bool _quickSendCatalog = true;
    private QuickSaveLocation? _quickCurrent;
    private QuickSaveLocation? _quickPrevious;
    private (ushort Id, bool Previous, float Expires)? _quickRequest;
    private float _quickAskAgain;
    private float _quickNextCatalogRequest;

    internal Action? DisconnectQuickSession { get; set; }
    internal bool QuickIsHost => IsHosting?.Invoke() == true;
    internal bool QuickBusy => _quick != null;
    internal string QuickRequester { get; private set; } = "";
    internal event Action<string>? QuickNotice;
    internal string QuickSlotLabel(bool previous) => (previous ? _quickPrevious : _quickCurrent)?.Label ?? "";

    private static int QuickSlot => global::GameManager.instance != null ? global::GameManager.instance.profileID : -1;
    private static QuickSaveStore QuickStore(int slot) => new(
        GetSaveFolder() ?? throw new IOException(Lang.Pick("The save folder is unavailable.", "无法读取存档目录。")), slot
    );

    private void RefreshQuickCatalog(int slot, bool validate = false) {
        _quickSendCatalog = false;
        _quickCatalogSlot = slot;
        _quickCurrent = _quickPrevious = null;
        if (slot > 0 && GetSaveFolder() != null) {
            var store = QuickStore(slot);
            validate |= SteelPending || SteelProtectionEnabled();
            _quickCurrent = ReadQuickLocation(store, false, validate);
            _quickPrevious = ReadQuickLocation(store, true, validate);
        }
        var packet = QuickPacket(QuickAction.Catalog, CoopTargets.Everyone, NextQuickId(_quickLastCatalog));
        _quickLastCatalog = packet.Key;
        packet.Names = [_quickCurrent?.Scene ?? "", _quickCurrent?.UtcTicks ?? "",
            _quickPrevious?.Scene ?? "", _quickPrevious?.UtcTicks ?? ""];
        Send(packet);
    }

    private QuickSaveLocation? ReadQuickLocation(QuickSaveStore store, bool previous, bool validate) {
        try {
            if (validate && store.Exists(previous)) {
                var record = store.Read(previous);
                var members = SteelMembers().Select(p => p.SaveKey).Append(LocalKey);
                return new HashSet<string>(members, StringComparer.Ordinal).SetEquals(record.Players.Keys)
                    ? new QuickSaveLocation(record.Scene, record.SavedUtc) : null;
            }
            return store.Describe(previous) is { } entry ? new QuickSaveLocation(entry.Scene, entry.SavedUtc) : null;
        } catch (Exception e) {
            Logger.Warn("Cannot read quick save header: " + e.Message);
            return null;
        }
    }

    internal void QuickSaveNow() => StartQuickRound(false, false);

    internal void QuickLoadNow(bool previous) {
        if (SteelPending) return;
        if (QuickIsHost) {
            StartQuickRound(true, previous);
            return;
        }

        if (!_netClient.IsConnected || QuickBusy || Time.realtimeSinceStartup < _quickAskAgain) {
            return;
        }

        _quickAskAgain = Time.realtimeSinceStartup + 3f;
        var packet = QuickPacket(QuickAction.RequestLoad, CoopTargets.Everyone, 0);
        packet.Sequence = previous ? 1UL : 0UL;
        Send(packet);
        QuickNotice?.Invoke(Lang.Pick("Asked the host to load the checkpoint.", "已请求房主读取快速档。"));
    }

    internal void QuickAnswerRequest(bool accept) {
        if (!QuickIsHost || _quickRequest is not { } request) {
            return;
        }
        ClearQuickRequest();
        if (accept) {
            QuickLoadNow(request.Previous);
        } else {
            Send(QuickPacket(QuickAction.RequestDeclined, request.Id, 0));
        }
    }

    private void ClearQuickRequest() {
        _quickRequest = null;
        QuickRequester = "";
    }

    private static ulong NextQuickId(ulong previous) =>
        System.Math.Max((ulong) DateTime.UtcNow.Ticks, previous + 1);

    private static CoopSaveUpdate QuickPacket(QuickAction action, ushort target, ulong id) =>
        new() { Kind = CoopSaveUpdateKind.QuickSession, Key = id, TargetId = target, Part = (ushort) action };

    private void StartQuickRound(bool load, bool previous, ulong steelCase = 0) {
        if (!QuickIsHost || QuickBusy || SteelPending && (steelCase == 0 || steelCase != _steel!.Id)) {
            return;
        }

        try {
            if (!_netClient.IsConnected || QuickSlot <= 0 || _playerData.Count == 0) {
                throw new InvalidOperationException(Lang.Pick("Join a co-op game first.", "请先进入联机游戏。"));
            }

            var players = (steelCase == 0 ? _playerData.Values.AsEnumerable() : SteelMembers()).ToArray();
            var keys = new HashSet<string>(players.Select(p => p.SaveKey), StringComparer.Ordinal) { LocalKey };
            if (keys.Count != players.Length + 1 || keys.Contains("")) {
                throw new InvalidOperationException(Lang.Pick("The team identities are unavailable.", "无法识别全队成员。"));
            }

            var store = QuickStore(QuickSlot);
            if (load && !store.Exists(previous)) {
                throw new InvalidOperationException(Lang.Pick("There is no checkpoint in this slot.", "这个栏位还没有快速档。"));
            }
            var record = load ? store.Read(previous) : null;
            var scene = record?.Scene ?? SceneUtil.GetCurrentSceneName();
            if (record != null && !keys.SetEquals(record.Players.Keys)) {
                throw new InvalidOperationException(Lang.Pick(
                    "This checkpoint belongs to a different team.", "这个快速档的队员与当前房间不一致。"
                ));
            }
            if (!load && (!_checkedMembers.SetEquals(_playerData.Keys) || _playerData.Values.Any(p => p.Room != scene))) {
                throw new InvalidOperationException(Lang.Pick(
                    "Everyone must be ready in the same room.", "请等全队完成同步并进入同一房间。"
                ));
            }

            var round = _quick = new QuickRound(NextQuickId(_quickLastRound), scene, QuickSlot,
                load ? QuickPhase.Preparing : QuickPhase.Freezing, CoopTargets.Everyone, steelCase);
            _quickLastRound = round.Id;
            foreach (var member in players) {
                round.Members.Add(member.Id, member.SaveKey);
            }
            ClearQuickRequest();
            if (record == null) {
                FreezeQuickMember(scene);
                var packet = QuickPacket(QuickAction.Freeze, CoopTargets.Everyone, round.Id);
                packet.Scene = scene;
                Send(packet);
            } else {
                PrepareQuickRestore(QuickSaveTransfer.Unpack(record.Players[LocalKey]), scene);
                round.LocalReady = true;
                foreach (var member in round.Members) {
                    round.Streams.Enqueue(new QuickStream(member.Key, QuickAction.LoadPart, record.Players[member.Value]));
                }
                NotifyQuickReturn(scene);
            }
        } catch (Exception e) {
            FailQuick(e.Message);
        }
    }

    private void NotifyQuickReturn(string scene) {
        var area = QuickSaveLocation.Area(scene);
        QuickNotice?.Invoke(Lang.Pick($"Returning to {area}…", $"即将返回 {area}…"));
    }

    private void ReceiveQuick(ClientPlayerData sender, CoopSaveUpdate packet) {
        try {
            TakeQuick(sender, packet);
        } catch (Exception e) {
            FailQuick(e.Message);
        }
    }

    private void TakeQuick(ClientPlayerData sender, CoopSaveUpdate packet) {
        var action = (QuickAction) packet.Part;
        if (action is >= QuickAction.SteelDeath and <= QuickAction.SteelReceipt) {
            ReceiveSteel(sender, action, packet);
            return;
        }
        if (action == QuickAction.Catalog && !QuickIsHost && packet.Names.Count == 4 && packet.Key > _quickLastCatalog) {
            _quickHostKey = sender.SaveKey;
            _quickLastCatalog = packet.Key;
            _quickCurrent = QuickSaveLocation.FromWire(packet.Names[0], packet.Names[1]);
            _quickPrevious = QuickSaveLocation.FromWire(packet.Names[2], packet.Names[3]);
            return;
        }
        if (action == QuickAction.RequestCatalog && QuickIsHost) {
            _quickSendCatalog = true;
            return;
        }
        if (action == QuickAction.RequestLoad && QuickIsHost && !SteelPending && !QuickBusy && _quickRequest == null) {
            var previous = packet.Sequence == 1;
            var label = QuickSlotLabel(previous);
            if (label.Length == 0) {
                Send(QuickPacket(QuickAction.RequestDeclined, sender.Id, 0));
                return;
            }
            _quickRequest = (sender.Id, previous, Time.realtimeSinceStartup + 20f);
            QuickRequester = sender.Username + " · " + label;
            QuickNotice?.Invoke(Lang.Pick($"{sender.Username} requests a reload.", $"{sender.Username} 请求读档。"));
            return;
        }
        if (action == QuickAction.RequestDeclined && !QuickIsHost) {
            QuickNotice?.Invoke(Lang.Pick("Reload request declined.", "读档请求已被拒绝。"));
            return;
        }

        if (!QuickIsHost && packet.Key > _quickLastRound &&
            action is QuickAction.Freeze or QuickAction.LoadPart or QuickAction.Abort) {
            if (action != QuickAction.Abort && (SteelPending
                    ? action != QuickAction.LoadPart || _steel!.Id == 0 || _steel.HostKey != sender.SaveKey ||
                        !ulong.TryParse(packet.StateName, out var guard) || guard != _steel.Id
                    : packet.StateName.Length != 0)) return;
            if (_quick is { } older) {
                if (older.Host != sender.Id || older.Phase == QuickPhase.Applying && !older.LocalReady) {
                    return;
                }
                _quick = null;
                ReleaseQuickRuntime();
                if (older.Phase == QuickPhase.Applying) {
                    _netClient.UpdateManager.SetSceneResyncRequest();
                }
            }
            _quickLastRound = packet.Key;
            if (action == QuickAction.Abort) {
                return;
            }

            var phase = action == QuickAction.Freeze ? QuickPhase.Freezing : QuickPhase.Preparing;
            _quick = new QuickRound(packet.Key, packet.Scene, QuickSlot, phase, sender.Id, _steel?.Id ?? 0);
            if (phase == QuickPhase.Freezing) {
                if (!_checkedMembers.Contains(sender.Id) || SceneUtil.GetCurrentSceneName() != packet.Scene) {
                    throw new InvalidOperationException(Lang.Pick("The team changed rooms.", "队员正在换房间。"));
                }
                FreezeQuickMember(packet.Scene);
                Send(QuickPacket(QuickAction.Frozen, sender.Id, packet.Key));
                return;
            }
            NotifyQuickReturn(packet.Scene);
        }

        var round = _quick;
        if (round == null || packet.Key != round.Id ||
            (QuickIsHost ? !round.Members.ContainsKey(sender.Id) : round.Host != sender.Id)) {
            return;
        }
        if (QuickIsHost && !QuickTeamMatches(round)) {
            FailQuick(Lang.Pick("The team changed.", "房间成员已变更。"));
            return;
        }

        switch (action) {
            case QuickAction.Waiting when !QuickIsHost:
                round.Deadline = Time.realtimeSinceStartup + 90f;
                break;
            case QuickAction.Frozen when QuickIsHost && round.Phase == QuickPhase.Freezing:
                if (round.Acknowledged.Add(sender.Id) && round.Acknowledged.Count == round.Members.Count) {
                    round.Phase = QuickPhase.Capturing;
                    round.Snapshots.Add(LocalKey, QuickSaveTransfer.Pack(CaptureQuickMember(round.Scene)));
                    round.Allocated = round.Snapshots[LocalKey].Length;
                    Send(QuickPacket(QuickAction.Capture, CoopTargets.Everyone, round.Id));
                }
                break;
            case QuickAction.Capture when !QuickIsHost && round.Phase == QuickPhase.Freezing:
                round.Phase = QuickPhase.Capturing;
                var data = QuickSaveTransfer.Pack(CaptureQuickMember(round.Scene));
                round.Streams.Enqueue(new QuickStream(sender.Id, QuickAction.CapturedPart, data));
                break;
            case QuickAction.CapturedPart when QuickIsHost && round.Phase == QuickPhase.Capturing:
                if (!round.Snapshots.ContainsKey(sender.SaveKey) && ReceiveQuickPart(round, sender.Id, packet) is { } saved) {
                    round.Snapshots.Add(sender.SaveKey, saved);
                    if (round.Snapshots.Count == round.Members.Count + 1) {
                        round.SavedUtc = DateTime.UtcNow;
                        var record = new QuickSaveRecord(round.Scene, round.SavedUtc, round.Snapshots);
                        QuickStore(round.Slot).Write(record);
                        _quickSendCatalog = true;
                        CompleteQuickRound(round);
                    }
                }
                break;
            case QuickAction.LoadPart when !QuickIsHost && round.Phase == QuickPhase.Preparing && !round.LocalReady:
                if (ReceiveQuickPart(round, sender.Id, packet) is { } packed) {
                    PrepareQuickRestore(QuickSaveTransfer.Unpack(packed), round.Scene);
                    round.LocalReady = true;
                    Send(QuickPacket(QuickAction.Prepared, round.Host, round.Id));
                }
                break;
            case QuickAction.Prepared when QuickIsHost && round.Phase == QuickPhase.Preparing:
                if (round.Acknowledged.Add(sender.Id) && round.Acknowledged.Count == round.Members.Count) {
                    Send(QuickPacket(QuickAction.Commit, CoopTargets.Everyone, round.Id));
                    ApplyQuickRound(round);
                }
                break;
            case QuickAction.Commit when !QuickIsHost && round.Phase == QuickPhase.Preparing && round.LocalReady:
                ApplyQuickRound(round);
                break;
            case QuickAction.Loaded when QuickIsHost && round.Phase == QuickPhase.Applying:
                round.Acknowledged.Add(sender.Id);
                TryCompleteQuickLoad(round);
                break;
            case QuickAction.Complete when !QuickIsHost && (round.Phase == QuickPhase.Capturing ||
                    round.Phase == QuickPhase.Applying && round.LocalReady):
                if (round.Phase == QuickPhase.Capturing) {
                    round.SavedUtc = new DateTime(checked((long) packet.Sequence), DateTimeKind.Utc);
                }
                ReleaseQuickRound(round);
                break;
            case QuickAction.Fail when QuickIsHost:
                FailQuick(sender.Username + " · " + packet.StateName);
                break;
            case QuickAction.Abort when !QuickIsHost:
                StopQuickRound(packet.StateName, round.Phase == QuickPhase.Applying || packet.Sequence == 1);
                break;
        }
    }

    private static byte[]? ReceiveQuickPart(QuickRound round, ushort sender, CoopSaveUpdate part) {
        if (part.Scene != round.Scene || part.Amounts.Count != 1) {
            throw new InvalidDataException("Invalid quick save part header");
        }
        var length = part.Amounts[0];
        if (!round.Receivers.TryGetValue(sender, out var receiver)) {
            round.Allocated += length;
            if (round.Allocated > 64L * 1024 * 1024) {
                throw new InvalidDataException("Team quick save is too large");
            }
            round.Receivers[sender] = receiver = new QuickSaveTransfer(length, part.ObjectPath);
        }
        var complete = receiver.Accept(length, part.ObjectPath, part.Sequence, part.Bytes);
        if (complete != null) {
            round.Receivers.Remove(sender);
        }
        round.Deadline = Time.realtimeSinceStartup + 90f;
        return complete;
    }

    private void ApplyQuickRound(QuickRound round) {
        if (round.SteelCase != 0 && _steel != null) _steel.Applied = true;
        round.Phase = QuickPhase.Applying;
        round.Acknowledged.Clear();
        round.LocalReady = false;
        round.Deadline = Time.realtimeSinceStartup + 90f;
        _netClient.BeginQuickEpoch(round.Id, round.Members.Keys);
        CommitQuickRestore(ok => {
            if (_quick != round) {
                return;
            }
            if (!ok) {
                FailQuick(Lang.Pick("Could not restore the checkpoint.", "无法恢复快速档。"));
                return;
            }
            round.LocalReady = true;
            if (round.SteelCase != 0 && _steel != null) _steel.LocalLoaded = round.Id;
            if (QuickIsHost) {
                TryCompleteQuickLoad(round);
            } else {
                Send(QuickPacket(QuickAction.Loaded, round.Host, round.Id));
            }
        });
    }

    private void TryCompleteQuickLoad(QuickRound round) {
        if (round.LocalReady && round.Acknowledged.Count == round.Members.Count) {
            CompleteQuickRound(round);
        }
    }

    private void CompleteQuickRound(QuickRound round) {
        var packet = QuickPacket(QuickAction.Complete, CoopTargets.Everyone, round.Id);
        packet.Sequence = (ulong) round.SavedUtc.Ticks;
        Send(packet);
        ReleaseQuickRound(round);
        if (round.SteelCase != 0 && _steel?.Id == round.SteelCase) CloseHostSteel(round.Id);
    }

    private void ReleaseQuickRound(QuickRound round) {
        _quick = null;
        ReleaseQuickRuntime();
        if (SteelPending) HoldSteelRuntime();
        if (round.Phase == QuickPhase.Applying) {
            _netClient.UpdateManager.SetSceneResyncRequest();
        }
        var action = round.Phase == QuickPhase.Capturing
            ? Lang.Pick("Checkpoint saved", "已快速存档")
            : Lang.Pick("Checkpoint loaded", "已读取快速档");
        var place = round.Phase == QuickPhase.Capturing
            ? new QuickSaveLocation(round.Scene, round.SavedUtc).Label
            : QuickSaveLocation.Area(round.Scene);
        QuickNotice?.Invoke(action + " · " + place);
    }

    private bool QuickTeamMatches(QuickRound round) =>
        round.Slot == QuickSlot &&
        (round.SteelCase == 0 ? round.Members.Count == _playerData.Count : _steel?.Id == round.SteelCase) &&
        round.Members.All(entry => _playerData.TryGetValue(entry.Key, out var p) && p.SaveKey == entry.Value);

    private void UpdateQuickSession() {
        if (!_netClient.IsConnected) {
            return;
        }
        try {
            TickSteelDecision();
            if (QuickIsHost && (_quickSendCatalog || _quickCatalogSlot != QuickSlot)) {
                RefreshQuickCatalog(QuickSlot);
            }
            var now = Time.realtimeSinceStartup;
            if (!QuickIsHost && _quickLastCatalog == 0 && _playerData.Count != 0 && now >= _quickNextCatalogRequest) {
                _quickNextCatalogRequest = now + 10f;
                Send(QuickPacket(QuickAction.RequestCatalog, CoopTargets.Everyone, 0));
            }
            if (_quickRequest is { } request && now >= request.Expires) {
                QuickAnswerRequest(false);
            }
            var round = _quick;
            if (round == null) {
                return;
            }
            if (round.Slot != QuickSlot || QuickIsHost && !QuickTeamMatches(round)) {
                FailQuick(Lang.Pick("The team or save slot changed.", "队员或存档栏位已变更。"));
            } else if (now >= round.Deadline || now >= round.Expires) {
                FailQuick(Lang.Pick("A teammate timed out.", "等待队员超时。"));
            } else if (round.Streams.Count > 0 && now >= round.NextSend) {
                round.NextSend = now + HostSaveSendInterval;
                for (var i = 0; i < HostSavePartsPerSend && round.Streams.Count != 0; i++) {
                    SendQuickPart(round);
                }
                round.Deadline = now + 90f;
            }
            if (QuickIsHost && _quick == round && now >= round.NextHeartbeat) {
                round.NextHeartbeat = now + 10f;
                Send(QuickPacket(QuickAction.Waiting, CoopTargets.Everyone, round.Id));
            }
        } catch (Exception e) {
            FailQuick(e.Message);
        }
    }

    private void SendQuickPart(QuickRound round) {
        var stream = round.Streams.Dequeue();
        var offset = stream.Index * QuickSaveTransfer.PartSize;
        var length = System.Math.Min(QuickSaveTransfer.PartSize, stream.Packed.Length - offset);
        var packet = QuickPacket(stream.Action, stream.Target, round.Id);
        packet.Bytes = new byte[length];
        Buffer.BlockCopy(stream.Packed, offset, packet.Bytes, 0, length);
        packet.Sequence = (ulong) stream.Index++;
        packet.ObjectPath = stream.Digest;
        packet.Scene = round.Scene;
        packet.Amounts = [stream.Packed.Length];
        if (round.SteelCase != 0) packet.StateName = round.SteelCase.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Send(packet);
        if (offset + length < stream.Packed.Length) {
            round.Streams.Enqueue(stream);
        }
    }

    private void FailQuick(string reason) {
        var round = _quick;
        if (round != null && _netClient.IsConnected) {
            var packet = QuickPacket(QuickIsHost ? QuickAction.Abort : QuickAction.Fail, round.Host, round.Id);
            packet.Sequence = round.Phase == QuickPhase.Applying ? 1UL : 0UL;
            packet.StateName = reason.Length > 200 ? reason.Substring(0, 200) : reason;
            Send(packet);
        }
        StopQuickRound(reason, round?.Phase == QuickPhase.Applying);
    }

    private void StopQuickRound(string reason, bool disconnect) {
        var wasBusy = _quick != null;
        _quick = null;
        if (wasBusy) {
            ReleaseQuickRuntime();
        }
        Logger.Warn("Team quick save/load: " + reason);
        QuickNotice?.Invoke(reason);
        if (_steel is { } pending) {
            pending.RecoveryFailed |= pending.Applied;
            _steelStatus = reason;
            HoldSteelRuntime();
            _quickSendCatalog = true;
        } else if (disconnect) {
            DisconnectQuickSession?.Invoke();
        }
    }

    private void QuickPlayerLeft(ushort id) {
        if (_steel is { } s && QuickIsHost &&
            !s.Members.IsSubsetOf(_playerData.Values.Select(p => p.SaveKey))) {
            s.LostPeer = true;
            s.Frozen.Clear();
            CancelSteelVerification();
            SteelRevision++;
            _steelNextSend = 0;
        }
        if (_quickRequest?.Id == id) {
            ClearQuickRequest();
        }
        if (_quick != null && (_quick.Host == id || _quick.Members.ContainsKey(id))) {
            FailQuick(Lang.Pick("A teammate disconnected.", "队员已断开连接。"));
        }
    }

    private void ResetQuickConnection() {
        if (_steel is { } active) {
            active.LostPeer = true;
            active.Frozen.Clear();
            CancelSteelVerification();
            SteelRevision++;
            _steelNextSend = 0;
        }
        ClearQuickRequest();
        if (_quick != null) {
            _quick = null;
            ReleaseQuickRuntime();
        }
        _quickSendCatalog = true;
        _quickAskAgain = _quickNextCatalogRequest = 0;
        _quickHostKey = "";
        _steelCatalogStamp = null;
        _steelNextCatalogCheck = 0;
        _quickCatalogSlot = -1;
        _quickLastRound = _quickLastCatalog = 0;
        _quickCurrent = _quickPrevious = null;
        if (SteelPending) HoldSteelRuntime();
    }
}
