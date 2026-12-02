namespace SSMP.Game.Client.Save;

internal sealed class CreatureRecoveryProtection {
    public const float MinimumSeconds = 1.5f;
    public const float MaximumSeconds = 4f;
    private const float QuietSeconds = 0.25f;

    public bool Active { get; private set; }
    public float StartedAt { get; private set; }
    private float _quietUntil;

    public void Begin(float now) {
        Active = true;
        StartedAt = now;
        _quietUntil = now;
    }

    public bool Sample(float now, bool pendingCreatureUpdates) {
        if (!Active) {
            return false;
        }

        if (pendingCreatureUpdates) {
            _quietUntil = now + QuietSeconds;
        }

        var elapsed = now - StartedAt;
        Active = elapsed < MaximumSeconds && (elapsed < MinimumSeconds || now < _quietUntil);
        return Active;
    }

    public void Clear() => Active = false;
}
