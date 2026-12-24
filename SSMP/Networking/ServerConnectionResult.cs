namespace SSMP.Networking;

/// <summary>
/// Enumeration of connection result values.
/// </summary>
internal enum ServerConnectionResult {
    /// <summary>
    /// The client was accepted.
    /// </summary>
    Accepted = 0,
    /// <summary>
    /// The client is using different addons to the server, which only a host of a build that still loaded addons
    /// answers: this one reads it from such a host, to tell its player that the host runs an older version.
    /// </summary>
    InvalidAddons,
    /// <summary>
    /// The client was rejected for other reasons.
    /// </summary>
    RejectedOther
}
