namespace SSMP.Fsm;

/// <summary>
/// Tells by the clock whether an object that was last said to move has stopped without its game saying so (see
/// <see cref="PredictiveInterpolation"/>). A game says that its player stopped with a position that has no speed, and
/// says it several times over; this is for when none of those came although the connection carried other things all
/// the while.
///
/// It used to be told by counting the packets that came without a position, which held while a packet was sent every
/// 17 ms. A packet now goes out as soon as there is something that cannot wait, mostly without a position, and three
/// of those within one frame said that a running character had stopped.
/// </summary>
internal struct PositionFlow {
    /// <summary>
    /// The shortest an object that was moving has to go without a position for it to have stopped, in seconds, while
    /// the connection carries other things: seven positions of a game that sends sixty a second.
    /// </summary>
    private const double ShortestStopAfter = 0.12;

    /// <summary>
    /// How many of the usual gaps between two positions of the object have to pass for it to have stopped, when that
    /// is longer: a game that draws twenty frames a second sends a position only every 50 ms.
    /// </summary>
    private const double StopGaps = 3d;

    /// <summary>
    /// The longest a gap between two positions counts for the usual gap, in seconds.
    /// </summary>
    private const double LongestLearntGap = 0.15;

    /// <summary>
    /// How much of each gap goes into the usual gap.
    /// </summary>
    private const double GapLearnRate = 0.1;

    private double _at;

    private bool _moving;

    private double _usualGap;

    /// <summary>
    /// How long the object has to go without a position, while the connection carries other things, for it to have
    /// stopped, in seconds.
    /// </summary>
    public readonly double StopAfter => System.Math.Max(ShortestStopAfter, StopGaps * _usualGap);

    /// <summary>
    /// Takes a position of the object, which came with a speed or without.
    /// </summary>
    public void Took(double now, bool moving) {
        var gap = System.Math.Min(now - _at, LongestLearntGap);
        if (moving && _moving && gap > 0d) {
            _usualGap = _usualGap <= 0d ? gap : _usualGap + (gap - _usualGap) * GapLearnRate;
        }

        _at = now;
        _moving = moving;
    }

    /// <summary>
    /// Whether an object that was last said to move has stopped. The time is counted from when the connection last
    /// came back from going quiet, if that was later: what went missing before that says nothing.
    /// </summary>
    public readonly bool Stopped(double now, double returnedAt, bool flowing) {
        return flowing && now - System.Math.Max(_at, returnedAt) >= StopAfter;
    }
}
