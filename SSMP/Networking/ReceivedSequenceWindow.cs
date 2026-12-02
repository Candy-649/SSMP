namespace SSMP.Networking;

internal struct ReceivedSequenceWindow {
    private const int Size = sizeof(ulong) * 8;
    private const int HalfSequenceSpace = (ushort.MaxValue + 1) / 2;

    public ushort Latest { get; private set; }
    public ulong AckField { get; private set; }
    public bool HasLatest { get; private set; }

    public void Record(ushort sequence) {
        if (IsNewer(sequence, Latest)) {
            var advance = unchecked((ushort) (sequence - Latest));
            AckField = advance < Size ? AckField << advance : 0;
            if (HasLatest && advance <= Size) {
                AckField |= 1UL << (advance - 1);
            }

            Latest = sequence;
            HasLatest = true;
            return;
        }

        var age = unchecked((ushort) (Latest - sequence));
        if (age == 0) {
            HasLatest = true;
        } else if (age <= Size) {
            AckField |= 1UL << (age - 1);
        }
    }

    public void RecordLatest(ushort sequence) {
        if (IsNewer(sequence, Latest)) {
            Latest = sequence;
        }
    }

    public static bool IsNewer(ushort sequence, ushort previous) {
        var distance = sequence - previous;
        return distance > 0 ? distance <= HalfSequenceSpace : distance < -HalfSequenceSpace;
    }
}
