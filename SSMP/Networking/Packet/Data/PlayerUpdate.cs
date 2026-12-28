using System.Collections.Generic;
using SSMP.Math;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for the player update data.
/// </summary>
internal class PlayerUpdate : GenericClientData {
    /// <summary>
    /// The number of distinct update types in the <see cref="PlayerUpdateType"/> enumeration.
    /// Used during packet serialization to avoid Enum.GetNames allocations.
    /// </summary>
    private static readonly int PlayerUpdateTypeCount = Util.EnumCache<PlayerUpdateType>.Count;

    /// <summary>
    /// Set containing the update types that this packet contains.
    /// </summary>
    public HashSet<PlayerUpdateType> UpdateTypes { get; }

    /// <summary>
    /// The position of the player in the room, or from what carries them along (see <see cref="Carrier"/>).
    /// </summary>
    public Vector2 Position { get; private set; } = Vector2.Zero;

    /// <summary>
    /// What carries the player along, which <see cref="Position"/> is from, by the number that every game has for it
    /// (see <see cref="PlayerUpdateType.OnCarrier"/>), or null for a position in the room.
    /// </summary>
    public uint? Carrier { get; private set; }

    /// <summary>
    /// The sequence number of the packet this arrived in, filled in on reading rather than sent: by it, whoever applies
    /// the position tells how many packets it covers.
    /// </summary>
    public ushort ReceivedSequence { get; set; }

    /// <summary>
    /// The scale of the player.
    /// </summary>
    public bool Scale { get; set; }

    /// <summary>
    /// The map position of the player.
    /// </summary>
    public Vector2 MapPosition { get; set; } = Vector2.Zero;

    /// <summary>
    /// List of animation info instances.
    /// </summary>
    public List<AnimationInfo> AnimationInfos { get; }

    /// <summary>
    /// How many clip changes of their character the player had sent when they sent this, counted round (see
    /// <see cref="PlayerUpdateType.ClipState"/>).
    /// </summary>
    public ushort ClipChanges { get; private set; }

    /// <summary>
    /// The clip that the player's character plays: the one of the last of those changes.
    /// </summary>
    public ushort StateClipId { get; private set; }

    /// <summary>
    /// How far into that clip the player's character is, in milliseconds: how long ago they started it, and how far
    /// into it the frame was that they started it from.
    /// </summary>
    public ushort StateClipTime { get; private set; }

    /// <summary>
    /// The effect info of that clip when what its effect sets holds while the clip plays, such as whether a player who
    /// plays the needolin wears the charm that widens its ranges (AnimationEffect.HoldsWhileClipPlays); otherwise null.
    /// </summary>
    public byte[]? StateEffectInfo { get; private set; }

    /// <summary>
    /// Which update of the player this said their looks in, counted round (see <see cref="PlayerUpdateType.Looks"/>).
    /// </summary>
    public ushort LooksStamp { get; private set; }

    /// <summary>
    /// The looks that showed on the player's character when they sent this: none, when the list is empty.
    /// </summary>
    public List<LookInfo> Looks { get; private set; }

    /// <summary>
    /// Construct the player update data.
    /// </summary>
    public PlayerUpdate() {
        UpdateTypes = new HashSet<PlayerUpdateType>();
        AnimationInfos = new List<AnimationInfo>();
        Looks = new List<LookInfo>();

        IsReliable = false;
        DropReliableDataIfNewerExists = false;
    }

    /// <summary>
    /// The kinds of update that say where the player is and which way they face.
    /// </summary>
    private static readonly PlayerUpdateType[] PlaceTypes = [
        PlayerUpdateType.Position, PlayerUpdateType.OnCarrier, PlayerUpdateType.Scale, PlayerUpdateType.MapPosition
    ];

    /// <summary>
    /// Leaves out where the player is and which way they face, of an update that is taken in after one that they sent
    /// later (see UpdatePacket.CameLate). Taken as it came, the place of a packet that was sent again after a stall of
    /// the network put the figure back to where the player had been 20 s before, up to 76 away, five times in 4 s
    /// (the logs of 12-28, 00:46:40); and a server that took it passed it on to the others in a packet of its own, in
    /// which nothing told them that it was old.
    /// </summary>
    public void LeaveOutPlace() {
        UpdateTypes.ExceptWith(PlaceTypes);
    }

    /// <summary>
    /// Says where the player is.
    /// </summary>
    /// <param name="position">Their position in the room, or from what carries them along.</param>
    /// <param name="carrier">What that is (see <see cref="Carrier"/>), or null for a position in the room.</param>
    public void SetPosition(Vector2 position, uint? carrier) {
        UpdateTypes.Add(PlayerUpdateType.Position);
        Position = position;
        Carrier = carrier;
        if (carrier != null) {
            UpdateTypes.Add(PlayerUpdateType.OnCarrier);
        } else {
            UpdateTypes.Remove(PlayerUpdateType.OnCarrier);
        }
    }

    /// <summary>
    /// Says what the player's character plays now (see <see cref="PlayerUpdateType.ClipState"/>), unless this update
    /// says something newer already: one that carries what two updates of the player said keeps the newer.
    /// </summary>
    /// <param name="clipChanges">How many clip changes the player had sent, counted round.</param>
    /// <param name="clipId">The clip of the last of them.</param>
    /// <param name="clipTime">How far into it the character is, in milliseconds.</param>
    /// <param name="effectInfo">Its effect info, when what its effect sets holds while it plays.</param>
    public void SetClipState(ushort clipChanges, ushort clipId, ushort clipTime, byte[]? effectInfo) {
        if (UpdateTypes.Contains(PlayerUpdateType.ClipState) && (short) (clipChanges - ClipChanges) < 0) {
            return;
        }

        UpdateTypes.Add(PlayerUpdateType.ClipState);
        ClipChanges = clipChanges;
        StateClipId = clipId;
        StateClipTime = clipTime;
        StateEffectInfo = effectInfo;
    }

    /// <summary>
    /// Says in another update what this one says the player's character plays, if it says it.
    /// </summary>
    public void CopyClipStateTo(PlayerUpdate other) {
        if (UpdateTypes.Contains(PlayerUpdateType.ClipState)) {
            other.SetClipState(ClipChanges, StateClipId, StateClipTime, StateEffectInfo);
        }
    }

    /// <summary>
    /// Says which looks show on the player's character now (see <see cref="PlayerUpdateType.Looks"/>), unless this
    /// update says newer ones already: one that carries what two updates of the player said keeps the newer.
    /// </summary>
    /// <param name="stamp">Which update of the player said them, counted round.</param>
    /// <param name="looks">The looks that show, or an empty list for none.</param>
    public void SetLooks(ushort stamp, List<LookInfo> looks) {
        if (UpdateTypes.Contains(PlayerUpdateType.Looks) && (short) (stamp - LooksStamp) < 0) {
            return;
        }

        UpdateTypes.Add(PlayerUpdateType.Looks);
        LooksStamp = stamp;
        Looks = looks;
    }

    /// <summary>
    /// Says in another update which looks this one says show on the player's character, if it says it.
    /// </summary>
    public void CopyLooksTo(PlayerUpdate other) {
        if (UpdateTypes.Contains(PlayerUpdateType.Looks)) {
            other.SetLooks(LooksStamp, Looks);
        }
    }

    /// <inheritdoc />
    public override void WriteData(IPacket packet) {
        // Write the player update information
        packet.Write(Id);

        // Construct the byte flag representing update types
        byte updateTypeFlag = 0;
        // Keep track of value of current bit
        byte currentTypeValue = 1;

        for (var i = 0; i < PlayerUpdateTypeCount; i++) {
            // Cast the current index of the loop to a PlayerUpdateType and check if it is
            // contained in the update type list, if so, we add the current bit to the flag
            if (UpdateTypes.Contains((PlayerUpdateType) i)) {
                updateTypeFlag |= currentTypeValue;
            }

            currentTypeValue *= 2;
        }

        // Write the update type flag
        packet.Write(updateTypeFlag);

        // Conditionally write the position, scale, map position and animation info
        if (UpdateTypes.Contains(PlayerUpdateType.Position)) {
            packet.Write(Position);
        }

        if (Carrier is { } carrier) {
            packet.Write(carrier);
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Scale)) {
            packet.Write(Scale);
        }

        if (UpdateTypes.Contains(PlayerUpdateType.MapPosition)) {
            packet.Write(MapPosition);
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Animation)) {
            // First write the number of infos we are writing
            // We also limit this to a byte, if the list is larger than 255 animations,
            // we just don't send them the rest ¯\_(ツ)_/¯
            var numAnimations = (byte) System.Math.Min(AnimationInfos.Count, 255);

            packet.Write(numAnimations);

            for (var i = 0; i < numAnimations; i++) {
                var animationInfo = AnimationInfos[i];

                packet.Write(animationInfo.ClipId);
                packet.Write(animationInfo.Frame);

                // Check whether there is effect info to write
                if (animationInfo.EffectInfo == null) {
                    packet.Write((byte) 0);
                } else {
                    // Again, we first write the length of the effect info array
                    var numEffects = animationInfo.EffectInfo.Length;
                    packet.Write((byte) numEffects);

                    for (var j = 0; j < numEffects; j++) {
                        packet.Write(animationInfo.EffectInfo[j]);
                    }
                }
            }
        }

        if (UpdateTypes.Contains(PlayerUpdateType.ClipState)) {
            packet.Write(ClipChanges);
            packet.Write(StateClipId);
            packet.Write(StateClipTime);

            // Its length first, as with the effect info of a clip change
            var numEffects = (byte) System.Math.Min(StateEffectInfo?.Length ?? 0, byte.MaxValue);
            packet.Write(numEffects);
            for (var i = 0; i < numEffects; i++) {
                packet.Write(StateEffectInfo![i]);
            }
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Looks)) {
            packet.Write(LooksStamp);

            var numLooks = (byte) System.Math.Min(Looks.Count, byte.MaxValue);
            packet.Write(numLooks);
            for (var i = 0; i < numLooks; i++) {
                var look = Looks[i];
                packet.Write(look.Kind);

                var numBytes = (byte) System.Math.Min(look.Info.Length, byte.MaxValue);
                packet.Write(numBytes);
                for (var j = 0; j < numBytes; j++) {
                    packet.Write(look.Info[j]);
                }
            }
        }
    }

    /// <inheritdoc />
    public override void ReadData(IPacket packet) {
        Id = packet.ReadUShort();

        // Read the byte flag representing update types and reconstruct it
        var updateTypeFlag = packet.ReadByte();
        // Keep track of value of current bit
        var currentTypeValue = 1;

        for (var i = 0; i < PlayerUpdateTypeCount; i++) {
            // If this bit was set in our flag, we add the type to the list
            if ((updateTypeFlag & currentTypeValue) != 0) {
                UpdateTypes.Add((PlayerUpdateType) i);
            }

            // Increase the value of current bit
            currentTypeValue *= 2;
        }

        // Based on the update types, we read the corresponding values
        if (UpdateTypes.Contains(PlayerUpdateType.Position)) {
            Position = packet.ReadVector2();
        }

        if (UpdateTypes.Contains(PlayerUpdateType.OnCarrier)) {
            Carrier = packet.ReadUInt();
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Scale)) {
            Scale = packet.ReadBool();
        }

        if (UpdateTypes.Contains(PlayerUpdateType.MapPosition)) {
            MapPosition = packet.ReadVector2();
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Animation)) {
            // We first read how many animations are in the packet
            var numAnimations = packet.ReadByte();

            for (var i = 0; i < numAnimations; i++) {
                // Create a new animation info instance
                var animationInfo = new AnimationInfo {
                    ClipId = packet.ReadUShort(),
                    Frame = packet.ReadByte()
                };

                // Now we read how many effect are in the packet and
                // create an array with that length
                var numEffects = packet.ReadByte();
                // Check whether there is effect info to be read
                if (numEffects != 0) {
                    var effectInfo = new byte[numEffects];

                    for (var j = 0; j < numEffects; j++) {
                        effectInfo[j] = packet.ReadByte();
                    }

                    // Save the effect info in the animation info instance
                    animationInfo.EffectInfo = effectInfo;
                }

                AnimationInfos.Add(animationInfo);
            }
        }

        if (UpdateTypes.Contains(PlayerUpdateType.ClipState)) {
            ClipChanges = packet.ReadUShort();
            StateClipId = packet.ReadUShort();
            StateClipTime = packet.ReadUShort();

            var numEffects = packet.ReadByte();
            if (numEffects != 0) {
                var effectInfo = new byte[numEffects];
                for (var i = 0; i < numEffects; i++) {
                    effectInfo[i] = packet.ReadByte();
                }

                StateEffectInfo = effectInfo;
            }
        }

        if (UpdateTypes.Contains(PlayerUpdateType.Looks)) {
            LooksStamp = packet.ReadUShort();

            var numLooks = packet.ReadByte();
            for (var i = 0; i < numLooks; i++) {
                var kind = packet.ReadByte();
                var info = new byte[packet.ReadByte()];
                for (var j = 0; j < info.Length; j++) {
                    info[j] = packet.ReadByte();
                }

                Looks.Add(new LookInfo { Kind = kind, Info = info });
            }
        }
    }
}

/// <summary>
/// Enumeration of player update types.
/// </summary>
internal enum PlayerUpdateType {
    Position = 0,
    Scale,
    MapPosition,
    Animation,

    /// <summary>
    /// What the player's character plays now, said with every update of theirs whether it changed or not. A clip change
    /// is said once, in an update that is not sent again if it is lost on the way, which left the character of another
    /// player on the clip before it - running on the spot, or frozen on the end of a slash - until their next change
    /// (the user, 10-16). The next update that arrives puts it right.
    /// </summary>
    ClipState,

    /// <summary>
    /// The looks that show on the player's character now, like the hero being hidden or the dust of running, said with
    /// every update, also when none shows (see Animation.ILook). Each look was said on its own once, as a sub-animation,
    /// and made up for lost words with timers of its own: said again every so often, and ended in the other games after
    /// a while without a word. Said with every update, a look that showed and is not in the newest one ends at once.
    /// </summary>
    Looks,

    /// <summary>
    /// Says of the <see cref="Position"/> with it that it is from what carries the player along, which
    /// <see cref="PlayerUpdate.Carrier"/> names: the ferryman's boat, which each game has where it is for its own
    /// player (see Game.Client.TravelBoat), or a lift under way or a floor that carries them, which have moved on by
    /// the time that a place in the room arrives (see CoopSave.FindLiftUnder and Game.Client.CarryingFloor).
    /// </summary>
    OnCarrier,
}

/// <summary>
/// A look that shows on a player's character (see <see cref="PlayerUpdateType.Looks"/>).
/// </summary>
internal class LookInfo {
    /// <summary>
    /// The kind of look (see Animation.LookKind).
    /// </summary>
    public byte Kind { get; init; }

    /// <summary>
    /// What the look shows, as its kind writes it.
    /// </summary>
    public byte[] Info { get; init; } = [];

    /// <summary>
    /// The most bytes that a look goes over the network with, whose count is a byte.
    /// </summary>
    private const int MostBytes = byte.MaxValue;

    /// <summary>
    /// Adds a look to those of an update. One of more bytes than a look goes with goes as several of its kind, each full
    /// but the last.
    /// </summary>
    /// <param name="looks">The looks of the update.</param>
    /// <param name="kind">The kind of look.</param>
    /// <param name="info">What it shows.</param>
    public static void AddTo(List<LookInfo> looks, byte kind, byte[] info) {
        var from = 0;
        for (; info.Length - from >= MostBytes; from += MostBytes) {
            looks.Add(new LookInfo { Kind = kind, Info = info[from..(from + MostBytes)] });
        }

        looks.Add(new LookInfo { Kind = kind, Info = from == 0 ? info : info[from..] });
    }

    /// <summary>
    /// The looks of an update, those that went as several put together again (see <see cref="AddTo"/>).
    /// </summary>
    /// <param name="looks">The looks as they came.</param>
    public static IEnumerable<LookInfo> PutTogether(List<LookInfo> looks) {
        List<byte>? whole = null;
        foreach (var look in looks) {
            if (look.Info.Length == MostBytes) {
                (whole ??= []).AddRange(look.Info);
                continue;
            }

            if (whole == null) {
                yield return look;
                continue;
            }

            whole.AddRange(look.Info);
            yield return new LookInfo { Kind = look.Kind, Info = whole.ToArray() };
            whole = null;
        }
    }
}

/// <summary>
/// Data class for animation related info.
/// </summary>
internal class AnimationInfo {
    /// <summary>
    /// The ID of the animation clip.
    /// </summary>
    public ushort ClipId { get; init; }

    /// <summary>
    /// The frame of the animation to start at.
    /// </summary>
    public byte Frame { get; init; }

    /// <summary>
    /// Byte array containing additional effect info.
    /// </summary>
    public byte[]? EffectInfo { get; set; }
}
