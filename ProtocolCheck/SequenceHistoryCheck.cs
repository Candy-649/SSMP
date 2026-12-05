using SSMP.Networking;

namespace ProtocolCheck;

internal static class SequenceHistoryCheck {
    public static void Run() {
        var history = new SequenceHistory();
        Expect(history, 10, SequenceMark.New);
        Expect(history, 10, SequenceMark.Seen);
        Expect(history, 12, SequenceMark.New);
        Expect(history, 11, SequenceMark.New);
        Expect(history, 11, SequenceMark.Seen);
        Expect(history, 12, SequenceMark.Seen);
        Expect(history, 9, SequenceMark.New);

        const int size = SequenceHistory.Size;
        history.Clear();
        Expect(history, 0, SequenceMark.New);
        Expect(history, size - 1, SequenceMark.New);
        Expect(history, 0, SequenceMark.Seen);
        Expect(history, 1, SequenceMark.New);
        Expect(history, size, SequenceMark.New);
        Expect(history, 0, SequenceMark.TooOld);
        Expect(history, 1, SequenceMark.Seen);
        Expect(history, 2, SequenceMark.New);

        // The place of a number that fell out is used again, and must not say the new one was seen
        history.Clear();
        for (var sequence = 0; sequence < size; sequence++) {
            Expect(history, sequence, SequenceMark.New);
        }
        for (var sequence = size; sequence < 3 * size; sequence += 2) {
            Expect(history, sequence, SequenceMark.New);
        }
        Expect(history, 3 * size - 3, SequenceMark.New);
        Expect(history, 3 * size - 4, SequenceMark.Seen);

        history.Clear();
        Expect(history, 5, SequenceMark.New);
        Expect(history, 5 + size, SequenceMark.New);
        Expect(history, 6, SequenceMark.New);
        Expect(history, 5, SequenceMark.TooOld);
        Expect(history, 5 + 5 * size, SequenceMark.New);
        Expect(history, 6 + 4 * size, SequenceMark.New);

        history.Clear();
        Expect(history, 65530, SequenceMark.New);
        Expect(history, 65535, SequenceMark.New);
        Expect(history, 3, SequenceMark.New);
        Expect(history, 65535, SequenceMark.Seen);
        Expect(history, 0, SequenceMark.New);
        Expect(history, 65533, SequenceMark.New);
        Expect(history, 65530, SequenceMark.Seen);
        Expect(history, 3, SequenceMark.Seen);
        Expect(history, unchecked((ushort) (3 - size)), SequenceMark.TooOld);
        Expect(history, unchecked((ushort) (4 - size)), SequenceMark.New);

        // Every number once over more than the whole run of numbers, each arriving a second time some packets later
        history.Clear();
        const int lag = 700;
        for (var i = 0; i < 3 * 65536; i++) {
            Expect(history, i, SequenceMark.New);
            if (i >= lag) {
                Expect(history, i - lag, SequenceMark.Seen);
            }
        }

        history.Clear();
        Expect(history, 40000, SequenceMark.New);
        history.Clear();
        Expect(history, 40000, SequenceMark.New);
        Expect(history, 39999, SequenceMark.New);

        ResendsAreTakenInOnce();

        Console.WriteLine(
            "Sequence history passed: duplicates, reordering, window edge, reused places, wrap-around, clear and " +
            "resends taken in once."
        );
    }

    /// <summary>
    /// The way UpdatePacket.DropDeliveredData uses the history: the sequence of a packet and those of the resends in it
    /// are marked as they arrive, and what was marked before is dropped.
    /// </summary>
    private static void ResendsAreTakenInOnce() {
        // Packet 10 is lost, 14 sends its data again and arrives, 14 is given up on too and 18 sends both again
        var delivered = new SequenceHistory();
        Expect(delivered, 9, SequenceMark.New);
        Expect(delivered, 14, SequenceMark.New);
        Expect(delivered, 10, SequenceMark.New);
        Expect(delivered, 18, SequenceMark.New);
        Expect(delivered, 14, SequenceMark.Seen);
        Expect(delivered, 10, SequenceMark.Seen);

        // Packet 10 itself arrives after all: its reliable data was taken in with 14
        Expect(delivered, 10, SequenceMark.Seen);

        // A resend older than what is kept is taken in rather than lost
        Expect(delivered, 18 + SequenceHistory.Size, SequenceMark.New);
        Expect(delivered, 17, SequenceMark.TooOld);
    }

    private static void Expect(SequenceHistory history, int sequence, SequenceMark expected) {
        var mark = history.Mark(unchecked((ushort) sequence));
        if (mark != expected) {
            throw new InvalidOperationException(
                $"Expected sequence {unchecked((ushort) sequence)} to be {expected}, got {mark}."
            );
        }
    }
}
