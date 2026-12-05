using System.Threading;

namespace SSMP.Networking;

/// <summary>
/// Tells from when the packets of a connection came whether it went quiet (see <see cref="LinkWatch"/>). One thread
/// takes the packets in, and any thread may ask whether it is quiet.
/// </summary>
internal struct LinkCadence {
    /// <summary>
    /// How long nothing has to come in for the connection to count as having gone quiet, in seconds.
    ///
    /// A packet is sent every 17 ms at the least and read about as often, and a read that finds nothing is ordinary:
    /// 34 ms between two packets is nothing, while 51 ms is two that didn't come.
    /// </summary>
    private const double QuietAfter = 0.04;

    /// <summary>
    /// How many of the usual gaps between two packets have to pass for the connection to count as gone quiet, when
    /// that is longer than <see cref="QuietAfter"/>: the sender sends a packet only every 50 ms on a slow link
    /// (CongestionManager), and the connection went quiet between any two packets then.
    /// </summary>
    private const double QuietGaps = 2.5;

    /// <summary>
    /// The longest a gap between two packets counts for the usual gap, in seconds: a long quiet stretch lengthens the
    /// usual gap no more than a gap of 100 ms would.
    /// </summary>
    private const double LongestLearntGap = 0.1;

    /// <summary>
    /// The shortest gap between two packets that counts for the usual gap, in seconds. A packet that was sent ahead of
    /// its time because something in it could not wait comes a few milliseconds after the one before it, and says
    /// nothing of how often they come when there is nothing of the kind.
    /// </summary>
    private const double ShortestLearntGap = 0.008;

    /// <summary>
    /// How many ticks make a second.
    /// </summary>
    private readonly long _frequency;

    private long _last;

    private long _usualGap;

    public LinkCadence(long frequency) {
        _frequency = frequency;
        _last = 0;
        _usualGap = 0;
    }

    /// <summary>
    /// Notes that a packet came in.
    /// </summary>
    /// <param name="now">The time, in ticks.</param>
    /// <returns>How long the quiet stretch lasted that it came after, in milliseconds, or zero if after none.</returns>
    public int Arrived(long now) {
        var before = _last;
        var usual = _usualGap;
        Volatile.Write(ref _last, now);
        if (before == 0) {
            return 0;
        }

        var gap = now - before;
        if (gap >= (long) (ShortestLearntGap * _frequency)) {
            var learnt = System.Math.Min(gap, (long) (LongestLearntGap * _frequency));
            Volatile.Write(ref _usualGap, usual == 0 ? learnt : usual + (learnt - usual) / 16);
        }

        if (gap <= QuietTicks(usual)) {
            return 0;
        }

        return (int) System.Math.Min(int.MaxValue, gap * 1000 / _frequency);
    }

    /// <summary>
    /// Whether the connection is quiet: nothing came in for longer than the gaps between its packets account for, or
    /// nothing ever did.
    /// </summary>
    /// <param name="now">The time, in ticks.</param>
    public bool QuietAt(long now) {
        var last = Volatile.Read(ref _last);
        return last == 0 || now - last > QuietTicks(Volatile.Read(ref _usualGap));
    }

    private readonly long QuietTicks(long usualGap) {
        return System.Math.Max((long) (QuietAfter * _frequency), (long) (usualGap * QuietGaps));
    }
}
