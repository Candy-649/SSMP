using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private sealed class SteelDecision(int slot, ulong id, string hostKey) {
        internal readonly int Slot = slot;
        internal ulong Id = id;
        internal string HostKey = hostKey;
        internal readonly HashSet<string> Members = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Frozen = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, ulong> Deaths = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> Victims = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Replied = new(StringComparer.Ordinal);
        internal ulong Verification;
        internal ulong? ClosingLoad;
        internal bool LostPeer;
        internal bool RecoveryFailed;
        internal bool Applied;
        internal ulong LocalLoaded;
    }

    private sealed record SteelReceipt(ulong Case, ulong Token, ulong Load);
    private SteelDecision? _steel;
    private readonly Dictionary<string, SteelReceipt> _steelReceipts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SteelReceipt> _steelAccepted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> _steelClosed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> _steelHandledDeaths = new(StringComparer.Ordinal);
    private string _quickHostKey = "";
    private (long, long) _steelCatalogStamp;
    private float _steelNextCatalogCheck;
    private ulong _steelLastNumber, _steelLocalToken;
    private float _steelNextSend;
    private string _steelStatus = "";

    internal bool SteelPending => _steel != null;
    internal Action? RetryOriginalRoom { private get; set; }
    internal Func<bool>? IsJoiningOriginalLobby { private get; set; }
    internal bool SteelConnecting => _netClient.ConnectionStatus == ClientConnectionStatus.Connecting ||
                                     IsJoiningOriginalLobby?.Invoke() == true;
    internal bool SteelCanReconnect => SteelPending && !SteelConnecting && RetryOriginalRoom != null &&
                                       _netClient.ConnectionStatus == ClientConnectionStatus.NotConnected;

    internal void ReconnectSteelRoom() {
        if (SteelCanReconnect) RetryOriginalRoom!();
    }

    internal ulong SteelRevision { get; private set; }
    internal string SteelVictims => _steel == null ? "" : string.Join(", ", _steel.Victims.Values);
    internal bool SteelCanDecide => _steel is { Verification: 0, ClosingLoad: null } s &&
        QuickIsHost && s.HostKey == LocalKey && !QuickBusy &&
        _netClient.IsConnected && s.Slot == QuickSlot && s.Frozen.SetEquals(s.Members) &&
        s.Members.IsSubsetOf(_playerData.Values.Select(p => p.SaveKey));
    internal bool SteelCanLeave => _steel is { } s && !SteelConnecting && (!_netClient.IsConnected ||
        !QuickBusy && (s.LostPeer || s.RecoveryFailed && !s.ClosingLoad.HasValue));
    internal bool SteelCanAcceptDeath => SteelCanDecide && !_steel!.Applied;
    internal string SteelStatus => SteelConnecting
        ? Lang.Pick("Reconnecting to the original room…", "正在重连原房间…")
        : !_netClient.IsConnected
        ? Lang.Pick("Disconnected. The death is still on hold.", "连接已断开，死亡结算仍然暂停。")
        : _steel is { ClosingLoad: not null } ? Lang.Pick("Waiting for teammates to receive the decision.", "等待队友收到裁决。")
        : _steel is { Verification: > 0 } ? Lang.Pick("Checking all affected players…", "正在核对全体受击队员…")
        : _steelStatus.Length != 0 || !QuickIsHost || SteelCanDecide ? _steelStatus
        : Lang.Pick("Waiting for the original team.", "正在等待原队员就绪。");
    private bool CanInterceptSteelDeath => SteelRuntimeSlotActive && _netClient.IsConnected &&
        (SteelPending || SteelProtectionEnabled());

    private IEnumerable<ClientPlayerData> SteelMembers() => _playerData.Values.Where(p =>
        _steel != null ? _steel.Members.Contains(p.SaveKey) : _checkedMembers.Contains(p.Id) || p.Room.Length != 0);

    private ulong NewSteelNumber() => _steelLastNumber = NextQuickId(_steelLastNumber);

    private void ReportLocalSteelDeath() {
        if (_steelLocalToken != 0) return;
        _steelLocalToken = NewSteelNumber();
        if (QuickIsHost) {
            HostSteelDeath(LocalKey, Lang.Pick("Host", "房主"), _steelLocalToken);
        } else {
            if (_steel == null) StartSteelHold(new SteelDecision(QuickSlot, 0, _quickHostKey));
            _steel!.Victims[LocalKey] = Lang.Pick("You", "你");
            SendSteelReport();
        }
    }

    internal QuickSaveLocation? SteelCheckpoint() {
        if (QuickIsHost && _netClient.IsConnected && QuickSlot > 0 &&
            Time.realtimeSinceStartup >= _steelNextCatalogCheck) {
            _steelNextCatalogCheck = Time.realtimeSinceStartup + 1f;
            try {
                var stamp = GetUnifiedStamp(QuickSlot);
                if (_quickSendCatalog || _quickCatalogSlot != QuickSlot || _steelCatalogStamp != stamp) {
                    _steelCatalogStamp = stamp;
                    RefreshQuickCatalog(QuickSlot);
                }
            } catch (Exception ex) {
                _steelStatus = ex.Message;
                _quickCurrent = null;
            }
        }
        return _quickCurrent;
    }

    internal void SteelLoad(QuickSaveLocation? displayed) {
        if (!SteelCanDecide || displayed == null) return;
        _steelStatus = "";
        StartQuickRound(true, _steel!.Id, displayed);
    }

    internal void SteelAcceptDeath(ulong revision) {
        if (SteelCanAcceptDeath && revision == SteelRevision) {
            var s = _steel!;
            s.Verification = NewSteelNumber();
            s.Replied.Clear();
            if (s.Members.Count == 0) CloseHostSteel(0);
            else BroadcastSteelHold();
        }
    }

    private void CancelSteelVerification() {
        if (_steel is not { Verification: > 0, ClosingLoad: null } s) return;
        s.Verification = 0;
        s.Replied.Clear();
    }

    private void StartSteelHold(SteelDecision decision) {
        if (_steel?.Applied == true) decision.Applied = true;
        _steel = decision;
        _steelStatus = "";
        SteelRevision++;
        ClearQuickRequest();
        if (_quick != null) {
            decision.Applied |= _quick.Phase == QuickPhase.Applying;
            FailQuick(Lang.Pick("A Steel Soul death interrupted the checkpoint.", "钢魂致死打断了存读档。"));
        }
        HoldSteelRuntime();
    }

    private void HostSteelDeath(string key, string name, ulong token) {
        if (token == 0) return;
        if (_steelReceipts.TryGetValue(key, out var old) && old.Token >= token) {
            if (old.Token == token) SendSteelReceipt(key, old);
            return;
        }
        if (_steelHandledDeaths.TryGetValue(key, out var handled) && token <= handled) return;
        if (_steel == null) {
            if (!SteelRuntimeSlotActive) return;
            var decision = new SteelDecision(QuickSlot, NewSteelNumber(), LocalKey);
            decision.Members.UnionWith(SteelMembers().Select(p => p.SaveKey));
            if (key != LocalKey) decision.Members.Add(key);
            StartSteelHold(decision);
            RefreshQuickCatalog(QuickSlot);
        }
        var s = _steel!;
        if (s.ClosingLoad.HasValue || s.HostKey != LocalKey || (key != LocalKey && !s.Members.Contains(key)) ||
            s.Deaths.TryGetValue(key, out var existing) && existing >= token) return;
        CancelSteelVerification();
        s.Deaths[key] = token;
        s.Victims[key] = name;
        SteelRevision++;
        _steelNextSend = 0;
        BroadcastSteelHold();
    }

    private void BroadcastSteelHold() {
        if (_steel is not { } s || !_netClient.IsConnected || s.HostKey != LocalKey) return;
        foreach (var member in _playerData.Values) {
            if (!s.Members.Contains(member.SaveKey)) continue;
            if (s.ClosingLoad.HasValue) {
                if (!s.Replied.Contains(member.SaveKey) && _steelReceipts.TryGetValue(member.SaveKey, out var receipt))
                    SendSteelReceipt(member.SaveKey, receipt);
                continue;
            }
            var packet = QuickPacket(QuickAction.SteelHold, member.Id, s.Id);
            packet.StateName = s.LostPeer ? "disconnected" : s.RecoveryFailed ? "failed" : "";
            packet.Sequence = SteelRevision;
            if (s.Verification != 0) {
                s.Deaths.TryGetValue(member.SaveKey, out var token);
                packet.Scene = token.ToString(CultureInfo.InvariantCulture);
                packet.ObjectPath = s.Verification.ToString(CultureInfo.InvariantCulture);
            }
            packet.Names = s.Victims.Values.ToList();
            Send(packet);
        }
    }

    private void SendSteelReport(string verification = "") {
        if (!_netClient.IsConnected || _steel == null) return;
        var recipient = CoopTargets.Everyone;
        if (_steel.HostKey.Length != 0) {
            var host = _playerData.Values.FirstOrDefault(p => p.SaveKey == _steel.HostKey);
            if (host == null) return;
            recipient = host.Id;
        }
        var packet = QuickPacket(_steel.Id == 0 ? QuickAction.SteelDeath : QuickAction.SteelFrozen,
            recipient, _steel.Id);
        packet.StateName = _steel.Applied ? "applied" : "";
        packet.ObjectPath = verification;
        packet.Sequence = _steelLocalToken;
        Send(packet);
    }

    private void CloseHostSteel(ulong load) {
        var s = _steel!;
        if (load != 0) {
            PublishSteelDecision(s, load);
            return;
        }
        if (s.ClosingLoad.HasValue) return;
        s.ClosingLoad = 0;
        try {
            InvalidateUnifiedSlot(s.Slot, OnRetired);
        } catch (Exception ex) {
            SSMP.Logging.Logger.Warn("Could not retire the co-op slot: " + ex.Message);
            OnRetired(false);
        }

        void OnRetired(bool ok) {
            if (_steel != s) return;
            if (!ok) {
                s.ClosingLoad = null;
                CancelSteelVerification();
                _steelStatus = Lang.Pick("Could not clear recovery data. Try again.", "未能清除恢复数据，请重试。");
                SteelRevision++;
                return;
            }
            _quickSendCatalog = true;
            PublishSteelDecision(s, load);
        }
    }

    private void PublishSteelDecision(SteelDecision s, ulong load) {
        foreach (var (key, token) in s.Deaths) _steelHandledDeaths[key] = token;
        s.Verification = 0;
        s.ClosingLoad = load;
        s.Replied.Clear();
        foreach (var key in s.Members) {
            s.Deaths.TryGetValue(key, out var token);
            var receipt = new SteelReceipt(s.Id, token, load);
            _steelReceipts[key] = receipt;
            SendSteelReceipt(key, receipt);
        }
        if (s.Members.Count == 0) FinishHostSteel(s, load);
    }

    private void FinishHostSteel(SteelDecision s, ulong load) {
        s.Deaths.TryGetValue(LocalKey, out var confirmed);
        if (_steelLocalToken == confirmed) {
            EndSteelDecision(load == 0 && confirmed != 0);
        } else {
            _steel = null;
            HostSteelDeath(LocalKey, Lang.Pick("Host", "房主"), _steelLocalToken);
        }
    }

    private void AckSteelReceipt(ushort target, SteelReceipt receipt) {
        var ack = QuickPacket(QuickAction.SteelReceipt, target, receipt.Case);
        ack.Sequence = receipt.Token;
        ack.ObjectPath = receipt.Load.ToString(CultureInfo.InvariantCulture);
        Send(ack);
    }

    private void SendSteelReceipt(string key, SteelReceipt receipt) {
        var target = _playerData.Values.FirstOrDefault(p => p.SaveKey == key);
        if (target == null) return;
        var packet = QuickPacket(QuickAction.SteelResolved, target.Id, receipt.Case);
        packet.Sequence = receipt.Token;
        packet.ObjectPath = receipt.Load.ToString(CultureInfo.InvariantCulture);
        Send(packet);
    }

    private void EndSteelDecision(bool acceptDeath) {
        if (_steel is { Id: > 0 } s) _steelClosed[s.HostKey] = s.Id;
        _steel = null;
        _steelLocalToken = 0;
        _steelStatus = "";
        SteelRevision++;
        FinishSteelRuntime(acceptDeath);
    }

    private void ForgetSteelSession() {
        _steel = null;
        _steelLocalToken = 0;
        _steelStatus = "";
        _steelHandledDeaths.Clear();
        _steelReceipts.Clear();
        SteelRevision++;
    }

    private void TickSteelDecision() {
        if (_steel == null || Time.realtimeSinceStartup < _steelNextSend) return;
        _steelNextSend = Time.realtimeSinceStartup + 2f;
        if (QuickIsHost) BroadcastSteelHold();
        else SendSteelReport();
    }

    private void ReceiveSteel(ClientPlayerData sender, QuickAction action, CoopSaveUpdate packet) {
        if (QuickIsHost) {
            if (action == QuickAction.SteelDeath) {
                HostSteelDeath(sender.SaveKey, sender.Username, packet.Sequence);
                return;
            }
            if (action == QuickAction.SteelReceipt && _steel is { ClosingLoad: { } closing } final &&
                packet.Key == final.Id && _steelReceipts.TryGetValue(sender.SaveKey, out var expected) &&
                expected.Case == packet.Key && expected.Token == packet.Sequence &&
                expected.Load.ToString(CultureInfo.InvariantCulture) == packet.ObjectPath) {
                final.Replied.Add(sender.SaveKey);
                if (final.Replied.SetEquals(final.Members)) FinishHostSteel(final, closing);
                return;
            }
            if (action != QuickAction.SteelFrozen) return;
            if (_steelReceipts.TryGetValue(sender.SaveKey, out var receipt) && receipt.Case == packet.Key) {
                if (receipt.Token == packet.Sequence) SendSteelReceipt(sender.SaveKey, receipt);
                else if (packet.Sequence > receipt.Token) HostSteelDeath(sender.SaveKey, sender.Username, packet.Sequence);
                return;
            }
            if (_steel is not { } s || s.Id != packet.Key || !s.Members.Contains(sender.SaveKey)) return;
            if (packet.Sequence != 0) HostSteelDeath(sender.SaveKey, sender.Username, packet.Sequence);
            s.Frozen.Add(sender.SaveKey);
            if (s.Frozen.SetEquals(s.Members) && s.Members.IsSubsetOf(_playerData.Values.Select(p => p.SaveKey))) {
                s.LostPeer = false;
            }
            if (packet.StateName == "applied" && !s.Applied) {
                s.Applied = true;
                CancelSteelVerification();
                SteelRevision++;
            }
            if (s.Verification != 0 && packet.ObjectPath == s.Verification.ToString(CultureInfo.InvariantCulture)) {
                s.Deaths.TryGetValue(sender.SaveKey, out var expectedToken);
                if (packet.Sequence == expectedToken && s.Replied.Add(sender.SaveKey) && s.Replied.SetEquals(s.Members))
                    CloseHostSteel(0);
            }
            return;
        }

        if (action == QuickAction.SteelHold && packet.Key != 0) {
            if (_steelClosed.TryGetValue(sender.SaveKey, out var closed) && packet.Key <= closed) return;
            if (_steel is { } bound && ((bound.HostKey.Length > 0 && bound.HostKey != sender.SaveKey) ||
                (bound.Id > 0 && packet.Key != bound.Id))) return;
            if (!SteelRuntimeSlotActive && _steel == null) return;
            if (_steel == null || _steel.Id == 0) StartSteelHold(new SteelDecision(QuickSlot, packet.Key, sender.SaveKey));
            var decision = _steel!;
            decision.LostPeer = packet.StateName == "disconnected";
            decision.RecoveryFailed |= packet.StateName == "failed";
            if (packet.Sequence >= SteelRevision || decision.Victims.Count == 0) {
                decision.Victims.Clear();
                for (var i = 0; i < packet.Names.Count; i++)
                    decision.Victims[i.ToString(CultureInfo.InvariantCulture)] = packet.Names[i];
                SteelRevision = packet.Sequence;
            }
            SendSteelReport(packet.Scene == _steelLocalToken.ToString(CultureInfo.InvariantCulture) ? packet.ObjectPath : "");
            return;
        }

        if (action == QuickAction.SteelResolved && _steelAccepted.TryGetValue(sender.SaveKey, out var past) &&
            packet.Key == past.Case && past.Token == packet.Sequence && past.Load.ToString(CultureInfo.InvariantCulture) == packet.ObjectPath) {
            AckSteelReceipt(sender.Id, past);
            return;
        }
        if (action != QuickAction.SteelResolved || _steel is not { } pending ||
            pending.Id != packet.Key || pending.HostKey != sender.SaveKey ||
            !ulong.TryParse(packet.ObjectPath, NumberStyles.None, CultureInfo.InvariantCulture, out var load) ||
            (load == 0 ? pending.Applied : pending.LocalLoaded != load)) return;
        if (_steelLocalToken != packet.Sequence && packet.Sequence != 0) return;
        var accepted = new SteelReceipt(pending.Id, packet.Sequence, load);
        _steelAccepted[sender.SaveKey] = accepted;
        AckSteelReceipt(sender.Id, accepted);
        if (_quick is { } round && round.Id == load && round.LocalReady) ReleaseQuickRound(round);
        if (_steelLocalToken != packet.Sequence) {
            _steelClosed[sender.SaveKey] = pending.Id;
            StartSteelHold(new SteelDecision(QuickSlot, 0, sender.SaveKey));
            SendSteelReport();
        } else {
            EndSteelDecision(load == 0 && _steelLocalToken != 0);
        }
    }
}
