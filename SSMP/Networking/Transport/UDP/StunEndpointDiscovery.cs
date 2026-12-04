using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SSMP.Networking.Transport.UDP;

internal sealed class StunEndpointDiscovery {
    private const string ServerHost = "stun.cloudflare.com";
    private const int HeaderSize = 20;
    private const int TransactionOffset = 8;
    private const uint MagicCookie = 0x2112a442;
    private const ushort BindingRequest = 0x0001;
    private const ushort BindingSuccess = 0x0101;
    private const ushort XorMappedAddress = 0x0020;
    private static readonly int[] ServerPorts = [3478, 53];

    private readonly Action<byte[], IPEndPoint> _send;
    private readonly Func<Task<IPAddress[]>> _resolve;
    private readonly int _dnsTimeout;
    private readonly int _initialRetry;
    private Task<IPAddress[]>? _dnsTask;
    private PendingRequest? _pending;
    private int _running;

    public StunEndpointDiscovery(Action<byte[], IPEndPoint> send) : this(
        send, () => Dns.GetHostAddressesAsync(ServerHost), dnsTimeout: 1250, initialRetry: 500
    ) { }

    internal StunEndpointDiscovery(
        Action<byte[], IPEndPoint> send, Func<Task<IPAddress[]>> resolve, int dnsTimeout, int initialRetry
    ) {
        _send = send;
        _resolve = resolve;
        _dnsTimeout = dnsTimeout;
        _initialRetry = initialRetry;
    }

    public async Task<IPEndPoint?> DiscoverAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _running, 1) != 0) return null;

        try {
            var address = await ResolveAsync(cancellationToken).ConfigureAwait(false);
            if (address == null) return null;

            foreach (var port in ServerPorts) {
                var endpoint = new IPEndPoint(address, port);
                var mapped = await RequestAsync(endpoint, cancellationToken).ConfigureAwait(false);
                if (mapped != null) return mapped;
            }
            return null;
        } finally {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<IPAddress?> ResolveAsync(CancellationToken cancellationToken) {
        var dns = _dnsTask ??= ResolveAddressesAsync();
        var deadline = Task.Delay(_dnsTimeout, cancellationToken);
        var finished = await Task.WhenAny(dns, deadline).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (finished != dns) return null;

        _dnsTask = null;
        var addresses = await dns.ConfigureAwait(false);
        return Array.Find(addresses, address => address.AddressFamily == AddressFamily.InterNetwork);
    }

    private async Task<IPAddress[]> ResolveAddressesAsync() {
        try {
            return await _resolve().ConfigureAwait(false);
        } catch (SocketException) {
            return [];
        }
    }

    private async Task<IPEndPoint?> RequestAsync(IPEndPoint server, CancellationToken cancellationToken) {
        var request = new PendingRequest(server);
        Volatile.Write(ref _pending, request);
        try {
            for (var retry = 0; retry < 2; retry++) {
                cancellationToken.ThrowIfCancellationRequested();
                _send(request.Data, server);
                var deadline = Task.Delay(_initialRetry << retry, cancellationToken);
                var finished = await Task.WhenAny(request.Result.Task, deadline).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (finished == request.Result.Task) return await request.Result.Task.ConfigureAwait(false);
            }
            return null;
        } catch (SocketException) {
            return null;
        } finally {
            Volatile.Write(ref _pending, null);
        }
    }

    public bool TryConsume(IPEndPoint source, byte[] data, int length) {
        if (length < HeaderSize || length > data.Length || data[0] > 3 ||
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4)) != MagicCookie) {
            return false;
        }

        var pending = Volatile.Read(ref _pending);
        if (pending != null && pending.Server.Equals(source) &&
            data.AsSpan(TransactionOffset, HeaderSize - TransactionOffset)
                .SequenceEqual(pending.Data.AsSpan(TransactionOffset)) &&
            ReadMappedEndpoint(data.AsSpan(0, length)) is { } endpoint) {
            pending.Result.TrySetResult(endpoint);
        }
        return true;
    }

    private static IPEndPoint? ReadMappedEndpoint(ReadOnlySpan<byte> message) {
        if (BinaryPrimitives.ReadUInt16BigEndian(message) != BindingSuccess) return null;
        var attributes = message.Slice(HeaderSize);
        if (attributes.Length != BinaryPrimitives.ReadUInt16BigEndian(message.Slice(2)) ||
            (attributes.Length & 3) != 0) return null;

        IPEndPoint? endpoint = null;
        while (!attributes.IsEmpty) {
            var kind = BinaryPrimitives.ReadUInt16BigEndian(attributes);
            var length = BinaryPrimitives.ReadUInt16BigEndian(attributes.Slice(2));
            var paddedLength = (length + 3) & ~3;
            attributes = attributes.Slice(4);
            if (paddedLength > attributes.Length) return null;

            if (kind == XorMappedAddress && endpoint == null) {
                if (length != 8 || attributes[1] != 1) return null;
                var port = BinaryPrimitives.ReadUInt16BigEndian(attributes.Slice(2)) ^ (int) (MagicCookie >> 16);
                var address = BinaryPrimitives.ReadUInt32BigEndian(attributes.Slice(4)) ^ MagicCookie;
                if (port == 0 || address is 0 or uint.MaxValue) return null;
                var addressBytes = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(addressBytes, address);
                endpoint = new IPEndPoint(new IPAddress(addressBytes), port);
            }
            attributes = attributes.Slice(paddedLength);
        }
        return endpoint;
    }

    private sealed class PendingRequest {
        public IPEndPoint Server { get; }
        public byte[] Data { get; } = new byte[HeaderSize];
        public TaskCompletionSource<IPEndPoint> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PendingRequest(IPEndPoint server) {
            Server = server;
            BinaryPrimitives.WriteUInt16BigEndian(Data, BindingRequest);
            BinaryPrimitives.WriteUInt32BigEndian(Data.AsSpan(4), MagicCookie);
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(Data, TransactionOffset, HeaderSize - TransactionOffset);
        }
    }
}
