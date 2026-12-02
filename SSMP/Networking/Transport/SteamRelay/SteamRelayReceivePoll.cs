using System;
using System.Diagnostics;
using System.Threading;

namespace SSMP.Networking.Transport.SteamRelay;

internal static class SteamRelayReceivePoll {
    public const int BatchSize = 64;
    private const int MaxBatches = 4;
    private const int BudgetMs = 4;

    public static void Drain(Func<int> receiveBatch, Stopwatch clock, CancellationToken cancellationToken) {
        var started = clock.ElapsedMilliseconds;
        for (var i = 0; i < MaxBatches && !cancellationToken.IsCancellationRequested; i++) {
            if (receiveBatch() < BatchSize || clock.ElapsedMilliseconds - started >= BudgetMs) {
                break;
            }
        }
    }
}
