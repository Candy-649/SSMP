namespace SSMP.Networking;

/// <summary>
/// The sequence numbers of update packets, which go round from 65535 to 0.
/// </summary>
internal static class SequenceNumbers {
    /// <summary>
    /// Threshold for sequence number wrap-around detection.
    /// </summary>
    private const ushort WrapThreshold = 32768;

    /// <summary>
    /// Check whether the first given sequence number is greater than the second given sequence number.
    /// Accounts for sequence number wrap-around, by inverse comparison if differences are larger than half
    /// of the sequence number space.
    /// </summary>
    /// <param name="sequence1">The first sequence number to compare.</param>
    /// <param name="sequence2">The second sequence number to compare.</param>
    /// <returns>True if the first sequence number is greater than the second sequence number.</returns>
    public static bool IsGreaterThan(ushort sequence1, ushort sequence2) {
        return (sequence1 > sequence2 && sequence1 - sequence2 <= WrapThreshold) ||
               (sequence1 < sequence2 && sequence2 - sequence1 > WrapThreshold);
    }
}
