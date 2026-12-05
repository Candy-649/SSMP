using SSMP.Networking;

namespace ProtocolCheck;

internal static class RetransmitTimingCheck {
    private const int Beat = 17;
    private const int CongestedBeat = 50;

    public static void Run() {
        Timeouts();
        Backoff();
        Overtaking();

        Console.WriteLine(
            "Retransmit timing passed: initial, floor per send interval, RTT plus deviations or two beats, ceiling, late " +
            "acknowledgements, backoff, and packets overtaken by three acknowledged ones across wrap-around."
        );
    }

    private static void Timeouts() {
        var rtt = new RttEstimate();
        Equal(RetransmitTiming.Timeout(rtt, Beat), 5000, "timeout before the first acknowledgement");
        Equal(RetransmitTiming.OvertakenAge(rtt), 0, "overtaken age before the first acknowledgement");

        rtt.Add(40);
        Equal(rtt.Smoothed, 40f, "first smoothed round trip");
        Equal(rtt.Variation, 20f, "first deviation");
        Equal(RetransmitTiming.Timeout(rtt, Beat), 120, "timeout after one sample");
        Equal(RetransmitTiming.OvertakenAge(rtt), 60, "overtaken age after one sample");

        rtt.Add(60);
        Near(rtt.Variation, 20f, "deviation after a second sample");
        Near(rtt.Smoothed, 42f, "smoothed round trip after a second sample");

        // A steady round trip leaves the floor: two send intervals and the margin, more at the congested rate
        Equal(RetransmitTiming.MinTimeout(Beat), 50, "floor at the usual rate");
        Equal(RetransmitTiming.MinTimeout(CongestedBeat), 116, "floor at the congested rate");
        var steady = Steady(5);
        Equal(RetransmitTiming.Timeout(steady, Beat), 50, "timeout on a steady short round trip");
        Equal(RetransmitTiming.Timeout(steady, CongestedBeat), 116, "congested timeout on a steady short round trip");
        Equal(RetransmitTiming.Timeout(steady, 2000), 1000, "floor above the ceiling");

        // The other side acknowledges up to a beat late, and a beat later still when one packet of its own is lost.
        // Four deviations alone fell within that every few seconds
        var jittered = new RttEstimate();
        var random = new Random(1);
        for (var i = 0; i < 20000; i++) {
            jittered.Add(80 + random.Next(Beat + 1));
            if (RetransmitTiming.Timeout(jittered, Beat) <= 80 + 2 * Beat) {
                throw new InvalidOperationException(
                    $"Timeout {RetransmitTiming.Timeout(jittered, Beat)} ms is within an acknowledgement two beats late."
                );
            }
        }
        var settled = RetransmitTiming.Timeout(jittered, Beat);
        if (settled > 135) {
            throw new InvalidOperationException($"Timeout on an 80 ms round trip settled at {settled} ms.");
        }
        if (RetransmitTiming.OvertakenAge(jittered) >= settled) {
            throw new InvalidOperationException("Overtaken packets wait as long as the timeout.");
        }

        Equal(RetransmitTiming.Timeout(Steady(700), Beat), 734, "timeout on a steady long round trip");
        Equal(RetransmitTiming.Timeout(Steady(1500), Beat), 1000, "ceiling");

        // A round trip that grows past the timeout is still measured by its late acknowledgements
        var grown = Steady(30);
        var before = RetransmitTiming.Timeout(grown, Beat);
        for (var i = 0; i < 3 && RetransmitTiming.Timeout(grown, Beat) <= 150; i++) {
            grown.Add(150);
        }
        if (before >= 150 || RetransmitTiming.Timeout(grown, Beat) <= 150) {
            throw new InvalidOperationException("The timeout did not follow a round trip that grew past it.");
        }
    }

    private static void Backoff() {
        Equal(RetransmitTiming.BackedOff(60, 0), 60, "timeout of new data");
        Equal(RetransmitTiming.BackedOff(60, 1), 120, "timeout of data sent again once");
        Equal(RetransmitTiming.BackedOff(60, 3), 480, "timeout of data sent again three times");
        Equal(RetransmitTiming.BackedOff(60, 5), 1000, "timeout of data sent again five times");
        Equal(RetransmitTiming.BackedOff(60, int.MaxValue), 1000, "timeout of data sent again without end");
        Equal(RetransmitTiming.BackedOff(1000, 4), 1000, "timeout at the ceiling");
        Equal(RetransmitTiming.BackedOff(5000, 2), 5000, "timeout before the first acknowledgement");
    }

    private static void Overtaking() {
        Equal(RetransmitTiming.AckedAfter(100, 100, ulong.MaxValue), 0, "acknowledged after the newest");
        Equal(RetransmitTiming.AckedAfter(101, 100, ulong.MaxValue), 0, "acknowledged after one not yet seen");
        Equal(RetransmitTiming.AckedAfter(99, 100, 0), 1, "acknowledged after the one before the newest");
        Equal(RetransmitTiming.AckedAfter(99, 100, ulong.MaxValue), 1, "acknowledged after, with older bits set");
        Equal(RetransmitTiming.AckedAfter(98, 100, 0b1), 2, "acknowledged after the second before the newest");
        Equal(RetransmitTiming.AckedAfter(97, 100, 0b011), 3, "acknowledged after the third before the newest");
        Equal(RetransmitTiming.AckedAfter(97, 100, 0b101), 2, "its own bit is not counted");
        Equal(RetransmitTiming.AckedAfter(96, 100, 0b0101), 3, "acknowledged with one missing in between");
        Equal(RetransmitTiming.AckedAfter(36, 100, ulong.MaxValue), 64, "acknowledged after the oldest in the field");
        Equal(RetransmitTiming.AckedAfter(35, 100, ulong.MaxValue), 65, "acknowledged after one past the field");
        Equal(RetransmitTiming.AckedAfter(0, 100, 0b11), 3, "acknowledged after one long past the field");
        Equal(RetransmitTiming.AckedAfter(65534, 1, 0b01), 2, "acknowledged across the wrap");
        Equal(RetransmitTiming.AckedAfter(65533, 1, 0b111), 4, "acknowledged across the wrap, all of them");
        Equal(RetransmitTiming.AckedAfter(2, 65535, ulong.MaxValue), 0, "newer than the newest across the wrap");
        Equal(RetransmitTiming.AckedAfter(32868, 100, ulong.MaxValue), 0, "half the numbers away");

        Check(!RetransmitTiming.IsOvertaken(98, 100, 0b1), "two acknowledged after it");
        Check(RetransmitTiming.IsOvertaken(97, 100, 0b011), "three acknowledged after it");
        Check(!RetransmitTiming.IsOvertaken(97, 100, 0b001), "three sent after it, two acknowledged");
        Check(RetransmitTiming.IsOvertaken(65535, 2, 0b11), "three acknowledged after it across the wrap");
        Check(!RetransmitTiming.IsOvertaken(65535, 2, 0b10), "two acknowledged after it across the wrap");

        // Every packet but one arrives: it is overtaken once three newer ones are acknowledged, wherever the wrap is
        for (var start = 65500; start < 65600; start++) {
            var lost = unchecked((ushort) start);
            for (var later = 1; later <= 80; later++) {
                var ack = unchecked((ushort) (lost + later));
                var field = later > 64 ? ulong.MaxValue : ulong.MaxValue & ~(1UL << (later - 1));
                if (RetransmitTiming.IsOvertaken(lost, ack, field) != later >= 3) {
                    throw new InvalidOperationException($"Packet {lost} against acknowledgement {ack} was misjudged.");
                }
                for (var other = 1; other < later && other <= 64; other++) {
                    if (RetransmitTiming.IsOvertaken(unchecked((ushort) (ack - other)), ack, 0)) {
                        throw new InvalidOperationException("One acknowledged packet overtook another.");
                    }
                }
            }
        }
    }

    private static RttEstimate Steady(float rtt) {
        var estimate = new RttEstimate();
        for (var i = 0; i < 200; i++) {
            estimate.Add(rtt);
        }
        return estimate;
    }

    private static void Check(bool condition, string what) {
        if (!condition) {
            throw new InvalidOperationException($"Wrong for: {what}.");
        }
    }

    private static void Equal<T>(T actual, T expected, string what) where T : IEquatable<T> {
        if (!actual.Equals(expected)) {
            throw new InvalidOperationException($"Expected {expected} for {what}, got {actual}.");
        }
    }

    private static void Near(float actual, float expected, string what) {
        if (MathF.Abs(actual - expected) > 0.001f) {
            throw new InvalidOperationException($"Expected {expected} for {what}, got {actual}.");
        }
    }
}
