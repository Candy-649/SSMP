namespace SSMP.Networking.Packet.Data;

/// <summary>
/// A speed along one axis as it goes in a packet: hundredths of a unit a second in sixteen bits, which reaches 327
/// units a second either way.
/// </summary>
internal static class PackedVelocity {
    /// <summary>
    /// How many steps of the packed speed make one unit a second.
    /// </summary>
    private const float Scale = 100f;

    /// <summary>
    /// The fastest speed that fits, in units a second.
    /// </summary>
    public const float Fastest = short.MaxValue / Scale;

    public static short Pack(float unitsPerSecond) {
        if (float.IsNaN(unitsPerSecond)) {
            return 0;
        }

        var steps = System.Math.Round(unitsPerSecond * (double) Scale);
        return (short) System.Math.Clamp(steps, -short.MaxValue, short.MaxValue);
    }

    public static float Unpack(short packed) => packed / Scale;
}
