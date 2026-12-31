namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for empty data.
/// </summary>
public sealed class EmptyData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => false;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
    }
}
