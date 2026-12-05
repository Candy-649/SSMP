using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace SSMP.Networking.Transport.SteamRelay;

internal static class SteamDirectProtocol {
    public const int ClientChannel = 2;
    public const int ServerChannel = 3;
    public const byte KeepAlive = 3;
    public const byte Cancel = 4;
    public const int MaxCandidates = 2;
    private const byte Hello = 1;
    private const byte Offer = 2;
    private const byte Candidates = 5;
    private const byte OfferV6 = 6;
    private const byte Refusal = 7;
    private const int GuidSize = 16;
    private const int FingerprintSize = 32;
    private const int OfferSize = 1 + 2 * GuidSize + 4 + 2 + FingerprintSize;
    private const int ExtendedOfferSize = OfferSize + sizeof(ushort);
    private const int OfferV6Size = 1 + 2 * GuidSize + 16 + 2 + FingerprintSize;
    private const int ProbeSize = 2 + 4 + 1 + GuidSize + 4;
    private static ReadOnlySpan<byte> PunchMarker => "SSMPPNCH"u8;

    public static bool IsPublicV4(IPAddress address) {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        var first = bytes[0];
        var second = bytes[1];
        return first is > 0 and < 224 and not (10 or 127) &&
               !(first == 100 && second is >= 64 and <= 127) &&
               !(first == 169 && second == 254) &&
               !(first == 172 && second is >= 16 and <= 31) &&
               !(first == 192 && second == 168);
    }

    public static bool IsGlobalUnicastV6(IPAddress address) {
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6) return false;
        var bytes = address.GetAddressBytes();
        if ((bytes[0] & 0xe0) != 0x20) return false;
        // Tunnels (Teredo, 6to4), protocol assignments and documentation ranges are not reachable peers.
        if (bytes[0] == 0x20 && bytes[1] == 0x02) return false;
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] <= 0x01 || (bytes[2] == 0x0d && bytes[3] == 0xb8))) {
            return false;
        }
        return !(bytes[0] == 0x3f && bytes[1] == 0xff && bytes[2] <= 0x0f);
    }

    public static bool IsPublic(IPAddress address) => IsPublicV4(address) || IsGlobalUnicastV6(address);

    public static byte[] WriteHello(Guid request, bool cancel = false) => WriteRequest(cancel ? Cancel : Hello, request);

    public static bool TryReadHello(ReadOnlySpan<byte> data, out Guid request, bool cancel = false) =>
        TryReadRequest(data, cancel ? Cancel : Hello, out request);

    public static byte[] WriteRefusal(Guid request) => WriteRequest(Refusal, request);

    public static bool TryReadRefusal(ReadOnlySpan<byte> data, out Guid request) =>
        TryReadRequest(data, Refusal, out request);

    private static byte[] WriteRequest(byte kind, Guid request) {
        var data = new byte[1 + GuidSize];
        data[0] = kind;
        request.TryWriteBytes(data.AsSpan(1));
        return data;
    }

    private static bool TryReadRequest(ReadOnlySpan<byte> data, byte kind, out Guid request) {
        request = default;
        if (data.Length != 1 + GuidSize || data[0] != kind) return false;
        request = new Guid(data.Slice(1));
        return request != Guid.Empty;
    }

    public static byte[] WriteCandidates(Guid request, IPEndPoint[] endpoints) {
        if (endpoints.Length is 0 or > MaxCandidates) throw new ArgumentOutOfRangeException(nameof(endpoints));
        var size = 2 + GuidSize;
        foreach (var endpoint in endpoints) size += 3 + AddressSize(endpoint.AddressFamily);

        var data = new byte[size];
        data[0] = Candidates;
        request.TryWriteBytes(data.AsSpan(1, GuidSize));
        data[1 + GuidSize] = (byte) endpoints.Length;
        var offset = 2 + GuidSize;
        foreach (var endpoint in endpoints) {
            var addressSize = AddressSize(endpoint.AddressFamily);
            data[offset] = (byte) (addressSize == 4 ? 4 : 6);
            endpoint.Address.TryWriteBytes(data.AsSpan(offset + 1, addressSize), out _);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 1 + addressSize), (ushort) endpoint.Port);
            offset += 3 + addressSize;
        }
        return data;
    }

    public static bool TryReadCandidates(ReadOnlySpan<byte> data, out Guid request, out IPEndPoint[] endpoints) {
        request = default;
        endpoints = [];
        if (data.Length < 2 + GuidSize || data[0] != Candidates) return false;
        var count = data[1 + GuidSize];
        if (count is 0 or > MaxCandidates) return false;

        var read = new IPEndPoint[count];
        var rest = data.Slice(2 + GuidSize);
        for (var index = 0; index < count; index++) {
            if (rest.IsEmpty || rest[0] is not (4 or 6)) return false;
            var addressSize = rest[0] == 4 ? 4 : 16;
            if (rest.Length < 3 + addressSize) return false;
            var address = new IPAddress(rest.Slice(1, addressSize));
            var port = BinaryPrimitives.ReadUInt16LittleEndian(rest.Slice(1 + addressSize));
            if (port == 0 || !IsPublic(address)) return false;
            for (var earlier = 0; earlier < index; earlier++) {
                if (read[earlier].AddressFamily == address.AddressFamily) return false;
            }
            read[index] = new IPEndPoint(address, port);
            rest = rest.Slice(3 + addressSize);
        }
        if (!rest.IsEmpty) return false;

        request = new Guid(data.Slice(1, GuidSize));
        if (request == Guid.Empty) return false;
        endpoints = read;
        return true;
    }

    private static int AddressSize(AddressFamily family) => family switch {
        AddressFamily.InterNetwork => 4,
        AddressFamily.InterNetworkV6 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    public static byte[] WriteOffer(Guid request, Guid token, IPEndPoint endpoint, byte[] fingerprint, int alternatePort = 0) {
        if (alternatePort is < 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(alternatePort));
        var hasAlternate = alternatePort != 0 && alternatePort != endpoint.Port;
        var data = new byte[hasAlternate ? ExtendedOfferSize : OfferSize];
        data[0] = Offer;
        request.TryWriteBytes(data.AsSpan(1, GuidSize));
        token.TryWriteBytes(data.AsSpan(17, GuidSize));
        endpoint.Address.TryWriteBytes(data.AsSpan(33, 4), out _);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(37), (ushort) endpoint.Port);
        fingerprint.CopyTo(data.AsSpan(39, FingerprintSize));
        if (hasAlternate) {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(OfferSize), (ushort) alternatePort);
        }
        return data;
    }

    public static DirectOffer? ReadOffer(ReadOnlySpan<byte> data, Guid request) {
        if (data.Length is not (OfferSize or ExtendedOfferSize) || data[0] != Offer ||
            new Guid(data.Slice(1, GuidSize)) != request) {
            return null;
        }

        var token = new Guid(data.Slice(17, GuidSize));
        var address = new IPAddress(data.Slice(33, 4));
        var port = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(37));
        if (token == Guid.Empty || port == 0 || !IsPublicV4(address)) return null;

        IPEndPoint? alternate = null;
        if (data.Length == ExtendedOfferSize) {
            var alternatePort = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(OfferSize));
            if (alternatePort == 0 || alternatePort == port) return null;
            alternate = new IPEndPoint(address, alternatePort);
        }
        return new DirectOffer(token, new IPEndPoint(address, port), data.Slice(39, FingerprintSize).ToArray(), alternate);
    }

    public static byte[] WriteOfferV6(Guid request, Guid token, IPEndPoint endpoint, byte[] fingerprint) {
        if (endpoint.AddressFamily != AddressFamily.InterNetworkV6) throw new ArgumentOutOfRangeException(nameof(endpoint));
        var data = new byte[OfferV6Size];
        data[0] = OfferV6;
        request.TryWriteBytes(data.AsSpan(1, GuidSize));
        token.TryWriteBytes(data.AsSpan(17, GuidSize));
        endpoint.Address.TryWriteBytes(data.AsSpan(33, 16), out _);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(49), (ushort) endpoint.Port);
        fingerprint.CopyTo(data.AsSpan(51, FingerprintSize));
        return data;
    }

    public static DirectOffer? ReadOfferV6(ReadOnlySpan<byte> data, Guid request) {
        if (data.Length != OfferV6Size || data[0] != OfferV6 || new Guid(data.Slice(1, GuidSize)) != request) {
            return null;
        }

        var token = new Guid(data.Slice(17, GuidSize));
        var address = new IPAddress(data.Slice(33, 16));
        var port = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(49));
        if (token == Guid.Empty || port == 0 || !IsGlobalUnicastV6(address)) return null;
        return new DirectOffer(token, new IPEndPoint(address, port), data.Slice(51, FingerprintSize).ToArray(), null);
    }

    public static byte[] WritePunch() => PunchMarker.ToArray();

    public static bool IsPunch(byte[] data, int length) =>
        length == PunchMarker.Length && length <= data.Length && data.AsSpan(0, length).SequenceEqual(PunchMarker);

    public static byte[] WriteProbe(Guid token, uint id, bool reply, bool ready = false) {
        var data = new byte[ProbeSize];
        BinaryPrimitives.WriteUInt16LittleEndian(data, ProbeSize - 2);
        "SDU1"u8.CopyTo(data.AsSpan(2));
        data[6] = (byte) ((reply ? 1 : 0) | (ready ? 2 : 0));
        token.TryWriteBytes(data.AsSpan(7, GuidSize));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(23), id);
        return data;
    }

    public static bool TryReadProbe(ReadOnlySpan<byte> data, out DirectProbe probe) {
        probe = default;
        if (data.Length != ProbeSize || !data.Slice(2, 4).SequenceEqual("SDU1"u8)) return false;
        probe = new DirectProbe(new Guid(data.Slice(7, GuidSize)), BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(23)), data[6]);
        return true;
    }

    internal sealed record DirectOffer(Guid Token, IPEndPoint Endpoint, byte[] Fingerprint, IPEndPoint? AlternateEndpoint);
    internal readonly record struct DirectProbe(Guid Token, uint Id, byte Kind);
}
