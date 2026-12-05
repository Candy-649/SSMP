namespace SSMP.Game.Client;

/// <summary>
/// Decides in every frame whether the position of the local player is sent, and how fast it says they go.
///
/// A position is sent in every frame in which it changed, with the speed it changed at, read off the positions
/// themselves over the time that really passed: the character is also moved by what its body's speed knows nothing of,
/// like the platform it stands on, a state machine or a film of the game, and the other games go on from a position
/// at the speed it came with. In the frame in which it stops changing it is sent with no speed, so that they stop it
/// there rather than work out from what no longer comes that it stopped, and again in every frame for a moment after,
/// as a position that goes missing is not sent again. After that it is sent now and then while it stays the same.
/// </summary>
/// <param name="stillEvery">How often the position is sent while it stays the same, in seconds.</param>
internal sealed class PositionSampler(double stillEvery) {
    /// <summary>
    /// For how long after the position stopped changing it is sent in every frame, in seconds: nine packets, or three
    /// on a link slow enough to be sent to only every 50 ms.
    /// </summary>
    public const double StopRepeatFor = 0.15;

    /// <summary>
    /// The longest two samples may be apart for a speed to be read off them, in seconds. Further apart, nothing was
    /// sampled in between, as in a room that loads.
    /// </summary>
    private const double LongestStep = 0.1;

    /// <summary>
    /// A change faster than this, in units a second, is the character being put somewhere and no speed it goes at.
    /// </summary>
    private const float FastestMove = 80f;

    /// <summary>
    /// The square of how far the position has to be from the last for it to have changed, as Unity compares vectors.
    /// </summary>
    private const float ChangedSq = 1e-10f;

    /// <summary>
    /// For how many steps of the physics a position that only they move has to stay the same for the character to have
    /// stopped: between two steps it stays the same while it moves.
    /// </summary>
    private const double StillSteps = 1.5;

    /// <summary>
    /// Over how many steps of the physics the speed of such a position is read, as a frame holds none, one or two.
    /// </summary>
    private const double SmoothedSteps = 2.5;

    /// <summary>
    /// The latest samples, the oldest first: all since the position last stood, as far as they fit.
    /// </summary>
    private readonly (double At, float X, float Y)[] _trail = new (double, float, float)[16];

    private int _trailCount;

    private bool _has;

    private bool _moving;

    private double _sampledAt;

    private double _changedAt;

    private double _stoppedAt;

    private double _sentAt;

    private float _x;

    private float _y;

    /// <summary>
    /// Takes the position of the character in this frame, at the time that really passed, in seconds. The step is the
    /// length of a step of the physics while nothing moves the character between two of them, or zero while it is
    /// moved in every frame.
    /// </summary>
    /// <returns>Whether the position is sent, with the speed in units a second.</returns>
    public bool Sample(double now, float x, float y, double step, out float velocityX, out float velocityY) {
        velocityX = 0f;
        velocityY = 0f;

        if (!_has || now - _sampledAt > LongestStep) {
            _has = true;
            Stand(now, x, y);
            return true;
        }

        var dx = x - _x;
        var dy = y - _y;
        var changed = dx * dx + dy * dy >= ChangedSq;
        _sampledAt = now;
        _x = x;
        _y = y;

        if (changed) {
            // A step of the physics takes its own length, however soon after the last frame it shows
            var from = TrailStart(now, SmoothedSteps * step);
            var elapsed = System.Math.Max(now - from.At, step);
            if (elapsed > 0d) {
                velocityX = (float) ((x - from.X) / elapsed);
                velocityY = (float) ((y - from.Y) / elapsed);
            }

            if (velocityX * velocityX + velocityY * velocityY > FastestMove * FastestMove) {
                velocityX = 0f;
                velocityY = 0f;
                Stand(now, x, y);
                return true;
            }

            Push(now, x, y);
            _moving = true;
            _changedAt = now;
            _sentAt = now;
            return true;
        }

        if (_moving) {
            if (now - _changedAt <= StillSteps * step) {
                Push(now, x, y);
                return false;
            }

            _moving = false;
            _stoppedAt = now;
        }

        _trailCount = 0;
        Push(now, x, y);
        if (now - _stoppedAt > StopRepeatFor && now - _sentAt < stillEvery) {
            return false;
        }

        _sentAt = now;
        return true;
    }

    private void Stand(double now, float x, float y) {
        _sampledAt = now;
        _x = x;
        _y = y;
        _moving = false;
        _stoppedAt = now;
        _sentAt = now;
        _trailCount = 0;
        Push(now, x, y);
    }

    private void Push(double now, float x, float y) {
        if (_trailCount == _trail.Length) {
            System.Array.Copy(_trail, 1, _trail, 0, _trail.Length - 1);
            _trailCount--;
        }

        _trail[_trailCount++] = (now, x, y);
    }

    /// <summary>
    /// The sample to read the speed from: the oldest that is no older than the given time, or the last one.
    /// </summary>
    private (double At, float X, float Y) TrailStart(double now, double within) {
        var index = _trailCount - 1;
        while (index > 0 && now - _trail[index - 1].At <= within) {
            index--;
        }

        return _trail[index];
    }
}
