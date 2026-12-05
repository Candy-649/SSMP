using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SSMP.Logging;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// The joining side of the direct path. <see cref="Tick"/> and <see cref="ReceiveControl"/> run on the relay's poll
/// thread, which owns the attempt and the retry schedule; other threads only stop this or leave it a flag.
/// </summary>
internal sealed class SteamDirectGuest(ulong host, Action<byte[], int> receiveGame) {
    private const int OfferTimeout = 8000;
    private const int HelloInterval = 1000;
    private const int DiscoveryTimeout = 2500;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SteamDirectRetry _retry = new();
    private readonly object _gate = new();
    private Action? _onFallback;
    private bool _stopped;
    private Attempt? _attempt;
    private SteamDirectLink? _link;
    private int _rejected;
    private int _relayRenewed;

    public SteamDirectLink? Link => Volatile.Read(ref _link);

    public void Begin(Action onFallback) {
        lock (_gate) {
            if (!_stopped) _onFallback ??= onFallback;
        }
    }

    /// <summary>
    /// The game judged the direct path lossy or stalled while it was in use.
    /// </summary>
    public void RejectDirect() => Interlocked.Exchange(ref _rejected, 1);

    /// <summary>
    /// The game closed the Steam session to have it opened anew, which the next negotiation waits for.
    /// </summary>
    public void RelayRenewed() => Interlocked.Exchange(ref _relayRenewed, 1);

    public void Tick() {
        Attempt? attempt;
        lock (_gate) {
            if (_stopped || _onFallback == null) return;
            attempt = _attempt;
        }

        var now = _clock.ElapsedMilliseconds;
        _retry.Begin(now);
        if (Interlocked.Exchange(ref _rejected, 0) != 0) _retry.Reject();
        var relayRenewed = Interlocked.Exchange(ref _relayRenewed, 0) != 0;

        if (attempt == null) {
            if (relayRenewed) _retry.Defer(now);
            if (!_retry.Due(now)) return;
            if (!SteamRelayMessaging.SessionConnected(host)) {
                _retry.Defer(now);
                return;
            }
            Start();
            return;
        }

        if (attempt.Link is { } link) {
            if (link.Tick()) SendControl([SteamDirectProtocol.KeepAlive]);
            if (link.WasActive) _retry.Activated(now);
            if (relayRenewed && !link.WasActive) link.Fail("Steam relay is being reopened");
            if (link.Closed) {
                End(attempt, now, deferred: relayRenewed && !link.WasActive);
                return;
            }
            if (link.Attached) return;
        } else if (relayRenewed) {
            End(attempt, now, deferred: true);
            return;
        } else if (!attempt.Discovered) {
            return;
        } else {
            if (attempt.HelloFrom < 0) {
                attempt.HelloFrom = now;
                Logger.Info($"Steam UDP: direct attempt {_retry.Attempts}, {attempt.DescribeCandidates()}");
            }
            if (now - attempt.HelloFrom >= OfferTimeout) {
                Logger.Info("Steam UDP: no direct offer; using Steam relay");
                End(attempt, now, deferred: false);
                return;
            }
        }

        if (now >= attempt.NextHello) {
            attempt.NextHello = now + HelloInterval;
            SendControl(attempt.Hello());
        }
    }

    private void Start() {
        var attempt = new Attempt();
        lock (_gate) {
            if (_stopped) return;
            _attempt = attempt;
        }
        _retry.Started();
        _ = Task.Run(attempt.Discover);
    }

    private void End(Attempt attempt, long now, bool deferred) {
        lock (_gate) {
            if (ReferenceEquals(_attempt, attempt)) _attempt = null;
        }
        attempt.Dispose();

        // Sending while the session is being reopened would open it from this side, which the game is holding back
        if (!deferred && !attempt.Refused) SendControl(SteamDirectProtocol.WriteHello(attempt.Request, cancel: true));

        if (deferred) {
            _retry.Defer(now);
        } else {
            _retry.Ended(now);
        }

        if (_retry.WaitFrom(now) is { } wait) {
            Logger.Info($"Steam UDP: next direct attempt in {wait / 1000} s");
        } else if (_retry.Stopped) {
            Logger.Info("Steam UDP: no further direct attempts in this session");
        }
    }

    private void SendControl(byte[] data) {
        SteamRelayMessaging.Send(host, data, 0, data.Length, SteamDirectProtocol.ClientChannel, reliable: true);
    }

    public void ReceiveControl(byte[] data, int length) {
        Attempt? attempt;
        Action? onFallback;
        lock (_gate) {
            if (_stopped) return;
            attempt = _attempt;
            onFallback = _onFallback;
        }
        if (attempt == null || onFallback == null) return;

        var message = data.AsSpan(0, length);
        if (SteamDirectProtocol.TryReadRefusal(message, out var refused)) {
            if (refused != attempt.Request) return;
            attempt.Refused = true;
            RejectDirect();
            attempt.Link?.Fail("the host selected Steam relay");
            return;
        }

        var offer = SteamDirectProtocol.ReadOffer(message, attempt.Request) ??
                    SteamDirectProtocol.ReadOfferV6(message, attempt.Request);
        if (offer == null) return;

        var link = attempt.Link;
        if (link == null) {
            if (attempt.HelloFrom < 0 || _clock.ElapsedMilliseconds - attempt.HelloFrom >= OfferTimeout) return;
            link = new SteamDirectLink(offer.Token, receiveGame, onFallback, RefuseIfSlowerThanRelay);
            lock (_gate) {
                if (_stopped) return;
                attempt.Link = link;
                Volatile.Write(ref _link, link);
            }
        } else if (link.Token != offer.Token) {
            return;
        }

        attempt.Connect(link, offer.Endpoint, offer.Fingerprint, prebound: true);
        if (offer.AlternateEndpoint is { } alternate) {
            attempt.Connect(link, alternate, offer.Fingerprint, prebound: false);
        }
    }

    private string? RefuseIfSlowerThanRelay(int directPing) {
        int? relayPing;
        try {
            relayPing = SteamRelayMessaging.PingTo(host);
        } catch (Exception) {
            return null;
        }

        return SteamDirectHealth.SlowerThanRelay(directPing, relayPing)
            ? $"direct RTT {directPing} ms is slower than Steam relay at {relayPing} ms"
            : null;
    }

    public bool Stop() {
        Attempt? attempt;
        lock (_gate) {
            _stopped = true;
            attempt = _attempt;
            _attempt = null;
        }
        attempt?.Dispose();
        return Link?.Stop() == true;
    }

    private sealed class Attempt {
        public readonly Guid Request = Guid.NewGuid();
        public long HelloFrom = -1;
        public long NextHello;
        public SteamDirectLink? Link;
        public bool Refused;

        private readonly CancellationTokenSource _discovery = new(DiscoveryTimeout);
        private readonly HashSet<IPEndPoint> _tried = [];
        private readonly object _sync = new();
        private IPEndPoint[] _candidates = [];
        private Socket? _v4;
        private Socket? _v6;
        private int _connecting;
        private bool _discovered;
        private bool _disposed;

        public bool Discovered => Volatile.Read(ref _discovered);

        public void Discover() {
            try {
                var v4 = Adopt(UdpCandidateSocket.Bind(AddressFamily.InterNetwork), v6: false);
                var v6 = Adopt(UdpCandidateSocket.Bind(AddressFamily.InterNetworkV6), v6: true);
                var mapped4 = Task.Run(() => Map(v4));
                var mapped6 = Map(v6);
                var candidates = new List<IPEndPoint>(SteamDirectProtocol.MaxCandidates);
                if (mapped4.Result is { } first) candidates.Add(first);
                if (mapped6 is { } second) candidates.Add(second);
                Volatile.Write(ref _candidates, candidates.ToArray());
            } catch (Exception e) {
                Logger.Debug($"Steam UDP: own endpoint discovery failed ({e.GetType().Name})");
            } finally {
                Volatile.Write(ref _discovered, true);
            }
        }

        private IPEndPoint? Map(Socket? socket) =>
            socket != null && UdpCandidateSocket.Discover(socket, _discovery.Token) is { } mapped &&
            SteamDirectProtocol.IsPublic(mapped.Address)
                ? mapped
                : null;

        private Socket? Adopt(Socket? socket, bool v6) {
            lock (_sync) {
                if (_disposed) {
                    socket?.Dispose();
                    return null;
                }

                if (v6) {
                    _v6 = socket;
                } else {
                    _v4 = socket;
                }
                return socket;
            }
        }

        public byte[] Hello() {
            var candidates = Volatile.Read(ref _candidates);
            return candidates.Length == 0
                ? SteamDirectProtocol.WriteHello(Request)
                : SteamDirectProtocol.WriteCandidates(Request, candidates);
        }

        public string DescribeCandidates() {
            var own = Volatile.Read(ref _candidates);
            var v4 = Array.Exists(own, candidate => candidate.AddressFamily == AddressFamily.InterNetwork);
            var v6 = Array.Exists(own, candidate => candidate.AddressFamily == AddressFamily.InterNetworkV6);
            return $"own public IPv4 {(v4 ? "found" : "unknown")}, IPv6 {(v6 ? "found" : "none")}";
        }

        public void Connect(SteamDirectLink link, IPEndPoint endpoint, byte[] fingerprint, bool prebound) {
            Socket? socket = null;
            lock (_sync) {
                if (_disposed || link.Attached || !_tried.Add(endpoint)) return;
                if (prebound) {
                    if (endpoint.AddressFamily == AddressFamily.InterNetworkV6) {
                        (socket, _v6) = (_v6, null);
                    } else {
                        (socket, _v4) = (_v4, null);
                    }
                }
                _connecting++;
            }

            _ = Task.Run(() => {
                var attached = TryConnect(link, endpoint, fingerprint, socket);
                bool last;
                lock (_sync) last = --_connecting == 0;
                if (attached) {
                    var family = endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
                    Logger.Info($"Steam UDP: direct candidate connected over {family}");
                } else if (last && !link.Attached) {
                    link.Fail("no UDP candidate completed DTLS with framing");
                }
            });
        }

        public void Dispose() {
            Socket? v4, v6;
            lock (_sync) {
                if (_disposed) return;
                _disposed = true;
                (v4, _v4) = (_v4, null);
                (v6, _v6) = (_v6, null);
            }
            _discovery.Cancel();
            v4?.Dispose();
            v6?.Dispose();
        }
    }

    private static bool TryConnect(SteamDirectLink link, IPEndPoint endpoint, byte[] fingerprint, Socket? socket) {
        UdpEncryptedTransport? transport = null;
        var attached = false;
        try {
            socket ??= UdpCandidateSocket.Bind(endpoint.AddressFamily);
            if (socket == null || link.Closed) return false;

            var punch = SteamDirectProtocol.WritePunch();
            socket.SendTo(punch, endpoint);
            socket.SendTo(punch, endpoint);
            socket.Connect(endpoint);

            transport = new UdpEncryptedTransport(fingerprint, SteamDirectProtocol.IsPunch);
            var connected = socket;
            socket = null;
            transport.Connect(endpoint, connected);
            attached = transport.HandlesFragmentation && link.Attach(transport.Send, transport.Disconnect);
            if (attached) transport.DataReceivedEvent += link.Receive;
            return attached;
        } catch (Exception e) {
            Logger.Debug($"Steam UDP: direct candidate failed ({e.GetType().Name})");
            return false;
        } finally {
            socket?.Dispose();
            if (!attached && transport != null) {
                try {
                    transport.Disconnect();
                } catch (Exception e) {
                    Logger.Warn($"Steam UDP: direct link cleanup failed ({e.GetType().Name})");
                }
            }
        }
    }
}
