using System.Text.Json;
using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class RosaryLoanCheck {
    public static void Run() {
        CheckBorrowAndRepay();
        CheckTransferLimits();
        CheckReconnect();
        Console.WriteLine("Rosary loans passed: loan, partial and full repayment, retries, account isolation, wallet limits and reconnect.");
    }

    private static void CheckBorrowAndRepay() {
        var borrower = new RosaryLoanAccount();
        var lender = new RosaryLoanAccount();
        var other = new RosaryLoanAccount();
        var request = Guid.NewGuid().ToString("N");
        borrower.Authorize(request, 40);

        Expect(!lender.TryDebit(request, 40, false, 39), "Spending before confirmation must prevent the loan.");
        Expect(lender.TryDebit(request, 40, false, 85), "The lender should be able to lend 40 of 85 rosaries.");
        var loan = lender.Pending!;
        Expect(!lender.TryDebit(request, 40, false, 45), "Repeated confirmation must not debit twice.");
        Expect(!other.TryCredit(loan, 60, 999), "A different borrower never requested the loan.");
        Expect(borrower.TryCredit(loan, 60, 999), "The approved borrower must receive the credit.");
        Expect(!borrower.TryCredit(loan, 100, 999), "A replay before acknowledgment must not credit again.");
        lender.Acknowledge(loan.Sequence);
        Expect(lender.Pending == null, "An acknowledged transfer should stop retrying.");
        Expect(!lender.TryDebit(request, 40, false, 45), "A delayed confirmation must not re-open a settled request.");
        Expect(borrower.Owed == 40 && lender.OwedToYou == 40, "The debt must match on both sides.");
        Expect(!borrower.TryDebit(Guid.NewGuid().ToString("N"), 41, true, 100), "Overpayment must fail.");

        foreach (var amount in new[] { 10, 30 }) {
            var previous = borrower.Owed;
            Expect(borrower.TryDebit(Guid.NewGuid().ToString("N"), amount, true, 60), "Repayment should be affordable.");
            var repayment = borrower.Pending!;
            Expect(lender.TryCredit(repayment, 45, 999), "The lender should receive the repayment.");
            Expect(!lender.TryCredit(repayment, 45 + amount, 999), "Repayment was credited twice.");
            borrower.Acknowledge(repayment.Sequence);
            Expect(borrower.Owed == previous - amount && borrower.Owed == lender.OwedToYou, "Both debt records should decrease.");
        }
        Expect(borrower.Owed == 0 && lender.OwedToYou == 0, "The debt should be settled.");
    }

    private static void CheckTransferLimits() {
        var borrower = new RosaryLoanAccount();
        var lender = new RosaryLoanAccount();
        var request = Guid.NewGuid().ToString("N");
        borrower.Authorize(request, 20);
        foreach (var amount in new[] { 0, -1, int.MinValue }) {
            Expect(!lender.TryDebit(request, amount, false, 100), "Amounts must be positive.");
        }
        Expect(lender.TryDebit(request, 20, false, 20), "The exact available balance should be spendable.");
        var loan = lender.Pending!;
        var changed = new RosaryTransfer { Sequence = loan.Sequence, RequestId = request, Amount = 10 };
        Expect(!borrower.TryCredit(changed, 0, 100), "The lender must not change the requested amount.");
        changed.Amount = 20;
        changed.Sequence++;
        Expect(!borrower.TryCredit(changed, 0, 100), "Out-of-order deliveries must not skip an unsettled transfer.");
        Expect(!borrower.TryCredit(loan, int.MaxValue - 1, int.MaxValue), "Credit must not overflow the wallet.");
        Expect(borrower.Owed == 0, "Credit that did not fit must not create a debt.");
        lender.Acknowledge(loan.Sequence + 1);
        Expect(lender.Pending != null, "An unrelated acknowledgment must not clear a transfer.");
        Expect(borrower.TryCredit(loan, 80, 100), "The same transfer can settle after the borrower makes room.");
    }

    private static void CheckReconnect() {
        var lender = new RosaryLoanAccount();
        var borrower = new RosaryLoanAccount();
        var request = Guid.NewGuid().ToString("N");
        Expect(borrower.Authorize(request, 40), "The first request should be authorized.");
        Expect(lender.TryDebit(request, 40, false, 85), "The lender should create a pending transfer.");
        lender = Reload(lender);
        borrower = Reload(borrower);
        var loan = lender.Pending ?? throw new InvalidOperationException("Disconnected lender lost the outgoing transfer.");
        Expect(borrower.TryCredit(loan, 60, 999), "Reconnect should finish a transfer that did not arrive.");
        borrower = Reload(borrower);
        Expect(!borrower.TryCredit(loan, 100, 999), "A lost acknowledgment and reload must not duplicate credit.");
        Expect(lender.Acknowledge(borrower.ReceivedSequence), "The restored receipt should release the lender's pending transfer.");

        Expect(borrower.TryDebit(Guid.NewGuid().ToString("N"), 10, true, 100),
            "The borrower should be able to repay part of a loan.");
        borrower = Reload(borrower);
        var repayment = borrower.Pending ?? throw new InvalidOperationException("Disconnected borrower lost the repayment.");
        Expect(lender.TryCredit(repayment, 45, 999), "Reconnect should deliver the pending repayment.");
        lender = Reload(lender);
        Expect(!lender.TryCredit(repayment, 55, 999), "Replaying the repayment must not change the balance.");
        Expect(borrower.Acknowledge(lender.ReceivedSequence) && lender.OwedToYou == 30 && borrower.Owed == 30,
            "After reconnect both sides must agree on the remaining balance.");
    }

    private static RosaryLoanAccount Reload(RosaryLoanAccount account) =>
        JsonSerializer.Deserialize<RosaryLoanAccount>(JsonSerializer.Serialize(account))!;

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
