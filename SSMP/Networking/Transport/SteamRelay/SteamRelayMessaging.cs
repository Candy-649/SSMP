using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SSMP.Game;
using SSMP.Logging;
using Steamworks;

namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// The parts of Steam's relayed messaging that both ends of this transport need in the same shape: sending a buffer
/// to a player, draining a channel, and saying in words why a session failed.
///
/// Steam's relayed messaging carries traffic over Valve's own relay network rather than trying to reach the other
/// player directly. That is the whole reason this transport exists: a direct route between two players on different
/// continents can be established and still fail to carry anything, which is what the older transport ran into.
/// </summary>
internal static class SteamRelayMessaging {
    /// <summary>
    /// Channel the client sends to the server on.
    /// </summary>
    public const int ClientToServerChannel = 0;

    /// <summary>
    /// Channel the server sends to the client on.
    /// </summary>
    public const int ServerToClientChannel = 1;

    /// <summary>
    /// Largest packet this transport carries, set so that nothing is ever cut up to go over it.
    ///
    /// It used to be 1200, to match the transport this one replaced, on the grounds that the rest of the mod was
    /// splitting its data for that limit anyway. That was the wrong way round. The pieces a packet is cut into
    /// carry no mark of their own - only the first one holds the length that says where the packet ends - so the
    /// far end can do nothing but glue them together in the order they arrive. On this transport that order is not
    /// something to rely on: reliable and unreliable messages travel here together and are not ordered against each
    /// other, so an ordinary position update can land between two pieces of something important and be glued into
    /// the middle of it. What comes out is a length read off the wrong bytes, and then every message that follows
    /// is swallowed waiting for an end that never comes. That is how a player lost sight of their partner for a
    /// whole session, and went deaf to the enemies in the room besides.
    ///
    /// Steam's relayed messaging carries far more than this in one piece and puts it back together itself, in
    /// order, which is the thing being badly reinvented above. The number is one over what the mod's own framing
    /// can produce - a packet longer than <see cref="ushort.MaxValue"/> throws where the length is written - so on
    /// this transport the cutting-up path is not merely avoided but unreachable.
    /// </summary>
    public const int MaxPacketSize = ushort.MaxValue + 2;

    /// <summary>
    /// How many messages one drain of a channel takes at most.
    /// </summary>
    public const int ReceiveBatchSize = 64;

    /// <summary>
    /// Flags for an unreliable send. The session is rebuilt by Steam if it broke, rather than the send being lost -
    /// a session that dies mid-game is exactly the failure this transport is meant to survive.
    /// </summary>
    // Spelled out in full because this mod has a Constants of its own, which an unqualified name finds first
    public const int UnreliableFlags =
        Steamworks.Constants.k_nSteamNetworkingSend_UnreliableNoDelay |
        Steamworks.Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

    /// <summary>
    /// Flags for a reliable send.
    /// </summary>
    public const int ReliableFlags =
        Steamworks.Constants.k_nSteamNetworkingSend_Reliable |
        Steamworks.Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

    /// <summary>
    /// How long, in milliseconds, Steam waits on a session that hears nothing before it gives up on it: longer than
    /// the mod's own wait (UpdateManager.ReconnectCeiling, 60 s).
    ///
    /// Steam's own default is 10 s. A session it gives up on is rebuilt by itself at the next send
    /// (AutoRestartBrokenSession) - and Steam's own header says that whatever reliable messages had not been delivered
    /// are dropped when it does, without a word. A gap in the relay of a little over 10 s therefore lost, silently and
    /// for good, everything important sent in it, while the mod, which waited 30 s, never knew anything was wrong. With
    /// Steam waiting longer than the mod, a session ends only once the mod has given up on it too.
    /// </summary>
    private const int SessionTimeout = 75000;

    /// <summary>
    /// Makes Steam wait longer than the mod on a session that hears nothing (see <see cref="SessionTimeout"/>), for
    /// every session from here on. Set once, before any session starts.
    /// </summary>
    public static void WaitLongerThanTheMod() {
        SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_TimeoutInitial, SessionTimeout);
        SetGlobalInt(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_TimeoutConnected, SessionTimeout);
    }

    /// <summary>
    /// Sets one of Steam's networking settings for every session.
    /// </summary>
    private static void SetGlobalInt(ESteamNetworkingConfigValue setting, int value) {
        var handle = GCHandle.Alloc(value, GCHandleType.Pinned);
        try {
            if (!SteamNetworkingUtils.SetConfigValue(
                    setting, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global, IntPtr.Zero,
                    ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, handle.AddrOfPinnedObject()
                )) {
                Logger.Warn($"Steam relay: could not set {setting} to {value}");
            }
        } catch (Exception e) {
            Logger.Warn($"Steam relay: could not set {setting} to {value}: {e.Message}");
        } finally {
            handle.Free();
        }
    }

    /// <summary>
    /// How long, in milliseconds, after a session that a player asked for is closed (see <see cref="Refuse"/>), the
    /// next one they ask for is left open before it is closed too.
    /// </summary>
    private const int RefuseEvery = 3000;

    /// <summary>
    /// What each transport that talks to players does with the sessions they ask for (see
    /// <see cref="TakeSessionRequests"/>).
    /// </summary>
    private static readonly HashSet<Func<SteamNetworkingIdentity, bool>> Takers = new();

    /// <summary>
    /// The one handler for players asking for a session, while the mod uses Steam (see
    /// <see cref="AnswerSessionRequests"/>).
    /// </summary>
    private static Callback<SteamNetworkingMessagesSessionRequest_t>? _requests;

    /// <summary>
    /// The sessions closed so far, by Steam ID, for each player who asked for one that nothing here took.
    /// </summary>
    private static readonly Dictionary<ulong, Refusals> Refused = new();

    /// <summary>
    /// The clock that <see cref="RefuseEvery"/> is kept by.
    /// </summary>
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>
    /// The sessions closed for one player who asked for them while nothing here took them.
    /// </summary>
    private sealed class Refusals {
        /// <summary>
        /// When the last one was closed, on <see cref="Clock"/>.
        /// </summary>
        public long LastMs;

        /// <summary>
        /// How many have been closed.
        /// </summary>
        public int Closed;

        /// <summary>
        /// What answers the one the player asked for after the last was closed, once <see cref="RefuseEvery"/> has
        /// passed since; null while they have asked for none.
        /// </summary>
        public Timer? Later;
    }

    /// <summary>
    /// Has a transport take the sessions that the players it talks to ask for: <paramref name="taker"/> is given every
    /// request, accepts it if it comes from such a player, and says whether it did. Taking twice is taking once.
    /// </summary>
    /// <param name="taker">What the transport does with a request, returning whether it took it.</param>
    public static void TakeSessionRequests(Func<SteamNetworkingIdentity, bool> taker) {
        lock (Takers) {
            Takers.Add(taker);
        }
    }

    /// <summary>
    /// Stops a transport taking the sessions that players ask for (see <see cref="TakeSessionRequests"/>), if it did.
    /// </summary>
    /// <param name="taker">What the transport gave <see cref="TakeSessionRequests"/>.</param>
    public static void StopTakingSessionRequests(Func<SteamNetworkingIdentity, bool> taker) {
        lock (Takers) {
            Takers.Remove(taker);
        }
    }

    /// <summary>
    /// Answers every session that a player asks for, from now until the mod is done with Steam: the transport that
    /// talks to the player takes it (see <see cref="TakeSessionRequests"/>), and one that no transport here takes is
    /// closed (see <see cref="Refuse"/>), as after a game is left or before one is hosted or joined. Only this closes
    /// them: a transport only takes, so that one left behind, which takes nothing, can never close what another would
    /// take (review of 7812c04).
    ///
    /// Steam keeps a session that is never answered open for the player who asked, until it lets it go by itself or
    /// the game shuts Steam down. On 10-17 one came from the other player as they left, while the host's server was
    /// stopping, and nothing answered it. When the host quit 14 s later, Steam's own networking crashed the game as
    /// the mod shut Steam down: it posted what had become of a connection on a part of Steam that was already gone
    /// (PostConnectionStateMsgTask on CSteamNetworkingUtilsSDR, steamclient64 11.12.30.7). Which connection that was
    /// could not be told from the crash. What players ask for once the mod is done with Steam, while the game is still
    /// closing, is left unanswered as before.
    /// </summary>
    public static void AnswerSessionRequests() {
        _requests ??= Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest);
    }

    /// <summary>
    /// Stops answering the sessions that players ask for (see <see cref="AnswerSessionRequests"/>), for the mod being
    /// done with Steam.
    /// </summary>
    public static void StopAnsweringSessionRequests() {
        _requests?.Dispose();
        _requests = null;

        lock (Refused) {
            foreach (var refusals in Refused.Values) {
                refusals.Later?.Dispose();
            }

            Refused.Clear();
        }
    }

    /// <summary>
    /// Answers the session that a player asks for (see <see cref="AnswerSessionRequests"/>).
    /// </summary>
    private static void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request) {
        Answer(request.m_identityRemote, false);
    }

    /// <summary>
    /// Has the transport that talks to a player take the session they asked for, or closes it if none does.
    /// </summary>
    /// <param name="identity">The player who asked.</param>
    /// <param name="due">Whether the session was left open after the player's last one was closed and is due to be
    /// closed now if nothing takes it (see <see cref="Refuse"/>).</param>
    private static void Answer(SteamNetworkingIdentity identity, bool due) {
        if (!SteamManager.IsInitialized) {
            return;
        }

        Func<SteamNetworkingIdentity, bool>[] takers;
        lock (Takers) {
            takers = new Func<SteamNetworkingIdentity, bool>[Takers.Count];
            Takers.CopyTo(takers);
        }

        foreach (var taker in takers) {
            if (taker(identity)) {
                return;
            }
        }

        var why = takers.Length == 0 ? "as no game is hosted or joined here" : "as no game here is with them";
        Refuse(identity, why, due);
    }

    /// <summary>
    /// Closes the session that a player asked for and that nothing here takes, rather than leave it open until Steam
    /// lets it go by itself (see <see cref="AnswerSessionRequests"/>).
    ///
    /// A player who is still sending can ask again straight after, as what they send rebuilds a session that broke
    /// (see <see cref="ReliableFlags"/>), and closing every one of those at once could open and close sessions in a
    /// loop for as long as they send (review of 7812c04). So one asked for within <see cref="RefuseEvery"/> of the
    /// last close for the same player is left open until then and answered after: at most one close every few
    /// seconds, and none left open for longer.
    /// </summary>
    /// <param name="identity">The player who asked.</param>
    /// <param name="why">Why nothing here takes it, for the log.</param>
    /// <param name="due">Whether to close it now whenever the last close was (see <see cref="AnswerLater"/>).</param>
    private static void Refuse(SteamNetworkingIdentity identity, string why, bool due) {
        var steamId = identity.GetSteamID64();
        int closed;
        lock (Refused) {
            var now = Clock.ElapsedMilliseconds;
            if (!Refused.TryGetValue(steamId, out var refusals)) {
                refusals = new Refusals { LastMs = now - RefuseEvery };
                Refused[steamId] = refusals;
            }

            if (!due) {
                // Already left open to be answered: whatever session the player has then is the one answered
                if (refusals.Later != null) {
                    return;
                }

                var wait = refusals.LastMs + RefuseEvery - now;
                if (wait > 0) {
                    refusals.Later = new Timer(_ => AnswerLater(identity), null, wait, Timeout.Infinite);
                    return;
                }
            }

            refusals.LastMs = now;
            closed = ++refusals.Closed;
        }

        var count = closed > 1 ? $" (closed for them so far: {closed}, at most one every {RefuseEvery / 1000} s)" : "";
        try {
            if (SteamNetworkingMessages.CloseSessionWithUser(ref identity)) {
                Logger.Info($"Steam relay: closed the session that {steamId} asked for, {why}{count}");
            } else {
                Logger.Info($"Steam relay: found no session left to close that {steamId} asked for, {why}{count}");
            }
        } catch (Exception e) {
            Logger.Warn($"Steam relay: could not close the session that {steamId} asked for: {e.Message}");
        }
    }

    /// <summary>
    /// Answers, once <see cref="RefuseEvery"/> has passed, the session that a player asked for just after their last
    /// one was closed: taken if something here takes it by now, closed otherwise (see <see cref="Refuse"/>).
    /// </summary>
    private static void AnswerLater(SteamNetworkingIdentity identity) {
        // Nothing may leave a timer's thread: an exception there would close the game
        try {
            lock (Refused) {
                if (!Refused.TryGetValue(identity.GetSteamID64(), out var refusals) || refusals.Later == null) {
                    return;
                }

                refusals.Later.Dispose();
                refusals.Later = null;
            }

            Answer(identity, true);
        } catch (Exception e) {
            Logger.Warn($"Steam relay: could not answer a session asked for a moment ago: {e.Message}");
        }
    }

    /// <summary>
    /// Builds an identity for a player from their Steam ID.
    /// </summary>
    public static SteamNetworkingIdentity IdentityOf(ulong steamId) {
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID64(steamId);
        return identity;
    }

    /// <summary>
    /// The round trip to a player in milliseconds, as Valve's own relay network measures it, or null while there is
    /// no session to measure.
    ///
    /// This transport carries none of the sequence numbers that the rest of the mod times a round trip from, so
    /// asking the relay is the only honest answer available here. Timing the gap between a send and the next arrival
    /// of anything, as this used to do instead, reports the send interval - a small number that stays the same
    /// whether the two players are in one room or on different continents.
    /// </summary>
    /// <param name="steamId">The player to measure the round trip to.</param>
    /// <returns>The round trip in milliseconds, or null if the relay has no connected session to report on.</returns>
    public static int? PingTo(ulong steamId) {
        if (steamId == 0) {
            return null;
        }

        // Hosting for yourself never leaves the machine, and Steam has no session with you to ask about
        if (steamId == SteamUser.GetSteamID().m_SteamID) {
            return 0;
        }

        var identity = IdentityOf(steamId);
        var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out var status);
        if (state != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected) {
            return null;
        }

        return status.m_nPing >= 0 ? status.m_nPing : null;
    }

    /// <summary>
    /// Whether the relay still has a link to a player, or is building one, as opposed to having closed it or given
    /// up on it.
    ///
    /// Deliberately not <see cref="PingTo"/>. That answers "how far away are they", and says nothing at all in two
    /// cases that have nothing to do with each other: there is no session, and there is a session whose round trip
    /// the relay has not measured yet. Sending carries <c>AutoRestartBrokenSession</c>, so a session that breaks is
    /// rebuilt by the next thing sent - and while that is happening there is a session, being connected, with no
    /// round trip to report. Reading that as "they are gone" is what ended a game that was seconds from carrying on.
    ///
    /// Having no session at all counts as up for the same reason: it means the relay has not started rebuilding
    /// one yet, and the send loop is about to make it. A session the other side closed counts as up too: that is how
    /// the other side renews a link that carries nothing (<see cref="RenewSession"/>), and the next send here opens
    /// the new one. A player whose game goes away closes it the same way, after saying so in a message of its own.
    /// What counts as down is this machine giving up on the session or failing to make it.
    /// </summary>
    /// <param name="steamId">The player to ask about.</param>
    /// <returns>Whether there is a link, or the making of one.</returns>
    public static bool SessionUp(ulong steamId) {
        if (steamId == 0) {
            return false;
        }

        // Hosting for yourself never leaves the machine
        if (steamId == SteamUser.GetSteamID().m_SteamID) {
            return true;
        }

        var identity = IdentityOf(steamId);
        var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out _);

        return state is ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None
            or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting
            or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_FindingRoute
            or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected
            or ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer;
    }

    /// <summary>
    /// Whether Steam calls its session with a player connected: neither still being built nor ended. Never for this
    /// player, whom nothing leaves the machine for.
    /// </summary>
    /// <param name="steamId">The player to ask about.</param>
    public static bool SessionConnected(ulong steamId) {
        if (steamId == 0 || steamId == SteamUser.GetSteamID().m_SteamID) {
            return false;
        }

        var identity = IdentityOf(steamId);
        return SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out _) ==
               ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected;
    }

    /// <summary>
    /// Closes the session with a player that Steam still calls connected, so that a new one is opened, which finds its
    /// way over the relay network anew: by the other side's next send (<c>AutoRestartBrokenSession</c>), while this
    /// side sends nothing for a while (UpdateManager.RenewalHoldMs), or else by this side's next send once that while
    /// is over. Steam tells the other side of the close as a failure when
    /// something was still on its way over the session, which the server does not take as the player leaving
    /// (SteamRelayTransportServer.OnSessionFailed). It is closed for carrying nothing for a while, or for losing much
    /// of what comes over it while things still arrive (UpdateManager.RenewStalledLink, RenewLossyLink).
    ///
    /// On 10-15 nothing from the host reached the joining player for 30 s while what the joining player sent reached
    /// the host throughout, and Steam called the session connected the whole time, counting dozens of end-to-end
    /// timeouts; a new lobby two minutes later connected at once. What either side still had on its way over the old
    /// session is sent again over the new one, in order, as far as it carried reliable data: the packets with it are
    /// numbered (ReliableNumbering), and those the other side did not take in go again
    /// (UpdateManager.SendAgainAfterRenewal).
    /// </summary>
    /// <param name="steamId">The player.</param>
    /// <param name="who">Who the player is, for the log.</param>
    /// <returns>Whether the session was closed: not one that Steam is still building or has ended.</returns>
    public static bool RenewSession(ulong steamId, string who) {
        if (steamId == 0 || steamId == SteamUser.GetSteamID().m_SteamID) {
            return false;
        }

        var identity = IdentityOf(steamId);
        var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out _);
        if (state != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected) {
            return false;
        }

        // How it stood is said before closing it, after which there is nothing left to ask
        var stood = DescribeSession(steamId);
        if (!SteamNetworkingMessages.CloseSessionWithUser(ref identity)) {
            Logger.Warn($"Steam relay: could not close the session with {who} ({steamId}) to open it anew");
            return false;
        }

        Logger.Info(
            $"Steam relay: closed the session with {who} ({steamId}), which Steam called connected, so that the next " +
            $"send opens a new one ({stood})"
        );
        return true;
    }

    /// <summary>
    /// How long, in milliseconds, the session with a player is left open after the last thing a game that ends sent
    /// them, before it is closed: long enough for Steam to get it across, and to send it again if it was lost, at the
    /// round trips the two players have. Steam drops what it has not sent yet over a session that is closed, and the
    /// host's server closed its players' sessions a few milliseconds after telling them that it was closing, so they
    /// never heard it (the user, 10-22). The other player's game went on sending, which opened the session again, and
    /// the host's next game took it in as a player who had just come.
    /// </summary>
    private const int GoodbyeMs = 2000;

    /// <summary>
    /// The sessions left open for a moment after the last thing sent over them (see <see cref="CloseAfterGoodbye"/>),
    /// by Steam ID.
    /// </summary>
    private static readonly Dictionary<ulong, Goodbye> Goodbyes = new();

    /// <summary>
    /// A session left open for a moment after the last thing sent over it, and what closes it then.
    /// </summary>
    private sealed class Goodbye {
        /// <summary>
        /// The player the session is with.
        /// </summary>
        public readonly ulong SteamId;

        /// <summary>
        /// What closes the session once the time is up.
        /// </summary>
        public Timer? Timer;

        public Goodbye(ulong steamId) {
            SteamId = steamId;
        }
    }

    /// <summary>
    /// Closes the session with a player once what was just sent to them has had time to arrive (see
    /// <see cref="GoodbyeMs"/>), rather than at once.
    /// </summary>
    /// <param name="steamId">The player.</param>
    public static void CloseAfterGoodbye(ulong steamId) {
        if (steamId == 0 || steamId == SteamUser.GetSteamID().m_SteamID) {
            return;
        }

        var goodbye = new Goodbye(steamId);
        Goodbye? earlier;
        lock (Goodbyes) {
            Goodbyes.Remove(steamId, out earlier);
            Goodbyes[steamId] = goodbye;
            goodbye.Timer = new Timer(EndGoodbye, goodbye, GoodbyeMs, Timeout.Infinite);
        }

        earlier?.Timer?.Dispose();
    }

    /// <summary>
    /// Closes a session that was left open after the last thing sent over it, once the time for it is up, unless this
    /// game took it up again since (see <see cref="KeepSession"/>).
    /// </summary>
    private static void EndGoodbye(object? state) {
        // Nothing may leave a timer's thread: an exception there would close the game
        try {
            if (state is not Goodbye goodbye) {
                return;
            }

            // Closed while the entry is still held, so that a connection to the player that keeps the session
            // (KeepSession) or the mod letting go of Steam (CloseGoodbyesNow) waits for the close rather than crossing
            // it (review of d82c3f0)
            lock (Goodbyes) {
                if (!Goodbyes.TryGetValue(goodbye.SteamId, out var current) || current != goodbye) {
                    return;
                }

                Goodbyes.Remove(goodbye.SteamId);
                CloseGoodbyeSession(goodbye.SteamId, "once what was sent to them last had had time to arrive");
            }

            goodbye.Timer?.Dispose();
        } catch (Exception e) {
            Logger.Warn($"Steam relay: could not close a session after the game's last word over it: {e.Message}");
        }
    }

    /// <summary>
    /// Keeps the session with a player open past the moment it was left open for (see
    /// <see cref="CloseAfterGoodbye"/>): this game talks to them again, over the same session.
    /// </summary>
    /// <param name="steamId">The player.</param>
    public static void KeepSession(ulong steamId) {
        Goodbye? goodbye;
        lock (Goodbyes) {
            if (!Goodbyes.Remove(steamId, out goodbye)) {
                return;
            }
        }

        goodbye.Timer?.Dispose();
    }

    /// <summary>
    /// Closes at once every session that was left open after the last thing sent over it (see
    /// <see cref="CloseAfterGoodbye"/>).
    /// </summary>
    /// <param name="why">Why now, for the log.</param>
    public static void CloseGoodbyesNow(string why) {
        lock (Goodbyes) {
            foreach (var goodbye in Goodbyes.Values) {
                goodbye.Timer?.Dispose();
                CloseGoodbyeSession(goodbye.SteamId, why);
            }

            Goodbyes.Clear();
        }
    }

    /// <summary>
    /// Closes a session that was left open after the last thing sent over it, if there still is one: the player's own
    /// game closes it as soon as it hears what was sent.
    /// </summary>
    private static void CloseGoodbyeSession(ulong steamId, string why) {
        if (!SteamManager.IsInitialized) {
            return;
        }

        var identity = IdentityOf(steamId);
        if (SteamNetworkingMessages.CloseSessionWithUser(ref identity)) {
            Logger.Info($"Steam relay: closed the session with {steamId}, {why}");
        }
    }

    /// <summary>
    /// Takes everything waiting on a channel and lets it go unread.
    /// </summary>
    /// <returns>How many messages there were.</returns>
    public static int DropAll(int channel, IntPtr[] messageBuffer) {
        var dropped = 0;
        int count;
        while ((count = Drain(channel, messageBuffer, Ignore)) > 0) {
            dropped += count;
        }

        return dropped;
    }

    /// <summary>
    /// What <see cref="DropAll"/> does with each message: nothing.
    /// </summary>
    private static readonly Action<ulong, byte[], int> Ignore = (_, _, _) => { };

    /// <summary>
    /// Says in words how Steam's link to a player stands, and how this machine's access to the relay network does, for
    /// the log of a connection that hears nothing.
    ///
    /// A player once joined three times and heard nothing back, while the host's game logged that it had accepted
    /// every session and its own loop that reads them was running throughout; only a new lobby got through. Neither
    /// log said what Steam itself made of the link, so there was nothing left to tell why.
    /// </summary>
    /// <param name="steamId">The player to ask about.</param>
    public static string DescribeSession(ulong steamId) {
        try {
            if (steamId == 0) {
                return "no player to ask about";
            }

            if (steamId == SteamUser.GetSteamID().m_SteamID) {
                return "the player is this one, so nothing leaves the machine";
            }

            var identity = IdentityOf(steamId);
            var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out var info, out var status);
            var endSaid = info.m_szEndDebug;
            var session = state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None
                ? "Steam has no session with them"
                : $"Steam's session with them is {state}, ended for {(ESteamNetConnectionEnd) info.m_eEndReason}" +
                  $"{(string.IsNullOrEmpty(endSaid) ? "" : $" ('{endSaid}')")}, relay " +
                  $"{SteamRelayRecorder.RelayName(info.m_idPOPRelay)}, " +
                  $"ping {status.m_nPing} ms";

            return $"{session}; {DescribeRelayNetwork()}";
        } catch (Exception e) {
            return $"Steam could not say how the link stands: {e.Message}";
        }
    }

    /// <summary>
    /// Says in words whether this machine can reach Steam's relay network, which every session here goes through.
    /// </summary>
    public static string DescribeRelayNetwork() {
        try {
            var availability = SteamNetworkingUtils.GetRelayNetworkStatus(out var network);
            var said = network.m_debugMsg;
            return $"relay network {availability} (its settings {network.m_eAvailNetworkConfig}, any relay " +
                   $"{network.m_eAvailAnyRelay}{(string.IsNullOrEmpty(said) ? "" : $", '{said}'")})";
        } catch (Exception e) {
            return $"Steam could not say how its relay network stands: {e.Message}";
        }
    }

    /// <summary>
    /// Whether Steam took the last message for each player, by whether it was one that must arrive: a stretch in which
    /// it takes none is said as it starts and as it ends, not for each message tried meanwhile.
    /// </summary>
    private static readonly ConcurrentDictionary<(ulong SteamId, bool Reliable), bool> Taking = new();

    /// <summary>
    /// Sends a buffer to a player over the relay network.
    /// </summary>
    /// <returns>Whether Steam accepted the message for sending.</returns>
    public static bool Send(ulong steamId, byte[] buffer, int offset, int length, int channel, bool reliable) {
        if (length <= 0 || length > MaxPacketSize) {
            Logger.Warn($"Steam relay: refusing to send {length} bytes, which is outside what this transport carries");
            return false;
        }

        // Steam takes unmanaged memory, so the bytes are copied out and freed again around the call. The buffer is
        // small and a send is not frequent enough for this to be worth pooling.
        var unmanaged = Marshal.AllocHGlobal(length);
        try {
            Marshal.Copy(buffer, offset, unmanaged, length);
            var identity = IdentityOf(steamId);
            var result = SteamNetworkingMessages.SendMessageToUser(
                ref identity,
                unmanaged,
                (uint)length,
                reliable ? ReliableFlags : UnreliableFlags,
                channel
            );

            var taken = result == EResult.k_EResultOK;
            SteamRelayRecorder.Gave(steamId, length, taken);
            if (Taking.GetOrAdd((steamId, reliable), true) != taken) {
                Taking[(steamId, reliable)] = taken;
                var which = reliable ? "that must arrive" : "that may be lost";
                if (taken) {
                    Logger.Info($"Steam relay: takes messages {which} for {steamId} again");
                } else {
                    Logger.Warn($"Steam relay: could not send to {steamId}: {result}, a message {which}");
                }
            }

            return taken;
        } finally {
            Marshal.FreeHGlobal(unmanaged);
        }
    }

    /// <summary>
    /// Takes everything waiting on a channel and hands each message to <paramref name="handle"/> as the sender's
    /// Steam ID and a copy of its bytes.
    /// </summary>
    /// <returns>How many messages were handled.</returns>
    public static int Drain(int channel, IntPtr[] messageBuffer, Action<ulong, byte[], int> handle) {
        SteamRelayRecorder.Looked(channel);
        var count = SteamNetworkingMessages.ReceiveMessagesOnChannel(channel, messageBuffer, messageBuffer.Length);
        if (count <= 0) {
            return 0;
        }

        for (var i = 0; i < count; i++) {
            var pointer = messageBuffer[i];
            if (pointer == IntPtr.Zero) {
                continue;
            }

            try {
                var message = SteamNetworkingMessage_t.FromIntPtr(pointer);
                var size = message.m_cbSize;
                if (size > 0 && message.m_pData != IntPtr.Zero) {
                    var data = new byte[size];
                    Marshal.Copy(message.m_pData, data, 0, size);
                    var sender = message.m_identityPeer.GetSteamID64();
                    SteamRelayRecorder.Took(sender, size);
                    handle(sender, data, size);
                }
            } catch (Exception e) {
                Logger.Error($"Steam relay: error handling a received message: {e}");
            } finally {
                // Always, or Steam's own buffers are never given back
                SteamNetworkingMessage_t.Release(pointer);
            }
        }

        return count;
    }

    /// <summary>
    /// Describes a failed session in terms that say what to do about it, which is what the old transport's bare
    /// "timed out" never did.
    /// </summary>
    public static string DescribeFailure(SteamNetConnectionInfo_t info) {
        var reason = (ESteamNetConnectionEnd)info.m_eEndReason;
        var detail = reason switch {
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Misc_NoRelaySessionsToClient =>
                "no relay could reach the other player",
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Local_ManyRelayConnectivity =>
                "this machine could not reach Steam's relays",
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Misc_SteamConnectivity =>
                "this machine lost its connection to Steam",
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Misc_P2P_NAT_Firewall =>
                "a firewall or router on one side refused the traffic",
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Remote_Timeout or
                ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Misc_Timeout =>
                "the other player stopped answering",
            ESteamNetConnectionEnd.k_ESteamNetConnectionEnd_Remote_BadProtocolVersion =>
                "the other player's game speaks a different version",
            _ => "no further detail"
        };

        return $"{reason} ({detail}), state {info.m_eState}, relay {SteamRelayRecorder.RelayName(info.m_idPOPRelay)}";
    }
}
