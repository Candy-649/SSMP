using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using SSMP.Logging;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectLink(
    Guid token, Action<byte[], int> receiveGame, Action onFallback, Func<int, string?>? refuse = null
) {
    private const int KeepAliveInterval = 5000;
    private const int PunchInterval = 250;

    private readonly SteamDirectHealth _health = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private Action<byte[], int, int>? _send;
    private Action? _close;
    private bool _closed;
    private bool _wasActive;
    private bool _peerReady;
    private bool _admitted = refuse == null;
    private long _keepAliveAt;
    private IPEndPoint[] _punchTargets = [];
    private long _punchAt;
    private bool Ready => _health.Active && _peerReady && _admitted;

    public Guid Token { get; } = token;

    public bool Active {
        get {
            lock (_gate) return Ready;
        }
    }

    public bool Closed {
        get {
            lock (_gate) return _closed;
        }
    }

    public int? Ping {
        get {
            lock (_gate) return Ready ? _health.Ping : null;
        }
    }

    public bool Attached {
        get {
            lock (_gate) return _send != null;
        }
    }

    public bool WasActive {
        get {
            lock (_gate) return _wasActive;
        }
    }

    public void PunchToward(IPEndPoint[] targets) {
        lock (_gate) {
            if (_closed || _send != null) return;
            _punchTargets = targets;
            _punchAt = 0;
        }
    }

    /// <summary>
    /// Where to send hole-punch datagrams now, while no encrypted session has been bound to this link.
    /// </summary>
    public IPEndPoint[]? PunchDue() {
        lock (_gate) {
            if (_closed || _send != null || _punchTargets.Length == 0) return null;
            var now = _clock.ElapsedMilliseconds;
            if (now < _punchAt) return null;
            _punchAt = now + PunchInterval;
            return _punchTargets;
        }
    }

    public bool Attach(Action<byte[], int, int> send, Action close) {
        lock (_gate) {
            if (_closed || _send != null) return false;
            _send = send;
            _close = close;
            return true;
        }
    }

    public bool Tick() {
        lock (_gate) {
            if (_closed) return false;
            var now = _clock.ElapsedMilliseconds;
            if (ProbeTimedOut(now)) return false;

            if (_send != null && _health.Tick(now) is { } id) {
                SendProbe(id, reply: false);
            }

            if (!Ready || now < _keepAliveAt) return false;
            _keepAliveAt = now + KeepAliveInterval;
            return true;
        }
    }

    public void Receive(byte[] data, int length) {
        lock (_gate) {
            if (_closed || _send == null) return;
            var now = _clock.ElapsedMilliseconds;
            if (ProbeTimedOut(now)) return;
            if (SteamDirectProtocol.TryReadProbe(data.AsSpan(0, length), out var probe)) {
                if (probe.Token != Token || probe.Id == 0 || probe.Kind > 3) return;
                if ((probe.Kind & 1) == 0) {
                    SendProbe(probe.Id, reply: true);
                } else {
                    _health.ReceivePong(probe.Id, now);
                }
                if (_health.Active && !_admitted) {
                    if (refuse!(_health.BestPing ?? 0) is { } reason) {
                        Close(fallback: true, reason);
                        return;
                    }
                    _admitted = true;
                }
                _peerReady |= (probe.Kind & 2) != 0;
                if (Ready && !_wasActive) {
                    _wasActive = true;
                    Logger.Info($"Steam UDP: direct link active, RTT {_health.Ping} ms");
                }
                return;
            }
        }
        receiveGame(data, length);
    }

    private bool ProbeTimedOut(long now) {
        _health.CheckTimeout(now);
        if (!_health.Expired && (_wasActive || now < SteamDirectHealth.InitialTimeout)) return false;
        Close(fallback: true, "probe timed out");
        return true;
    }

    private void SendProbe(uint id, bool reply) {
        var probe = SteamDirectProtocol.WriteProbe(Token, id, reply, _health.Active && _admitted);
        TrySendLocked(probe, 0, probe.Length);
    }

    public bool TrySend(byte[] data, int offset, int length) {
        lock (_gate) {
            return Ready && length <= UdpMessageFraming.SingleDatagramPayloadLimit && TrySendLocked(data, offset, length);
        }
    }

    private bool TrySendLocked(byte[] data, int offset, int length) {
        if (_send == null) return false;
        try {
            _send(data, offset, length);
            return true;
        } catch (Exception e) {
            Close(fallback: true, e.GetType().Name);
            return false;
        }
    }

    public void Fail(string reason) {
        lock (_gate) Close(fallback: true, reason);
    }

    public bool FailIfActive(string reason) {
        lock (_gate) {
            if (!Ready) return false;
            Close(fallback: true, reason);
            return true;
        }
    }

    public bool Stop() {
        lock (_gate) {
            var wasActive = _wasActive;
            Close(fallback: false, "");
            return wasActive;
        }
    }

    private void Close(bool fallback, string reason) {
        if (_closed) return;
        _closed = true;
        _health.Expire();
        _send = null;
        if (_close is { } close) {
            _close = null;
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    close();
                } catch (Exception e) {
                    Logger.Warn($"Steam UDP: direct link cleanup failed ({e.GetType().Name})");
                }
            });
        }

        if (fallback) {
            if (_wasActive) onFallback();
            Logger.Info($"Steam UDP: using Steam relay ({reason})");
        }
    }
}
