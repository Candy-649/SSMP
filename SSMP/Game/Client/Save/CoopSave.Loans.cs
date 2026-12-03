using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal sealed record LoanPeer(string Key, string Name, int Owed, int OwedToYou, bool Online);
internal sealed record LoanRequest(string Id, string PeerKey, string Name, int Amount);

internal partial class CoopSave {
    private enum LoanMessage : ushort { Hello, HelloReply, Request, Decline, Transfer, Receipt, RequestSeen }
    private sealed record LoanLink(ushort PlayerId, string PeerKey, string Name, string Session);
    private sealed class LoanWallet {
        public string Id { get; set; } = NewLoanId();
        public Dictionary<string, RosaryLoanAccount> Accounts { get; set; } = new();
    }

    private static readonly FieldInfo? CurrencyQueuedField = typeof(CurrencyManager).GetField("updateQueued", StaticFlags);
    private static readonly FieldInfo? SaveTaskField = typeof(SaveDataUtility).GetField("_runningSaveTask", StaticFlags);
    private readonly Dictionary<ushort, LoanLink> _loanLinks = new();
    private readonly Dictionary<ushort, string> _loanHelloChallenges = new();
    private readonly Dictionary<string, LoanRequest> _incomingLoans = new();
    private readonly Dictionary<string, (LoanRequest Request, bool Seen)> _askedLoans = new();
    private readonly HashSet<string> _declinedLoans = new();
    private readonly HashSet<string> _deferredLoanNotices = new();
    private LoanWallet? _loanWallet;
    private SceneData? _loanScenes;
    private string _loanScene = "";
    private string _loanSnapshot = "";
    private string _loanSession = NewLoanId();
    private int _loanRevision;
    private int _savedLoanRevision;
    private bool _savingLoan;
    private bool _loanSnapshotDirty;
    private bool _loanSaveFailureTold;
    private float _nextLoanSave;
    private float _nextLoanExchange;

    public int LooseRosaries => PlayerData.instance?.geo ?? 0;
    public LoanRequest? NextLoanRequest => _incomingLoans.Count == 0 ? null : _incomingLoans.Values.First();
    public LoanRequest? FindLoanRequest(string id) => _incomingLoans.TryGetValue(id, out var request) ? request : null;
    public IReadOnlyList<LoanPeer> LoanPeers {
        get {
            var peers = new Dictionary<string, LoanPeer>();
            if (_loanWallet != null) {
                foreach (var pair in _loanWallet.Accounts) {
                    var account = pair.Value;
                    if (account.Owed != 0 || account.OwedToYou != 0 || account.Pending != null) {
                        peers[pair.Key] = new LoanPeer(pair.Key, account.Name, account.Owed, account.OwedToYou, false);
                    }
                }
                foreach (var link in _loanLinks.Values.Where(link => _checkedMembers.Contains(link.PlayerId))) {
                    _loanWallet.Accounts.TryGetValue(link.PeerKey, out var account);
                    peers[link.PeerKey] = new LoanPeer(
                        link.PeerKey, link.Name, account?.Owed ?? 0, account?.OwedToYou ?? 0, true
                    );
                }
            }
            return peers.Values.OrderByDescending(peer => peer.Online).ThenBy(peer => peer.Name).ToList();
        }
    }

    private static string NewLoanId() => Guid.NewGuid().ToString("N");
    private static bool IsLoanId(string id) => Guid.TryParseExact(id, "N", out _);
    private static string LoanOffline => Lang.Pick("This partner is no longer in this save.", "这位队友已离开此存档。");
    private static string LoanBusy => Lang.Pick("A transfer is settling. Please try again shortly.", "上一笔念珠正在结算，请稍后再试。");
    private static string LoanSaveDisabled => Lang.Pick("Rosary transfers require saving to be enabled.", "需要开启游戏存档才能借还念珠。");
    private static bool CurrencyIsSettling => CurrencyQueuedField?.GetValue(null) is not false ||
        SaveTaskField == null || SaveTaskField.GetValue(null) != null;
    private static bool CanSaveLoans => CheatManager.AllowSaving && !DemoHelper.IsDemoMode &&
        global::GameManager.instance?.gameConfig is { disableSaveGame: false };

    private LoanLink? FindLoanLink(string key) => _loanLinks.Values.FirstOrDefault(link =>
        link.PeerKey == key && _checkedMembers.Contains(link.PlayerId) && IsLoanWalletCurrent());

    private bool IsLoanWalletCurrent() => _loanWallet != null && ReferenceEquals(_loanScenes, SceneData.instance) &&
        global::GameManager.instance?.profileID == _sessionSlot && GetCurrentMarker() != null;

    private RosaryLoanAccount AccountOf(LoanLink link) {
        if (!_loanWallet!.Accounts.TryGetValue(link.PeerKey, out var account)) {
            account = new RosaryLoanAccount();
            _loanWallet.Accounts.Add(link.PeerKey, account);
        }
        account.Name = link.Name;
        return account;
    }

    public string? RequestLoan(string peerKey, int amount) {
        if (FindLoanLink(peerKey) is not { } link) return LoanOffline;
        if (!CanSaveLoans) return LoanSaveDisabled;
        if (CurrencyIsSettling) return LoanBusy;
        if (_askedLoans.ContainsKey(peerKey)) return Lang.Pick("Already waiting for their reply.", "正在等待这位队友答复。");
        if (amount <= 0 || amount > GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money) - LooseRosaries) {
            return Lang.Pick("That amount won't fit in your purse.", "你的钱包放不下这个数量。");
        }
        var request = new LoanRequest(NewLoanId(), peerKey, link.Name, amount);
        if (!AccountOf(link).Authorize(request.Id, amount)) return LoanBusy;
        _askedLoans.Add(peerKey, (request, false));
        RecordLoanWallet();
        return null;
    }

    public string? AnswerLoan(string requestId, bool accept) {
        if (!_incomingLoans.TryGetValue(requestId, out var request) || FindLoanLink(request.PeerKey) is not { } link) {
            return LoanOffline;
        }
        if (accept) {
            if (DebitLoan(link, requestId, request.Amount, false) is { } error) return error;
        } else {
            _declinedLoans.Add(requestId);
            SendLoan(link, LoanMessage.Decline, requestId);
        }
        _incomingLoans.Remove(requestId);
        return null;
    }

    public string? RepayLoan(string peerKey, int amount) => FindLoanLink(peerKey) is { } link
        ? DebitLoan(link, NewLoanId(), amount, true)
        : LoanOffline;

    private string? DebitLoan(LoanLink link, string id, int amount, bool repay) {
        if (!CanSaveLoans) return LoanSaveDisabled;
        if (CurrencyIsSettling) return LoanBusy;
        if (amount <= 0 || LooseRosaries < amount) {
            return Lang.Pick("You don't have enough loose rosaries.", "身上的散装念珠不足。");
        }
        var account = AccountOf(link);
        if (repay && amount > account.Owed) return Lang.Pick("That exceeds what you owe.", "归还数量超过了当前欠款。");
        if (!account.TryDebit(id, amount, repay, LooseRosaries)) return LoanBusy;
        ChangeLoanPurse(-amount);
        RecordLoanWallet();
        return null;
    }

    private static void ChangeLoanPurse(int delta) {
        // ChangeCurrency queues until LateUpdate. The wallet and its receipt must enter the same save.
        var pd = PlayerData.instance;
        try {
            CurrencyCounter.RefreshStartCount(CurrencyType.Money);
        } catch (Exception ex) {
            Logger.Warn($"Could not refresh the rosary counter: {ex.Message}");
        }
        if (delta > 0) pd.AddGeo(delta);
        else pd.TakeGeo(-delta);
        try {
            if (delta > 0) CurrencyCounter.Add(delta, CurrencyType.Money);
            else CurrencyCounter.Take(-delta, CurrencyType.Money);
        } catch (Exception ex) {
            Logger.Warn($"Could not show the rosary counter: {ex.Message}");
        }
    }

    private void ResetLoanConnections() {
        _loanLinks.Clear();
        _loanHelloChallenges.Clear();
        _askedLoans.Clear();
        _incomingLoans.Clear();
        _declinedLoans.Clear();
        _deferredLoanNotices.Clear();
        _loanSession = NewLoanId();
        _nextLoanExchange = 0;
    }

    private void ForgetLoanPeer(ushort id) {
        _loanHelloChallenges.Remove(id);
        if (!_loanLinks.TryGetValue(id, out var link)) return;
        _loanLinks.Remove(id);
        _askedLoans.Remove(link.PeerKey);
        foreach (var request in _incomingLoans.Values.Where(r => r.PeerKey == link.PeerKey).ToList()) {
            _incomingLoans.Remove(request.Id);
        }
    }

    private void ResetLoanWallet() {
        ResetLoanConnections();
        _loanWallet = null;
        _loanScenes = null;
        _loanSnapshot = "";
        _loanRevision = _savedLoanRevision = 0;
        _savingLoan = false;
        _loanSnapshotDirty = false;
        _loanSaveFailureTold = false;
        _nextLoanSave = 0;
    }

    private void LoadLoanWallet() {
        ResetLoanWallet();
        _loanScenes = SceneData.instance;
        _loanScene = "SSMP.RosaryLoans." + LocalKey + "." + _sessionSlot;
        _loanScenes.PersistentInts.Mutate(item => {
            if (item.SceneName == _loanScene) _loanSnapshot = item.ID;
        });
        _loanWallet = _loanSnapshot.Length == 0 ? new LoanWallet() :
            JsonConvert.DeserializeObject<LoanWallet>(_loanSnapshot) ?? throw new JsonException("Empty rosary ledger");
        // A session can reset without replacing its live SceneData, even during an unfinished save.
        if (_loanSnapshot.Length != 0) _loanRevision++;
    }

    private void RecordLoanWallet() {
        var snapshot = JsonConvert.SerializeObject(_loanWallet);
        _loanSnapshotDirty = false;
        if (snapshot == _loanSnapshot) return;
        var ints = _loanScenes!.PersistentInts;
        ints.SetValue(new PersistentItemData<int> { SceneName = _loanScene, ID = snapshot, Value = 1 });
        if (_loanSnapshot.Length != 0) ints.Remove(_loanScene, _loanSnapshot);
        _loanSnapshot = snapshot;
        _loanRevision++;
        _nextLoanExchange = 0;
    }

    private void SaveLoanWallet() {
        if (_savingLoan || !CanSaveLoans || Time.unscaledTime < _nextLoanSave) return;
        _savingLoan = true;
        var wallet = _loanWallet;
        var revision = _loanRevision;
        void Finished(bool saved) {
            if (!ReferenceEquals(wallet, _loanWallet)) return;
            _savingLoan = false;
            if (saved) {
                _savedLoanRevision = revision;
                _loanSaveFailureTold = false;
                _nextLoanExchange = 0;
            } else {
                _nextLoanSave = Time.unscaledTime + 3;
                if (!_loanSaveFailureTold) {
                    _loanSaveFailureTold = true;
                    Chat(Lang.Pick("Couldn't save the rosary transfer. Retrying.", "念珠交易存档失败，正在重试。"));
                }
            }
        }
        try {
            global::GameManager.instance.SaveGame(Finished);
        } catch (Exception ex) {
            Finished(false);
            Logger.Error($"Could not save the rosary ledger: {ex}");
        }
    }

    private void UpdateRosaryLoans() {
        if (_sessionSlot <= 0 || SceneData.instance == null || GetCurrentMarker() == null) return;
        if (!ReferenceEquals(_loanScenes, SceneData.instance)) LoadLoanWallet();
        if (_loanWallet == null) return;
        if (_loanSnapshotDirty && !CurrencyIsSettling) RecordLoanWallet();
        if (_savedLoanRevision != _loanRevision) {
            SaveLoanWallet();
            return;
        }
        if (Time.unscaledTime < _nextLoanExchange) return;
        _nextLoanExchange = Time.unscaledTime + 2;
        foreach (var player in GetCheckedMembers()) {
            if (player.SaveKey.Length == 0) continue;
            if (!_loanLinks.TryGetValue(player.Id, out var link)) {
                SendLoanHello(player.Id, "");
                continue;
            }
            if (_askedLoans.TryGetValue(link.PeerKey, out var ask) && !ask.Seen) {
                SendLoan(link, LoanMessage.Request, ask.Request.Id, ask.Request.Amount);
            }
            if (_loanWallet.Accounts.TryGetValue(link.PeerKey, out var account) && account.Pending is { } transfer) {
                SendLoan(link, LoanMessage.Transfer, transfer.RequestId, transfer.Amount, transfer.Sequence, transfer.Repayment);
            }
        }
    }

    private void SendLoanHello(ushort id, string replyingTo, string challenge = "") {
        if (replyingTo.Length == 0 && !_loanHelloChallenges.TryGetValue(id, out challenge)) {
            _loanHelloChallenges[id] = challenge = NewLoanId();
        }
        Send(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RosaryLoan, TargetId = id,
            Part = (ushort) (replyingTo.Length == 0 ? LoanMessage.Hello : LoanMessage.HelloReply),
            Scene = _loanWallet!.Id, ObjectPath = _loanSession, FsmName = replyingTo, StateName = challenge
        });
    }

    private void SendLoan(LoanLink link, LoanMessage kind, string request = "", int amount = 0,
        long sequence = 0, bool repayment = false) {
        Send(new CoopSaveUpdate {
            Kind = CoopSaveUpdateKind.RosaryLoan, TargetId = link.PlayerId, Part = (ushort) kind,
            Scene = _loanWallet!.Id, ObjectPath = _loanSession, FsmName = link.Session,
            PartnerKey = link.PeerKey, StateName = request, Amounts = [amount], Sequence = (ulong) sequence,
            PartCount = (ushort) (repayment ? 1 : 0)
        });
    }

    private void ReceiveLoanUpdate(ClientPlayerData player, CoopSaveUpdate update) {
        if (!_checkedMembers.Contains(player.Id) || player.SaveKey.Length == 0 || !IsLoanWalletCurrent() ||
            !IsLoanId(update.Scene) || !IsLoanId(update.ObjectPath)) return;
        var kind = (LoanMessage) update.Part;
        if (kind == LoanMessage.Hello) {
            if (!IsLoanId(update.StateName)) return;
            if (_loanLinks.TryGetValue(player.Id, out var existing) && existing.Session != update.ObjectPath) {
                SendLoanHello(player.Id, "");
            }
            SendLoanHello(player.Id, update.ObjectPath, update.StateName);
            return;
        }
        if (update.FsmName != _loanSession) return;
        var peerKey = player.SaveKey + "/" + update.Scene;
        if (kind == LoanMessage.HelloReply) {
            if (!_loanHelloChallenges.TryGetValue(player.Id, out var challenge) || update.StateName != challenge) return;
            _loanHelloChallenges.Remove(player.Id);
            if (!_loanLinks.TryGetValue(player.Id, out var old) || old.PeerKey != peerKey || old.Session != update.ObjectPath) {
                ForgetLoanPeer(player.Id);
                _loanLinks[player.Id] = new LoanLink(player.Id, peerKey, player.Username, update.ObjectPath);
                _nextLoanExchange = 0;
            }
            return;
        }
        if (!_loanLinks.TryGetValue(player.Id, out var link) || link.PeerKey != peerKey ||
            update.ObjectPath != link.Session || update.PartnerKey != LocalKey + "/" + _loanWallet!.Id ||
            update.Amounts.Count != 1 || !IsLoanId(update.StateName) || update.Sequence > long.MaxValue ||
            update.PartCount > 1) return;
        var amount = update.Amounts[0];
        var id = update.StateName;
        var sequence = (long) update.Sequence;
        var account = AccountOf(link);
        switch (kind) {
            case LoanMessage.Request:
                if (_declinedLoans.Contains(id)) {
                    SendLoan(link, LoanMessage.Decline, id);
                    break;
                }
                if (amount > 0 && amount <= GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money) &&
                    !_incomingLoans.Values.Any(r => r.PeerKey == peerKey) && !account.FundedRequests.Contains(id)) {
                    _incomingLoans.TryAdd(id, new LoanRequest(id, peerKey, link.Name, amount));
                }
                if (_incomingLoans.ContainsKey(id) || account.FundedRequests.Contains(id)) SendLoan(link, LoanMessage.RequestSeen, id);
                break;
            case LoanMessage.RequestSeen:
                if (_askedLoans.TryGetValue(peerKey, out var seen) && seen.Request.Id == id) {
                    _askedLoans[peerKey] = (seen.Request, true);
                }
                break;
            case LoanMessage.Decline:
                if (_askedLoans.TryGetValue(peerKey, out var ask) && ask.Request.Id == id) {
                    _askedLoans.Remove(peerKey);
                    if (account.Authorizations.Remove(id)) _loanSnapshotDirty = true;
                    Chat(Lang.Pick($"{link.Name} declined the request.", $"{link.Name} 婉拒了借款请求。"));
                }
                break;
            case LoanMessage.Transfer:
                ReceiveLoanTransfer(link, account, new RosaryTransfer {
                    RequestId = id, Amount = amount, Sequence = sequence, Repayment = update.PartCount == 1
                });
                break;
            case LoanMessage.Receipt:
                if (!CurrencyIsSettling && account.Pending?.RequestId == id && account.Acknowledge(sequence)) {
                    RecordLoanWallet();
                }
                break;
        }
    }

    private void ReceiveLoanTransfer(LoanLink link, RosaryLoanAccount account, RosaryTransfer transfer) {
        if (transfer.Sequence <= 0 || transfer.Amount <= 0) return;
        if (transfer.Sequence <= account.ReceivedSequence) {
            if (_loanRevision == _savedLoanRevision) {
                SendLoan(link, LoanMessage.Receipt, transfer.RequestId, sequence: transfer.Sequence);
            }
            return;
        }
        if (!CanSaveLoans || CurrencyIsSettling) return;
        int cap = GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money);
        if (!account.TryCredit(transfer, LooseRosaries, cap)) {
            if (transfer.Amount > cap - LooseRosaries && _deferredLoanNotices.Add(link.PeerKey)) {
                Chat(Lang.Pick("Make room in your purse to receive the pending rosaries.", "身上的念珠已接近上限，腾出空间后会自动到账。"));
            }
            return;
        }
        ChangeLoanPurse(transfer.Amount);
        _deferredLoanNotices.Remove(link.PeerKey);
        if (_askedLoans.TryGetValue(link.PeerKey, out var ask) && ask.Request.Id == transfer.RequestId) {
            _askedLoans.Remove(link.PeerKey);
        }
        RecordLoanWallet();
        Chat(transfer.Repayment
            ? Lang.Pick($"{link.Name} repaid {transfer.Amount} rosaries.", $"{link.Name} 还来了 {transfer.Amount} 枚念珠。")
            : Lang.Pick($"{link.Name} lent you {transfer.Amount} rosaries.", $"收到了 {link.Name} 借给你的 {transfer.Amount} 枚念珠。"));
    }
}
