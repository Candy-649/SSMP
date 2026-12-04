using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SSMP.Logging;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectHost {
    private const int EndpointLifetime = 10000;
    private const int FailureRetryDelay = 3000;

    public static int? ConfiguredPort { get; set; }
    public static bool AcceptDirect { get; set; } = true;

    private readonly int _port;
    private readonly Func<Guid, SteamDirectLink?> _findLink;
    private readonly UdpEncryptedTransportServer _server;
    private readonly StunEndpointDiscovery _discovery;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _discoveryGate = new();
    private CancellationTokenSource? _discoveryLifetime = new();
    private IPEndPoint? _mappedEndpoint;
    private bool _discovering;
    private long _expiresAt;
    private long _retryAt;

    public SteamDirectHost(int port, Func<Guid, SteamDirectLink?> findLink) {
        _port = port;
        _findLink = findLink;
        _discovery = new StunEndpointDiscovery(SendDiscovery);
        _server = new UdpEncryptedTransportServer(limitSidecarConnections: true, tryConsumeDatagram: _discovery.TryConsume);
    }

    public void Start() {
        _server.ClientConnectedEvent += OnClientConnected;
        _server.Start(_port);
        FindOrRefreshEndpoint();
    }

    public void Stop() {
        CancellationTokenSource? lifetime;
        lock (_discoveryGate) {
            lifetime = _discoveryLifetime;
            _discoveryLifetime = null;
        }
        lifetime?.Cancel();
        lifetime?.Dispose();

        _server.ClientConnectedEvent -= OnClientConnected;
        try {
            _server.Stop();
        } catch (Exception e) {
            Logger.Warn($"Steam UDP: direct listener cleanup failed ({e.GetType().Name})");
        }
    }

    public void Offer(SteamRelayTransportClient client, Guid request) {
        if (!client.CanOfferDirect || FindOrRefreshEndpoint() is not { } endpoint) return;
        if (client.GetDirectOffer(request) is not { Closed: false } link) return;
        var fingerprint = _server.CertificateFingerprint;
        var offer = SteamDirectProtocol.WriteOffer(request, link.Token, endpoint, fingerprint, alternatePort: _port);
        SteamRelayMessaging.Send(client.SteamId, offer, 0, offer.Length, SteamDirectProtocol.ServerChannel, reliable: true);
        if (endpoint.Port != _port) {
            var legacyOffer = SteamDirectProtocol.WriteOffer(
                request, link.Token, new IPEndPoint(endpoint.Address, _port), fingerprint
            );
            SteamRelayMessaging.Send(
                client.SteamId, legacyOffer, 0, legacyOffer.Length, SteamDirectProtocol.ServerChannel, reliable: true
            );
        }
    }

    private IPEndPoint? FindOrRefreshEndpoint() {
        lock (_discoveryGate) {
            if (_discoveryLifetime == null) return null;
            var now = _clock.ElapsedMilliseconds;
            if (now < _expiresAt) return _mappedEndpoint;
            if (!_discovering && now >= _retryAt) {
                _discovering = true;
                var cancellation = _discoveryLifetime.Token;
                _ = Task.Run(() => DiscoverEndpointAsync(cancellation));
            }
            return null;
        }
    }

    private async Task DiscoverEndpointAsync(CancellationToken cancellation) {
        IPEndPoint? endpoint = null;
        try {
            var mapped = await _discovery.DiscoverAsync(cancellation).ConfigureAwait(false);
            if (mapped != null && SteamDirectProtocol.IsPublicV4(mapped.Address)) endpoint = mapped;
        } catch (Exception) when (cancellation.IsCancellationRequested) {
            return;
        } catch (Exception e) {
            Logger.Warn($"Steam UDP: public endpoint discovery failed ({e.GetType().Name})");
        }

        lock (_discoveryGate) {
            if (_discoveryLifetime == null) return;
            _discovering = false;
            var now = _clock.ElapsedMilliseconds;
            _mappedEndpoint = endpoint;
            _expiresAt = endpoint == null ? 0 : now + EndpointLifetime;
            _retryAt = endpoint == null ? now + FailureRetryDelay : 0;
        }

        Logger.Info(endpoint == null
            ? "Steam UDP: no public endpoint discovered; using Steam relay"
            : "Steam UDP: public endpoint discovered automatically");
    }

    private void SendDiscovery(byte[] data, IPEndPoint endpoint) => _server.SendRaw(data, endpoint);

    private void OnClientConnected(IEncryptedTransportClient client) {
        SteamDirectLink? bound = null;
        var rejected = false;
        client.DataReceivedEvent += (data, length) => {
            if (bound != null) {
                bound.Receive(data, length);
                return;
            }
            if (rejected) return;

            if (client is ITransportFragmentation { HandlesFragmentation: true } &&
                SteamDirectProtocol.TryReadProbe(data.AsSpan(0, length), out var probe) &&
                probe is { Kind: 0 or 2, Id: > 0 } &&
                _findLink(probe.Token) is { Closed: false } found &&
                _server.ConfirmSidecarClient(client) &&
                found.Attach(client.Send, () => _server.DisconnectClient(client))) {
                bound = found;
                found.Receive(data, length);
                return;
            }

            rejected = true;
            _server.DisconnectClient(client);
        };
    }
}
