namespace SSMP.Networking.Packet.Data;

internal abstract class CoopEvent : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public ushort PlayerId { get; set; }
    public ushort TargetId { get; set; }
    public uint Order { get; set; }
    public ushort[]? RoomTargets { get; private set; }

    internal CoopEvent AddressedTo(ushort target, ushort[]? roomTargets = null) {
        var copy = (CoopEvent) MemberwiseClone();
        copy.TargetId = target;
        copy.RoomTargets = roomTargets;
        return copy;
    }

    internal CoopEvent ForwardedTo(ushort? recipient) => AddressedTo(RoomTargets == null ? TargetId :
        recipient ?? throw new System.ArgumentNullException(nameof(recipient)));

    protected void WriteAddress(IPacket packet) {
        if (RoomTargets == null) {
            packet.Write(PlayerId);
            packet.Write(TargetId);
            return;
        }

        // No player can be assigned this sender ID. Only a host advertising room targets receives this header.
        packet.Write(ushort.MaxValue);
        packet.Write(checked((ushort) RoomTargets.Length));
        foreach (var target in RoomTargets) {
            packet.Write(target);
        }
    }

    protected void ReadAddress(IPacket packet) {
        PlayerId = packet.ReadUShort();
        var targetOrCount = packet.ReadUShort();
        if (PlayerId != ushort.MaxValue) {
            TargetId = targetOrCount;
            RoomTargets = null;
            return;
        }

        if (packet is Packet raw && targetOrCount * sizeof(ushort) > raw.RemainingBytes) {
            throw new System.IO.InvalidDataException("Incomplete co-op recipient list");
        }

        RoomTargets = new ushort[targetOrCount];
        for (var i = 0; i < RoomTargets.Length; i++) {
            RoomTargets[i] = packet.ReadUShort();
        }
    }

    public abstract void WriteData(IPacket packet);
    public abstract void ReadData(IPacket packet);
}
