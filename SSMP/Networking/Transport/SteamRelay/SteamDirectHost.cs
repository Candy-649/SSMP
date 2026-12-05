using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SSMP.Logging;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectHost {
    private const int EndpointLifetime = 10000;
    private const int FailureRetryDelay = 3000;
    private const int V6FailureRetryDelay = 30000;

    public static int? ConfiguredPort { get; set; }
    public static bool AcceptDirect { get; set; } = true;

    private static readonly byte[] PunchDatagram = SteamDirectProtocol.WritePunch();

    private readonly int _port;
    private readonly Func<Guid, SteamDirectLink?> _findLink;
    private readonly Listener _v4 = new(AddressFamily.InterNetwork);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _discoveryGate = new();
    private CancellationTokenSource? _discoveryLifetime = new();
    private Listener? _v6;

    public SteamDirectHost(int port, Func<Guid, SteamDirectLink?> findLink) {
        _port = port;
        _findLink = findLink;
    }

    public void Start() {
        Listen(_v4, null);
        FindOrRefreshEndpoint(_v4);
        StartV6();
    }

    /// <summary>
    /// A second listener for IPv6 only, so that the IPv4 listener stays exactly as it was.
    /// </summary>
    private void StartV6() {
        if (UdpCandidateSocket.Bind(AddressFamily.InterNetworkV6, _port) is not { } socket) return;
        var listener = new Listener(AddressFamily.InterNetworkV6);
        try {
            Listen(listener, socket);
        } catch (Exception e) {
            Logger.Info($"Steam UDP: no IPv6 listener ({e.GetType().Name})");
            socket.Dispose();
            StopListener(listener);
            return;
        }

        _v6 = listener;
        FindOrRefreshEndpoint(listener);
    }

    private void Listen(Listener listener, Socket? socket) {
        listener.Server.ClientConnectedEvent += client => OnClientConnected(listener.Server, client);
        if (socket == null) {
            listener.Server.Start(_port);
        } else {
            listener.Server.Start(_port, socket);
        }
    }

    public void Stop() {
        CancellationTokenSource? lifetime;
        lock (_discoveryGate) {
            lifetime = _discoveryLifetime;
            _discoveryLifetime = null;
        }
        lifetime?.Cancel();
        lifetime?.Dispose();

        StopListener(_v4);
        if (_v6 != null) StopListener(_v6);
    }

    private static void StopListener(Listener listener) {
        try {
            listener.Server.Stop();
        } catch (Exception e) {
            Logger.Warn($"Steam UDP: direct listener cleanup failed ({e.GetType().Name})");
        }
    }

    public void Offer(SteamRelayTransportClient client, Guid request, IPEndPoint[] guestCandidates) {
        if (client.DirectRefused) {
            Send(client, SteamDirectProtocol.WriteRefusal(request));
            return;
        }
        if (!client.CanOfferDirect) return;

        var v4 = FindOrRefreshEndpoint(_v4);
        var v6 = _v6 == null ? null : FindOrRefreshEndpoint(_v6);
        if (v4 == null && v6 == null) return;
        if (client.GetDirectOffer(request) is not { Closed: false } link) return;

        // Punched before the offer leaves, so the guest's first datagram already finds the way in open
        link.PunchToward(guestCandidates);
        Punch(link.PunchDue());

        if (v4 != null) {
            Send(client, SteamDirectProtocol.WriteOffer(
                request, link.Token, v4, _v4.Server.CertificateFingerprint, alternatePort: _port
            ));
        }
        if (v6 != null) {
            Send(client, SteamDirectProtocol.WriteOfferV6(request, link.Token, v6, _v6!.Server.CertificateFingerprint));
        }
    }

    private static void Send(SteamRelayTransportClient client, byte[] data) {
        SteamRelayMessaging.Send(
            client.SteamId, data, 0, data.Length, SteamDirectProtocol.ServerChannel, reliable: true
        );
    }

    public void Punch(IPEndPoint[]? targets) {
        if (targets == null) return;
        foreach (var target in targets) {
            var listener = target.AddressFamily == AddressFamily.InterNetworkV6 ? _v6 : _v4;
            try {
                listener?.Server.SendRaw(PunchDatagram, target);
            } catch (Exception e) when (e is SocketException or ObjectDisposedException) {
                // An unreachable candidate only means that this one does not open.
            }
        }
    }

    private IPEndPoint? FindOrRefreshEndpoint(Listener listener) {
        lock (_discoveryGate) {
            if (_discoveryLifetime == null) return null;
            var now = _clock.ElapsedMilliseconds;
            if (now < listener.ExpiresAt) return listener.Mapped;
            if (!listener.Discovering && now >= listener.RetryAt) {
                listener.Discovering = true;
                var cancellation = _discoveryLifetime.Token;
                _ = Task.Run(() => DiscoverEndpointAsync(listener, cancellation));
            }
            return null;
        }
    }

    private async Task DiscoverEndpointAsync(Listener listener, CancellationToken cancellation) {
        IPEndPoint? endpoint = null;
        try {
            var mapped = await listener.Discovery.DiscoverAsync(cancellation).ConfigureAwait(false);
            if (mapped != null && SteamDirectProtocol.IsPublic(mapped.Address)) endpoint = mapped;
        } catch (Exception) when (cancellation.IsCancellationRequested) {
            return;
        } catch (Exception e) {
            Logger.Warn($"Steam UDP: public endpoint discovery failed ({e.GetType().Name})");
        }

        var isV6 = listener.Family == AddressFamily.InterNetworkV6;
        bool changed;
        lock (_discoveryGate) {
            if (_discoveryLifetime == null) return;
            listener.Discovering = false;
            var now = _clock.ElapsedMilliseconds;
            changed = !listener.Told || listener.Mapped == null != (endpoint == null);
            listener.Told = true;
            listener.Mapped = endpoint;
            listener.ExpiresAt = endpoint == null ? 0 : now + EndpointLifetime;
            listener.RetryAt = endpoint == null ? now + (isV6 ? V6FailureRetryDelay : FailureRetryDelay) : 0;
        }

        if (isV6) {
            if (changed) {
                Logger.Info(endpoint == null
                    ? "Steam UDP: no public IPv6 endpoint; IPv6 is not offered"
                    : "Steam UDP: public IPv6 endpoint discovered automatically");
            }
            return;
        }

        Logger.Info(endpoint == null
            ? "Steam UDP: no public endpoint discovered; using Steam relay"
            : "Steam UDP: public endpoint discovered automatically");
    }

    private void OnClientConnected(UdpEncryptedTransportServer server, IEncryptedTransportClient client) {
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
                server.ConfirmSidecarClient(client) &&
                found.Attach(client.Send, () => server.DisconnectClient(client))) {
                bound = found;
                found.Receive(data, length);
                return;
            }

            rejected = true;
            server.DisconnectClient(client);
        };
    }

    private sealed class Listener {
        public readonly AddressFamily Family;
        public readonly UdpEncryptedTransportServer Server;
        public readonly StunEndpointDiscovery Discovery;
        public IPEndPoint? Mapped;
        public bool Discovering;
        public bool Told;
        public long ExpiresAt;
        public long RetryAt;

        public Listener(AddressFamily family) {
            Family = family;
            Discovery = new StunEndpointDiscovery(SendDiscovery, family);
            Server = new UdpEncryptedTransportServer(limitSidecarConnections: true, tryConsumeDatagram: TryConsume);
        }

        private void SendDiscovery(byte[] data, IPEndPoint endpoint) => Server.SendRaw(data, endpoint);

        private bool TryConsume(IPEndPoint source, byte[] data, int length) =>
            Discovery.TryConsume(source, data, length) || SteamDirectProtocol.IsPunch(data, length);
    }
}
