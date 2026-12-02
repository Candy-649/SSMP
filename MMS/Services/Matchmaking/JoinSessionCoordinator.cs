using System.Net.WebSockets;
using MMS.Models;
using MMS.Models.Lobbies;
using MMS.Models.Matchmaking;
using MMS.Services.Lobbies;
using MMS.Services.Utility;

namespace MMS.Services.Matchmaking;

/// <summary>
/// Coordinates join-session lifecycle, discovery routing, and NAT punch orchestration.
/// </summary>
public sealed class JoinSessionCoordinator {
    /// <summary>
    /// Thread-safe in-memory store for active join sessions and discovery tokens.
    /// </summary>
    private readonly JoinSessionStore _store;

    /// <summary>
    /// Service for sending WebSocket and HTTP messages to clients and hosts.
    /// </summary>
    private readonly JoinSessionMessenger _messenger;

    /// <summary>
    /// Service for managing lobby state and metadata.
    /// </summary>
    private readonly LobbyService _lobbyService;

    /// <summary>
    /// Logger instance for this coordinator.
    /// </summary>
    private readonly ILogger<JoinSessionCoordinator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="JoinSessionCoordinator"/> class.
    /// </summary>
    /// <param name="store">Thread-safe in-memory store for active join sessions.</param>
    /// <param name="messenger">Service for sending session-related messages.</param>
    /// <param name="lobbyService">Service for managing lobby state.</param>
    /// <param name="logger">Logger instance for this coordinator.</param>
    public JoinSessionCoordinator(
        JoinSessionStore store,
        JoinSessionMessenger messenger,
        LobbyService lobbyService,
        ILogger<JoinSessionCoordinator> logger
    ) {
        _store = store;
        _messenger = messenger;
        _lobbyService = lobbyService;
        _logger = logger;
    }

    /// <summary>
    /// Allocates a new join session for a client attempting to connect to <paramref name="lobby"/>.
    /// </summary>
    /// <param name="lobby">The target lobby. Steam lobbies are rejected immediately.</param>
    /// <param name="clientIp">The joining client's IP address, used later for punch coordination.</param>
    /// <returns>
    /// The new <see cref="JoinSession"/>, or <see langword="null"/> for Steam lobbies
    /// </returns>
    public JoinSession? CreateJoinSession(Lobby lobby, string clientIp) {
        if (lobby.LobbyType.Equals("steam", StringComparison.OrdinalIgnoreCase) || lobby.IsRemoved || lobby.IsDead)
            return null;

        var session = new JoinSession {
            JoinId = TokenGenerator.GenerateToken(32),
            Lobby = lobby,
            LobbyConnectionData = lobby.ConnectionData,
            ClientIp = clientIp,
            ClientDiscoveryToken = TokenGenerator.GenerateToken(32)
        };

        _store.Add(session);
        _store.UpsertDiscoveryToken(
            session.ClientDiscoveryToken,
            new DiscoveryTokenMetadata { JoinId = session.JoinId }
        );

        RegisterHostDiscoveryTokenIfAbsent(lobby);
        if (lobby.IsRemoved) {
            CleanupJoinSession(session);
            if (lobby.HostDiscoveryToken is { } token)
                _store.RemoveDiscoveryToken(token);
            return null;
        }

        return session;
    }

    /// <summary>
    /// Returns an active, non-expired session by its identifier.
    /// Expired sessions are cleaned up upon access.
    /// </summary>
    /// <param name="joinId">The join session identifier.</param>
    /// <returns>The session, or <see langword="null"/> if not found or expired.</returns>
    public JoinSession? GetJoinSession(string joinId) {
        if (!_store.TryGet(joinId, out var session) || session == null)
            return null;

        if (session.ExpiresAtUtc >= DateTime.UtcNow && session.Lobby?.IsRemoved != true)
            return session;

        CleanupJoinSession(session);
        return null;
    }

    /// <summary>
    /// Associates a WebSocket with an existing session so the server can push events to the client.
    /// </summary>
    /// <param name="joinId">The join session identifier.</param>
    /// <param name="webSocket">The client's WebSocket connection.</param>
    /// <returns><see langword="true"/> if the session was found and the socket was attached.</returns>
    public bool AttachJoinWebSocket(string joinId, WebSocket webSocket) {
        var session = GetJoinSession(joinId);
        if (session == null) return false;

        session.ClientWebSocket = webSocket;
        return true;
    }

    /// <summary>
    /// Records the externally observed UDP port for a discovery token and advances the punch flow.
    /// </summary>
    /// <remarks>
    /// The token determines whether this is a host or client port discovery event and
    /// dispatches to the appropriate handler.
    /// </remarks>
    /// <param name="token">The discovery token included in the UDP packet.</param>
    /// <param name="port">The external port observed by the server.</param>
    /// <param name="cancellationToken">Propagates notification that the operation should be cancelled.</param>
    public async Task SetDiscoveredPortAsync(string token, int port, CancellationToken cancellationToken = default) {
        if (!_store.TryGetDiscoveryMetadata(token, out var metadata))
            return;

        if (metadata.HostConnectionData is { } connectionData) {
            var lobby = _lobbyService.GetLobby(connectionData);
            if (lobby?.HostDiscoveryToken == token && _store.TrySetDiscoveredPort(token, port)) {
                await HandleHostPortDiscoveredAsync(lobby, port, cancellationToken);
            }
        } else if (metadata.JoinId is { } joinId && GetJoinSession(joinId) is { } session &&
                   session.ClientDiscoveryToken == token && _store.TrySetDiscoveredPort(token, port)) {
            await HandleClientPortDiscoveredAsync(session, port, cancellationToken);
        }
    }

    /// <summary>
    /// Validates that a client discovery packet arrived from the same IP address that created the join session.
    /// Host discovery packets are ignored by this check.
    /// </summary>
    /// <param name="token">The discovery token included in the UDP packet.</param>
    /// <param name="clientIp">The IP address observed for the UDP packet.</param>
    /// <param name="cancellationToken">Propagates notification that the operation should be cancelled.</param>
    /// <returns>
    /// <see langword="true"/> when discovery processing may continue; otherwise <see langword="false"/>.
    /// </returns>
    public async Task<bool> ValidateDiscoveredClientIpAsync(
        string token,
        string clientIp,
        CancellationToken cancellationToken = default
    ) {
        if (!_store.TryGetDiscoveryMetadata(token, out var metadata))
            return false;

        if (metadata.JoinId == null)
            return true;

        var session = GetJoinSession(metadata.JoinId);
        if (session == null)
            return false;

        if (string.Equals(session.ClientIp, clientIp, StringComparison.Ordinal))
            return true;

        _logger.LogWarning(
            "Client path mismatch for join {JoinId}: HTTPS join used {JoinIp}, UDP discovery used {DiscoveryIp}",
            metadata.JoinId,
            session.ClientIp,
            clientIp
        );
        await FailJoinSessionAsync(metadata.JoinId, "client_path_mismatch", cancellationToken);
        return false;
    }

    /// <summary>
    /// Returns the externally observed UDP port for a discovery token, or
    /// <see langword="null"/> if the port has not yet been recorded.
    /// </summary>
    /// <param name="token">The discovery token to query.</param>
    public int? GetDiscoveredPort(string token) {
        if (!_store.TryGetDiscoveryMetadata(token, out var metadata)) return null;

        if (metadata.HostConnectionData is { } key && _lobbyService.GetLobby(key)?.HostDiscoveryToken != token)
            return null;
        if (metadata.JoinId is { } joinId && GetJoinSession(joinId)?.ClientDiscoveryToken != token)
            return null;

        return metadata.DiscoveredPort;
    }

    /// <summary>
    /// Sends the <c>begin_client_mapping</c> message to the client identified by <paramref name="joinId"/>.
    /// </summary>
    /// <param name="joinId">The join session identifier.</param>
    /// <param name="cancellationToken">Propagates notification that the operation should be cancelled.</param>
    public Task SendBeginClientMappingAsync(string joinId, CancellationToken cancellationToken) {
        var session = GetJoinSession(joinId);
        return session == null
            ? Task.CompletedTask
            : JoinSessionMessenger.SendBeginClientMappingAsync(session, cancellationToken);
    }

    /// <summary>
    /// Asks the host to refresh its NAT mapping for the given join session.
    /// </summary>
    /// <param name="joinId">The join session identifier used to locate the lobby.</param>
    /// <param name="cancellationToken">Propagates notification that the operation should be cancelled.</param>
    /// <returns>
    /// <see langword="true"/> if the refresh message was dispatched successfully.
    /// </returns>
    public async Task<bool> SendHostRefreshRequestAsync(string joinId, CancellationToken cancellationToken) {
        var session = GetJoinSession(joinId);
        return session != null &&
               await _messenger.SendHostRefreshRequestAsync(
                   joinId, session.LobbyConnectionData, cancellationToken, session.Lobby
               );
    }

    /// <summary>
    /// Fails a join session: notifies both the client and the host, then cleans up the session.
    /// </summary>
    /// <param name="joinId">The join session identifier.</param>
    /// <param name="reason">A short machine-readable failure reason (e.g. <c>"host_unreachable"</c>).</param>
    /// <param name="cancellationToken">Propagates notification that the operation should be cancelled.</param>
    public async Task FailJoinSessionAsync(
        string joinId,
        string reason,
        CancellationToken cancellationToken = default
    ) {
        var session = GetJoinSession(joinId);
        if (session == null) return;

        try {
            await JoinSessionMessenger.SendJoinFailedToClientAsync(session, reason, cancellationToken);
        } catch (Exception ex) when (IsSocketSendFailure(ex)) {
            _logger.LogDebug(ex, "Failed to notify join client for {JoinId}", joinId);
        }

        try {
            await _messenger.SendJoinFailedToHostAsync(
                session.LobbyConnectionData, joinId, reason, cancellationToken, session.Lobby
            );
        } catch (Exception ex) when (IsSocketSendFailure(ex)) {
            _logger.LogDebug(ex, "Failed to notify host about join failure for {JoinId}", joinId);
        }

        CleanupJoinSession(session);
    }

    /// <summary>
    /// Removes all sessions that have passed their expiry time and purges stale discovery tokens.
    /// </summary>
    /// <remarks>
    /// Discovery tokens are considered stale after 2 minutes, giving them a longer
    /// grace period than sessions to handle timing edge cases.
    /// </remarks>
    /// <returns>The number of expired sessions removed during this call.</returns>
    public int CleanupExpiredSessions() {
        var now = DateTime.UtcNow;
        var removed = 0;

        foreach (var joinId in _store.GetExpiredJoinIds(now)) {
            if (_store.TryGet(joinId, out var session) && session != null && session.ExpiresAtUtc < now &&
                CleanupJoinSession(session)) {
                removed++;
            }
        }

        foreach (var token in _store.GetExpiredDiscoveryTokens(now.AddMinutes(-2)))
            _store.RemoveDiscoveryToken(token);

        return removed;
    }

    /// <summary>
    /// Removes all sessions belonging to <paramref name="lobby"/> and its host discovery token.
    /// Called when a lobby is closed or evicted.
    /// </summary>
    /// <param name="lobby">The lobby being removed.</param>
    public void CleanupSessionsForLobby(Lobby lobby) {
        foreach (var session in SessionsForLobby(lobby))
            CleanupJoinSession(session);

        if (!string.IsNullOrEmpty(lobby.HostDiscoveryToken))
            _store.RemoveDiscoveryToken(lobby.HostDiscoveryToken);
    }

    private IEnumerable<JoinSession> SessionsForLobby(Lobby lobby) {
        foreach (var joinId in _store.GetJoinIdsForLobby(lobby.ConnectionData)) {
            if (_store.TryGet(joinId, out var session) && session?.Lobby == lobby) {
                yield return session;
            }
        }
    }

    /// <summary>
    /// Registers the host discovery token for a lobby if it is not already tracked.
    /// This ensures the server can correlate the host's UDP packet with the correct lobby.
    /// </summary>
    private void RegisterHostDiscoveryTokenIfAbsent(Lobby lobby) {
        if (lobby.HostDiscoveryToken == null)
            return;

        _store.RegisterDiscoveryToken(
            lobby.HostDiscoveryToken,
            new DiscoveryTokenMetadata { HostConnectionData = lobby.ConnectionData }
        );
    }

    /// <summary>
    /// Handles a UDP port discovery event originating from the host side.
    /// Records the host's external port and attempts to advance any pending client sessions.
    /// </summary>
    private async Task HandleHostPortDiscoveredAsync(
        Lobby lobby,
        int port,
        CancellationToken cancellationToken
    ) {
        lobby.ExternalPort = port;

        var pending = SessionsForLobby(lobby).ToArray();
        foreach (var session in pending) {
            session.AwaitingHostRefresh = false;
        }

        await JoinSessionMessenger.SendHostMappingReceivedAsync(lobby, port, cancellationToken);
        foreach (var session in pending) {
            await TryStartJoinSessionAsync(session, cancellationToken);
        }
    }

    /// <summary>
    /// Handles a UDP port discovery event originating from the client side.
    /// Records the client's external port, requests a host refresh, and attempts to start punching.
    /// </summary>
    private async Task HandleClientPortDiscoveredAsync(
        JoinSession session,
        int port,
        CancellationToken cancellationToken
    ) {
        var joinId = session.JoinId;
        session.ClientExternalPort = port;
        session.AwaitingHostRefresh = true;
        await JoinSessionMessenger.SendClientMappingReceivedAsync(session, port, cancellationToken);

        var hostRefreshed = await _messenger.SendHostRefreshRequestAsync(
            joinId,
            session.LobbyConnectionData,
            cancellationToken,
            session.Lobby
        );

        if (!hostRefreshed) {
            await FailJoinSessionAsync(joinId, "host_unreachable", cancellationToken);
            return;
        }

        await TryStartJoinSessionAsync(session, cancellationToken);
    }

    /// <summary>
    /// Attempts to issue synchronized <c>start_punch</c> messages to both sides.
    /// </summary>
    /// <remarks>
    /// The host is notified first so a late host disconnect cannot leave the client punching alone.
    /// Any socket failure while dispatching the pair is converted into a join failure.
    /// </remarks>
    private async Task TryStartJoinSessionAsync(JoinSession session, CancellationToken cancellationToken) {
        var joinId = session.JoinId;
        if (GetJoinSession(joinId) != session || session.ClientExternalPort is not { } clientPort) return;

        if (session.AwaitingHostRefresh) return;

        var lobby = _lobbyService.GetLobby(session.LobbyConnectionData);
        if (lobby == null || lobby != session.Lobby) {
            await FailJoinSessionAsync(joinId, "lobby_closed", cancellationToken);
            return;
        }

        if (lobby.HostWebSocket is not { State: WebSocketState.Open }) {
            await FailJoinSessionAsync(joinId, "host_unreachable", cancellationToken);
            return;
        }

        if (session.ClientWebSocket is not { State: WebSocketState.Open }) {
            await FailJoinSessionAsync(joinId, "client_disconnected", cancellationToken);
            return;
        }

        // Host port is not yet known so we wait for the next host discovery event.
        if (lobby.ExternalPort is not { } hostPort) return;

        var hostIp = lobby.HostAddress.ToString();
        var serverTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var startTimeMs = serverTimeMs + MatchmakingProtocol.PunchTimingOffsetMs;

        try {
            var hostSent = await JoinSessionMessenger.SendStartPunchToHostAsync(
                lobby,
                joinId,
                session.ClientIp,
                clientPort,
                hostPort,
                startTimeMs,
                cancellationToken,
                serverTimeMs
            );
            if (!hostSent) {
                await FailJoinSessionAsync(joinId, "host_unreachable", cancellationToken);
                return;
            }

            if (lobby.IsRemoved) {
                CleanupJoinSession(session);
                return;
            }

            var clientSent = await JoinSessionMessenger.SendStartPunchToClientAsync(
                session,
                hostPort,
                hostIp,
                startTimeMs,
                cancellationToken,
                serverTimeMs
            );
            if (!clientSent) {
                await FailJoinSessionAsync(joinId, "client_disconnected", cancellationToken);
                return;
            }
        } catch (Exception ex) when (IsSocketSendFailure(ex)) {
            _logger.LogDebug(ex, "Failed to dispatch start_punch for join {JoinId}", joinId);
            await FailJoinSessionAsync(joinId, "host_unreachable", cancellationToken);
            return;
        }

        CleanupJoinSession(session);
    }

    /// <summary>
    /// Removes a session and its client discovery token from the store,
    /// then performs a best-effort close of the client WebSocket.
    /// </summary>
    private bool CleanupJoinSession(JoinSession session) {
        if (!_store.Remove(session)) return false;

        _store.RemoveDiscoveryToken(session.ClientDiscoveryToken);

        if (session.ClientWebSocket is { State: WebSocketState.Open } ws)
            _ = CloseJoinSocketAsync(ws, session.JoinId);
        return true;
    }

    /// <summary>
    /// Attempts a graceful close of the client rendezvous socket using a bounded timeout.
    /// </summary>
    /// <param name="webSocket">The client WebSocket to close.</param>
    /// <param name="joinId">Join identifier used for debug logging.</param>
    private async Task CloseJoinSocketAsync(WebSocket webSocket, string joinId) {
        try {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "join complete", timeoutCts.Token);
        } catch (Exception ex) when (IsSocketSendFailure(ex) || ex is OperationCanceledException) {
            _logger.LogDebug(ex, "Failed to close client join WebSocket for join {JoinId}", joinId);
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> for exceptions that commonly mean the peer disappeared during send/close.
    /// </summary>
    /// <param name="ex">The exception raised by a socket operation.</param>
    private static bool IsSocketSendFailure(Exception ex) =>
        ex is WebSocketException or ObjectDisposedException;
}
