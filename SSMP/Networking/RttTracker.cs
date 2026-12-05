using System.Collections.Concurrent;
using System.Diagnostics;

namespace SSMP.Networking;

/// <summary>
/// Tracks round-trip times (RTT) for sent packets using exponential moving average.
/// Provides adaptive RTT measurements for reliability and congestion management.
/// </summary>
internal sealed class RttTracker {
    /// <summary>
    /// How many of the last sequence numbers are tracked: two seconds of them at the most packets a second that the
    /// send loop sends when asked to send early.
    /// </summary>
    private const int MaxTrackedPackets = 512;

    /// <summary>
    /// Dictionary tracking packets by sequence number with their send timestamp (from Stopwatch.GetTimestamp()).
    /// </summary>
    private readonly ConcurrentDictionary<ushort, long> _trackedPackets = new();

    private RttEstimate _estimate;
    private ushort _lastTracked;
    private bool _tracking;

    /// <summary>
    /// Gets the current smoothed round-trip time in milliseconds.
    /// Uses exponential moving average for stable measurements.
    /// </summary>
    public float AverageRtt => _estimate.Smoothed;

    /// <summary>
    /// After how many milliseconds without an acknowledgement a packet counts as lost
    /// (see <see cref="RetransmitTiming.Timeout"/>).
    /// </summary>
    /// <param name="sendIntervalMs">The interval between two packets of the send loop.</param>
    public int RetransmitTimeout(int sendIntervalMs) => RetransmitTiming.Timeout(_estimate, sendIntervalMs);

    /// <inheritdoc cref="RetransmitTiming.OvertakenAge" />
    public int OvertakenAge => RetransmitTiming.OvertakenAge(_estimate);

    /// <summary>
    /// Begins tracking round-trip time for a packet with the given sequence number.
    /// </summary>
    /// <param name="sequence">The packet sequence number to track.</param>
    public void OnSendPacket(ushort sequence) {
        _trackedPackets[sequence] = Stopwatch.GetTimestamp();

        // Sequence numbers in between went to packets that are not tracked, which let go of nothing
        var advanced = _tracking ? unchecked((ushort) (sequence - _lastTracked)) : 1;
        for (var i = 0; i < advanced; i++) {
            _trackedPackets.TryRemove(unchecked((ushort) (sequence - MaxTrackedPackets - i)), out _);
        }

        _lastTracked = sequence;
        _tracking = true;
    }

    /// <summary>
    /// Records acknowledgment receipt and updates RTT statistics. A packet that was given up on as lost is still
    /// timed when its acknowledgement comes late: left out, a round trip that grew past the timeout was never
    /// measured, and everything was sent again for good.
    /// </summary>
    /// <param name="sequence">The acknowledged packet sequence number.</param>
    public void OnAckReceived(ushort sequence) {
        if (!_trackedPackets.TryRemove(sequence, out var timestamp)) {
            return;
        }

        var elapsedTicks = Stopwatch.GetTimestamp() - timestamp;
        _estimate.Add(elapsedTicks * 1000f / Stopwatch.Frequency);
    }

    /// <summary>
    /// Resets the RTT tracker to its initial state.
    /// Clears all tracked packets and resets RTT statistics.
    /// </summary>
    public void Reset() {
        _trackedPackets.Clear();
        _estimate = default;
        _tracking = false;
    }
}
