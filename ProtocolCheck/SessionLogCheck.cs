using SSMP.Logging;

namespace ProtocolCheck;

internal static class SessionLogCheck {
    internal static void Run() {
        var start = new DateTime(2026, 12, 7, 22, 19, 39);
        Require(SessionLogFiles.FileName(start) == "ssmp-2026-12-07_22-19-39.log", "wrong session log name");

        var folder = Path.Combine(Path.GetTempPath(), "ssmp-session-log-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try {
            var names = new List<string>();
            for (var i = 0; i < 3; i++) {
                using var stream = SessionLogFiles.Create(folder, start);
                names.Add(Path.GetFileName(stream.Name));
            }

            Require(names.Distinct().Count() == 3 && names[0] == SessionLogFiles.FileName(start),
                "starts in the same second should each get their own log");

            var now = new DateTime(2026, 12, 17, 12, 0, 0);
            var old = Path.Combine(folder, names[0]);
            var recent = Path.Combine(folder, names[1]);
            var other = Path.Combine(folder, "notes.log");
            File.WriteAllText(other, "");
            File.SetLastWriteTime(old, now.AddDays(-11));
            File.SetLastWriteTime(recent, now.AddDays(-9));
            File.SetLastWriteTime(Path.Combine(folder, names[2]), now.AddHours(-1));
            File.SetLastWriteTime(other, now.AddDays(-30));

            Require(SessionLogFiles.Prune(folder, 10, now) == 1, "only logs older than ten days should be removed");
            Require(!File.Exists(old) && File.Exists(recent) && File.Exists(other), "pruned the wrong files");

            Require(SessionLogFiles.Prune(folder, 0, now) == 1, "a keep of zero days should still keep the last day");
            Require(!File.Exists(recent) && File.Exists(Path.Combine(folder, names[2])) && File.Exists(other),
                "a keep of zero days pruned the wrong files");
        } finally {
            Directory.Delete(folder, true);
        }

        Console.WriteLine("Session log: one file per start, ten days kept");
    }

    private static void Require(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
}
