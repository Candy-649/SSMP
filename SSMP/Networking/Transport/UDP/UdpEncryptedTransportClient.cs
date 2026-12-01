using System;
using System.Net;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.Common;

namespace SSMP.Networking.Transport.UDP;

/// <summary>
/// UDP+DTLS implementation of <see cref="IEncryptedTransportClient"/>.
/// </summary>
internal class UdpEncryptedTransportClient : IEncryptedTransportClient, ITransportFragmentation {
    /// <summary>
    /// The underlying DTLS server client.
    /// </summary>
    internal DtlsServerClient DtlsClient { get; }
    private readonly UdpMessageFraming _framing = new();
    
    /// <inheritdoc />
    public string ToDisplayString() => "UDP Direct";
    
    /// <inheritdoc />
    public string GetUniqueIdentifier() => EndPoint.ToString();
    
    /// <summary>
    /// The IP endpoint of the server client.
    /// Provides direct access to the underlying endpoint for UDP-specific operations.
    /// </summary>
    public IPEndPoint EndPoint => DtlsClient.EndPoint;

    /// <inheritdoc />
    /// <remarks>The host's own game connects to its server at 127.0.0.1.</remarks>
    public bool IsLocal => IPAddress.IsLoopback(EndPoint.Address);

    /// <inheritdoc />
    public bool RequiresReliability => true;

    /// <inheritdoc />
    public bool RequiresSequencing => true;

    /// <summary>
    /// The largest message this carries in one piece, which is what a longer packet is cut up for.
    /// </summary>
    public int MaxPacketSize => UdpMessageFraming.DatagramLimit;
    public bool HandlesFragmentation => DtlsClient.UsesUdpFraming;

    /// <inheritdoc />
    /// <remarks>Plain UDP measures nothing of its own, so the round trip is timed from sequence numbers.</remarks>
    public int? Ping => null;

    /// <inheritdoc />
    public event Action<byte[], int>? DataReceivedEvent;

    public UdpEncryptedTransportClient(DtlsServerClient dtlsServerClient) {
        DtlsClient = dtlsServerClient;
    }

    /// <inheritdoc />
    public void Send(byte[] buffer, int offset, int length) {
        var transport = DtlsClient.DtlsTransport;
        if (HandlesFragmentation) {
            _framing.Send(buffer, offset, length, transport.GetSendLimit(), transport.Send);
        } else {
            transport.Send(buffer, offset, length);
        }
    }

    /// <summary>
    /// Raises the <see cref="DataReceivedEvent"/> with the given data.
    /// </summary>
    internal void RaiseDataReceived(byte[] data, int length) {
        if (!HandlesFragmentation) {
            DataReceivedEvent?.Invoke(data, length);
        } else if (_framing.Receive(data.AsSpan(0, length), Environment.TickCount) is { } message) {
            DataReceivedEvent?.Invoke(message, message.Length);
        }
    }
}
