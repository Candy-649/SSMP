using System;
using System.Net;
using System.Threading;
using SSMP.Util;

namespace SSMP.Networking.Client;

internal sealed class DirectJoinDiagnostics {
    private volatile FramingMode _framing;
    private int _scheduledResends;
    private int _receivedResendPackets;

    public bool AwaitingScene { get; set; }

    public static DirectJoinDiagnostics? ForAddress(string address) {
        if (address.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(address, out var ip) &&
             IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip))) {
            return null;
        }

        return new DirectJoinDiagnostics();
    }

    public void HandshakeCompleted(bool framing) =>
        _framing = framing ? FramingMode.Version1 : FramingMode.Legacy;

    public void NoteScheduledResend() => Interlocked.Increment(ref _scheduledResends);
    public void NoteReceivedResend() => Interlocked.Increment(ref _receivedResendPackets);

    public string Describe() {
        var framing = _framing;
        if (framing == FramingMode.HandshakePending) {
            return Lang.Pick("UDP direct · DTLS handshake pending", "UDP 直连 · DTLS 握手尚未完成");
        }

        var mode = framing == FramingMode.Version1 ? "v1" : Lang.Pick("legacy", "旧版");
        var scheduled = Volatile.Read(ref _scheduledResends);
        var received = Volatile.Read(ref _receivedResendPackets);
        return Lang.Pick(
            $"UDP direct · DTLS ready · framing {mode} · retry queued {scheduled}, resend packets received {received}",
            $"UDP 直连 · 握手已完成 · 分包 {mode} · 本端安排重传 {scheduled} 次，收到含重传的更新包 {received} 个"
        );
    }

    private enum FramingMode {
        HandshakePending,
        Legacy,
        Version1
    }
}
