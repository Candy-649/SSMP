using System;
using System.Net;
using System.Net.Sockets;
using SSMP.Networking.Client;
using SSMP.Networking.Transport.Common;

namespace SSMP.Networking.Transport.UDP;

/// <summary>
/// UDP+DTLS implementation of <see cref="IEncryptedTransport"/> that wraps DtlsClient.
/// </summary>
internal class UdpEncryptedTransport : IEncryptedTransport, ITransportFragmentation {
    /// <summary>
    /// The underlying DTLS client.
    /// </summary>
    private readonly DtlsClient _dtlsClient;
    private UdpMessageFraming _framing = new();

    /// <inheritdoc />
    public event Action<byte[], int>? DataReceivedEvent;

    /// <inheritdoc />
    public bool RequiresReliability => true;

    /// <inheritdoc />
    public bool RequiresSequencing => true;

    /// <inheritdoc />
    /// <remarks>Plain UDP measures nothing of its own, so the round trip is timed from sequence numbers.</remarks>
    public int? Ping => null;

    /// <inheritdoc />
    public int MaxPacketSize => UdpMessageFraming.DatagramLimit;
    public bool HandlesFragmentation => _dtlsClient.UsesUdpFraming;

    public UdpEncryptedTransport(
        byte[]? expectedServerFingerprint = null, Func<byte[], int, bool>? tryConsumeDatagram = null
    ) {
        _dtlsClient = new DtlsClient(
            advertiseUdpFraming: true, expectedServerFingerprint: (byte[]?) expectedServerFingerprint?.Clone(),
            tryConsumeDatagram: tryConsumeDatagram
        );
        _dtlsClient.DataReceivedEvent += OnDataReceived;
    }

    /// <inheritdoc />
    public void Connect(string address, int port) {
        _framing = new UdpMessageFraming();
        _dtlsClient.Connect(address, port);
    }

    /// <summary>
    /// Connects over a socket that is already bound and connected to the endpoint, which this takes ownership of.
    /// </summary>
    public void Connect(IPEndPoint endpoint, Socket connectedSocket) {
        _framing = new UdpMessageFraming();
        _dtlsClient.Connect(endpoint.Address.ToString(), endpoint.Port, connectedSocket);
    }

    /// <inheritdoc />
    public void Send(byte[] buffer, int offset, int length) {
        var transport = _dtlsClient.DtlsTransport ?? throw new InvalidOperationException("Not connected");
        if (HandlesFragmentation) {
            _framing.Send(buffer, offset, length, transport.GetSendLimit(), transport.Send);
        } else {
            transport.Send(buffer, offset, length);
        }
    }

    /// <inheritdoc />
    public void Disconnect() {
        _dtlsClient.Disconnect();
    }

    /// <summary>
    /// Raises the <see cref="DataReceivedEvent"/> with the given data.
    /// </summary>
    private void OnDataReceived(byte[] data, int length) {
        if (!HandlesFragmentation) {
            DataReceivedEvent?.Invoke(data, length);
        } else if (_framing.Receive(data.AsSpan(0, length), Environment.TickCount) is { } message) {
            DataReceivedEvent?.Invoke(message, message.Length);
        }
    }
}
