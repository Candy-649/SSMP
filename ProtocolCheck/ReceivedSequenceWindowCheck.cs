using SSMP.Networking;

namespace ProtocolCheck;

internal static class ReceivedSequenceWindowCheck {
    public static void Run() {
        var window = new ReceivedSequenceWindow();
        Expect(window, 0, 0, false);
        window.Record(ushort.MaxValue);
        Expect(window, 0, 1, false);
        window.Record(1);
        Expect(window, 1, 2);
        window.Record(0);
        Expect(window, 1, 3);

        window = default;
        for (ushort sequence = 0; sequence <= 64; sequence++) {
            window.Record(sequence);
        }

        for (var i = 0; i < 4_096; i++) {
            window.Record(64);
            window.Record(ushort.MaxValue);
        }
        Expect(window, 64, ulong.MaxValue);

        window.Record(128);
        Expect(window, 128, 1UL << 63);
        window.Record(127);
        Expect(window, 128, (1UL << 63) | 1);
        window.Record(193);
        Expect(window, 193, 0);

        window = default;
        window.Record(32768);
        window.Record(65534);
        window.Record(ushort.MaxValue);
        window.Record(1);
        Expect(window, 1, 6);
        window.Record(0);
        Expect(window, 1, 7);
        window.Record(unchecked((ushort) (window.Latest - 64)));
        Expect(window, 1, (1UL << 63) | 7);

        window = default;
        window.RecordLatest(32768);
        window.RecordLatest(0);
        Expect(window, 32768, 0, false);
        window.RecordLatest(ushort.MaxValue);
        window.RecordLatest(0);
        window.RecordLatest(ushort.MaxValue);
        Expect(window, 0, 0, false);

        Console.WriteLine("Received sequence window passed: duplicates, reordering, ACK bit 63, wrap-around, reset and latest-only mode.");
    }

    private static void Expect(ReceivedSequenceWindow window, ushort latest, ulong ackField, bool hasLatest = true) {
        if ((window.Latest, window.AckField, window.HasLatest) != (latest, ackField, hasLatest)) {
            throw new InvalidOperationException(
                $"Expected ACK {latest}/{ackField:X16}/{hasLatest}, got {window.Latest}/{window.AckField:X16}/{window.HasLatest}."
            );
        }
    }
}
