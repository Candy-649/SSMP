using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SSMP.Game.Client.Save;

internal sealed class QuickSaveTransfer {
    internal const int PartSize = 900;
    internal const int MaxPacked = 8 * 1024 * 1024;
    private const int MaxJson = 32 * 1024 * 1024;
    private readonly byte[] _packed;
    private readonly bool[] _received;
    private readonly string _digest;
    private int _count;

    internal QuickSaveTransfer(int length, string digest) {
        if (length is < 1 or > MaxPacked || digest.Length != 44) {
            throw new InvalidDataException("Invalid quick save transfer header");
        }

        _packed = new byte[length];
        _received = new bool[(length + PartSize - 1) / PartSize];
        _digest = digest;
    }

    internal byte[]? Accept(int length, string digest, ulong index, byte[] bytes) {
        if (length != _packed.Length || digest != _digest || index >= (ulong) _received.Length) {
            throw new InvalidDataException("Inconsistent quick save transfer");
        }

        var i = (int) index;
        var offset = i * PartSize;
        if (bytes.Length != System.Math.Min(PartSize, length - offset)) {
            throw new InvalidDataException("Invalid quick save part length");
        }

        if (_received[i]) {
            return null;
        }

        Buffer.BlockCopy(bytes, 0, _packed, offset, bytes.Length);
        _received[i] = true;
        if (++_count != _received.Length) {
            return null;
        }

        if (Digest(_packed) != _digest) {
            throw new InvalidDataException("Quick save checksum mismatch");
        }

        return _packed;
    }

    internal static string Digest(byte[] packed) {
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(packed));
    }

    internal static byte[] Pack(string json) {
        if (Encoding.UTF8.GetByteCount(json) > MaxJson) {
            throw new InvalidDataException("Quick save is too large");
        }

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, true)) {
            var data = Encoding.UTF8.GetBytes(json);
            gzip.Write(data, 0, data.Length);
        }

        if (output.Length > MaxPacked) {
            throw new InvalidDataException("Compressed quick save is too large");
        }

        return output.ToArray();
    }

    internal static string Unpack(byte[] packed) {
        using var input = new MemoryStream(packed, false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = gzip.Read(buffer, 0, buffer.Length)) != 0) {
            if (output.Length + read > MaxJson) {
                throw new InvalidDataException("Expanded quick save is too large");
            }
            output.Write(buffer, 0, read);
        }

        return new UTF8Encoding(false, true).GetString(output.GetBuffer(), 0, (int) output.Length);
    }
}
