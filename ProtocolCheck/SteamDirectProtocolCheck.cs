using System.Buffers.Binary;
using System.Net;
using SSMP.Networking.Transport.SteamRelay;
using SSMP.Networking.Transport.UDP;

namespace ProtocolCheck;

internal static class SteamDirectProtocolCheck {
    private static readonly Guid Request = new("1d56b6a9-f87c-41e4-bcad-f9208ef2c2b9");
    private static readonly Guid Token = new("f6762fbc-ab0e-4c59-8d5e-638bcfe31fd5");

    public static void Run() {
        CheckHello();
        CheckOffer();
        CheckProbes();

        Console.WriteLine("Steam direct protocol passed: request binding, single and dual endpoint offers, endpoint filtering, certificate and UDP-framed probes.");
    }

    private static void CheckHello() {
        var hello = SteamDirectProtocol.WriteHello(Request);
        Check(SteamDirectProtocol.TryReadHello(hello, out var request) && request == Request,
            "Hello did not preserve the request nonce.");
        Check(!SteamDirectProtocol.TryReadHello(hello.AsSpan(0, hello.Length - 1), out _), "Accepted a truncated hello.");
        Check(!SteamDirectProtocol.TryReadHello(SteamDirectProtocol.WriteHello(Guid.Empty), out _),
            "Accepted an empty hello nonce.");
        var cancel = SteamDirectProtocol.WriteHello(Request, cancel: true);
        Check(!SteamDirectProtocol.TryReadHello(cancel, out _) &&
              SteamDirectProtocol.TryReadHello(cancel, out var cancelledRequest, cancel: true) &&
              cancelledRequest == Request, "Cancellation changed the request or was treated as a new request.");
        hello[0] = SteamDirectProtocol.KeepAlive;
        Check(!SteamDirectProtocol.TryReadHello(hello, out _), "Accepted the wrong control message as a hello.");
    }

    private static void CheckOffer() {
        var endpoint = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 26960);
        var fingerprint = Enumerable.Range(0, 32).Select(index => (byte) (index * 17)).ToArray();
        var data = SteamDirectProtocol.WriteOffer(Request, Token, endpoint, fingerprint);
        var offer = SteamDirectProtocol.ReadOffer(data, Request);
        Check(offer is { AlternateEndpoint: null } && offer.Token == Token && offer.Endpoint.Equals(endpoint) &&
              offer.Fingerprint.AsSpan().SequenceEqual(fingerprint), "Offer did not preserve its endpoint or credentials.");
        Check(data.Length == 71 && data.AsSpan().SequenceEqual(
                SteamDirectProtocol.WriteOffer(Request, Token, endpoint, fingerprint, endpoint.Port)
            ), "A single endpoint no longer uses the legacy encoding.");
        CheckAlternateEndpoint(endpoint, fingerprint, data);

        Check(SteamDirectProtocol.ReadOffer(data, Token) == null, "Accepted an offer for another request.");
        Check(SteamDirectProtocol.ReadOffer(data.AsSpan(0, data.Length - 1), Request) == null,
            "Accepted an offer with a truncated fingerprint.");
        byte[] overlong = [.. data, 0];
        Check(SteamDirectProtocol.ReadOffer(overlong, Request) == null, "Accepted an overlong offer.");
        Check(SteamDirectProtocol.ReadOffer(SteamDirectProtocol.WriteOffer(Request, Guid.Empty, endpoint, fingerprint), Request) == null,
            "Accepted an offer with an empty token.");
        var zeroPort = new IPEndPoint(endpoint.Address, 0);
        Check(SteamDirectProtocol.ReadOffer(SteamDirectProtocol.WriteOffer(Request, Token, zeroPort, fingerprint), Request) == null,
            "Accepted a zero UDP port.");

        foreach (var address in new[] { "0.0.0.0", "10.0.0.1", "100.64.0.1", "127.0.0.1", "169.254.0.1",
                     "172.16.0.1", "192.168.0.1", "224.0.0.1", "255.255.255.255" }) {
            var local = new IPEndPoint(IPAddress.Parse(address), endpoint.Port);
            var invalid = SteamDirectProtocol.WriteOffer(Request, Token, local, fingerprint);
            Check(SteamDirectProtocol.ReadOffer(invalid, Request) == null, $"Accepted an offer for {address}.");
        }

        Check(!SteamDirectProtocol.IsPublicV4(IPAddress.IPv6Loopback), "Treated IPv6 as a public IPv4 candidate.");
        data[0] = SteamDirectProtocol.KeepAlive;
        Check(SteamDirectProtocol.ReadOffer(data, Request) == null, "Accepted the wrong control message as an offer.");
    }

    private static void CheckAlternateEndpoint(IPEndPoint primary, byte[] fingerprint, byte[] legacy) {
        const ushort alternatePort = ushort.MaxValue;
        var data = SteamDirectProtocol.WriteOffer(Request, Token, primary, fingerprint, alternatePort);
        var offer = SteamDirectProtocol.ReadOffer(data, Request);
        Check(data.Length == legacy.Length + sizeof(ushort) && data.AsSpan(0, legacy.Length).SequenceEqual(legacy),
            "The alternate port changed the primary offer encoding.");
        Check(offer?.AlternateEndpoint is { } alternate && alternate.Port == alternatePort &&
              alternate.Address.Equals(primary.Address) && offer.Endpoint.Equals(primary) && offer.Token == Token &&
              offer.Fingerprint.AsSpan().SequenceEqual(fingerprint), "The two endpoints or their credentials changed.");
        Check(SteamDirectProtocol.ReadOffer(data.AsSpan(0, data.Length - 1), Request) == null,
            "Accepted a truncated alternate port.");
        byte[] overlong = [.. data, 0];
        Check(SteamDirectProtocol.ReadOffer(overlong, Request) == null, "Accepted extra data after the alternate port.");
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(legacy.Length), (ushort) primary.Port);
        Check(SteamDirectProtocol.ReadOffer(data, Request) == null, "Accepted a duplicate alternate port.");
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(legacy.Length), 0);
        Check(SteamDirectProtocol.ReadOffer(data, Request) == null, "Accepted a zero alternate port.");
    }

    private static void CheckProbes() {
        var sender = new UdpMessageFraming();
        var receiver = new UdpMessageFraming();
        foreach (var reply in new[] { false, true }) {
            const uint id = 0x12345678;
            var control = SteamDirectProtocol.WriteProbe(Token, id, reply, ready: reply);
            var datagrams = new List<byte[]>();
            sender.Send(control, 0, control.Length, 32, (buffer, offset, length) => {
                datagrams.Add(buffer.AsSpan(offset, length).ToArray());
            });
            Check(datagrams.Count == 2 && receiver.Receive(datagrams[1], 0) == null, "Released an incomplete UDP probe.");
            var frame = receiver.Receive(datagrams[0], 1);
            Check(frame != null && SteamDirectProtocol.TryReadProbe(frame, out var probe) &&
                  probe.Token == Token && probe.Id == id && probe.Kind == (reply ? 3 : 0),
                "UDP framing changed the probe's token, ID or kind.");
            Check(!SteamDirectProtocol.TryReadProbe(control.AsSpan(0, control.Length - 1), out _),
                "Accepted a truncated probe.");
            control[2] = 0;
            Check(!SteamDirectProtocol.TryReadProbe(control, out _), "Accepted a frame without the probe marker.");
        }
    }

    private static void Check(bool passes, string message) {
        if (!passes) throw new InvalidOperationException(message);
    }
}
