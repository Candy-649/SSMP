using System.Diagnostics;
using SSMP.Networking.Transport.SteamRelay;

namespace ProtocolCheck;

internal static class SteamReceivePollCheck {
    public static void Run() {
        CheckQueue(0, 1, 0);
        CheckQueue(63, 1, 0);
        CheckQueue(65, 2, 0);
        CheckQueue(257, 4, 1);

        CheckCadence();
        var poll = new SteamRelayReceivePoll();
        using var stop = new CancellationTokenSource();
        var polls = 0;
        int CancelAfterBatch() {
            polls++;
            stop.Cancel();
            return SteamRelayReceivePoll.BatchSize;
        }
        poll.Drain(CancelAfterBatch, new Stopwatch(), stop.Token);
        poll.Drain(CancelAfterBatch, new Stopwatch(), stop.Token);
        if (polls != 1) throw new InvalidOperationException("Polled a cancelled channel.");

        var clock = Stopwatch.StartNew();
        polls = 0;
        int SlowBatch() {
            polls++;
            Thread.Sleep(10);
            return SteamRelayReceivePoll.BatchSize;
        }
        poll.Drain(SlowBatch, clock, CancellationToken.None);
        if (polls != 1) throw new InvalidOperationException("Started another batch after the time budget.");

        Console.WriteLine("Steam receive poll passed: empty, partial, burst, active and idle intervals, batch limit, time budget and cancellation.");
    }

    private static void CheckCadence() {
        var poll = new SteamRelayReceivePoll();
        if (poll.NextPollAt(0, 0, false) != 17 ||
            poll.NextPollAt(17, 19, true) != 23 ||
            poll.NextPollAt(23, 23, false) != 29 ||
            poll.NextPollAt(100, 100, true) != 106 ||
            poll.NextPollAt(199, 199, false) != 205 ||
            poll.NextPollAt(205, 205, false) != 222 ||
            poll.NextPollAt(500, 540, true) != 541) {
            throw new InvalidOperationException("Relay polling failed to follow activity, idle time or a slow drain.");
        }
    }

    private static void CheckQueue(int queued, int expectedPolls, int expectedRemaining) {
        var polls = 0;
        var initialCount = queued;
        int TakeBatch() {
            polls++;
            var taken = Math.Min(queued, SteamRelayReceivePoll.BatchSize);
            queued -= taken;
            return taken;
        }
        var next = new SteamRelayReceivePoll().Drain(TakeBatch, new Stopwatch(), CancellationToken.None);
        if (next != (initialCount == 0 ? 17 : 6)) {
            throw new InvalidOperationException($"Unexpected first interval {next} for {initialCount} queued messages.");
        }
        if (polls != expectedPolls || queued != expectedRemaining) {
            throw new InvalidOperationException($"Polled {polls} times with {queued} messages left.");
        }
    }
}
