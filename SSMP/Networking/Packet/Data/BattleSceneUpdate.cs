namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for the state of an arena, where gates close and waves of enemies attack.
/// </summary>
internal class BattleSceneUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The ID of the player who sent it, which the server fills in for the players who receive it.
    /// </summary>
    public ushort PlayerId { get; set; }

    /// <summary>
    /// The name of the scene that the arena is in.
    /// </summary>
    public string SceneName { get; set; } = "";

    /// <summary>
    /// The path of the arena object in the scene.
    /// </summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// The state of the battle in the arena.
    /// </summary>
    public BattleSceneStatus Status { get; set; }

    /// <summary>
    /// The last wave that started, or -1 if no wave started yet.
    /// </summary>
    public short Wave { get; set; }

    /// <summary>
    /// The number of enemies that the arena counts as remaining.
    /// </summary>
    public short Enemies { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(PlayerId);
        packet.Write(SceneName);
        packet.Write(Path);
        packet.Write((byte) Status);
        packet.Write(Wave);
        packet.Write(Enemies);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        PlayerId = packet.ReadUShort();
        SceneName = packet.ReadString();
        Path = packet.ReadString();
        Status = (BattleSceneStatus) packet.ReadByte();
        Wave = packet.ReadShort();
        Enemies = packet.ReadShort();
    }
}
