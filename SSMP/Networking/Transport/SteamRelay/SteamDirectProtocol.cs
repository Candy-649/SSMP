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
    private const byte Hello = 1;
    private const byte Offer = 2;
    private const int GuidSize = 16;
    private const int FingerprintSize = 32;
    private const int OfferSize = 1 + 2 * GuidSize + 4 + 2 + FingerprintSize;
    private const int ExtendedOfferSize = OfferSize + sizeof(ushort);
    private const int ProbeSize = 2 + 4 + 1 + GuidSize + 4;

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

    public static byte[] WriteHello(Guid request, bool cancel = false) {
        var data = new byte[1 + GuidSize];
        data[0] = cancel ? Cancel : Hello;
        request.TryWriteBytes(data.AsSpan(1));
        return data;
    }

    public static bool TryReadHello(ReadOnlySpan<byte> data, out Guid request, bool cancel = false) {
        request = default;
        if (data.Length != 1 + GuidSize || data[0] != (cancel ? Cancel : Hello)) return false;
        request = new Guid(data.Slice(1));
        return request != Guid.Empty;
    }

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
