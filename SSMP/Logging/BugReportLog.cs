using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SSMP.Logging;

internal static class BugReportLog {
    internal const int Capacity = 24;

    private static readonly Queue<string> Entries = new(Capacity);
    private static readonly object Sync = new();

    private static readonly (string Prefix, string Summary)[] Summaries = [
        ("Failed to connect due to SocketException:", "Socket error during connection"),
        ("Failed to connect due to IOException:", "I/O error during connection"),
        ("Unexpected error during connection:", "Unexpected connection error"),
        ("Error processing incoming packet:", "Incoming packet failed"),
        ("DTLS handshake timed out ", "DTLS handshake timed out"),
        ("DTLS handshake failed with exception:", "DTLS handshake failed"),
        ("MmsClient: matchmaking join failed - ", "Matchmaking join failed"),
        ("MmsJoinCoordinator: Failed to parse start punch payload:", "Invalid hole punch response"),
        ("Steam relay: the session with the host failed:", "Steam host session failed"),
        ("Steam relay: the session with ", "Steam peer session failed"),
        ("Could not start hosting on port ", "Could not start hosting"),
        ("Could not update the two-player save:", "Could not update the co-op save"),
        ("Could not finish an action of the two-player save in the menu:", "Co-op save menu action failed"),
        ("Could not report the start of boss room ", "Boss room start could not be reported"),
    ];

    private static readonly Regex Component = new(@"\A[A-Za-z_][A-Za-z0-9_.]{0,55}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ExceptionType = new(
        @"(?m)(?:^|: )(?:System\.(?:IO\.|Net\.Sockets\.|Threading\.Tasks\.)?|UnityEngine\.)(ArgumentException|ArgumentNullException|FileNotFoundException|IOException|InvalidOperationException|MissingMethodException|NullReferenceException|ObjectDisposedException|OperationCanceledException|SocketException|TaskCanceledException|TimeoutException|TypeLoadException|UnityException)(?=[:\r\n]|\z)",
        RegexOptions.CultureInvariant
    );

    internal static void RecordInfo(string timestamp, string origin, string message) {
        var summary = message switch {
            "DTLS connection timed out" => "DTLS connection timed out",
            "Connection to server timed out, moving to main menu" => "Server connection timed out",
            _ => null
        };
        if (summary != null) Enqueue(timestamp, origin, "INFO", summary);
    }

    internal static void Record(bool error, string timestamp, string origin, string message) {
        var summary = error ? "Error" : "Warning";
        foreach (var (prefix, description) in Summaries) {
            if (message.StartsWith(prefix, StringComparison.Ordinal)) {
                summary = description;
                break;
            }
        }

        var type = ExceptionType.Match(message, 0, System.Math.Min(message.Length, 512));
        var detail = type.Success ? $" ({type.Groups[1].Value})" : "";
        Enqueue(timestamp, origin, error ? "ERROR" : "WARN", summary + detail);
    }

    private static void Enqueue(string timestamp, string origin, string severity, string summary) {
        var source = Component.IsMatch(origin) ? origin : "SSMP";
        var entry = $"{timestamp} {severity} {source}: {summary}";
        lock (Sync) {
            if (Entries.Count == Capacity) Entries.Dequeue();
            Entries.Enqueue(entry);
        }
    }

    internal static string[] Snapshot() {
        lock (Sync) {
            return Entries.ToArray();
        }
    }
}
