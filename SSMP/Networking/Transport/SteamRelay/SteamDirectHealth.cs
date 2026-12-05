namespace SSMP.Networking.Transport.SteamRelay;

internal sealed class SteamDirectHealth {
    private const int ProbeInterval = 400;
    private const int ProbeLifetime = 1200;
    public const int InitialTimeout = 8000;
    private const int ActiveTimeout = 3000;
    private const int RequiredReplies = 2;
    private const int RelayMargin = 30;

    private readonly Probe[] _probes = new Probe[ProbeLifetime / ProbeInterval];
    private long _nextProbeAt;
    private uint _probeId;
    private long _lastReplyAt;
    private int _initialReplies;

    public bool Active { get; private set; }
    public bool Expired { get; private set; }
    public int? Ping { get; private set; }
    public int? BestPing { get; private set; }

    public static bool SlowerThanRelay(int directPing, int? relayPing) =>
        relayPing is { } relay and >= 0 && directPing - relay > System.Math.Max(RelayMargin, relay / 4);

    public uint? Tick(long now) {
        CheckTimeout(now);
        if (Expired || now < _nextProbeAt) return null;

        _nextProbeAt = now + ProbeInterval;
        var id = ++_probeId;
        _probes[id % _probes.Length] = new Probe(id, now);
        return id;
    }

    public void ReceivePong(uint id, long now) {
        CheckTimeout(now);
        if (Expired || id == 0) return;

        ref var probe = ref _probes[id % _probes.Length];
        var roundTrip = now - probe.SentAt;
        if (probe.Id != id || roundTrip < 0 || roundTrip >= ProbeLifetime) return;

        probe = default;
        _lastReplyAt = now;
        Ping = (int) roundTrip;
        if (BestPing is not { } best || roundTrip < best) BestPing = (int) roundTrip;
        if (!Active && ++_initialReplies >= RequiredReplies) {
            Active = true;
        }
    }

    public void Expire() {
        Active = false;
        Expired = true;
        Ping = null;
        BestPing = null;
    }

    public void CheckTimeout(long now) {
        if (!Expired && (Active ? now - _lastReplyAt >= ActiveTimeout : now >= InitialTimeout)) {
            Expire();
        }
    }

    private readonly record struct Probe(uint Id, long SentAt);
}
