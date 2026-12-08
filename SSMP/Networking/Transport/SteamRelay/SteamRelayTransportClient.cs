using System;
using System.Net;
using System.Threading;
using SSMP.Game;
using SSMP.Logging;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.UDP;
using Steamworks;

namespace SSMP.Networking.Transport.SteamRelay;

/// <summary>
/// One player as the server sees them, over Steam's relayed messaging.
///
/// This says <see cref="IReliableTransportClient"/> and not just <see cref="IEncryptedTransportClient"/> because
/// that is what decides whether a reliable send stays reliable: the sender picks the reliable path by testing for
/// this interface, and anything without it is quietly sent unreliably instead.
/// </summary>
internal class SteamRelayTransportClient : IReliableTransportClient, ISessionStateTransport, IDirectDatagramTransport {
    /// <summary>
    /// The Steam ID of the player.
    /// </summary>
    public ulong SteamId { get; }

    /// <inheritdoc />
    public string ToDisplayString() => DirectLink?.Active == true ? "UDP Direct (Steam room)" : "SteamRelay";

    /// <inheritdoc />
    public string GetUniqueIdentifier() => SteamId.ToString();

    /// <inheritdoc />
    public IPEndPoint? EndPoint => null; // Steam identifies the player, so there is nothing to throttle by address

    /// <inheritdoc />
    /// <remarks>The host's own game is the one with the host's Steam ID, and is sent to by the loopback channel.</remarks>
    public bool IsLocal { get; }

    public int ActiveDatagramLimit => DirectLink?.Active == true ? UdpMessageFraming.SingleDatagramPayloadLimit : 0;

    /// <inheritdoc />
    public bool RequiresReliability => false;

    /// <inheritdoc />
    public bool RequiresSequencing => false;

    /// <summary>
    /// The largest message this carries in one piece. Large enough that a packet is never cut up on this transport.
    /// </summary>
    public int MaxPacketSize => SteamRelayMessaging.MaxPacketSize;

    /// <inheritdoc />
    public int? Ping => DirectLink?.Ping ?? SteamRelayMessaging.PingTo(SteamId);

    /// <inheritdoc />
    public bool SessionUp => DirectLink?.Active == true || SteamRelayMessaging.SessionUp(SteamId);

    /// <inheritdoc />
    public string DescribeSession() => DirectLink?.Ping is { } ping
        ? $"UDP direct, {ping} ms"
        : SteamRelayMessaging.DescribeSession(SteamId);

    /// <inheritdoc />
    public void RecordSession(string why, int secondsBack) => SteamRelayRecorder.Record(SteamId, why, secondsBack);

    /// <inheritdoc />
    public bool SessionConnected => SteamRelayMessaging.SessionConnected(SteamId);

    /// <inheritdoc />
    public bool RenewSession() {
        if (DirectLink?.FailIfActive("game traffic stalled or lost packets") != true) {
            return SteamRelayMessaging.RenewSession(SteamId, "a player");
        }

        // The guest drives the attempts, so it is told that this path is not worth another one
        Guid request;
        lock (_directGate) {
            _directRefused = true;
            request = _directRequest;
        }
        var refusal = SteamDirectProtocol.WriteRefusal(request);
        SteamRelayMessaging.Send(
            SteamId, refusal, 0, refusal.Length, SteamDirectProtocol.ServerChannel, reliable: true
        );
        return true;
    }

    /// <inheritdoc />
    public event Action<byte[], int>? DataReceivedEvent;

    private readonly object _directGate = new();
    private SteamDirectLink? _directLink;
    private Action? _onFallback;
    private Guid _directRequest;
    private bool _directRefused;
    private bool _closed;

    internal SteamDirectLink? DirectLink => Volatile.Read(ref _directLink);

    internal bool CanOfferDirect {
        get {
            lock (_directGate) return !_closed && !_directRefused && _onFallback != null;
        }
    }

    internal bool DirectRefused {
        get {
            lock (_directGate) return _directRefused && !_closed;
        }
    }

    public SteamRelayTransportClient(ulong steamId) {
        SteamId = steamId;
        IsLocal = SteamManager.IsInitialized && steamId == SteamUser.GetSteamID().m_SteamID;
    }

    internal void AllowDirect(Action onFallback) {
        lock (_directGate) {
            if (!_closed && !IsLocal) _onFallback = onFallback;
        }
    }

    internal SteamDirectLink? GetDirectOffer(Guid request) {
        lock (_directGate) {
            if (_closed || _directRefused || _onFallback == null) return null;
            if (_directRequest != request) {
                // A new request is the guest's next attempt, which the link of the last one does not serve
                _directLink?.Fail("the guest started a new attempt");
                _directRequest = request;
                Volatile.Write(
                    ref _directLink, new SteamDirectLink(Guid.NewGuid(), RaiseDataReceived, _onFallback)
                );
            }
            return _directLink;
        }
    }

    internal void CancelDirect(Guid request) {
        lock (_directGate) {
            if (_directRequest == request) _directLink?.Fail("peer selected Steam relay");
        }
    }

    internal bool CloseDirect() {
        lock (_directGate) {
            _closed = true;
            return _directLink?.Stop() == true;
        }
    }

    /// <inheritdoc/>
    public void Send(byte[] buffer, int offset, int length) {
        SendInternal(buffer, offset, length, reliable: false);
    }

    /// <inheritdoc/>
    public void SendReliable(byte[] buffer, int offset, int length) {
        SendInternal(buffer, offset, length, reliable: true);
    }

    private void SendInternal(byte[] buffer, int offset, int length, bool reliable) {
        if (!SteamManager.IsInitialized) {
            Logger.Warn($"Steam relay: cannot send to {SteamId}, Steam is not running");
            return;
        }

        // The host playing their own game never leaves the machine
        if (SteamId == SteamUser.GetSteamID().m_SteamID) {
            SteamRelayLoopbackChannel.GetOrCreate().SendToClient(buffer, offset, length);
            return;
        }

        // The direct path does not send again what it loses, so reliable data also goes the way that does
        if (DirectLink?.TrySend(buffer, offset, length) == true && !reliable) return;

        SteamRelayMessaging.Send(
            SteamId, buffer, offset, length, SteamRelayMessaging.ServerToClientChannel, reliable
        );
    }

    /// <summary>
    /// Hands data that arrived from this player to whoever is listening.
    /// </summary>
    internal void RaiseDataReceived(byte[] data, int length) {
        DataReceivedEvent?.Invoke(data, length);
    }
}
