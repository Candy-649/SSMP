using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SSMP.Logging;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectGuest(ulong host, Action<byte[], int> receiveGame) {
    private const int OfferTimeout = 8000;
    private const int HelloInterval = 1000;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Guid _request = Guid.NewGuid();
    private readonly object _gate = new();
    private long _requestedAt = -1;
    private long _nextHello;
    private bool _stopped;
    private int _cancelPending;
    private Action? _onFallback;
    private SteamDirectLink? _link;

    public SteamDirectLink? Link => Volatile.Read(ref _link);

    public void Begin(Action onFallback) {
        lock (_gate) {
            if (_stopped || _requestedAt >= 0) return;
            _onFallback = onFallback;
            _requestedAt = _clock.ElapsedMilliseconds;
        }
    }

    public void Tick() {
        if (Interlocked.Exchange(ref _cancelPending, 0) != 0) {
            SendControl(SteamDirectProtocol.WriteHello(_request, cancel: true));
        }

        if (Link is { } link) {
            if (link.Tick()) SendControl([SteamDirectProtocol.KeepAlive]);
            return;
        }

        lock (_gate) {
            if (_stopped || _requestedAt < 0) return;
            var now = _clock.ElapsedMilliseconds;
            if (now - _requestedAt >= OfferTimeout) {
                _stopped = true;
                Logger.Info("Steam UDP: no direct offer; using Steam relay");
                return;
            }

            if (now >= _nextHello) {
                _nextHello = now + HelloInterval;
                SendControl(SteamDirectProtocol.WriteHello(_request));
            }
        }
    }

    private void SendControl(byte[] data) {
        SteamRelayMessaging.Send(host, data, 0, data.Length, SteamDirectProtocol.ClientChannel, reliable: true);
    }

    public void ReceiveOffer(byte[] data, int length) {
        if (SteamDirectProtocol.ReadOffer(data.AsSpan(0, length), _request) is not { } offer) return;
        SteamDirectLink link;
        lock (_gate) {
            if (_stopped || _onFallback == null || _link != null ||
                _clock.ElapsedMilliseconds - _requestedAt >= OfferTimeout) return;
            link = new SteamDirectLink(offer.Token, receiveGame, _onFallback);
            Volatile.Write(ref _link, link);
        }
        _ = ConnectCandidatesAsync(link, offer);
    }

    private static async Task ConnectCandidatesAsync(SteamDirectLink link, SteamDirectProtocol.DirectOffer offer) {
        var primary = Task.Run(() => TryConnect(link, offer.Endpoint, offer.Fingerprint));
        var alternate = offer.AlternateEndpoint is { } endpoint
            ? Task.Run(() => TryConnect(link, endpoint, offer.Fingerprint))
            : Task.FromResult(false);
        var connected = await Task.WhenAll(primary, alternate).ConfigureAwait(false);
        if (!connected[0] && !connected[1]) link.Fail("no UDP candidate completed DTLS with framing");
    }

    private static bool TryConnect(SteamDirectLink link, IPEndPoint endpoint, byte[] fingerprint) {
        if (link.Closed) return false;
        var transport = new UdpEncryptedTransport(fingerprint);
        var attached = false;
        try {
            transport.Connect(endpoint.Address.ToString(), endpoint.Port);
            attached = transport.HandlesFragmentation && link.Attach(transport.Send, transport.Disconnect);
            if (attached) transport.DataReceivedEvent += link.Receive;
            return attached;
        } catch (Exception e) {
            Logger.Debug($"Steam UDP: direct candidate failed ({e.GetType().Name})");
            return false;
        } finally {
            if (!attached) {
                try {
                    transport.Disconnect();
                } catch (Exception e) {
                    Logger.Warn($"Steam UDP: direct link cleanup failed ({e.GetType().Name})");
                }
            }
        }
    }

    public void FinishSelection() {
        lock (_gate) {
            if (_stopped || _link?.FreezeIfReady() == true) return;
            _stopped = true;
            if (_requestedAt >= 0) Interlocked.Exchange(ref _cancelPending, 1);
            Logger.Info("Steam UDP: direct link not ready at save selection; using Steam relay");
        }
    }

    public bool Stop() {
        lock (_gate) {
            _stopped = true;
            return _link?.Stop() == true;
        }
    }
}
