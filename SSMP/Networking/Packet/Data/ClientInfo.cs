using System;
using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for the client info data.
/// </summary>
internal class ClientInfo : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The username of the client.
    /// </summary>
    public string Username { get; set; } = null!;

    /// <summary>
    /// The authentication key of the client.
    /// </summary>
    public string AuthKey { get; set; } = null!;

    /// <summary>
    /// The names and versions that the client tells the server: the version of the mod and KnightInSilksong where the
    /// game runs it.
    /// </summary>
    public List<NamedVersion>? NamedVersions { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Username);
        packet.Write(AuthKey);

        NamedVersions ??= [];

        var count = (byte) System.Math.Min(byte.MaxValue, NamedVersions.Count);

        packet.Write(count);

        for (var i = 0; i < count; i++) {
            packet.Write(NamedVersions[i].Identifier);
            packet.Write(NamedVersions[i].Version);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Username = packet.ReadString();
        AuthKey = packet.ReadString();

        var count = packet.ReadByte();

        NamedVersions = new List<NamedVersion>();

        for (var i = 0; i < count; i++) {
            var id = packet.ReadString();
            var version = packet.ReadString();

            if (id.Length > NamedVersion.MaxNameLength || version.Length > NamedVersion.MaxVersionLength) {
                throw new ArgumentException("Name or version exceeds max length");
            }

            NamedVersions.Add(new NamedVersion(id, version));
        }
    }
}

/// <summary>
/// A name and a version that a game tells the other as one joins the other: the version of the mod (see
/// <see cref="Util.ModVersion"/>) and KnightInSilksong where the game runs it (see <see cref="Util.KnightMod"/>). The
/// list of them goes where older builds of the mod sent the addons they had, and is read by every build as such: their
/// limits on its length are kept, and a build from before the check of the version reads the version as an addon it
/// doesn't have.
/// </summary>
internal class NamedVersion {
    /// <summary>
    /// The most characters that the name may have, as every build of the mod reads it.
    /// </summary>
    public const int MaxNameLength = 20;

    /// <summary>
    /// The most characters that the version may have, as every build of the mod reads it.
    /// </summary>
    public const int MaxVersionLength = 10;

    /// <summary>
    /// The name of what has the version.
    /// </summary>
    public string Identifier { get; }

    /// <summary>
    /// The version.
    /// </summary>
    public string Version { get; }

    public NamedVersion(string identifier, string version) {
        Identifier = identifier;
        Version = version;
    }
}
