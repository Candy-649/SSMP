namespace SSMP.Networking.Packet.Data;

internal interface ICoopEvent : IPacketData {
    ushort PlayerId { get; }
    uint Order { get; set; }
}
