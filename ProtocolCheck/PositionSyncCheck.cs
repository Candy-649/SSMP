using SSMP.Fsm;
using SSMP.Game.Client;
using SSMP.Networking;
using SSMP.Networking.Packet.Data;

namespace ProtocolCheck;

internal static class PositionSyncCheck {
    private const double StillEvery = 0.25;

    public static void Run() {
        CheckPackedVelocity();
        CheckEveryFrameIsSampled();
        CheckStartAndStop();
        CheckSteppedBody();
        CheckPutSomewhere();
        CheckStopByTheClock();
        CheckCadence();

        Console.WriteLine(
            "Position sync passed: packed speed, per-frame sampling, explicit stop and its repeats, stepped bodies, " +
            "stop by the clock and quiet links with early packets."
        );
    }

    private static void CheckPackedVelocity() {
        for (var packed = -short.MaxValue; packed <= short.MaxValue; packed++) {
            Check(
                PackedVelocity.Pack(PackedVelocity.Unpack((short) packed)) == packed,
                $"A relayed speed of {packed} steps changed on the way."
            );
        }

        Check(System.Math.Abs(PackedVelocity.Unpack(PackedVelocity.Pack(9.876f)) - 9.876f) <= 0.005f,
            "A packed speed is off by more than half a step.");
        Check(PackedVelocity.Pack(1000f) == short.MaxValue && PackedVelocity.Pack(-1000f) == -short.MaxValue,
            "A speed too fast to pack did not stay at the fastest.");
        Check(PackedVelocity.Unpack(short.MaxValue) == PackedVelocity.Fastest, "The fastest speed is not the largest.");
        Check(PackedVelocity.Pack(float.NaN) == 0, "A speed that is no number was packed as one.");
    }

    private static void CheckEveryFrameIsSampled() {
        foreach (var fps in new[] { 30, 60, 144 }) {
            var sampler = new PositionSampler(StillEvery);
            var frame = 1d / fps;
            sampler.Sample(0d, 0f, 0f, 0d, out _, out _);
            for (var i = 1; i <= fps; i++) {
                var sent = sampler.Sample(i * frame, (float) (9d * i * frame), 0f, 0d, out var vx, out var vy);
                Check(sent, $"A frame that moved was not sent at {fps} frames a second.");
                Check(System.Math.Abs(vx - 9f) < 0.05f && vy == 0f,
                    $"Running at 9 was sent as ({vx}, {vy}) at {fps} frames a second.");
            }
        }
    }

    private static void CheckStartAndStop() {
        const double frame = 1d / 60d;
        var sampler = new PositionSampler(StillEvery);
        var now = 0d;
        Check(sampler.Sample(now, 5f, 2f, 0d, out _, out _), "The first position was not sent.");

        // Standing for two seconds: every frame of the first moment, then now and then
        var sentStill = 0;
        for (var i = 0; i < 120; i++) {
            now += frame;
            if (sampler.Sample(now, 5f, 2f, 0d, out var vx, out var vy)) {
                sentStill++;
                Check(vx == 0f && vy == 0f, "A position that stood was sent with a speed.");
            }
        }

        Check(sentStill is >= 14 and <= 18, $"Two seconds of standing sent {sentStill} positions.");

        // The first frame that moves has the whole speed, not one thinned by the standing before it
        now += frame;
        Check(sampler.Sample(now, 5f + (float) (9d * frame), 2f, 0d, out var startX, out _) &&
              System.Math.Abs(startX - 9f) < 0.05f, $"The first frame of a run was sent at {startX}.");

        var x = 5f + (float) (9d * frame);
        for (var i = 0; i < 30; i++) {
            now += frame;
            x += (float) (9d * frame);
            Check(sampler.Sample(now, x, 2f, 0d, out _, out _), "A frame of a run was not sent.");
        }

        // The first frame that stays is the stop, said in every frame for a moment after
        var stoppedAt = now + frame;
        var repeats = 0;
        var lastSent = 0d;
        for (var i = 0; i < 60; i++) {
            now += frame;
            var sent = sampler.Sample(now, x, 2f, 0d, out var vx, out var vy);
            if (i == 0) {
                Check(sent && vx == 0f && vy == 0f, "The frame in which a run stopped did not say so.");
            }

            if (sent) {
                Check(vx == 0f && vy == 0f, "A position after the stop was sent with a speed.");
                if (now - stoppedAt <= PositionSampler.StopRepeatFor) {
                    repeats++;
                } else {
                    Check(now - lastSent >= StillEvery - 1e-9, "A standing position was sent again too soon.");
                }

                lastSent = now;
            } else {
                Check(now - stoppedAt > PositionSampler.StopRepeatFor, "A frame just after the stop was not sent.");
            }
        }

        Check(repeats >= 9, $"The stop was said only {repeats} times.");
    }

    private static void CheckSteppedBody() {
        // A body that only the physics moves, fifty steps a second, looked at 144 times a second
        const double step = 0.02;
        const double frame = 1d / 144d;
        var sampler = new PositionSampler(StillEvery);
        sampler.Sample(0d, 0f, 0f, step, out _, out _);
        var now = 0d;
        var falseStops = 0;
        var worst = 0f;
        var sentMoving = 0;
        for (var i = 1; i <= 288; i++) {
            now = i * frame;
            var x = (float) (9d * step * System.Math.Floor(now / step));
            if (!sampler.Sample(now, x, 0f, step, out var vx, out _)) {
                continue;
            }

            if (vx != 0f) {
                sentMoving++;
                worst = System.Math.Max(worst, System.Math.Abs(vx - 9f));
            } else if (sentMoving > 0) {
                falseStops++;
            }
        }

        Check(falseStops == 0, $"A body moved in steps was said to stop {falseStops} times while it ran.");
        Check(sentMoving > 50 && worst < 4.5f, $"A body moved in steps at 9 was sent up to {worst} off.");

        var end = (float) (9d * step * System.Math.Floor(now / step));
        var saidStop = -1d;
        for (var i = 1; i <= 20 && saidStop < 0d; i++) {
            if (sampler.Sample(now + i * frame, end, 0f, step, out var vx, out _)) {
                Check(vx == 0f, "A body moved in steps that stood was sent with a speed.");
                saidStop = i * frame;
            }
        }

        Check(saidStop > 1.5 * step - frame && saidStop <= 2.5 * step + frame,
            $"A body moved in steps said that it stopped after {saidStop} s.");
    }

    private static void CheckPutSomewhere() {
        const double frame = 1d / 60d;
        var sampler = new PositionSampler(StillEvery);
        sampler.Sample(0d, 0f, 0f, 0d, out _, out _);
        sampler.Sample(frame, 0.15f, 0f, 0d, out _, out _);
        Check(sampler.Sample(2 * frame, 30f, 10f, 0d, out var vx, out var vy) && vx == 0f && vy == 0f,
            "A character put somewhere else was sent as going there.");
        Check(sampler.Sample(3 * frame, 30.15f, 10f, 0d, out vx, out _) && System.Math.Abs(vx - 9f) < 0.1f,
            $"The frame after being put somewhere was sent at {vx}.");

        // A room that loads: nothing was sampled meanwhile
        Check(sampler.Sample(3 * frame + 2d, 31f, 10f, 0d, out vx, out vy) && vx == 0f && vy == 0f,
            "A position after a long gap was sent with a speed.");
    }

    private static void CheckStopByTheClock() {
        const double frame = 1d / 60d;
        var flow = new PositionFlow();
        var now = 10d;
        for (var i = 0; i < 60; i++) {
            now += frame;
            flow.Took(now, true);
        }

        // Three packets without a position within one frame are no stop
        Check(!flow.Stopped(now + 0.015, 0d, true), "A moving object stopped 15 ms after its last position.");
        Check(!flow.Stopped(now + 0.11, 0d, true), "A moving object stopped before the time was up.");
        Check(flow.Stopped(now + 0.125, 0d, true), "A moving object went on although nothing of it came.");
        Check(!flow.Stopped(now + 5d, 0d, false), "A moving object stopped while the connection was quiet.");
        Check(!flow.Stopped(now + 0.3, now + 0.25, true), "The time was not counted from when the connection came back.");
        Check(flow.Stopped(now + 0.38, now + 0.25, true), "A moving object went on long after the connection came back.");

        // A position now and then of one that stands says nothing of how often they come while it moves
        flow.Took(now + 0.25, false);
        flow.Took(now + 0.5, false);
        flow.Took(now + 0.75, true);
        Check(System.Math.Abs(flow.StopAfter - 0.12) < 1e-9, $"Standing lengthened the wait to {flow.StopAfter} s.");

        // A game that sends a position only every 50 ms is given longer
        var slow = new PositionFlow();
        now = 20d;
        for (var i = 0; i < 100; i++) {
            now += 0.05;
            slow.Took(now, true);
        }

        Check(!slow.Stopped(now + 0.13, 0d, true) && slow.Stopped(now + 0.16, 0d, true),
            $"A slow sender is waited for {slow.StopAfter} s.");
    }

    private static void CheckCadence() {
        // Ticks of a millisecond
        var cadence = new LinkCadence(1000);
        Check(cadence.QuietAt(5), "A connection that never brought anything is not quiet.");

        long now = 1000;
        Check(cadence.Arrived(now) == 0, "The first packet came after a quiet stretch.");
        for (var i = 0; i < 100; i++) {
            now += 17;
            Check(cadence.Arrived(now) == 0, "A packet every 17 ms came after a quiet stretch.");
        }

        Check(!cadence.QuietAt(now + 40) && cadence.QuietAt(now + 45), "The wrong gap counts as quiet at 17 ms.");
        now += 60;
        Check(cadence.Arrived(now) == 60, "A gap of 60 ms was no quiet stretch.");

        // Packets sent ahead of their time between the ones every 17 ms
        for (var i = 0; i < 200; i++) {
            now += 4;
            Check(cadence.Arrived(now) == 0, "An early packet came after a quiet stretch.");
            now += 13;
            Check(cadence.Arrived(now) == 0, "A packet after an early one came after a quiet stretch.");
        }

        // A slow link sends every 50 ms; a burst of early packets must not make that gap a quiet stretch
        cadence = new LinkCadence(1000);
        now = 1000;
        cadence.Arrived(now);
        for (var i = 0; i < 100; i++) {
            now += 50;
            cadence.Arrived(now);
        }

        for (var i = 0; i < 20; i++) {
            now += 4;
            Check(cadence.Arrived(now) == 0, "An early packet on a slow link came after a quiet stretch.");
        }

        now += 50;
        Check(cadence.Arrived(now) == 0, "The gap of a slow link after a burst of early packets counted as quiet.");
        Check(!cadence.QuietAt(now + 100) && cadence.QuietAt(now + 130), "The wrong gap counts as quiet at 50 ms.");
    }

    private static void Check(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
