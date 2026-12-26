using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The kinds of the messages about a thing of a tool that go from the thrower's game to the partner, and the ones that
/// go from the game of another player (<see cref="HurtBy"/>, <see cref="TakenBy"/>).
/// </summary>
internal enum ToolMessageKind : byte {
    /// <summary>
    /// The thing is on its way: what it is and how it moves, a moment after it came out.
    /// </summary>
    Spawn,

    /// <summary>
    /// A state machine of the thing changed state for a reason that only the thrower's game knows of.
    /// </summary>
    State,

    /// <summary>
    /// A damager of the thing landed a hit on an enemy, which the copy of the thing reacts to as the thing does.
    /// </summary>
    Hit,

    /// <summary>
    /// The thing broke by what only the thrower's game knows of.
    /// </summary>
    Break,

    /// <summary>
    /// A thing that its own code moves was changed by what only the thrower's game knows of, with its state after it.
    /// </summary>
    Motion,

    /// <summary>
    /// The thing is gone.
    /// </summary>
    End,

    /// <summary>
    /// The hero fired a shot that strikes at once, which is no thing of its own: see <see cref="BeamShot"/>.
    /// </summary>
    Beam,

    /// <summary>
    /// Which things of the thrower's tools are out, every so often, which puts right what a lost message left behind.
    /// </summary>
    LiveList,

    /// <summary>
    /// A thing of another player hurt the player who sends this, in their game, which breaks it there: the number the
    /// thrower gave it and the thrower's number, for the thrower's game to break theirs (see
    /// <see cref="ToolCopyRules.GetBreakOnHurt"/>). It goes to the thrower rather than from them.
    /// </summary>
    HurtBy,

    /// <summary>
    /// The player who sends this took a thing of another player's that every game has as its own, in their game: the
    /// number the thrower gave it and the thrower's number, for every other game's own of it to go, the thrower's as
    /// well (see <see cref="ToolCopyRules.GetEveryGamesOwn"/>). It goes from the taker rather than from the thrower.
    /// </summary>
    TakenBy,

    /// <summary>
    /// How far the player who sends this is with being pulled up by the line of another player: the number the thrower
    /// gave the lure and the thrower's number, and a <see cref="LinePhase"/>. Again and again for as long as they are on
    /// it. It goes from the one on the line rather than from the thrower.
    /// </summary>
    OnLine,

    /// <summary>
    /// The thrower of a lure pulls at the line that another player is on, for the game of that player to take them the
    /// way that it goes (see <see cref="LinecasterPull"/>).
    /// </summary>
    Pull
}

/// <summary>
/// Where a thing is and how it moves at one moment.
/// </summary>
internal struct ToolSnapshot {
    /// <summary>
    /// Where the thing is.
    /// </summary>
    public Vector2 Position;

    /// <summary>
    /// How it is turned, in degrees.
    /// </summary>
    public float Rotation;

    /// <summary>
    /// How fast it moves.
    /// </summary>
    public Vector2 Velocity;

    /// <summary>
    /// How fast it spins, in degrees per second.
    /// </summary>
    public float AngularVelocity;

    /// <summary>
    /// Whether it faces left: whether its size across is turned over.
    /// </summary>
    public bool FacesLeft;

    /// <summary>
    /// Takes a snapshot of a thing now.
    /// </summary>
    public static ToolSnapshot Of(GameObject thing) {
        var transform = thing.transform;
        var body = thing.GetComponent<Rigidbody2D>();
        return new ToolSnapshot {
            Position = transform.position,
            Rotation = transform.eulerAngles.z,
            Velocity = body != null ? body.linearVelocity : Vector2.zero,
            AngularVelocity = body != null ? body.angularVelocity : 0f,
            FacesLeft = transform.localScale.x < 0f
        };
    }

    /// <summary>
    /// Puts a thing where the snapshot has it and moving the way it moved, and facing the way it faced if its look comes
    /// from the thrower (see <see cref="ToolCopyRules.KeepsStartLook"/>).
    /// </summary>
    public void ApplyTo(GameObject thing) {
        var transform = thing.transform;
        transform.position = new Vector3(Position.x, Position.y, transform.position.z);
        transform.rotation = Quaternion.Euler(0f, 0f, Rotation);

        // A change of state turns a tack by a roll as it shakes, or to what struck it in each game, where the copy came
        // out mirrored half the time (review of e344a47)
        if (ToolCopyRules.KeepsStartLook(thing.name)) {
            var scale = transform.localScale;
            if (scale.x < 0f != FacesLeft) {
                transform.localScale = new Vector3(-scale.x, scale.y, scale.z);
            }
        }

        if (thing.TryGetComponent<Rigidbody2D>(out var body)) {
            body.position = Position;
            body.rotation = Rotation;
            body.linearVelocity = Velocity;
            body.angularVelocity = AngularVelocity;
        }
    }

    /// <summary>
    /// Writes the snapshot.
    /// </summary>
    public void Write(BinaryWriter writer) {
        writer.Write(Position.x);
        writer.Write(Position.y);
        writer.Write(Rotation);
        writer.Write(Velocity.x);
        writer.Write(Velocity.y);
        writer.Write(AngularVelocity);
        writer.Write(FacesLeft);
    }

    /// <summary>
    /// Reads a snapshot that <see cref="Write"/> wrote.
    /// </summary>
    public static ToolSnapshot Read(BinaryReader reader) {
        return new ToolSnapshot {
            Position = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
            Rotation = reader.ReadSingle(),
            Velocity = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
            AngularVelocity = reader.ReadSingle(),
            FacesLeft = reader.ReadBoolean()
        };
    }
}

/// <summary>
/// A thing of a tool that is on its way, as the thrower's game sends it.
/// </summary>
internal struct ToolSpawn {
    /// <summary>
    /// The name of the prefab of the thing.
    /// </summary>
    public string PrefabName;

    /// <summary>
    /// Whether the thrower has the pouch that poisons their tools.
    /// </summary>
    public bool Poisoned;

    /// <summary>
    /// Its scale, which is what faces it one way or the other.
    /// </summary>
    public Vector2 Scale;

    /// <summary>
    /// How far in front of or behind the rest it is drawn.
    /// </summary>
    public float Z;

    /// <summary>
    /// Where it is and how it moves.
    /// </summary>
    public ToolSnapshot Snapshot;

    /// <summary>
    /// What else a copy of this kind of thing needs to start the way it started, or empty.
    /// </summary>
    public byte[] Extra;

    /// <summary>
    /// Whether it stays with the hero of the thrower.
    /// </summary>
    public bool Follows;

    /// <summary>
    /// Where it is from the hero of the thrower, for a thing that stays with them.
    /// </summary>
    public Vector2 Offset;

    /// <summary>
    /// The dice that a thing that every game has as its own rolls with in every game, rolled by the thrower's game as it
    /// came out (see <see cref="ToolCopyRules.GetEveryGamesOwn"/>); 0 for any other thing.
    /// </summary>
    public int Dice;
}

/// <summary>
/// Writes and reads the messages about the things of tools.
/// </summary>
internal static class ToolMessages {
    /// <summary>
    /// Writes a message that a thing is on its way.
    /// </summary>
    public static byte[] WriteSpawn(byte id, ToolSpawn spawn) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) ToolMessageKind.Spawn);
        writer.Write(id);
        writer.Write(spawn.PrefabName);
        writer.Write(spawn.Poisoned);
        writer.Write(spawn.Scale.x);
        writer.Write(spawn.Scale.y);
        writer.Write(spawn.Z);
        spawn.Snapshot.Write(writer);
        writer.Write((byte) spawn.Extra.Length);
        writer.Write(spawn.Extra);
        writer.Write(spawn.Follows);
        if (spawn.Follows) {
            writer.Write(spawn.Offset.x);
            writer.Write(spawn.Offset.y);
        }

        writer.Write(spawn.Dice);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Reads a message that a thing is on its way, from after its kind and number.
    /// </summary>
    public static ToolSpawn ReadSpawn(BinaryReader reader) {
        var spawn = new ToolSpawn {
            PrefabName = reader.ReadString(),
            Poisoned = reader.ReadBoolean(),
            Scale = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
            Z = reader.ReadSingle(),
            Snapshot = ToolSnapshot.Read(reader)
        };
        spawn.Extra = reader.ReadBytes(reader.ReadByte());
        spawn.Follows = reader.ReadBoolean();
        if (spawn.Follows) {
            spawn.Offset = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        }

        spawn.Dice = reader.ReadInt32();
        return spawn;
    }

    /// <summary>
    /// Writes a message that a state machine of a thing changed state, with the numbers of it that the copy decides by
    /// afterwards.
    /// </summary>
    public static byte[] WriteState(byte id, byte fsmIndex, string state, ToolSnapshot snapshot, float[] floats) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) ToolMessageKind.State);
        writer.Write(id);
        writer.Write(fsmIndex);
        writer.Write(state);
        snapshot.Write(writer);
        writer.Write((byte) floats.Length);
        foreach (var value in floats) {
            writer.Write(value);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Writes a message that a thing that its own code moves was changed, with its state after it.
    /// </summary>
    public static byte[] WriteMotion(byte id, ToolSnapshot snapshot, byte[] state) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte) ToolMessageKind.Motion);
        writer.Write(id);
        snapshot.Write(writer);
        writer.Write((byte) state.Length);
        writer.Write(state);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Writes the list of which things of the thrower's tools are out, by their number, and, after the list, whether
    /// the thrower carries the white flower, which a creature near them reads (see Game.Client.PlayerFacts).
    /// </summary>
    public static byte[] WriteLiveList(ICollection<byte> ids, bool carriesWhiteFlower) {
        var count = ids.Count < byte.MaxValue ? ids.Count : byte.MaxValue;
        var message = new byte[4 + count];
        message[0] = (byte) ToolMessageKind.LiveList;
        message[2] = (byte) count;
        var i = 3;
        foreach (var id in ids) {
            if (i == 3 + count) {
                break;
            }

            message[i++] = id;
        }

        message[3 + count] = (byte) (carriesWhiteFlower ? 1 : 0);
        return message;
    }

    /// <summary>
    /// Writes a message that only says something happened to a thing, or to one of its parts.
    /// </summary>
    public static byte[] WriteSimple(ToolMessageKind kind, byte id, byte part = 0) {
        return [(byte) kind, id, part];
    }

    /// <summary>
    /// Writes a word about a thing of another player that goes from the game of the local player: that it hurt them
    /// (<see cref="ToolMessageKind.HurtBy"/>), or that they took it (<see cref="ToolMessageKind.TakenBy"/>). With the
    /// number the thrower gave it, and the thrower's number, low byte first.
    /// </summary>
    public static byte[] WriteAbout(ToolMessageKind kind, byte id, ushort thrower) {
        return [(byte) kind, id, (byte) thrower, (byte) (thrower >> 8)];
    }

    /// <summary>
    /// Writes how far the local player is with the line of another player that they are on.
    /// </summary>
    public static byte[] WriteOnLine(byte lure, ushort thrower, LinePhase phase) {
        return [.. WriteAbout(ToolMessageKind.OnLine, lure, thrower), (byte) phase];
    }

    /// <summary>
    /// Writes that the local player pulls at the line that another player is on, and the way that it takes them.
    /// </summary>
    /// <param name="lure">The number of the lure.</param>
    /// <param name="caught">The number of the player who is on the line.</param>
    /// <param name="to">Where the way ends.</param>
    /// <param name="top">How high it goes.</param>
    /// <param name="over">Where across it goes over the one who pulls.</param>
    /// <param name="time">The seconds that it takes.</param>
    public static byte[] WritePull(byte lure, ushort caught, Vector2 to, float top, float over, float time) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(WriteAbout(ToolMessageKind.Pull, lure, caught));
        writer.Write(to.x);
        writer.Write(to.y);
        writer.Write(top);
        writer.Write(over);
        writer.Write(time);
        writer.Flush();
        return stream.ToArray();
    }
}
