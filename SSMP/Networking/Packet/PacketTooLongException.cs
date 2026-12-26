using System;

namespace SSMP.Networking.Packet;

/// <summary>
/// A packet came to more than its length, which goes in front of it in two bytes, can say.
/// </summary>
/// <param name="bytes">How many bytes it came to.</param>
internal class PacketTooLongException(int bytes) : InvalidOperationException(
    $"A packet came to {bytes} bytes, more than the {ushort.MaxValue} that one holds"
);
