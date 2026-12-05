using System;

namespace SSMP.Networking;

internal enum SequenceMark {
    New,
    Seen,
    TooOld
}

/// <summary>
/// Which of the last <see cref="Size"/> sequence numbers up to the newest were marked. Not thread-safe.
/// </summary>
internal sealed class SequenceHistory {
    public const int Size = 2048;

    private const int HalfSequenceSpace = (ushort.MaxValue + 1) / 2;

    private readonly ulong[] _marked = new ulong[Size / 64];
    private ushort _newest;
    private bool _any;

    public SequenceMark Mark(ushort sequence) {
        if (!_any) {
            _any = true;
            _newest = sequence;
            Set(sequence);
            return SequenceMark.New;
        }

        var ahead = unchecked((ushort) (sequence - _newest));
        if (ahead == 0) {
            return SequenceMark.Seen;
        }

        if (ahead < HalfSequenceSpace) {
            if (ahead >= Size) {
                Array.Clear(_marked, 0, _marked.Length);
            } else {
                for (var i = 1; i <= ahead; i++) {
                    Unset(unchecked((ushort) (_newest + i)));
                }
            }

            _newest = sequence;
            Set(sequence);
            return SequenceMark.New;
        }

        if (unchecked((ushort) (_newest - sequence)) >= Size) {
            return SequenceMark.TooOld;
        }

        if (IsSet(sequence)) {
            return SequenceMark.Seen;
        }

        Set(sequence);
        return SequenceMark.New;
    }

    public void Clear() {
        Array.Clear(_marked, 0, _marked.Length);
        _newest = 0;
        _any = false;
    }

    private bool IsSet(ushort sequence) => (_marked[(sequence & (Size - 1)) >> 6] & (1UL << (sequence & 63))) != 0;

    private void Set(ushort sequence) => _marked[(sequence & (Size - 1)) >> 6] |= 1UL << (sequence & 63);

    private void Unset(ushort sequence) => _marked[(sequence & (Size - 1)) >> 6] &= ~(1UL << (sequence & 63));
}
