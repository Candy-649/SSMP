using System.Threading;

namespace SSMP.Networking;

internal sealed class QuickEpochFence {
    private long _epoch;
    public ulong Value => unchecked((ulong) Volatile.Read(ref _epoch));

    public void Set(ulong value) => Volatile.Write(ref _epoch, unchecked((long) value));
}
