using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using SSMP.Networking.Transport.SteamRelay;
using SSMP.Networking.Transport.UDP;

namespace ProtocolCheck;

internal static class SteamDirectCandidatesCheck {
    private const uint Cookie = 0x2112a442;
    private static readonly Guid Request = new("7a0c4d36-6f0f-4c55-9d0e-2f3f6f4f1c11");
    private static readonly Guid Token = new("0f1e2d3c-4b5a-4978-8695-a4b3c2d1e0f9");
    private static readonly IPEndPoint V4 = new(IPAddress.Parse("8.8.4.4"), 40123);
    private static readonly IPEndPoint V6 = new(IPAddress.Parse("2606:4700:4700::1111"), 26960);

    public static void Run() {
        CheckAddressClasses();
        CheckCandidates();
        CheckOfferV6();
        CheckPunchAndRefusal();
        CheckStunV6();

        Console.WriteLine("Steam direct candidates passed: IPv6 address classes, guest candidates, IPv6 offers, punch filtering, refusals and IPv6 STUN mappings.");
    }

    private static void CheckAddressClasses() {
        foreach (var address in new[] { "2606:4700:4700::1111", "2001:4860:4860::8888", "240e:1:2:3::4", "2409:8a00::1",
                     "2a00:1450:4001::200e" }) {
            Check(SteamDirectProtocol.IsGlobalUnicastV6(IPAddress.Parse(address)), $"Rejected global address {address}.");
        }

        foreach (var address in new[] { "::", "::1", "fe80::1", "fc00::1", "fd12:3456::1", "ff02::1", "::ffff:8.8.8.8",
                     "2001:db8::1", "2001:0:4136:e378::1", "2001:10::1", "2001:20::1", "2002:808:808::1", "3fff:0::1",
                     "64:ff9b::808:808", "4000::1", "8.8.8.8" }) {
            Check(!SteamDirectProtocol.IsGlobalUnicastV6(IPAddress.Parse(address)), $"Accepted {address} as global IPv6.");
        }

        Check(SteamDirectProtocol.IsPublic(V4.Address) && SteamDirectProtocol.IsPublic(V6.Address) &&
              !SteamDirectProtocol.IsPublic(IPAddress.Parse("192.168.1.2")) &&
              !SteamDirectProtocol.IsPublic(IPAddress.Parse("fe80::1")), "Mixed-family public check changed.");
    }

    private static void CheckCandidates() {
        foreach (var sent in new[] { new[] { V4 }, new[] { V6 }, new[] { V4, V6 }, new[] { V6, V4 } }) {
            var data = SteamDirectProtocol.WriteCandidates(Request, sent);
            Check(SteamDirectProtocol.TryReadCandidates(data, out var request, out var read) && request == Request &&
                  read.SequenceEqual(sent), "Candidates did not preserve the request or the endpoints.");
            Check(!SteamDirectProtocol.TryReadHello(data, out _) && !SteamDirectProtocol.TryReadHello(data, out _, cancel: true),
                "Candidates were read as a plain hello or a cancellation.");
            Check(!SteamDirectProtocol.TryReadCandidates(data.AsSpan(0, data.Length - 1), out _, out _),
                "Accepted truncated candidates.");
            byte[] overlong = [.. data, 0];
            Check(!SteamDirectProtocol.TryReadCandidates(overlong, out _, out _), "Accepted trailing data after candidates.");
        }

        Check(!SteamDirectProtocol.TryReadCandidates(SteamDirectProtocol.WriteHello(Request), out _, out _),
            "Read a plain hello as candidates.");
        Check(!SteamDirectProtocol.TryReadCandidates(SteamDirectProtocol.WriteCandidates(Guid.Empty, [V4]), out _, out _),
            "Accepted candidates without a request.");

        foreach (var address in new[] { "10.0.0.1", "192.168.0.1", "127.0.0.1", "100.64.0.1", "fe80::1", "fd00::1", "::1" }) {
            var local = SteamDirectProtocol.WriteCandidates(Request, [new IPEndPoint(IPAddress.Parse(address), 5000)]);
            Check(!SteamDirectProtocol.TryReadCandidates(local, out _, out _), $"Would punch toward {address}.");
        }

        var zeroPort = SteamDirectProtocol.WriteCandidates(Request, [new IPEndPoint(V4.Address, 0)]);
        Check(!SteamDirectProtocol.TryReadCandidates(zeroPort, out _, out _), "Accepted a zero candidate port.");
        var sameFamily = SteamDirectProtocol.WriteCandidates(Request, [V4, new IPEndPoint(IPAddress.Parse("1.1.1.1"), 9)]);
        Check(!SteamDirectProtocol.TryReadCandidates(sameFamily, out _, out _), "Accepted two candidates of one family.");

        var single = SteamDirectProtocol.WriteCandidates(Request, [V4]);
        single[17] = 0;
        Check(!SteamDirectProtocol.TryReadCandidates(single, out _, out _), "Accepted an empty candidate list.");
        single[17] = 3;
        Check(!SteamDirectProtocol.TryReadCandidates(single, out _, out _), "Accepted more candidates than allowed.");
        single[17] = 1;
        single[18] = 5;
        Check(!SteamDirectProtocol.TryReadCandidates(single, out _, out _), "Accepted an unknown address family.");

        CheckThrows(() => SteamDirectProtocol.WriteCandidates(Request, []), "Wrote an empty candidate list.");
        CheckThrows(() => SteamDirectProtocol.WriteCandidates(Request, [V4, V6, V4]), "Wrote too many candidates.");
    }

    private static void CheckOfferV6() {
        var fingerprint = Enumerable.Range(0, 32).Select(index => (byte) (255 - index * 3)).ToArray();
        var data = SteamDirectProtocol.WriteOfferV6(Request, Token, V6, fingerprint);
        var offer = SteamDirectProtocol.ReadOfferV6(data, Request);
        Check(offer is { AlternateEndpoint: null } && offer.Token == Token && offer.Endpoint.Equals(V6) &&
              offer.Fingerprint.AsSpan().SequenceEqual(fingerprint), "IPv6 offer did not preserve its endpoint or credentials.");
        Check(SteamDirectProtocol.ReadOffer(data, Request) == null, "The IPv4 reader accepted an IPv6 offer.");
        Check(SteamDirectProtocol.ReadOfferV6(SteamDirectProtocol.WriteOffer(Request, Token, V4, fingerprint), Request) == null,
            "The IPv6 reader accepted an IPv4 offer.");
        Check(SteamDirectProtocol.ReadOfferV6(data, Token) == null, "Accepted an IPv6 offer for another request.");
        Check(SteamDirectProtocol.ReadOfferV6(data.AsSpan(0, data.Length - 1), Request) == null,
            "Accepted a truncated IPv6 offer.");
        byte[] overlong = [.. data, 0];
        Check(SteamDirectProtocol.ReadOfferV6(overlong, Request) == null, "Accepted an overlong IPv6 offer.");
        Check(SteamDirectProtocol.ReadOfferV6(SteamDirectProtocol.WriteOfferV6(Request, Guid.Empty, V6, fingerprint), Request) == null,
            "Accepted an IPv6 offer with an empty token.");
        Check(SteamDirectProtocol.ReadOfferV6(
                SteamDirectProtocol.WriteOfferV6(Request, Token, new IPEndPoint(V6.Address, 0), fingerprint), Request
            ) == null, "Accepted a zero IPv6 port.");
        foreach (var address in new[] { "fe80::1", "fd00::1", "::1", "2001:db8::1", "2002:808:808::1" }) {
            var local = SteamDirectProtocol.WriteOfferV6(Request, Token, new IPEndPoint(IPAddress.Parse(address), 26960), fingerprint);
            Check(SteamDirectProtocol.ReadOfferV6(local, Request) == null, $"Accepted an IPv6 offer for {address}.");
        }
        CheckThrows(() => SteamDirectProtocol.WriteOfferV6(Request, Token, V4, fingerprint), "Wrote an IPv4 endpoint as an IPv6 offer.");
    }

    private static void CheckPunchAndRefusal() {
        var punch = SteamDirectProtocol.WritePunch();
        Check(SteamDirectProtocol.IsPunch(punch, punch.Length), "Did not recognise its own punch datagram.");
        // DTLS records start with content types 20-26 or a 0x20-0x3f unified header, STUN with 0-3
        Check(punch[0] > 63, "A punch datagram could be taken for DTLS or STUN.");
        Check(!new StunEndpointDiscovery((_, _) => { }).TryConsume(V4, punch, punch.Length), "STUN consumed a punch datagram.");
        Check(!SteamDirectProtocol.IsPunch(punch, punch.Length - 1), "Accepted a truncated punch datagram.");
        byte[] longer = [.. punch, 0];
        Check(!SteamDirectProtocol.IsPunch(longer, longer.Length) && SteamDirectProtocol.IsPunch(longer, punch.Length),
            "Punch detection ignored the received length.");
        Check(!SteamDirectProtocol.IsPunch(punch, punch.Length + 1), "Read past the end of the receive buffer.");
        var hello = new byte[punch.Length];
        hello[0] = 22;
        Check(!SteamDirectProtocol.IsPunch(hello, hello.Length), "Took a DTLS handshake record for a punch datagram.");

        var refusal = SteamDirectProtocol.WriteRefusal(Request);
        Check(SteamDirectProtocol.TryReadRefusal(refusal, out var refused) && refused == Request,
            "Refusal did not preserve the request.");
        Check(!SteamDirectProtocol.TryReadHello(refusal, out _) && !SteamDirectProtocol.TryReadHello(refusal, out _, cancel: true) &&
              SteamDirectProtocol.ReadOffer(refusal, Request) == null && SteamDirectProtocol.ReadOfferV6(refusal, Request) == null,
            "A refusal was read as another control message.");
        Check(!SteamDirectProtocol.TryReadRefusal(SteamDirectProtocol.WriteHello(Request, cancel: true), out _) &&
              !SteamDirectProtocol.TryReadRefusal(refusal.AsSpan(0, refusal.Length - 1), out _) &&
              !SteamDirectProtocol.TryReadRefusal(SteamDirectProtocol.WriteRefusal(Guid.Empty), out _),
            "Accepted a cancellation, a truncated or an empty refusal.");
    }

    private static void CheckStunV6() {
        var server = IPAddress.Parse("2606:4700:49::1");
        var mapped = new IPEndPoint(IPAddress.Parse("240e:3b1:2c4:5d00:1234:5678:9abc:def0"), 51234);

        StunEndpointDiscovery v6 = null!;
        v6 = Discoverer(AddressFamily.InterNetworkV6, server, (request, target) => {
            Check(target.Address.Equals(server), "IPv6 discovery did not pick the IPv6 server address.");
            Consume(v6, target, MakeReply(request, V4));
            Consume(v6, target, MakeReply(request, mapped));
        });
        Check(mapped.Equals(Discover(v6)), "Decoded the IPv6 mapping incorrectly or accepted an IPv4 one on IPv6.");

        StunEndpointDiscovery v4 = null!;
        var v4Server = IPAddress.Parse("192.0.2.3");
        v4 = Discoverer(AddressFamily.InterNetwork, v4Server, (request, target) => {
            Check(target.Address.Equals(v4Server), "IPv4 discovery did not pick the IPv4 server address.");
            Consume(v4, target, MakeReply(request, mapped));
            if (target.Port == 53) Consume(v4, target, MakeReply(request, V4));
        });
        Check(V4.Equals(Discover(v4)), "Accepted an IPv6 mapping on the IPv4 socket.");

        StunEndpointDiscovery unspecified = null!;
        unspecified = Discoverer(AddressFamily.InterNetworkV6, server, (request, target) => {
            Consume(unspecified, target, MakeReply(request, new IPEndPoint(IPAddress.IPv6Any, 5)));
            var shortened = MakeReply(request, mapped);
            BinaryPrimitives.WriteUInt16BigEndian(shortened.AsSpan(22), 8);
            Consume(unspecified, target, shortened);
        });
        Check(Discover(unspecified) == null, "Accepted an unspecified or malformed IPv6 mapping.");

        var none = new StunEndpointDiscovery(
            (_, _) => throw new InvalidOperationException("Sent IPv6 STUN without an IPv6 server address."),
            () => Task.FromResult(new[] { v4Server }), dnsTimeout: 100, initialRetry: 20, AddressFamily.InterNetworkV6
        );
        Check(Discover(none) == null, "Discovered an IPv6 mapping without an IPv6 server.");
    }

    private static StunEndpointDiscovery Discoverer(AddressFamily family, IPAddress server, Action<byte[], IPEndPoint> send) =>
        new(send, () => Task.FromResult(new[] { IPAddress.Parse("192.0.2.3"), IPAddress.Parse("2606:4700:49::1") }
                .OrderBy(address => address.Equals(server) ? 1 : 0).ToArray()),
            dnsTimeout: 100, initialRetry: 20, family);

    private static IPEndPoint? Discover(StunEndpointDiscovery discoverer) =>
        discoverer.DiscoverAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

    private static void Consume(StunEndpointDiscovery discoverer, IPEndPoint sender, byte[] response) =>
        Check(discoverer.TryConsume(sender, response, response.Length), "A STUN packet reached the DTLS demultiplexer.");

    private static byte[] MakeReply(byte[] request, IPEndPoint mapped) {
        var address = mapped.Address.GetAddressBytes();
        var response = new byte[20 + 8 + address.Length];
        BinaryPrimitives.WriteUInt16BigEndian(response, 0x0101);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2), (ushort) (response.Length - 20));
        request.AsSpan(4, 16).CopyTo(response.AsSpan(4));
        var attribute = response.AsSpan(20);
        BinaryPrimitives.WriteUInt16BigEndian(attribute, 0x0020);
        BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(2), (ushort) (4 + address.Length));
        attribute[5] = (byte) (address.Length == 4 ? 1 : 2);
        BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(6), (ushort) (mapped.Port ^ (Cookie >> 16)));
        for (var index = 0; index < address.Length; index++) {
            attribute[8 + index] = (byte) (address[index] ^ response[4 + index]);
        }
        return response;
    }

    private static void CheckThrows(Action action, string message) {
        try {
            action();
        } catch (ArgumentException) {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool passes, string message) {
        if (!passes) throw new InvalidOperationException(message);
    }
}
