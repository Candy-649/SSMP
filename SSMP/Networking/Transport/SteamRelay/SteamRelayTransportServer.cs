using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SSMP.Game;
using SSMP.Logging;
using SSMP.Networking.Transport.Common;
using Steamworks;

namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// The server half of a transport that carries the game over Steam's relay network.
/// </summary>
internal sealed class SteamRelayTransportServer : IEncryptedTransportServer {
    /// <summary>
    /// Polling interval in milliseconds, matching the old transport's ~58Hz.
    /// </summary>
    private const double PollIntervalMS = 17.2;

    /// <summary>
    /// How far behind the poll schedule may fall before it is simply reset.
    /// </summary>
    private const long MaxLagMS = 500;

    /// <summary>
    /// How often, in milliseconds, a player whose session was accepted and from whom nothing has arrived is written
    /// down, and how many times: a joining player gives up after 30 seconds.
    /// </summary>
    private const int SilenceToldEvery = 5000;

    /// <summary>
    /// How many times a player who has sent nothing that arrived is written down.
    /// </summary>
    private const int SilenceToldTimes = 5;

    /// <inheritdoc />
    public event Action<IEncryptedTransportClient>? ClientConnectedEvent;

    /// <summary>
    /// Connected players by Steam ID.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, SteamRelayTransportClient> _clients =
        new(Environment.ProcessorCount, 8);

    /// <summary>
    /// Reused buffer of message pointers for draining the channel.
    /// </summary>
    private readonly IntPtr[] _messageBuffer = new IntPtr[SteamRelayReceivePoll.BatchSize];

    private volatile bool _isRunning;

    private Callback<SteamNetworkingMessagesSessionFailed_t>? _sessionFailedCallback;

    private CancellationTokenSource? _receiveTokenSource;
    private Thread? _receiveThread;
    private SteamRelayLoopbackChannel? _loopbackChannel;
    private SteamDirectHost? _directHost;
    private Action<ulong, byte[], int>? _onDirectControl;

    /// <summary>
    /// The time this server has run for, which the receive loop marks each time it looks for messages.
    /// </summary>
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>
    /// When the receive loop last looked for messages, on <see cref="_clock"/>.
    /// </summary>
    private long _lastLookedMs;

    /// <summary>
    /// What writes down, by Steam ID, a player whose session was accepted and from whom nothing has arrived yet.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, Timer> _silenceWatches = new();

    /// <inheritdoc />
    public void Start(int port) {
        if (!SteamManager.IsInitialized) {
            throw new InvalidOperationException("Cannot host over the Steam relay: Steam is not running");
        }

        if (_isRunning) {
            Logger.Warn("Steam relay: server already running");
            return;
        }

        _isRunning = true;

        // Warms the relay network before anyone tries to join
        SteamNetworkingUtils.InitRelayNetworkAccess();
        SteamRelayMessaging.WaitLongerThanTheMod();
        SteamRelayRecorder.Start();

        // The players of the last game hosted here were told that it closed, and what they still sent is not for this
        // one, which took it as players who had just come (10-22)
        SteamRelayMessaging.CloseGoodbyesNow("as a new game is hosted here");
        var dropped = SteamRelayMessaging.DropAll(SteamRelayMessaging.ClientToServerChannel, _messageBuffer);
        if (dropped > 0) {
            Logger.Info($"Steam relay: let go of {dropped} message(s) that players of the last game here still sent");
        }

        SteamRelayMessaging.TakeSessionRequests(TakeSession);
        _sessionFailedCallback = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnSessionFailed);

        _loopbackChannel = SteamRelayLoopbackChannel.GetOrCreate();
        _loopbackChannel.RegisterServer(this);

        if (SteamDirectHost.ConfiguredPort is { } directPort) {
            var directHost = new SteamDirectHost(directPort, FindDirectLink);
            try {
                directHost.Start();
                _directHost = directHost;
                Logger.Info($"Steam UDP: direct listener ready on UDP port {directPort}");
            } catch (Exception e) {
                Logger.Warn($"Steam UDP: starting the direct listener failed ({e.GetType().Name}); using Steam relay");
                directHost.Stop();
            }
        }

        Logger.Info($"Steam relay: server started, waiting for players; {SteamRelayMessaging.DescribeRelayNetwork()}");

        _receiveTokenSource = new CancellationTokenSource();
        _receiveThread = new Thread(ReceiveLoop) {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "Steam Relay Server Receive"
        };
        _receiveThread.Start();
    }

    /// <inheritdoc />
    public void Stop() {
        if (!_isRunning) return;

        Logger.Info("Steam relay: stopping server");

        _isRunning = false;
        _receiveTokenSource?.Cancel();

        if (_receiveThread != null) {
            if (!_receiveThread.Join(5000)) {
                Logger.Warn("Steam relay: server receive thread did not finish within five seconds");
            }

            _receiveThread = null;
        }

        _receiveTokenSource?.Dispose();
        _receiveTokenSource = null;

        foreach (var watch in _silenceWatches.Values) {
            watch.Dispose();
        }

        _silenceWatches.Clear();

        // Each player's session stays open for a moment, for the server's last word - that it is closing - to reach
        // them: closed at once, it never did (SteamRelayMessaging.CloseAfterGoodbye)
        foreach (var client in _clients.Values) {
            DisconnectClientInternal(client, afterGoodbye: true);
        }

        _clients.Clear();
        _directHost?.Stop();
        _directHost = null;

        if (_loopbackChannel != null) {
            _loopbackChannel.UnregisterServer();
            SteamRelayLoopbackChannel.ReleaseIfEmpty();
            _loopbackChannel = null;
        }

        SteamRelayMessaging.StopTakingSessionRequests(TakeSession);

        _sessionFailedCallback?.Dispose();
        _sessionFailedCallback = null;

        SteamRelayRecorder.Stop();

        Logger.Info("Steam relay: server stopped");
    }

    /// <inheritdoc />
    public void DisconnectClient(IEncryptedTransportClient client) {
        if (client is SteamRelayTransportClient relayClient) {
            DisconnectClientInternal(relayClient);
        }
    }

    /// <summary>
    /// Lets a player go, closing their session at once or after the last thing sent to them had time to arrive.
    /// </summary>
    /// <param name="client">The player.</param>
    /// <param name="afterGoodbye">Whether to leave their session open for a moment first (see
    /// <see cref="SteamRelayMessaging.CloseAfterGoodbye"/>).</param>
    private void DisconnectClientInternal(SteamRelayTransportClient client, bool afterGoodbye = false) {
        // Only this entry of the player: one that a session of theirs opened since is not this one to end, as a player
        // let go for silence while their next session already carried their messages lost those too (review of
        // 54f7161)
        var entry = new KeyValuePair<ulong, SteamRelayTransportClient>(client.SteamId, client);
        if (!((ICollection<KeyValuePair<ulong, SteamRelayTransportClient>>) _clients).Remove(entry)) return;
        client.CloseDirect();

        // Whichever way they leave: a player who heard nothing from here leaves by their own game's choice, which this
        // game is told as an ordinary leave, and this is all that is left to tell where its messages stopped
        SteamRelayRecorder.Forget(client.SteamId, "the link to them is closed");

        if (SteamManager.IsInitialized && client.SteamId != SteamUser.GetSteamID().m_SteamID) {
            if (afterGoodbye) {
                SteamRelayMessaging.CloseAfterGoodbye(client.SteamId);
            } else {
                var identity = SteamRelayMessaging.IdentityOf(client.SteamId);
                SteamNetworkingMessages.CloseSessionWithUser(ref identity);
            }
        }

        Logger.Info($"Steam relay: disconnected {client.SteamId}");
    }

    /// <summary>
    /// Accepts a player who wants to talk to this server (see <see cref="SteamRelayMessaging.TakeSessionRequests"/>).
    /// </summary>
    /// <returns>Whether this took the session, as it does anyone's while it runs.</returns>
    private bool TakeSession(SteamNetworkingIdentity identity) {
        if (!_isRunning) {
            return false;
        }

        var steamId = identity.GetSteamID64();

        Logger.Info($"Steam relay: session request from {steamId}");

        if (!SteamNetworkingMessages.AcceptSessionWithUser(ref identity)) {
            Logger.Warn($"Steam relay: could not accept the session with {steamId}");
            return true;
        }

        WatchForSilence(steamId);
        return true;
    }

    /// <summary>
    /// Writes down, every few seconds for half a minute, how the link to a player whose session was just accepted
    /// stands for as long as nothing from them has arrived, and when this server last looked for messages. Whether
    /// the player could not reach this machine, or this machine stopped looking, could not be told apart before.
    /// </summary>
    private void WatchForSilence(ulong steamId) {
        var acceptedAt = _clock.ElapsedMilliseconds;
        var told = 0;
        Timer? watch = null;
        watch = new Timer(_ => {
            if (!_isRunning || _clients.ContainsKey(steamId) || ++told > SilenceToldTimes) {
                if (watch != null && _silenceWatches.TryGetValue(steamId, out var current) && current == watch) {
                    _silenceWatches.TryRemove(steamId, out var _);
                }

                watch?.Dispose();
                return;
            }

            var now = _clock.ElapsedMilliseconds;
            Logger.Info(
                $"Steam relay: nothing from {steamId} has arrived in the {(now - acceptedAt) / 1000.0:F0}s since " +
                $"their session was accepted; {SteamRelayMessaging.DescribeSession(steamId)}; this server last " +
                $"looked for messages {now - Interlocked.Read(ref _lastLookedMs)} ms ago"
            );
        }, null, SilenceToldEvery, SilenceToldEvery);

        if (_silenceWatches.TryRemove(steamId, out var earlier)) {
            earlier.Dispose();
        }

        _silenceWatches[steamId] = watch;
    }

    /// <summary>
    /// Says why a player's session failed, and lets them go.
    /// </summary>
    private void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t failure) {
        if (!_isRunning) return;

        var info = failure.m_info;
        var steamId = info.m_identityRemote.GetSteamID64();

        // A session the player closed is no failure of theirs: it is how either side opens a link that carries nothing
        // anew (SteamRelayMessaging.RenewSession), and the next message opens the new one. Steam reports such a close
        // as a failure when something was still on its way over the session (GameNetworkingSockets' CheckConnection),
        // and letting the player go for it ended the game that the new session was about to carry on. A player who
        // leaves says so in a message of their own, or is let go once nothing has arrived from them for long enough
        if (info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer) {
            Logger.Info(
                $"Steam relay: {steamId} closed their session, which is not taken as their leaving: " +
                SteamRelayMessaging.DescribeFailure(info)
            );
            return;
        }

        Logger.Warn($"Steam relay: the session with {steamId} failed: {SteamRelayMessaging.DescribeFailure(info)}");

        if (_clients.TryGetValue(steamId, out var client) && client.DirectLink?.Active != true) {
            DisconnectClientInternal(client);
        }
    }

    /// <summary>
    /// Drains everything players have sent, registering anyone not seen before.
    /// </summary>
    private int ProcessIncomingPackets() {
        if (!_isRunning) return 0;

        var controls = SteamRelayMessaging.Drain(
            SteamDirectProtocol.ClientChannel, _messageBuffer, _directHost == null ? null : _onDirectControl ??= OnDirectControl
        );
        if (_directHost is { } directHost) {
            foreach (var entry in _clients) {
                if (entry.Value.DirectLink is not { } link) continue;
                if (link.Tick()) {
                    byte[] keepAlive = [SteamDirectProtocol.KeepAlive];
                    SteamRelayMessaging.Send(
                        entry.Key, keepAlive, 0, keepAlive.Length, SteamDirectProtocol.ServerChannel, reliable: true
                    );
                } else {
                    directHost.Punch(link.PunchDue());
                }
            }
        }
        return controls + SteamRelayMessaging.Drain(
            SteamRelayMessaging.ClientToServerChannel, _messageBuffer, _onMessage ??= OnMessage
        );
    }

    private void OnDirectControl(ulong sender, byte[] data, int size) {
        if (!_isRunning || !_clients.TryGetValue(sender, out var client)) return;
        if (SteamDirectProtocol.TryReadCandidates(data.AsSpan(0, size), out var request, out var candidates)) {
            _directHost?.Offer(client, request, candidates);
        } else if (SteamDirectProtocol.TryReadHello(data.AsSpan(0, size), out request)) {
            _directHost?.Offer(client, request, []);
        } else if (SteamDirectProtocol.TryReadHello(data.AsSpan(0, size), out request, cancel: true)) {
            client.CancelDirect(request);
        }
    }

    private SteamDirectLink? FindDirectLink(Guid token) {
        if (!_isRunning) return null;
        foreach (var entry in _clients) {
            if (entry.Value.DirectLink is { } link && link.Token == token) return link;
        }
        return null;
    }

    /// <summary>
    /// <see cref="OnMessage"/>, made once rather than a delegate on every poll.
    /// </summary>
    private Action<ulong, byte[], int>? _onMessage;

    /// <summary>
    /// Hands the data of a message drained from the players' channel to the player who sent it.
    /// </summary>
    private void OnMessage(ulong sender, byte[] data, int size) {
        var client = GetOrAddClient(sender);
        client?.RaiseDataReceived(data, size);
    }

    /// <summary>
    /// The player this message came from, registering them as newly connected if this is the first thing heard from
    /// them.
    /// </summary>
    private SteamRelayTransportClient? GetOrAddClient(ulong steamId) {
        if (_clients.TryGetValue(steamId, out var existing)) {
            return existing;
        }

        var client = new SteamRelayTransportClient(steamId);
        if (_clients.TryAdd(steamId, client)) {
            Logger.Info($"Steam relay: new player connected: {steamId}");
            if (steamId != SteamUser.GetSteamID().m_SteamID) {
                SteamRelayRecorder.Watch(steamId, SteamRelayMessaging.ClientToServerChannel);
            }

            ClientConnectedEvent?.Invoke(client);
            return client;
        }

        _clients.TryGetValue(steamId, out var raced);
        return raced;
    }

    /// <summary>
    /// Receives a packet from the local player hosting their own game.
    /// </summary>
    public void ReceiveLoopbackPacket(byte[] data, int length) {
        if (!_isRunning) return;

        try {
            var client = GetOrAddClient(SteamUser.GetSteamID().m_SteamID);
            client?.RaiseDataReceived(data, length);
        } catch (Exception e) {
            Logger.Error($"Steam relay: error handling a loopback packet: {e}");
        }
    }

    /// <summary>
    /// Polls for incoming messages on a steady schedule, the same way the older transport does.
    /// </summary>
    private void ReceiveLoop() {
        var tokenSource = _receiveTokenSource;
        if (tokenSource == null) return;

        var cancellationToken = tokenSource.Token;
        var stopwatch = Stopwatch.StartNew();
        Func<int> receiveBatch = ProcessIncomingPackets;
        var nextPollTime = stopwatch.ElapsedMilliseconds;
        const long pollInterval = (long)PollIntervalMS;

        using var waitHandle = new ManualResetEventSlim(false);

        while (_isRunning) {
            try {
                if (cancellationToken.IsCancellationRequested) break;

                if (!SteamManager.IsInitialized) {
                    Logger.Info("Steam relay: Steam shut down, leaving the server receive loop");
                    break;
                }

                Interlocked.Exchange(ref _lastLookedMs, _clock.ElapsedMilliseconds);

                var currentTime = stopwatch.ElapsedMilliseconds;
                if (currentTime > nextPollTime + MaxLagMS) {
                    nextPollTime = currentTime;
                }

                var waitTime = nextPollTime - currentTime;
                if (waitTime > 0) {
                    try {
                        waitHandle.Wait((int)waitTime, cancellationToken);
                    } catch (OperationCanceledException) {
                        break;
                    }
                }

                SteamRelayReceivePoll.Drain(receiveBatch, stopwatch, cancellationToken);
                nextPollTime += pollInterval;
            } catch (InvalidOperationException e) when (e.Message.Contains("Steamworks is not initialized")) {
                Logger.Info("Steam relay: Steamworks shut down while receiving, leaving the server loop");
                break;
            } catch (ThreadAbortException) {
                Logger.Info("Steam relay: server receive thread aborted, leaving the loop");
                break;
            } catch (Exception e) {
                Logger.Error($"Steam relay: error in the server receive loop: {e}");
                nextPollTime = stopwatch.ElapsedMilliseconds + pollInterval;
            }
        }

        Logger.Info("Steam relay: server receive loop exited cleanly");
    }
}
