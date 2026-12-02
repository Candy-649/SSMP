using System.Net.WebSockets;

namespace MMS.Models.Lobbies;

/// <summary>
/// Game lobby. ConnectionData serves as both identifier and connection info.
/// Steam: ConnectionData = Steam lobby ID. Matchmaking: ConnectionData = IP:Port.
/// </summary>
public class Lobby(
    string connectionData,
    string hostToken,
    string lobbyCode,
    string lobbyName,
    string lobbyType = "matchmaking",
    string? hostLanIp = null,
    bool isPublic = true,
    string? hostDiscoveryToken = null
) {
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(60);
    private volatile PortMapping? _portMapping;
    private volatile bool _removed;

    internal bool IsRemoved => _removed;

    internal void MarkRemoved() => _removed = true;

    /// <summary>Stable connection data used as the lobby identity and storage key.</summary>
    public string ConnectionData { get; } = connectionData;

    /// <summary>Secret token for host authentication.</summary>
    public string HostToken { get; } = hostToken;

    /// <summary>Human-readable 6-character invite code.</summary>
    public string LobbyCode { get; } = lobbyCode;

    /// <summary>Display name of the lobby.</summary>
    public string LobbyName { get; } = lobbyName;

    /// <summary>Lobby type: "steam" or "matchmaking".</summary>
    public string LobbyType { get; } = lobbyType;

    /// <summary>Optional LAN IP for local network discovery.</summary>
    public string? HostLanIp { get; } = hostLanIp;

    /// <summary>Whether the lobby should appear in public browser listings.</summary>
    public bool IsPublic { get; } = isPublic;

    /// <summary>Timestamp of the last heartbeat from the host.</summary>
    public DateTime LastHeartbeat { get; set; } = DateTime.UtcNow;

    /// <summary>True if no heartbeat received in the last 60 seconds.</summary>
    public bool IsDead => IsExpiredAt(DateTime.UtcNow);

    internal bool IsExpiredAt(DateTime now) => now - LastHeartbeat > HeartbeatTimeout;

    internal ReadOnlySpan<char> HostAddress {
        get {
            var address = ConnectionData.AsSpan();
            var separator = address.IndexOf(':');
            return separator < 0 ? address : address[..separator];
        }
    }

    /// <summary>Discovered external port for NAT traversal.</summary>
    public int? ExternalPort {
        get => _portMapping?.Port;
        internal set {
            if (_portMapping?.Port == value) {
                return;
            }

            _portMapping = value is { } port
                ? new PortMapping(port, LobbyType.Equals("matchmaking", StringComparison.OrdinalIgnoreCase) ? $"{HostAddress}:{port}" : ConnectionData)
                : null;
        }
    }

    /// <summary>Token used for UDP port discovery.</summary>
    public string? HostDiscoveryToken { get; } = hostDiscoveryToken;

    /// <summary>Connection data that should be advertised to clients.</summary>
    public string AdvertisedConnectionData => _portMapping?.ConnectionData ?? ConnectionData;

    /// <summary>
    /// WebSocket connection from the host for push notifications.
    /// </summary>
    public WebSocket? HostWebSocket { get; set; }

    private sealed record PortMapping(int Port, string ConnectionData);
}
