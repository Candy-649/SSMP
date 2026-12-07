using System;
using System.Globalization;
using System.IO;

namespace SSMP.Logging;

internal static class SessionLogFiles {
    internal const string FolderName = "SSMP-logs";
    internal const int DefaultKeepDays = 10;

    private const string Prefix = "ssmp-";
    private const string Extension = ".log";

    internal static string FileName(DateTime start, int attempt = 0) {
        var stamp = start.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        return attempt == 0 ? $"{Prefix}{stamp}{Extension}" : $"{Prefix}{stamp}-{attempt + 1}{Extension}";
    }

    internal static int Prune(string folder, int keepDays, DateTime now) {
        var cutoff = now.AddDays(-System.Math.Max(1, keepDays));
        var removed = 0;
        foreach (var file in Directory.GetFiles(folder, Prefix + "*" + Extension)) {
            try {
                if (File.GetLastWriteTime(file) >= cutoff) continue;
                File.Delete(file);
                removed++;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            }
        }

        return removed;
    }

    internal static FileStream Create(string folder, DateTime start) {
        for (var attempt = 0; ; attempt++) {
            var path = Path.Combine(folder, FileName(start, attempt));
            try {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            } catch (IOException) when (attempt < 20 && File.Exists(path)) {
            }
        }
    }
}
