namespace SSMP.Game.Client.Save;

internal sealed class HitstopDebt {
    internal const float RepayScale = 1.15f;
    internal const float MaxOwed = 0.6f;

    private const float Settled = 0.001f;

    private float _heldUntil = float.NegativeInfinity;

    internal float Owed { get; private set; }

    internal bool Idle => Owed <= Settled && float.IsNegativeInfinity(_heldUntil);

    internal void Hold(float now, float duration) {
        _heldUntil = System.Math.Max(_heldUntil, now + duration);
    }

    internal bool Advance(float now, float real, float simulated) {
        var held = now < _heldUntil;
        if (!held) {
            _heldUntil = float.NegativeInfinity;
        }

        var lost = real - simulated;
        if (held || lost < 0f) {
            Owed = System.Math.Min(System.Math.Max(Owed + lost, 0f), MaxOwed);
        }

        return !held && Owed > Settled;
    }

    internal void Clear() {
        Owed = 0f;
        _heldUntil = float.NegativeInfinity;
    }
}
