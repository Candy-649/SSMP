using System;
using System.Diagnostics;
using System.Threading;
using SSMP.Game;
using SSMP.Logging;

namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// The thread of one half of the transport over Steam's relay network that looks for messages, on a steady schedule.
/// </summary>
/// <param name="name">What its loop is called in the log, and its thread after it.</param>
/// <param name="look">Looks for messages and hands them on.</param>
internal sealed class SteamRelayPoller(string name, Action look) {
    /// <summary>
    /// How long there is between two looks, in milliseconds, matching the ~58Hz of the older Steam transport.
    /// </summary>
    private const long Interval = 17;

    /// <summary>
    /// How far behind the schedule may fall, in milliseconds, before it is simply reset.
    /// </summary>
    private const long MaxLag = 500;

    /// <summary>
    /// The time this has existed for, which the loop marks each time it looks for messages.
    /// </summary>
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>
    /// When the loop last looked for messages, on <see cref="_clock"/>.
    /// </summary>
    private long _lastLooked;

    private CancellationTokenSource? _tokenSource;
    private Thread? _thread;

    /// <summary>
    /// How long ago the loop last looked for messages, in milliseconds.
    /// </summary>
    public long SinceLastLook => _clock.ElapsedMilliseconds - Interlocked.Read(ref _lastLooked);

    /// <summary>
    /// Starts looking for messages.
    /// </summary>
    public void Start() {
        var tokenSource = new CancellationTokenSource();
        _tokenSource = tokenSource;
        _thread = new Thread(() => Loop(tokenSource.Token)) {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = $"Steam Relay {name}"
        };
        _thread.Start();
    }

    /// <summary>
    /// Stops looking for messages, and waits until the thread is done with those it has.
    /// </summary>
    public void Stop() {
        _tokenSource?.Cancel();
        if (_thread != null && !_thread.Join(5000)) {
            Logger.Warn($"Steam relay: the thread of the {name} did not finish within five seconds");
        }

        _thread = null;
        _tokenSource?.Dispose();
        _tokenSource = null;
    }

    /// <summary>
    /// Looks for messages on the schedule until this is stopped or Steam shuts down.
    /// </summary>
    private void Loop(CancellationToken cancellationToken) {
        var nextLook = _clock.ElapsedMilliseconds;
        using var waitHandle = new ManualResetEventSlim(false);
        while (!cancellationToken.IsCancellationRequested) {
            try {
                if (!SteamManager.IsInitialized) {
                    Logger.Info($"Steam relay: Steam shut down, leaving the {name}");
                    break;
                }

                var now = _clock.ElapsedMilliseconds;
                Interlocked.Exchange(ref _lastLooked, now);
                if (now > nextLook + MaxLag) {
                    nextLook = now;
                }

                if (nextLook > now) {
                    try {
                        waitHandle.Wait((int) (nextLook - now), cancellationToken);
                    } catch (OperationCanceledException) {
                        break;
                    }
                }

                look();
                nextLook += Interval;
            } catch (InvalidOperationException e) when (e.Message.Contains("Steamworks is not initialized")) {
                Logger.Info($"Steam relay: Steamworks shut down while receiving, leaving the {name}");
                break;
            } catch (ThreadAbortException) {
                Logger.Info($"Steam relay: the thread was aborted, leaving the {name}");
                break;
            } catch (Exception e) {
                Logger.Error($"Steam relay: error in the {name}: {e}");
                nextLook = _clock.ElapsedMilliseconds + Interval;
            }
        }

        Logger.Info($"Steam relay: {name} exited cleanly");
    }
}
