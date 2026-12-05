using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.Common;

namespace SSMP.Networking.Transport.UDP;

/// <summary>
/// UDP+DTLS implementation of <see cref="IEncryptedTransportServer"/> that wraps DtlsServer.
/// </summary>
internal class UdpEncryptedTransportServer : IEncryptedTransportServer {
    /// <summary>
    /// The underlying DTLS server.
    /// </summary>
    private readonly DtlsServer _dtlsServer;
    /// <summary>
    /// Dictionary containing the clients of this server.
    /// </summary>
    private readonly ConcurrentDictionary<DtlsServerClient, UdpEncryptedTransportClient> _clients = new();

    /// <inheritdoc />
    public event Action<IEncryptedTransportClient>? ClientConnectedEvent;

    public UdpEncryptedTransportServer(
        bool limitSidecarConnections = false, Func<IPEndPoint, byte[], int, bool>? tryConsumeDatagram = null
    ) {
        _dtlsServer = new DtlsServer(
            advertiseUdpFraming: true, limitSidecarConnections: limitSidecarConnections,
            tryConsumeDatagram: tryConsumeDatagram
        );
        _dtlsServer.DataReceivedEvent += OnClientDataReceived;
        if (limitSidecarConnections) {
            _dtlsServer.SidecarClientClosed += client => _clients.TryRemove(client, out _);
        }
    }

    public byte[] CertificateFingerprint => _dtlsServer.CertificateFingerprint;

    public void SendRaw(byte[] data, IPEndPoint endpoint) => _dtlsServer.SendRaw(data, endpoint);

    public bool ConfirmSidecarClient(IEncryptedTransportClient client) =>
        client is UdpEncryptedTransportClient udpClient && _dtlsServer.ConfirmSidecarClient(udpClient.DtlsClient);

    /// <inheritdoc />
    public void Start(int port) {
        _dtlsServer.Start(port);
    }

    public void Start(int port, Socket boundSocket) {
        _dtlsServer.Start(port, boundSocket);
    }

    /// <inheritdoc />
    public void Stop() {
        _dtlsServer.Stop();
        _clients.Clear();
    }

    /// <inheritdoc />
    public void DisconnectClient(IEncryptedTransportClient client) {
        var udpClient = client as UdpEncryptedTransportClient;
        if (udpClient == null)
            return;
        
        _dtlsServer.DisconnectClient(udpClient.EndPoint, udpClient.DtlsClient);
        _clients.TryRemove(udpClient.DtlsClient, out _);
    }

    /// <summary>
    /// Callback method for when data is received from a server client.
    /// </summary>
    /// <param name="dtlsClient">The DTLS server client that the data was received from.</param>
    /// <param name="data">The data as a byte array.</param>
    /// <param name="length">The length of the data.</param>
    private void OnClientDataReceived(DtlsServerClient dtlsClient, byte[] data, int length) {
        var cancellation = dtlsClient.ReceiveLoopTokenSource;
        if (cancellation.IsCancellationRequested) return;

        if (!_clients.TryGetValue(dtlsClient, out var client)) {
            client = new UdpEncryptedTransportClient(dtlsClient);
            _clients[dtlsClient] = client;
            if (cancellation.IsCancellationRequested) {
                _clients.TryRemove(dtlsClient, out _);
                return;
            }
            ClientConnectedEvent?.Invoke(client);
        }

        if (!cancellation.IsCancellationRequested) {
            client.RaiseDataReceived(data, length);
        }
    }
}
