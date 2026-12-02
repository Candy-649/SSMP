using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Save;

internal sealed class RosaryTransfer {
    public long Sequence { get; set; }
    public string RequestId { get; set; } = "";
    public int Amount { get; set; }
    public bool Repayment { get; set; }
}

internal sealed class RosaryLoanAccount {
    public string Name { get; set; } = "";
    public int Owed { get; set; }
    public int OwedToYou { get; set; }
    public long SentSequence { get; set; }
    public long ReceivedSequence { get; set; }
    public RosaryTransfer? Pending { get; set; }
    public Dictionary<string, int> Authorizations { get; set; } = new();
    public HashSet<string> FundedRequests { get; set; } = new();

    public bool Authorize(string requestId, int amount) {
        return amount > 0 && !string.IsNullOrEmpty(requestId) && Authorizations.TryAdd(requestId, amount);
    }

    public bool TryDebit(string requestId, int amount, bool repayment, int wallet) {
        if (Pending != null || amount <= 0 || amount > wallet || SentSequence == long.MaxValue) {
            return false;
        }

        if (repayment) {
            if (amount > Owed) {
                return false;
            }
            Owed -= amount;
        } else {
            if (amount > int.MaxValue - OwedToYou || string.IsNullOrEmpty(requestId) || !FundedRequests.Add(requestId)) {
                return false;
            }
            OwedToYou += amount;
        }

        Pending = new RosaryTransfer {
            Sequence = ++SentSequence, RequestId = requestId, Amount = amount, Repayment = repayment
        };
        return true;
    }

    public bool TryCredit(RosaryTransfer transfer, int wallet, int cap) {
        var amount = transfer.Amount;
        if (transfer.Sequence <= 0 || transfer.Sequence - 1 != ReceivedSequence ||
            amount <= 0 || wallet < 0 || amount > (long) cap - wallet) {
            return false;
        }

        if (transfer.Repayment) {
            if (amount > OwedToYou) {
                return false;
            }
            OwedToYou -= amount;
        } else {
            if (amount > int.MaxValue - Owed ||
                !Authorizations.TryGetValue(transfer.RequestId, out var approved) || approved != amount) {
                return false;
            }
            Authorizations.Remove(transfer.RequestId);
            Owed += amount;
        }

        ReceivedSequence = transfer.Sequence;
        return true;
    }

    public bool Acknowledge(long sequence) {
        if (Pending == null || Pending.Sequence != sequence) {
            return false;
        }
        Pending = null;
        return true;
    }
}
