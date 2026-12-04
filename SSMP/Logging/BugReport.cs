using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SSMP.Logging;

internal sealed class BugReport {
    internal const int MaxUrlLength = 1900;
    private const string IssueUrl = "https://github.com/JadeWithinInk/SSMP/issues/new";
    private static readonly Regex SceneName = new(@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);

    private readonly string[] _context, _events;

    internal BugReport(string mod, string? game, string connection, string? scene, string? previousScene, string[] events) {
        var context = new List<string> {
            $"SSMP: {VersionText(mod)}   Silksong: {VersionText(game)}",
            $"Connection: {connection}",
            $"Scene: {SafeScene(scene)}"
        };
        if (previousScene != null && previousScene != scene) context.Add($"Last gameplay scene: {SafeScene(previousScene)}");
        _context = context.ToArray();
        _events = events.Length == 0 ? ["No recent SSMP diagnostic events."] : events;
    }

    internal IEnumerable<string> Lines => _context.Concat(_events);

    internal string Text => string.Join("\n", Lines);

    internal string CreateIssueUrl(bool chinese, bool includeDiagnostics) {
        const string title = "[Bug] ";
        var form = chinese
            ? "### 发生了什么\n\n\n### 如何复现\n\n\n### 预期结果\n\n"
            : "### What happened?\n\n\n### Steps to reproduce\n\n\n### Expected result\n\n";
        var prefix = $"{IssueUrl}?title={Uri.EscapeDataString(title)}&body=";
        var url = prefix + Uri.EscapeDataString(form);
        if (!includeDiagnostics) return url;

        var heading = chinese ? "SSMP 诊断" : "SSMP diagnostics";
        var details = $"<details>\n<summary>{heading}</summary>\n\n";
        for (var count = _events.Length; count >= 0; count--) {
            var lines = _context.Concat(_events.Skip(_events.Length - count)).Select(line => $"    {line}");
            var omitted = count == _events.Length ? "" : chinese
                ? "\n\n更早的记录可从游戏中复制或导出。"
                : "\n\nOlder entries can be copied or exported from the game.";
            var body = $"{form}\n{details}{string.Join("\n", lines)}{omitted}\n\n</details>";
            var candidate = prefix + Uri.EscapeDataString(body);
            if (candidate.Length <= MaxUrlLength) return candidate;
        }

        return url;
    }

    private static string VersionText(string? value) => Version.TryParse(value, out var version) ? version.ToString() : "Unknown";

    private static string SafeScene(string? scene) => scene != null && SceneName.IsMatch(scene) ? scene : "Unknown";
}
