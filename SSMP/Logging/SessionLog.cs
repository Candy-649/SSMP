using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Logging;

namespace SSMP.Logging;

internal sealed class SessionLog : ILogListener {
    private const string UnitySourceName = "Unity Log";
    private const int FlushIntervalMs = 1000;

    private const LogLevel WrittenLevels = LogLevel.Fatal | LogLevel.Error | LogLevel.Warning | LogLevel.Message | LogLevel.Info;
    private const LogLevel WrittenUnityLevels = LogLevel.Fatal | LogLevel.Error | LogLevel.Warning;

    internal static SessionLog? Current { get; private set; }

    internal string Path { get; }

    private readonly StreamWriter _writer;
    private readonly Queue<string> _pending = new();
    private readonly object _sync = new();
    private readonly AutoResetEvent _signal = new(false);
    private volatile bool _closing;

    private SessionLog(FileStream stream) {
        Path = stream.Name;
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
        new Thread(Run) { IsBackground = true, Name = "SSMP session log" }.Start();
    }

    internal static void Start(int keepDays) {
        if (Current != null) return;

        var folder = System.IO.Path.Combine(Paths.BepInExRootPath, SessionLogFiles.FolderName);
        try {
            Directory.CreateDirectory(folder);
            var removed = SessionLogFiles.Prune(folder, keepDays, DateTime.Now);

            var log = new SessionLog(SessionLogFiles.Create(folder, DateTime.Now));
            BepInEx.Logging.Logger.Listeners.Add(log);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => log.Dispose();
            Current = log;

            Logger.Info($"Session log: {log.Path} (keeping {System.Math.Max(1, keepDays)} days, removed {removed} older)");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Logger.Warn($"Could not start the session log in {folder}: {e.Message}");
        }
    }

    public void LogEvent(object sender, LogEventArgs eventArgs) {
        if (_closing) return;

        var levels = eventArgs.Source?.SourceName == UnitySourceName ? WrittenUnityLevels : WrittenLevels;
        if ((eventArgs.Level & levels) == 0) return;

        var line = eventArgs.ToString();
        lock (_sync) {
            _pending.Enqueue(line);
        }

        _signal.Set();
    }

    internal void CopyTo(string destination) {
        lock (_writer) {
            if (!_closing) Drain();
        }

        using var source = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = new FileStream(destination, FileMode.Create, FileAccess.Write);
        source.CopyTo(target);
    }

    private void Run() {
        while (!_closing) {
            _signal.WaitOne(FlushIntervalMs);
            lock (_writer) {
                if (_closing) return;
                Drain();
            }
        }
    }

    private void Drain() {
        try {
            while (true) {
                string line;
                lock (_sync) {
                    if (_pending.Count == 0) break;
                    line = _pending.Dequeue();
                }

                _writer.WriteLine(line);
            }

            _writer.Flush();
        } catch (Exception e) when (e is IOException or ObjectDisposedException) {
        }
    }

    public void Dispose() {
        lock (_writer) {
            if (_closing) return;
            _closing = true;
            Drain();
            _writer.Dispose();
        }

        BepInEx.Logging.Logger.Listeners.Remove(this);
        _signal.Set();
    }
}
