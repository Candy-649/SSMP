using System;
using System.Diagnostics;
using System.Threading;
using SSMP.Util;

namespace SSMP.Networking;

/// <summary>
/// Tells the smoothing of positions (PredictiveInterpolation) whether what the other players' games send is getting
/// through. A thing that goes on moving without a position of it coming either stopped without that being heard, or
/// the connection is quiet and it is most likely still going; only whether anything else comes tells them apart.
///
/// The packets watched are the ones that bring what the other players' games send: in a game that joined, those from
/// the server; in the game that hosts the server, those the server takes in from the other players, since its own
/// packets on to this game never stop or get lost, however quiet the others are.
///
/// It goes by when packets came and never by how many: a packet is sent as soon as something in it cannot wait, so
/// how many came says nothing of how much time passed.
///
/// That the connection came back from going quiet is taken on the main thread, where the contents of the packets are
/// handled, in the turn of the packet that it came back with, so that a position is never handled before the return
/// that brought it.
///
/// With three or more players, the game that hosts hears all the others together, so one of them going quiet while
/// another is heard counts as heard, and a game that joined hears the server either way.
/// </summary>
internal static class LinkWatch {
    #region Network threads

    /// <summary>
    /// Whether this game runs the server.
    /// </summary>
    private static volatile bool _hosting;

    /// <summary>
    /// When the packets from the server came. The client's receive thread takes them in.
    /// </summary>
    private static LinkCadence _fromServer = new(Stopwatch.Frequency);

    /// <summary>
    /// When the packets that the server in this game took in from the other players' games came. The server's thread
    /// takes them in.
    /// </summary>
    private static LinkCadence _fromOtherPlayers = new(Stopwatch.Frequency);

    /// <summary>
    /// How many times what the other players send came in again after going quiet. The thread that takes those
    /// packets in adds to it.
    /// </summary>
    private static int _cameBack;

    /// <summary>
    /// How long the last quiet stretch lasted, in milliseconds.
    /// </summary>
    private static volatile int _quietMs;

    #endregion

    #region Main thread

    /// <summary>
    /// How many of <see cref="_cameBack"/> have had their turn here.
    /// </summary>
    private static volatile int _seenCameBack;

    /// <summary>
    /// When what the other players send last came in again after going quiet, in the ticks of
    /// <see cref="Stopwatch"/>.
    /// </summary>
    private static long _cameBackAt;

    /// <summary>
    /// The quiet stretches since they were last taken (<see cref="TakeQuietStretches"/>).
    /// </summary>
    private static int _quietStretches;

    /// <summary>
    /// The longest of those, in milliseconds.
    /// </summary>
    private static int _longestQuietMs;

    /// <summary>
    /// How many times what the other players send came in again after going quiet.
    /// </summary>
    public static int Returns { get; private set; }

    /// <summary>
    /// The time that the times here are told in, in seconds.
    /// </summary>
    public static double Now => (double) Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    /// <summary>
    /// When what the other players send last came in again after going quiet, by <see cref="Now"/>.
    /// </summary>
    public static double ReturnedAt => (double) _cameBackAt / Stopwatch.Frequency;

    /// <summary>
    /// How long ago what the other players send last came in again after going quiet, in seconds.
    /// </summary>
    public static double SecondsSinceReturn =>
        (double) (Stopwatch.GetTimestamp() - _cameBackAt) / Stopwatch.Frequency;

    /// <summary>
    /// Whether what the other players send is coming in: the last of it came no longer ago than the gaps between its
    /// packets account for, and no return from going quiet still waits for its turn here.
    /// </summary>
    public static bool Flowing {
        get {
            if (Volatile.Read(ref _cameBack) != _seenCameBack) {
                return false;
            }

            var now = Stopwatch.GetTimestamp();
            return !(_hosting ? _fromOtherPlayers.QuietAt(now) : _fromServer.QuietAt(now));
        }
    }

    #endregion

    /// <summary>
    /// Takes the returns from going quiet that have not had their turn yet, made once.
    /// </summary>
    private static readonly Action TakeReturnsInTurn = TakeReturns;

    /// <summary>
    /// Whether this game runs the server (NetServer).
    /// </summary>
    public static bool Hosting {
        get => _hosting;
        set => _hosting = value;
    }

    /// <summary>
    /// Takes in a packet this game got from the server, on the client's receive thread, before its contents are handed
    /// to the main thread (NetClient). In the game that hosts, the packets from the server are not what is watched,
    /// and this only has the main thread take what the server noted of the others, in this packet's turn.
    /// </summary>
    public static void TookInFromServer() {
        if (!_hosting) {
            NoteArrival(ref _fromServer);
        }

        if (Volatile.Read(ref _cameBack) != _seenCameBack) {
            ThreadUtil.RunActionOnMainThread(TakeReturnsInTurn);
        }
    }

    /// <summary>
    /// Takes in a packet the server in this game got from another player's game, on the server's thread (NetServer).
    /// The packets of the host's own game are not watched: they never leave the machine.
    /// </summary>
    public static void TookInFromOtherPlayer() {
        NoteArrival(ref _fromOtherPlayers);
    }

    /// <summary>
    /// Takes out the quiet stretches since this was last called: how many there were and the longest of them.
    /// </summary>
    /// <param name="count">How many there were.</param>
    /// <param name="longestMs">How long the longest lasted, in milliseconds.</param>
    public static void TakeQuietStretches(out int count, out int longestMs) {
        count = _quietStretches;
        longestMs = _longestQuietMs;
        _quietStretches = 0;
        _longestQuietMs = 0;
    }

    /// <summary>
    /// Notes that a packet came in now, on the one thread that takes in these packets. How long the quiet stretch
    /// lasted is set before the return is counted, so the main thread never takes a return without it.
    /// </summary>
    private static void NoteArrival(ref LinkCadence cadence) {
        var quietMs = cadence.Arrived(Stopwatch.GetTimestamp());
        if (quietMs <= 0) {
            return;
        }

        _quietMs = quietMs;
        Interlocked.Increment(ref _cameBack);
    }

    /// <summary>
    /// Takes the returns from going quiet since the last turn as one, on the main thread.
    /// </summary>
    private static void TakeReturns() {
        var cameBack = Volatile.Read(ref _cameBack);
        if (cameBack == _seenCameBack) {
            return;
        }

        _seenCameBack = cameBack;
        Returns++;
        _cameBackAt = Stopwatch.GetTimestamp();
        _quietStretches++;
        var quietMs = _quietMs;
        if (quietMs > _longestQuietMs) {
            _longestQuietMs = quietMs;
        }
    }
}
