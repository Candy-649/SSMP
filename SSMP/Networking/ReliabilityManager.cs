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
        _sentPackets[sequence] = new TrackedPacket(
            packet.ContainsReliableData ? packet : null,
            Stopwatch.GetTimestamp(),
            packet.ContainsResentData ? packet.ResendGeneration : 0
        );
    }

    /// <summary>
    /// Records that an ACK was received, removing the packet from tracking.
    /// </summary>
    public void OnAckReceived(ushort sequence) {
        _sentPackets.TryRemove(sequence, out _);
    }

    /// <summary>
    /// Gives up on the sent packets that were not acknowledged within their timeout, queuing their reliable data for
    /// the packet that is sent next.
    /// </summary>
    public void ResendTimedOut() {
        var timeout = rttTracker.RetransmitTimeout(updateManager.CurrentSendRate);
        var now = Stopwatch.GetTimestamp();

        foreach (var entry in _sentPackets) {
            if (ElapsedMs(now, entry.Value) > RetransmitTiming.BackedOff(timeout, entry.Value.Generation)) {
                Resend(entry);
            }
        }
    }

    /// <summary>
    /// Gives up on the sent packets that the given acknowledgement says newer ones arrived ahead of, without waiting
    /// for their timeout, and has their reliable data sent early.
    /// </summary>
    public void ResendOvertaken(ushort ack, ulong ackField) {
        var minAge = rttTracker.OvertakenAge;
        var now = Stopwatch.GetTimestamp();
        var resent = false;

        foreach (var entry in _sentPackets) {
            if (RetransmitTiming.IsOvertaken(entry.Key, ack, ackField) && ElapsedMs(now, entry.Value) >= minAge) {
                resent |= Resend(entry);
            }
        }

        if (resent) {
            updateManager.RequestPromptResend();
        }
    }

    /// <summary>
    /// Stops tracking a packet and queues its reliable data again, unless it was acknowledged or given up on meanwhile:
    /// whichever takes it out of the tracked packets queues it, so its data is queued once.
    /// </summary>
    private bool Resend(KeyValuePair<ushort, TrackedPacket> entry) {
        if (!((ICollection<KeyValuePair<ushort, TrackedPacket>>) _sentPackets).Remove(entry) ||
            entry.Value.Packet is not { } packet) {
            return false;
        }

        updateManager.ResendReliableData(packet);
        return true;
    }

    private static long ElapsedMs(long now, TrackedPacket packet) =>
        (now - packet.Timestamp) * 1000 / Stopwatch.Frequency;

    private readonly record struct TrackedPacket(TOutgoing? Packet, long Timestamp, int Generation);
}
