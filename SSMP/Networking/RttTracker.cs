using System;
using System.Diagnostics;
using System.Threading;

namespace SSMP.Networking;

/// <summary>
/// Tracks round-trip times (RTT) for sent packets using exponential moving average.
/// Provides adaptive RTT measurements for reliability and congestion management.
/// </summary>
internal sealed class RttTracker {
    /// <summary>
    /// Initial connection timeout in milliseconds before first ACK is received.
    /// </summary>
    private const int InitialConnectionTimeout = 5000;

    /// <summary>
    /// Minimum RTT threshold in milliseconds.
    /// </summary>
    private const int MinRttThreshold = 200;

    /// <summary>
    /// Maximum RTT threshold in milliseconds.
    /// </summary>
    private const int MaxRttThreshold = 1000;

    /// <summary>
    /// EMA smoothing factor (0.1 = 10% of new sample, 90% of existing average).
    /// </summary>
    private const float RttSmoothingFactor = 0.1f;

    /// <summary>
    /// Loss detection multiplier (2x RTT).
    /// </summary>
    private const int LossDetectionMultiplier = 2;

    /// <summary>
    /// How many of the last sends are timed, a power of two. Each takes the slot of its sequence number, so above it
    /// the oldest goes: some 4 s of sends at the high send rate, twice <see cref="MaxTrackedAgeMillis"/>.
    /// </summary>
    private const int TrackedKept = 256;

    /// <summary>
    /// How long a send stays timed without an ACK, in milliseconds: twice the longest loss timeout, so that the late
    /// ACK of a packet that was counted as lost is still a sample, while a send whose ACK is not coming any more is no
    /// longer taken for one.
    /// </summary>
    private const int MaxTrackedAgeMillis = 2 * MaxRttThreshold;

    /// <summary>
    /// How many ticks of <see cref="Stopwatch"/> make a millisecond.
    /// </summary>
    private static readonly long TicksPerMillisecond = Stopwatch.Frequency / 1000;

    /// <summary>
    /// When each of the last <see cref="TrackedKept"/> sends went, by its sequence number: the time in milliseconds of
    /// <see cref="Stopwatch"/> shifted up 16 bits, with the sequence number in them, so that one read tells a send from
    /// the one that took its slot (as UpdateManager._sentAt does). Written as a packet is sent, and taken back to 0 by
    /// its first ACK, so that the ACKs of it that the next packets repeat are no samples. It was a dictionary until
    /// 2026-12-24, which dropped an arbitrary send once it held more than 128 by asking for all of its keys at every
    /// send, with every lock taken and a list made.
    /// </summary>
    private readonly long[] _sentAt = new long[TrackedKept];

    /// <summary>
    /// Indicates whether the first acknowledgment has been received.
    /// </summary>
    private bool _firstAckReceived;

    /// <summary>
    /// Gets the current smoothed round-trip time in milliseconds.
    /// Uses exponential moving average for stable measurements.
    /// </summary>
    public float AverageRtt { get; private set; }

    /// <summary>
    /// Gets the adaptive timeout threshold for packet loss detection.
    /// Returns 2× average RTT, clamped between 200-1000ms after first ACK,
    /// or 5000ms during initial connection phase.
    /// </summary>
    public int MaximumExpectedRtt {
        get {
            if (!_firstAckReceived)
                return InitialConnectionTimeout;

            // Adaptive timeout: 2×RTT, clamped to reasonable bounds
            var adaptiveTimeout = (int) System.Math.Ceiling(AverageRtt * LossDetectionMultiplier);
            return System.Math.Clamp(adaptiveTimeout, MinRttThreshold, MaxRttThreshold);
        }
    }

    /// <summary>
    /// Begins tracking round-trip time for a packet with the given sequence number.
    /// </summary>
    /// <param name="sequence">The packet sequence number to track.</param>
    public void OnSendPacket(ushort sequence) {
        Volatile.Write(
            ref _sentAt[sequence & (TrackedKept - 1)],
            (Stopwatch.GetTimestamp() / TicksPerMillisecond << 16) | sequence
        );
    }

    /// <summary>
    /// Records acknowledgment receipt and updates RTT statistics: the first ACK of a send that is still timed, also of
    /// one that was counted as lost. A send stays timed while it is lost, as that late ACK is the sample that raises
    /// the RTT and with it the loss timeout: taken out as lost until 2026-12-24, a round trip longer than the loss
    /// timeout had every packet counted as lost before its ACK came, the estimate stood still, and the reliable data
    /// of each went again in the next packet, which was counted as lost too.
    /// </summary>
    /// <param name="sequence">The acknowledged packet sequence number.</param>
    public void OnAckReceived(ushort sequence) {
        ref var slot = ref _sentAt[sequence & (TrackedKept - 1)];
        var sent = Volatile.Read(ref slot);

        // Taken back only if the send loop did not give the slot to a newer send in the meantime. An empty slot is
        // older than any send that is kept, and goes out by its age below
        if ((ushort) sent != sequence || Interlocked.CompareExchange(ref slot, 0, sent) != sent) {
            return;
        }

        var elapsedMs = Stopwatch.GetTimestamp() / TicksPerMillisecond - (sent >> 16);
        if (elapsedMs > MaxTrackedAgeMillis) {
            return;
        }

        _firstAckReceived = true;
        UpdateAverageRtt(elapsedMs);
    }

    /// <summary>
    /// Updates the smoothed RTT using exponential moving average.
    /// Formula: SRTT = (1 - α) × SRTT + α × RTT, where α = 0.1
    /// </summary>
    private void UpdateAverageRtt(long measuredRtt) {
        AverageRtt = AverageRtt == 0
            ? measuredRtt
            : AverageRtt + (measuredRtt - AverageRtt) * RttSmoothingFactor;
    }
    
    /// <summary>
    /// Resets the RTT tracker to its initial state.
    /// Clears all tracked packets and resets RTT statistics.
    /// </summary>
    public void Reset() {
        Array.Clear(_sentAt, 0, TrackedKept);
        _firstAckReceived = false;
        AverageRtt = 0;
    }
}
