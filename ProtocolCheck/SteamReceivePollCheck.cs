using System.Diagnostics;
using SSMP.Networking.Transport.SteamRelay;

namespace ProtocolCheck;

internal static class SteamReceivePollCheck {
    public static void Run() {
        CheckQueue(0, 1, 0);
        CheckQueue(63, 1, 0);
        CheckQueue(65, 2, 0);
        CheckQueue(257, 4, 1);

        using var stop = new CancellationTokenSource();
        var polls = 0;
        int CancelAfterBatch() {
            polls++;
            stop.Cancel();
            return SteamRelayReceivePoll.BatchSize;
        }
        SteamRelayReceivePoll.Drain(CancelAfterBatch, new Stopwatch(), stop.Token);
        SteamRelayReceivePoll.Drain(CancelAfterBatch, new Stopwatch(), stop.Token);
        if (polls != 1) throw new InvalidOperationException("Polled a cancelled channel.");

        var clock = Stopwatch.StartNew();
        polls = 0;
        int SlowBatch() {
            polls++;
            Thread.Sleep(10);
            return SteamRelayReceivePoll.BatchSize;
        }
        SteamRelayReceivePoll.Drain(SlowBatch, clock, CancellationToken.None);
        if (polls != 1) throw new InvalidOperationException("Started another batch after the time budget.");

        Console.WriteLine("Steam receive poll passed: empty, partial, burst, batch limit, time budget and cancellation.");
    }

    private static void CheckQueue(int queued, int expectedPolls, int expectedRemaining) {
        var polls = 0;
        int TakeBatch() {
            polls++;
            var taken = Math.Min(queued, SteamRelayReceivePoll.BatchSize);
            queued -= taken;
            return taken;
        }
        SteamRelayReceivePoll.Drain(TakeBatch, new Stopwatch(), CancellationToken.None);
        if (polls != expectedPolls || queued != expectedRemaining) {
            throw new InvalidOperationException($"Polled {polls} times with {queued} messages left.");
        }
    }
}
