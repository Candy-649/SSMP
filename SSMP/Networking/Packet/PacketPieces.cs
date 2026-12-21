using System;
using System.Collections.Generic;
using SSMP.Logging;

namespace SSMP.Networking.Packet;

/// <summary>
/// Puts together the packets that arrive over a connection in pieces, as a packet that is longer than the transport
/// carries in one message goes (see <see cref="Cut"/>): on a direct connection or one by hole punching, whose messages
/// are at most 1200 bytes long and may get lost, while Steam's relay carries every packet in one. Each piece says which
/// packet it is of, which piece of it, and how many it has, so a packet is put together once all of it is there,
/// whatever arrives in between, and one that lost a piece is lost whole, like any other lost packet, whose reliable
/// data is sent again (see ReliabilityManager).
///
/// The pieces used to carry no mark and were glued together in the order they arrived. One lost piece had everything
/// that arrived after it read as the middle of that packet, which nothing could be read out of any more, and the
/// connection was taken for gone 5 s later (two test games at 1% loss, 12-21 14:43:39, as the world progress of a
/// two-player save went over).
/// </summary>
internal sealed class PacketPieces {
    /// <summary>
    /// How long what a piece says of itself is, in front of its bytes: two zeros where a packet says how long it is,
    /// which is never nothing, the number of the packet it is of, which piece of it, and how many it has.
    /// </summary>
    private const int HeaderLength = 6;

    /// <summary>
    /// How many newer packets in pieces come before one that lacks a piece is given up on, as that piece is lost: each
    /// side sends some 60 packets a second at most (CongestionManager.HighSendRate), so what comes after 16 newer ones
    /// is over a quarter of a second behind them.
    /// </summary>
    private const int MostOvertaken = 16;

    /// <summary>
    /// The packets that wait for the rest of their pieces.
    /// </summary>
    private readonly List<Waiting> _waiting = [];

    /// <summary>
    /// The number of the newest packet that a piece came of, or null before the first.
    /// </summary>
    private ushort? _newest;

    /// <summary>
    /// Cuts a packet into the pieces that it goes in, each as long as the transport carries at most.
    /// </summary>
    /// <param name="raw">The packet as it is sent.</param>
    /// <param name="mostInOne">How long a message of the transport is at most.</param>
    /// <param name="number">The number of the packet, which tells its pieces from those of the ones before it.</param>
    /// <returns>The pieces, in order.</returns>
    public static List<byte[]> Cut(byte[] raw, int mostInOne, ushort number) {
        var most = mostInOne - HeaderLength;
        var count = (raw.Length + most - 1) / most;
        var pieces = new List<byte[]>(count);
        for (var i = 0; i < count; i++) {
            var length = System.Math.Min(most, raw.Length - i * most);
            var piece = new byte[HeaderLength + length];
            piece[2] = (byte) number;
            piece[3] = (byte) (number >> 8);
            piece[4] = (byte) i;
            piece[5] = (byte) count;
            Buffer.BlockCopy(raw, i * most, piece, HeaderLength, length);
            pieces.Add(piece);
        }

        return pieces;
    }

    /// <summary>
    /// Whether a message that arrived is a piece of a packet, rather than one packet or more in one.
    /// </summary>
    public static bool IsPiece(byte[] data, int length) => length > HeaderLength && data[0] == 0 && data[1] == 0;

    /// <summary>
    /// Takes in a piece of a packet.
    /// </summary>
    /// <param name="data">The message that arrived.</param>
    /// <param name="length">How long it is.</param>
    /// <returns>The packet as it was sent, if this was its last piece to come, or null.</returns>
    public byte[]? Take(byte[] data, int length) {
        var number = (ushort) (data[2] | data[3] << 8);
        int index = data[4], count = data[5];

        // How much newer the packet is than the newest so far, less than nothing for an older one: the numbers go round
        // after 65536, so one is newer where it is less than half of them ahead
        var ahead = _newest is { } newest ? unchecked((short) (number - newest)) : 1;
        if (ahead > 0) {
            _newest = number;
            GiveUpOnOlder(number);
        } else if (ahead < -MostOvertaken) {
            return null;
        }

        // A message may be anything before the game that sends it is known to be of this version, and is let go of if it
        // is no piece of a packet: read on, one stopped the thread that takes in what every player sends (review)
        var waiting = _waiting.Find(packet => packet.Number == number);
        if (index >= count || waiting != null &&
            (waiting.Pieces.Length != count || waiting.Pieces[index] != null)) {
            return null;
        }

        if (waiting == null) {
            waiting = new Waiting(number, count);
            _waiting.Add(waiting);
        }

        var piece = new byte[length - HeaderLength];
        Buffer.BlockCopy(data, HeaderLength, piece, 0, piece.Length);
        waiting.Pieces[index] = piece;
        waiting.Missing--;
        if (waiting.Missing > 0) {
            return null;
        }

        _waiting.Remove(waiting);
        var whole = new List<byte>();
        foreach (var part in waiting.Pieces) {
            whole.AddRange(part!);
        }

        return whole.ToArray();
    }

    /// <summary>
    /// Gives up on the packets that lack a piece still as one that much newer came (see <see cref="MostOvertaken"/>).
    /// Kept until 16 of them waited, one stayed on a link that seldom loses anything until its number came round again,
    /// and the pieces of the new packet of that number were put together with it (review).
    /// </summary>
    /// <param name="number">The number of the newest packet.</param>
    private void GiveUpOnOlder(ushort number) {
        for (var i = _waiting.Count - 1; i >= 0; i--) {
            var waiting = _waiting[i];
            if (unchecked((short) (number - waiting.Number)) <= MostOvertaken) {
                continue;
            }

            _waiting.RemoveAt(i);
            Logger.Info(
                $"A packet in {waiting.Pieces.Length} pieces is given up on, as {waiting.Missing} of them did not " +
                "arrive: what it has that must arrive is sent again"
            );
        }
    }

    /// <summary>
    /// A packet that waits for the rest of its pieces.
    /// </summary>
    private sealed class Waiting(ushort number, int count) {
        /// <summary>
        /// Its number.
        /// </summary>
        public ushort Number { get; } = number;

        /// <summary>
        /// Its pieces, with null for each that did not arrive yet.
        /// </summary>
        public byte[]?[] Pieces { get; } = new byte[]?[count];

        /// <summary>
        /// How many of them did not arrive yet.
        /// </summary>
        public int Missing { get; set; } = count;
    }
}
