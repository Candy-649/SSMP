using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SSMP.Game.Client.Save;

internal sealed class QuickSaveRecord(string scene, DateTime savedUtc, Dictionary<string, byte[]> players) {
    public string Scene { get; } = scene;
    public DateTime SavedUtc { get; } = savedUtc;
    public Dictionary<string, byte[]> Players { get; } = players;
}

internal sealed class QuickSaveStore {
    internal const int MaxMemberBytes = 8 * 1024 * 1024;
    internal const int MaxFileBytes = 64 * 1024 * 1024;
    private const uint Signature = 0x31514D53;
    private const int DigestLength = 32;
    private readonly string _current;
    private readonly string _previous;

    public QuickSaveStore(string directory, int slot) {
        _current = Path.Combine(directory, "SSMP", "quick-saves", $"slot-{slot}.quick");
        _previous = _current + ".previous";
    }

    internal (long Written, long Size) Stamp(bool previous) {
        var file = new FileInfo(previous ? _previous : _current);
        return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : default;
    }

    public bool Exists(bool previous) => File.Exists(previous ? _previous : _current);

    public (string Scene, DateTime SavedUtc)? Describe(bool previous) {
        if (!Exists(previous)) {
            return null;
        }
        using var stream = File.OpenRead(previous ? _previous : _current);
        using var reader = new BinaryReader(stream);
        return ReadHeader(reader);
    }

    public QuickSaveRecord Read(bool previous) {
        using var file = File.OpenRead(previous ? _previous : _current);
        return Decode(file);
    }

    internal static QuickSaveRecord Decode(Stream file) {
        if (file.Length < DigestLength || file.Length > MaxFileBytes) {
            throw new InvalidDataException("Invalid quick-save size");
        }
        using var source = new BinaryReader(file);
        var bytes = source.ReadBytes((int) file.Length - DigestLength);
        using var hash = SHA256.Create();
        if (!source.ReadBytes(DigestLength).SequenceEqual(hash.ComputeHash(bytes))) {
            throw new InvalidDataException("Quick-save checksum mismatch");
        }
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        var (scene, savedUtc) = ReadHeader(reader);
        var players = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var count = reader.ReadUInt16();
        for (var i = 0; i < count; i++) {
            var key = ReadText(reader);
            var size = reader.ReadInt32();
            if (size < 1 || size > MaxMemberBytes || size > stream.Length - stream.Position ||
                !players.TryAdd(key, reader.ReadBytes(size))) {
                throw new InvalidDataException("Invalid quick-save member");
            }
        }
        if (count == 0 || stream.Position != stream.Length) {
            throw new InvalidDataException("Invalid quick-save roster");
        }
        return new QuickSaveRecord(scene, savedUtc, players);
    }

    internal static byte[] Encode(QuickSaveRecord record) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Signature);
        writer.Write(record.SavedUtc.ToUniversalTime().Ticks);
        WriteText(writer, record.Scene);
        if (record.Players.Count < 1 || record.Players.Count > ushort.MaxValue) {
            throw new InvalidDataException("Invalid quick-save roster");
        }
        writer.Write((ushort) record.Players.Count);
        foreach (var (key, data) in record.Players) {
            WriteText(writer, key);
            if (data.Length < 1 || data.Length > MaxMemberBytes ||
                stream.Length + sizeof(int) + data.Length + DigestLength > MaxFileBytes) {
                throw new InvalidDataException("Quick-save member exceeds capacity");
            }
            writer.Write(data.Length);
            writer.Write(data);
        }
        writer.Flush();
        stream.Position = 0;
        using var hash = SHA256.Create();
        var digest = hash.ComputeHash(stream);
        stream.Position = stream.Length;
        stream.Write(digest, 0, digest.Length);
        return stream.ToArray();
    }

    internal void ArchiveLegacy() {
        foreach (var path in new[] { _current, _previous }) {
            if (File.Exists(path)) File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".legacy");
        }
    }

    public void Write(QuickSaveRecord record) {
        var data = Encode(record);
        Directory.CreateDirectory(Path.GetDirectoryName(_current)!);
        var temp = _current + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            if (File.Exists(_current)) {
                File.Replace(temp, _current, _previous);
            } else {
                File.Move(temp, _current);
            }
        } finally {
            File.Delete(temp);
        }
    }

    private static (string Scene, DateTime SavedUtc) ReadHeader(BinaryReader reader) {
        if (reader.ReadUInt32() != Signature) {
            throw new InvalidDataException("Unknown quick-save version");
        }
        var time = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);
        return (ReadText(reader), time);
    }

    private static string ReadText(BinaryReader reader) {
        var length = reader.ReadUInt16();
        if (length is 0 or > 1024) {
            throw new InvalidDataException("Invalid quick-save name");
        }
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length) {
            throw new EndOfStreamException();
        }
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteText(BinaryWriter writer, string text) {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length is 0 or > 1024) {
            throw new InvalidDataException("Invalid quick-save name");
        }
        writer.Write((ushort) bytes.Length);
        writer.Write(bytes);
    }
}
