using System.Buffers.Binary;
using System.Net;
using SSMP.Networking.Transport.UDP;

namespace ProtocolCheck;

internal static class StunEndpointDiscoveryCheck {
    private const uint Cookie = 0x2112a442;
    private static readonly IPAddress Server = IPAddress.Parse("192.0.2.3");
    private static readonly IPEndPoint Mapped = new(IPAddress.Parse("198.51.100.13"), 45678);
    private static readonly IPEndPoint Wrong = new(IPAddress.Parse("198.51.100.20"), 52345);

    public static void Run() {
        CheckReply();
        CheckRetries();
        CheckCancellation();
        CheckDnsDeadline();
        Console.WriteLine("STUN discovery passed: bound transport callbacks, IPv4 mappings, reply filtering, retries, DNS deadline and cancellation.");
    }

    private static StunEndpointDiscovery Discoverer(Action<byte[], IPEndPoint> send) =>
        new(send, () => Task.FromResult(new[] { IPAddress.IPv6Loopback, Server }), dnsTimeout: 100, initialRetry: 20);

    private static void CheckReply() {
        StunEndpointDiscovery discoverer = null!;
        discoverer = Discoverer((request, server) => {
            Check(server.Address.Equals(Server) && server.Port == 3478, "Wrong resolver address or primary port.");
            Check(request.Length == 20 && BinaryPrimitives.ReadUInt32BigEndian(request) == 0x00010000 &&
                  BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(4)) == Cookie, "Malformed STUN Binding request.");

            var wrong = MakeReply(request, Wrong);
            Consume(discoverer, new IPEndPoint(IPAddress.Parse("192.0.2.4"), server.Port), wrong);
            Consume(discoverer, new IPEndPoint(server.Address, server.Port + 1), wrong);

            wrong[8] ^= 1;
            Consume(discoverer, server, wrong);
            wrong[8] ^= 1;
            Check(discoverer.TryConsume(server, wrong, wrong.Length - 1), "Truncated STUN response escaped demultiplexing.");

            var trailing = new byte[wrong.Length + 4];
            wrong.CopyTo(trailing, 0);
            BinaryPrimitives.WriteUInt16BigEndian(trailing.AsSpan(2), (ushort) (trailing.Length - 20));
            BinaryPrimitives.WriteUInt16BigEndian(trailing.AsSpan(wrong.Length + 2), 5);
            Consume(discoverer, server, trailing);
            Consume(discoverer, server, MakeReply(request, new IPEndPoint(Wrong.Address, 0)));
            var unsupported = MakeReply(request, Wrong);
            unsupported[25] = 2;
            Consume(discoverer, server, unsupported);

            var dtls = MakeReply(request, Wrong);
            dtls[0] = 22;
            Check(!discoverer.TryConsume(server, dtls, dtls.Length), "DTLS traffic was consumed by STUN.");
            Consume(discoverer, server, MakeReply(request, Mapped, optionalAttribute: true));
        });

        Check(Mapped.Equals(Discover(discoverer)), "Accepted an invalid response or decoded the mapped endpoint incorrectly.");
    }

    private static void CheckRetries() {
        StunEndpointDiscovery discoverer = null!;
        var requests = new List<(int Port, byte[] Data)>();
        discoverer = Discoverer((request, server) => {
            requests.Add((server.Port, request));
            if (server.Port == 53) Consume(discoverer, server, MakeReply(request, Mapped));
        });

        Check(Mapped.Equals(Discover(discoverer)), "The alternate port did not recover discovery.");
        Check(requests.Select(request => request.Port).SequenceEqual(new[] { 3478, 3478, 53 }),
            "Primary or alternate retry order changed.");
        Check(requests[0].Data.AsSpan().SequenceEqual(requests[1].Data) &&
              !requests[1].Data.AsSpan(8).SequenceEqual(requests[2].Data.AsSpan(8)),
            "Retries must reuse a transaction ID and alternate servers must get a new one.");

        var attempts = 0;
        var silent = Discoverer((_, _) => attempts++);
        Check(Discover(silent) == null && attempts == 4, "A silent service did not time out after the bounded retries.");
    }

    private static void CheckCancellation() {
        StunEndpointDiscovery discoverer = null!;
        using var cancel = new CancellationTokenSource();
        var restart = false;
        discoverer = Discoverer((request, server) => {
            if (restart) {
                Consume(discoverer, server, MakeReply(request, Mapped));
            } else {
                cancel.Cancel();
            }
        });

        try {
            discoverer.DiscoverAsync(cancel.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancelled STUN wait completed as a discovery result.");
        } catch (OperationCanceledException) {
            restart = true;
        }
        Check(Mapped.Equals(Discover(discoverer)), "A cancelled transaction stranded the next discovery.");
    }

    private static void CheckDnsDeadline() {
        var dns = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discoverer = new StunEndpointDiscovery(
            (_, _) => throw new InvalidOperationException("Unexpected STUN send after aborted name resolution."),
            () => dns.Task,
            dnsTimeout: 20,
            initialRetry: 20
        );
        Check(Discover(discoverer) == null, "Name resolution did not time out.");
        dns.SetResult([]);
    }

    private static IPEndPoint? Discover(StunEndpointDiscovery discoverer) =>
        discoverer.DiscoverAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

    private static void Consume(StunEndpointDiscovery discoverer, IPEndPoint sender, byte[] response) =>
        Check(discoverer.TryConsume(sender, response, response.Length), "A STUN packet reached the DTLS demultiplexer.");

    private static byte[] MakeReply(byte[] request, IPEndPoint mapped, bool optionalAttribute = false) {
        var attributeOffset = optionalAttribute ? 28 : 20;
        var response = new byte[attributeOffset + 12];
        BinaryPrimitives.WriteUInt16BigEndian(response, 0x0101);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2), (ushort) (response.Length - 20));
        request.AsSpan(4, 16).CopyTo(response.AsSpan(4));
        if (optionalAttribute) {
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(20), 0x8022);
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(22), 1);
            response[24] = (byte) 'x';
        }
        var attribute = response.AsSpan(attributeOffset);
        BinaryPrimitives.WriteUInt16BigEndian(attribute, 0x0020);
        BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(2), 8);
        attribute[5] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(6), (ushort) (mapped.Port ^ (Cookie >> 16)));
        BinaryPrimitives.WriteUInt32BigEndian(
            attribute.Slice(8), BinaryPrimitives.ReadUInt32BigEndian(mapped.Address.GetAddressBytes()) ^ Cookie
        );
        return response;
    }

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
}
