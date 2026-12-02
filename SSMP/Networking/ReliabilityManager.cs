using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using SSMP.Networking.Packet.Update;

namespace SSMP.Networking;

/// <summary>
/// Manages packet reliability by detecting lost packets and triggering resends.
/// Uses RttTracker for RTT-based loss detection.
/// </summary>
internal class ReliabilityManager<TOutgoing, TPacketId>(
    UpdateManager<TOutgoing, TPacketId> updateManager,
    RttTracker rttTracker
)
    where TOutgoing : UpdatePacket<TPacketId>, new()
    where TPacketId : Enum {
    private readonly ConcurrentDictionary<ushort, TrackedPacket> _sentPackets = new();

    /// <summary>
    /// Records that a packet was sent for reliability tracking.
    /// </summary>
    public void OnSendPacket(ushort sequence, TOutgoing packet) {
        CheckForLostPackets();
        _sentPackets[sequence] = new TrackedPacket(
            packet.ContainsReliableData ? packet : null,
            Stopwatch.GetTimestamp()
        );
    }

    /// <summary>
    /// Records that an ACK was received, removing the packet from tracking.
    /// </summary>
    public void OnAckReceived(ushort sequence) {
        _sentPackets.TryRemove(sequence, out _);
    }

    /// <summary>
    /// Checks all sent packets for those exceeding maximum expected RTT.
    /// Removes expired entries, queuing reliable data for the next update.
    /// </summary>
    private void CheckForLostPackets() {
        var maxExpectedRtt = rttTracker.MaximumExpectedRtt;
        var currentTimestamp = Stopwatch.GetTimestamp();
        var sentPackets = (ICollection<KeyValuePair<ushort, TrackedPacket>>) _sentPackets;

        foreach (var entry in _sentPackets) {
            var elapsedTicks = currentTimestamp - entry.Value.Timestamp;
            var elapsedMs = elapsedTicks * 1000 / Stopwatch.Frequency;
            if (elapsedMs <= maxExpectedRtt || !sentPackets.Remove(entry)) {
                continue;
            }

            rttTracker.StopTracking(entry.Key);
            if (entry.Value.Packet is { } packet) {
                updateManager.ResendReliableData(packet);
            }
        }
    }

    private readonly record struct TrackedPacket(TOutgoing? Packet, long Timestamp);
}
