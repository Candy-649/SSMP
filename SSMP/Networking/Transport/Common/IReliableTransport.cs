namespace SSMP.Networking.Transport.Common;

/// <summary>
/// Interface for a transport that supports reliable packet sending.
/// </summary>
internal interface IReliableTransport : IEncryptedTransport {
    /// <summary>
    /// Send data to the server reliably.
    /// </summary>
    /// <param name="buffer">The byte array buffer containing the data.</param>
    /// <param name="offset">The offset in the buffer to start sending from.</param>
    /// <param name="length">The number of bytes to send from the buffer.</param>
    /// <returns>Whether the transport took the data: Steam takes none while too much waits to go.</returns>
    bool SendReliable(byte[] buffer, int offset, int length);
}
