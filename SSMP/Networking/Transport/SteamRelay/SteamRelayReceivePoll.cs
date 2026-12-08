using System;
using System.Diagnostics;
using System.Threading;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamRelayReceivePoll {
    public const int BatchSize = 64;
    public const int IdleIntervalMs = 17;
    private const int ActiveIntervalMs = 6;
    private const int ActiveWindowMs = 100;
    private long _activeUntil;
    private const int MaxBatches = 4;
    private const int BudgetMs = 4;

    public long Drain(Func<int> receiveBatch, Stopwatch clock, CancellationToken cancellationToken) {
        var started = clock.ElapsedMilliseconds;
        var received = false;
        for (var i = 0; i < MaxBatches && !cancellationToken.IsCancellationRequested; i++) {
            var count = receiveBatch();
            received |= count > 0;
            if (count < BatchSize || clock.ElapsedMilliseconds - started >= BudgetMs) {
                break;
            }
        }

        return NextPollAt(started, clock.ElapsedMilliseconds, received);
    }

    internal long NextPollAt(long started, long finished, bool received) {
        if (received) _activeUntil = finished + ActiveWindowMs;
        var interval = finished < _activeUntil ? ActiveIntervalMs : IdleIntervalMs;
        return System.Math.Max(started + interval, finished + 1);
    }
}
