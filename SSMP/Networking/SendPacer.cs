namespace SSMP.Networking;

/// <summary>
/// When the send loop sends next: on a fixed beat, or earlier when asked to, no sooner than
/// <see cref="MinGap"/> after the last send, from which the beat then counts anew. Times are in milliseconds.
/// </summary>
internal struct SendPacer {
    public const int MinGapFloorMs = 4;
    public const int MaxLagMs = 500;

    private long _nextBeat;
    private long _lastSend;
    private bool _sent;

    public SendPacer(long now) {
        _nextBeat = now;
        _lastSend = now;
        _sent = false;
    }

    public static int MinGap(int sendRate) => System.Math.Max(MinGapFloorMs, sendRate / 4);

    public long DueAt(long now, bool prompt, int sendRate) {
        if (now > _nextBeat + MaxLagMs) {
            _nextBeat = now;
        }

        if (!prompt) {
            return _nextBeat;
        }

        var earliest = _sent ? _lastSend + MinGap(sendRate) : now;
        return System.Math.Min(_nextBeat, System.Math.Max(now, earliest));
    }

    public void Sent(long now, int sendRate) {
        _nextBeat = now < _nextBeat ? now + sendRate : _nextBeat + sendRate;
        _lastSend = now;
        _sent = true;
    }
}
