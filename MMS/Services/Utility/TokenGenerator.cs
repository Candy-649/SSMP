using System.Security.Cryptography;

namespace MMS.Services.Utility;

/// <summary>
/// Generates random tokens and lobby codes using a cryptographically secure RNG.
/// </summary>
internal static class TokenGenerator {
    
    /// <summary>Characters used for host authentication tokens (lowercase alphanumeric).</summary>
    private const string TokenChars = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>Characters used for lobby codes (uppercase alphanumeric).</summary>
    private const string LobbyCodeChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    /// <summary>Fixed length of all generated lobby codes.</summary>
    private const int LobbyCodeLength = 6;

    /// <summary>
    /// Generates a random URL-safe token of the requested length.
    /// Characters are drawn from lowercase alphanumerics (<c>a-z0-9</c>).
    /// </summary>
    /// <param name="length">Number of characters in the returned token.</param>
    /// <returns>A random lowercase alphanumeric string of <paramref name="length"/> characters.</returns>
    public static string GenerateToken(int length) =>
        RandomNumberGenerator.GetString(TokenChars, length);

    /// <summary>
    /// Generates a random <see cref="LobbyCodeLength"/>-character lobby code.
    /// Characters are drawn from uppercase alphanumerics (<c>A-Z0-9</c>).
    /// </summary>
    public static string GenerateLobbyCode() =>
        RandomNumberGenerator.GetString(LobbyCodeChars, LobbyCodeLength);
}
