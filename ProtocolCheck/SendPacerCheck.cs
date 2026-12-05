using SSMP.Networking;

namespace ProtocolCheck;

internal static class SendPacerCheck {
    private const int Beat = 17;

    public static void Run() {
        Equal(SendPacer.MinGap(Beat), 4, "least gap at the usual rate");
        Equal(SendPacer.MinGap(50), 12, "least gap at the congested rate");
        Equal(SendPacer.MinGap(8), 4, "least gap at a fast rate");

        var pacer = new SendPacer(100);
        Equal(pacer.DueAt(100, false, Beat), 100, "first beat");
        Equal(pacer.DueAt(100, true, Beat), 100, "first beat when asked early");
        pacer.Sent(100, Beat);
        Equal(pacer.DueAt(100, false, Beat), 117, "second beat");

        // Asked right after a packet went: held off for the least gap, and the beat counts from that packet
        Equal(pacer.DueAt(101, true, Beat), 104, "early packet right after a beat");
        Equal(pacer.DueAt(104, true, Beat), 104, "early packet once the gap is over");
        pacer.Sent(104, Beat);
        Equal(pacer.DueAt(105, false, Beat), 121, "beat after an early packet");
        Equal(pacer.DueAt(117, false, Beat), 121, "no packet on the old beat");

        Equal(pacer.DueAt(110, true, Beat), 110, "early packet between beats");
        pacer.Sent(110, Beat);
        Equal(pacer.DueAt(110, false, Beat), 127, "beat after a second early packet");

        // Asked when the beat comes before the gap is over: it goes on the beat, which keeps its place
        Equal(pacer.DueAt(126, true, Beat), 126, "early packet just before the beat");
        pacer.Sent(127, Beat);
        Equal(pacer.DueAt(127, false, Beat), 144, "beat kept its place");

        // A beat that came late does not move the ones after it
        pacer.Sent(160, Beat);
        Equal(pacer.DueAt(160, false, Beat), 161, "beat after a late one");
        Equal(pacer.DueAt(160, true, Beat), 161, "early packet no later than the beat");
        pacer.Sent(161, Beat);
        Equal(pacer.DueAt(161, false, Beat), 178, "cadence after a late beat");

        Equal(pacer.DueAt(178 + SendPacer.MaxLagMs, false, Beat), 178, "beat within the lag allowed");
        Equal(pacer.DueAt(179 + SendPacer.MaxLagMs, false, Beat), 179 + SendPacer.MaxLagMs, "beat after a freeze");
        pacer.Sent(179 + SendPacer.MaxLagMs, Beat);
        Equal(pacer.DueAt(179 + SendPacer.MaxLagMs, false, Beat), 196 + SendPacer.MaxLagMs, "beat after catching up");

        pacer = new SendPacer(0);
        pacer.Sent(0, 50);
        Equal(pacer.DueAt(1, true, 50), 12, "early packet at the congested rate");

        Equal(Sends(1000, _ => false).Count, 59, "packets a second when never asked");
        var always = Sends(1000, _ => true);
        Equal(always.Count, 250, "packets a second when always asked");
        for (var i = 1; i < always.Count; i++) {
            if (always[i] - always[i - 1] < SendPacer.MinGap(Beat)) {
                throw new InvalidOperationException("Two packets went closer together than the least gap.");
            }
        }

        // Asked once: one packet more than the beat alone, and never two beats' worth of silence after it
        var once = Sends(1000, now => now == 500);
        Equal(once.Count, 60, "packets a second when asked once");
        for (var i = 1; i < once.Count; i++) {
            if (once[i] - once[i - 1] > Beat) {
                throw new InvalidOperationException("The beat was late after an early packet.");
            }
        }

        Console.WriteLine(
            "Send pacer passed: fixed beat, early packets with a least gap, beat counted from an early packet, late " +
            "beats, drift correction and the congested rate."
        );
    }

    private static List<long> Sends(int milliseconds, Func<long, bool> asked) {
        var pacer = new SendPacer(0);
        var sends = new List<long>();
        var prompt = false;
        for (long now = 1; now <= milliseconds; now++) {
            prompt |= asked(now);
            if (pacer.DueAt(now, prompt, Beat) <= now) {
                pacer.Sent(now, Beat);
                sends.Add(now);
                prompt = false;
            }
        }

        return sends;
    }

    private static void Equal(long actual, long expected, string what) {
        if (actual != expected) {
            throw new InvalidOperationException($"Expected {expected} for {what}, got {actual}.");
        }
    }
}
