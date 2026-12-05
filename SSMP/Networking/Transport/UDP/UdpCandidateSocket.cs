using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SSMP.Networking.Transport.UDP;

internal static class UdpCandidateSocket {
    private const int SioUdpConnReset = -1744830452;
    private const int PollMicroseconds = 20000;

    public static Socket? Bind(AddressFamily family, int port = 0) {
        Socket? socket = null;
        try {
            socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
            var isV6 = family == AddressFamily.InterNetworkV6;
            if (isV6) socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true);
            socket.Bind(new IPEndPoint(isV6 ? IPAddress.IPv6Any : IPAddress.Any, port));
        } catch (Exception) {
            socket?.Dispose();
            return null;
        }

        try {
            socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        } catch (Exception) {
            // Only Windows has this control.
        }
        return socket;
    }

    /// <summary>
    /// Asks STUN for the public mapping of a bound socket, reading replies on the calling thread so that nothing
    /// else reads the socket once this returns.
    /// </summary>
    public static IPEndPoint? Discover(Socket socket, CancellationToken cancellation) {
        var family = socket.AddressFamily;
        var discovery = new StunEndpointDiscovery((data, server) => socket.SendTo(data, server), family);
        var any = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        var buffer = new byte[1500];
        var mapped = discovery.DiscoverAsync(cancellation);
        // A socket closed under the request leaves it to fail by itself later.
        mapped.ContinueWith(
            static failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously
        );
        try {
            while (!mapped.IsCompleted) {
                if (!socket.Poll(PollMicroseconds, SelectMode.SelectRead)) continue;
                EndPoint source = any;
                int received;
                try {
                    received = socket.ReceiveFrom(buffer, ref source);
                } catch (SocketException) {
                    Thread.Sleep(5);
                    continue;
                }
                discovery.TryConsume((IPEndPoint) source, buffer, received);
            }
            return mapped.Status == TaskStatus.RanToCompletion ? mapped.Result : null;
        } catch (Exception e) when (e is ObjectDisposedException or SocketException or OperationCanceledException) {
            return null;
        }
    }
}
