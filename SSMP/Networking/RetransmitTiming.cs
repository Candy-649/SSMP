namespace SSMP.Networking;

/// <summary>
/// Smoothed round trip and its mean deviation, as in RFC 6298 but with the smoothing the round trip always had here.
/// </summary>
internal struct RttEstimate {
    private const float SmoothingFactor = 0.1f;
    private const float VariationFactor = 0.25f;

    public float Smoothed { get; private set; }
    public float Variation { get; private set; }
    public bool HasSample { get; private set; }

    public void Add(float sampleMs) {
        if (!HasSample) {
            HasSample = true;
            Smoothed = sampleMs;
            Variation = sampleMs / 2;
            return;
        }

        Variation += (System.Math.Abs(Smoothed - sampleMs) - Variation) * VariationFactor;
        Smoothed += (sampleMs - Smoothed) * SmoothingFactor;
    }
}

internal static class RetransmitTiming {
    public const int InitialTimeoutMs = 5000;
    public const int MaxTimeoutMs = 1000;

    /// <summary>
    /// What a send loop may wake late by: one tick of the default Windows timer.
    /// </summary>
    public const int SchedulingMarginMs = 16;

    public const int OvertakenBy = 3;

    private const int MaxBackoffDoublings = 6;
    private const int HalfSequenceSpace = (ushort.MaxValue + 1) / 2;

    /// <summary>
    /// The other side acknowledges with its next packet, up to one send interval after ours arrived, and one lost
    /// packet of theirs puts it off by another, so nothing shorter than two intervals tells a loss from a late ack.
    /// </summary>
    public static int MinTimeout(int sendIntervalMs) => 2 * sendIntervalMs + SchedulingMarginMs;

    /// <summary>
    /// After how long without an acknowledgement a packet counts as lost: the smoothed round trip and four times its
    /// deviation (RFC 6298), or two send intervals if that is more, as the deviation of a steady link falls below what
    /// the other side's beat alone puts an acknowledgement off by.
    /// </summary>
    public static int Timeout(RttEstimate rtt, int sendIntervalMs) {
        if (!rtt.HasSample) {
            return InitialTimeoutMs;
        }

        var allowance = System.Math.Max(4 * rtt.Variation, 2 * sendIntervalMs);
        var adaptive = (int) System.Math.Ceiling(rtt.Smoothed + allowance);
        var floor = System.Math.Min(MinTimeout(sendIntervalMs), MaxTimeoutMs);
        return System.Math.Clamp(adaptive, floor, MaxTimeoutMs);
    }

    /// <summary>
    /// The timeout of a packet that carries data sent again <paramref name="generation"/> times already: doubled each
    /// time, so that a link that is down is not filled with copies of the same data.
    /// </summary>
    public static int BackedOff(int timeoutMs, int generation) {
        if (generation <= 0 || timeoutMs >= MaxTimeoutMs) {
            return timeoutMs;
        }

        var backedOff = (long) timeoutMs << System.Math.Min(generation, MaxBackoffDoublings);
        return (int) System.Math.Min(backedOff, MaxTimeoutMs);
    }

    /// <summary>
    /// How old a packet has to be before newer ones acknowledged ahead of it count as its loss, so that packets sent
    /// a few milliseconds apart and reordered on the way are not sent again.
    /// </summary>
    public static int OvertakenAge(RttEstimate rtt) =>
        rtt.HasSample ? (int) System.Math.Ceiling(rtt.Smoothed + rtt.Variation) : 0;

    /// <summary>
    /// How many packets sent after <paramref name="sequence"/> the given acknowledgement says arrived.
    /// </summary>
    public static int AckedAfter(ushort sequence, ushort ack, ulong ackField) {
        var behind = unchecked((ushort) (ack - sequence));
        if (behind is 0 or >= HalfSequenceSpace) {
            return 0;
        }

        var between = behind - 1;
        var newer = between >= 64 ? ackField : ackField & ((1UL << between) - 1);
        return 1 + CountBits(newer);
    }

    public static bool IsOvertaken(ushort sequence, ushort ack, ulong ackField) =>
        AckedAfter(sequence, ack, ackField) >= OvertakenBy;

    private static int CountBits(ulong bits) {
        var count = 0;
        for (; bits != 0; bits &= bits - 1) {
            count++;
        }

        return count;
    }
}
