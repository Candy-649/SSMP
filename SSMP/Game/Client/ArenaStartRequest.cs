namespace SSMP.Game.Client;

internal struct ArenaStartRequest {
    private const float Timeout = 5f;

    private float? _deadline;

    public bool Pending => _deadline.HasValue;

    public void Begin(float now) => _deadline = now + Timeout;

    public bool CanRetry(float now) => _deadline is { } deadline && now < deadline;

    public bool Expire(float now) {
        if (_deadline is not { } deadline || now < deadline) {
            return false;
        }

        this = default;
        return true;
    }
}
