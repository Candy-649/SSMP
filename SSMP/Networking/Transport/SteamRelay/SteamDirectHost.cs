using System;
using System.Net;
using SSMP.Logging;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.UDP;

namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectHost(IPEndPoint endpoint, Func<Guid, SteamDirectLink?> findLink) {
    public static IPEndPoint? ConfiguredEndpoint { get; set; }
    public static bool AcceptDirect { get; set; } = true;

    private readonly UdpEncryptedTransportServer _server = new(limitSidecarConnections: true);

    public void Start() {
        _server.ClientConnectedEvent += OnClientConnected;
        _server.Start(endpoint.Port);
    }

    public void Stop() {
        _server.ClientConnectedEvent -= OnClientConnected;
        try {
            _server.Stop();
        } catch (Exception e) {
            Logger.Warn($"Steam UDP: direct listener cleanup failed ({e.GetType().Name})");
        }
    }

    public void Offer(SteamRelayTransportClient client, Guid request) {
        if (client.GetDirectOffer(request) is not { Closed: false } link) return;
        var offer = SteamDirectProtocol.WriteOffer(request, link.Token, endpoint, _server.CertificateFingerprint);
        SteamRelayMessaging.Send(client.SteamId, offer, 0, offer.Length, SteamDirectProtocol.ServerChannel, reliable: true);
    }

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
                findLink(probe.Token) is { Closed: false } found &&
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
