namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// Decides when a joining game negotiates the direct path again. All times are milliseconds on the caller's clock.
/// </summary>
internal sealed class SteamDirectRetry {
    public const int FirstDelay = 30000;
    public const int MaxDelay = 240000;
    public const int MaxFailures = 6;
    public const int MaxDrops = 3;
    public const int StableAfter = 120000;
    public const int RelayUnsettledDelay = 10000;

    private State _state;
    private long _nextAt;
    private long _activeSince = -1;
    private int _failures;
    private int _drops;

    public bool Stopped => _state == State.Stopped;
    public int Attempts { get; private set; }

    /// <summary>
    /// How long until the next attempt, or null when none is waiting.
    /// </summary>
    public long? WaitFrom(long now) => _state == State.Waiting ? System.Math.Max(0, _nextAt - now) : null;

    public void Begin(long now) {
        if (_state != State.Idle) return;
        _state = State.Waiting;
        _nextAt = now;
    }

    public bool Due(long now) => _state == State.Waiting && now >= _nextAt;

    public void Started() {
        if (_state != State.Waiting) return;
        _state = State.Running;
        _activeSince = -1;
        Attempts++;
    }

    public void Activated(long now) {
        if (_state == State.Running && _activeSince < 0) _activeSince = now;
    }

    /// <summary>
    /// The relay itself is being reopened or is not connected: wait without counting it against the direct path.
    /// </summary>
    public void Defer(long now) {
        if (_state == State.Running) {
            if (_activeSince >= 0) return;
            _state = State.Waiting;
            _nextAt = now + RelayUnsettledDelay;
        } else if (_state == State.Waiting) {
            _nextAt = System.Math.Max(_nextAt, now + RelayUnsettledDelay);
        }
    }

    public void Ended(long now) {
        if (_state != State.Running) return;

        if (_activeSince < 0) {
            _failures++;
        } else if (++_drops >= MaxDrops) {
            _state = State.Stopped;
            return;
        } else if (now - _activeSince >= StableAfter) {
            _failures = 0;
        } else {
            _failures++;
        }

        if (_failures >= MaxFailures) {
            _state = State.Stopped;
            return;
        }

        _state = State.Waiting;
        _nextAt = now + DelayAfter(_failures);
    }

    /// <summary>
    /// The direct path worked and was worse than the relay, which another attempt would not change.
    /// </summary>
    public void Reject() => _state = State.Stopped;

    public static int DelayAfter(int failures) {
        var doublings = System.Math.Min(System.Math.Max(0, failures - 1), 16);
        return (int) System.Math.Min(MaxDelay, (long) FirstDelay << doublings);
    }

    private enum State {
        Idle,
        Waiting,
        Running,
        Stopped
    }
}
