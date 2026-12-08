using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

internal partial class CoopSave {
    private readonly Dictionary<int, Queue<Action>> _unifiedWrites = new();
    private readonly HashSet<int> _clearingUnifiedSlots = new();
    private readonly Dictionary<string, UnifiedSlotWrites> _slotWrites = new(StringComparer.Ordinal);
    private byte[]? _unifiedExplicitWrite;
    private byte[]? _unifiedSteelRetire;
    private int _unifiedNativeSaves;
    [ThreadStatic] private static UnifiedSlotWrites.Ticket? _encodingTicket;

    private UnifiedSlotWrites WritesFor(int slot) {
        var key = GetSlotKey(slot);
        if (!_slotWrites.TryGetValue(key, out var writes)) _slotWrites[key] = writes = new UnifiedSlotWrites();
        return writes;
    }

    private static void WithSlotTicket(UnifiedSlotWrites.Ticket? ticket, Action action) {
        var previous = _encodingTicket;
        _encodingTicket = ticket;
        try {
            action();
        } finally {
            _encodingTicket = previous;
        }
    }

    private static void TrackSlotSerialization(
        Action<Action<TaskCompletionSource<string>>, Action<bool, string>> orig,
        Action<TaskCompletionSource<string>> work, Action<bool, string> serialized) {
        var ticket = _encodingTicket;
        if (ticket == null) orig(work, serialized);
        else orig(work, (ok, json) => WithSlotTicket(ticket, () => serialized(ok, json)));
    }

    private void TrackNativeSlotSave(int slot, Action<Action<bool>> save, Action<bool> callback) {
        if (GetMarker(slot) == null) {
            save(callback);
            return;
        }
        var ticket = WritesFor(slot).Issue();
        Interlocked.Increment(ref _unifiedNativeSaves);
        var pending = 1;
        void Complete() {
            if (Interlocked.Exchange(ref pending, 0) == 1) Interlocked.Decrement(ref _unifiedNativeSaves);
        }
        try {
            WithSlotTicket(ticket, () => save(ok => {
                Complete();
                callback?.Invoke(ok);
            }));
        } catch {
            Complete();
            throw;
        }
    }

    private bool HasPendingNativeSave(int slot) => Volatile.Read(ref _unifiedNativeSaves) != 0 ||
        Volatile.Read(ref _pendingSaveEncodings) != 0 || _unifiedWrites.ContainsKey(slot);

    private JObject CaptureUnifiedGame(global::GameManager gm, int slot) {
        if (HasPendingNativeSave(slot)) throw new InvalidOperationException(
            SSMP.Util.Lang.Pick("A save is in progress. Try again.", "正在保存，请稍后重试。"));
        if (QuickIsHost) WritesFor(slot).Capture();
        gm.SaveLevelState();
        return JObject.Parse(SaveDataUtility.SerializeSaveData(gm.CreateSaveGameData(slot), null));
    }

    private string? _unifiedCachedPath;
    private (long Written, long Size) _unifiedCachedStamp;
    private JObject? _unifiedCachedDocument;
    private QuickSaveRecord? _unifiedCachedAnchor;
    private bool _unifiedAnchorRead;

    private static readonly System.Reflection.FieldInfo? SlotSubsystem = typeof(DesktopPlatform).GetField("onlineSubsystem", InstanceFlags);
    private readonly Dictionary<string, (byte[] Bytes, long Ticks)> _platformSlots = new(StringComparer.Ordinal);
    private bool UsesOnlineSlotStore => Platform.Current is DesktopPlatform desktop &&
        SlotSubsystem?.GetValue(desktop) is DesktopOnlineSubsystem { HandlesGameSaves: true };

    private void TrackPlatformRead(Action<DesktopPlatform, int, Action<byte[]>> orig, DesktopPlatform platform,
        int slot, Action<byte[]> callback) {
        if (!UsesOnlineSlotStore) {
            orig(platform, slot, callback);
            return;
        }
        var key = GetSlotKey(slot);
        orig(platform, slot, bytes => {
            if (bytes == null || bytes.Length == 0) _platformSlots.Remove(key);
            else if (!_platformSlots.TryGetValue(key, out var cached) || !bytes.SequenceEqual(cached.Bytes))
                _platformSlots[key] = (bytes, DateTime.UtcNow.Ticks);
            callback?.Invoke(bytes!);
        });
    }

    private (long Written, long Size) GetUnifiedStamp(int slot) {
        if (UsesOnlineSlotStore) {
            return _platformSlots.TryGetValue(GetSlotKey(slot), out var cached) ? (cached.Ticks, cached.Bytes.Length) : default;
        }
        if (GetSaveFilePath(slot) is not { } path) return default;
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : default;
    }

    private JObject? ReadSlotDocument(int slot) {
        if (slot <= 0) return null;
        var online = UsesOnlineSlotStore;
        var path = online ? GetSlotKey(slot) : GetSaveFilePath(slot);
        if (path == null) return null;
        var stamp = GetUnifiedStamp(slot);
        if (stamp.Size == 0) return null;
        if (path == _unifiedCachedPath && _unifiedCachedStamp == stamp) return _unifiedCachedDocument;
        var document = DecodeSlot(online ? _platformSlots[path].Bytes : File.ReadAllBytes(path));
        _unifiedCachedPath = path;
        _unifiedCachedStamp = stamp;
        _unifiedCachedDocument = document;
        _unifiedAnchorRead = false;
        return document;
    }

    private static JObject DecodeSlot(byte[] bytes) {
        var doc = JObject.Parse(global::GameManager.instance.GetJsonForSaveBytes(bytes));
        if (doc["playerData"] is not JObject || doc["sceneData"] is not JObject)
            throw new InvalidDataException("Incomplete native save slot");
        return doc;
    }

    private static byte[] EncodeSlot(JObject doc) =>
        global::GameManager.instance.GetBytesForSaveJson(doc.ToString(Formatting.None));

    private JObject? ReadUnifiedGame(int slot) {
        if (ReadSlotDocument(slot) is not { } doc || (bool?) UnifiedSlotDocument.Extension(doc)?["retired"] == true) return null;
        return UnifiedSlotDocument.Game(doc);
    }

    private JObject? TryReadUnifiedProgress(int slot, long generation) {
        if (generation <= 0 || ReadSlotDocument(slot) is not { } doc ||
            (long?) UnifiedSlotDocument.Extension(doc)?["generation"] != generation) return null;
        return UnifiedSlotDocument.Game(doc);
    }

    private QuickSaveRecord? ReadUnifiedAnchor(int slot) {
        var doc = ReadSlotDocument(slot);
        if (doc == null) return null;
        if (!_unifiedAnchorRead) {
            _unifiedCachedAnchor = UnifiedSlotDocument.ReadAnchor(doc);
            _unifiedAnchorRead = true;
        }
        return _unifiedCachedAnchor;
    }

    private void MarkUnifiedCheckpoint() {
        if (_sessionSlot > 0 && QuickSlot == _sessionSlot && GetCurrentMarker() != null)
            WritesFor(_sessionSlot).Checkpoint();
    }

    private void RememberUnifiedGeneration(int slot, long generation) {
        if (slot <= 0 || generation <= 0) return;
        WritesFor(slot).Join(generation);
    }

    private void CommitUnifiedSave(int slot, QuickSaveRecord record, Action<bool> done) =>
        CommitUnifiedSave(slot, record, done, migration: false);

    private void CommitUnifiedSave(int slot, QuickSaveRecord record, Action<bool> done, bool migration) {
        var writes = WritesFor(slot);
        if (BlockSteelWrite(slot) || HasPendingNativeSave(slot) || !migration && !writes.CaptureIsCurrent) {
            done(false);
            return;
        }
        var host = DecodeAnchor(record, LocalKey);
        if (host.Slot != slot) throw new InvalidDataException("Host save slot changed");
        foreach (var player in record.Players.Keys.Where(k => k != LocalKey)) DecodeAnchor(record, player);
        var game = UnifiedSlotDocument.Game(host.Game!);
        UnifiedSlotDocument.PutAnchor(game, record);
        WriteExplicitSlot(slot, game, false, success => {
            if (success) writes.Join(0);
            done(success);
        });
    }

    private void InvalidateUnifiedSlot(int slot, Action<bool> done) {
        if (ReadSlotDocument(slot) is not { } stored) {
            ArchiveLegacySlot(slot);
            done(true);
            return;
        }
        var game = UnifiedSlotDocument.Game(stored);
        game[UnifiedSlotDocument.Key] = new JObject { ["version"] = 1, ["generation"] = 0, ["retired"] = true };
        WriteExplicitSlot(slot, game, true, success => {
            if (success) {
                ForgetUnifiedSlot(slot);
                ArchiveLegacySlot(slot);
            }
            done(success);
        });
    }

    private void WriteExplicitSlot(int slot, JObject document, bool retire, Action<bool> done) {
        var bytes = EncodeSlot(document);
        _unifiedExplicitWrite = bytes;
        if (retire) _unifiedSteelRetire = bytes;
        try {
            Platform.Current.WriteSaveSlot(slot, bytes, done);
        } finally {
            _unifiedExplicitWrite = _unifiedSteelRetire = null;
        }
    }

    private void WriteUnifiedJoinedSlot(int slot, SaveGameData merged, long generation, bool recovering,
        Func<bool>? canCreate, Action<bool> done) {
        var document = JObject.Parse(SaveDataUtility.SerializeSaveData(merged, null));
        document[UnifiedSlotDocument.Key] = UnifiedSlotDocument.Stamp(generation);
        void Write(Action<bool> result) => WriteExplicitSlot(slot, document, false, success => {
            if (success) WritesFor(slot).Join(generation);
            result(success);
        });

        if (canCreate == null) {
            Write(done);
            return;
        }

        var platform = Platform.Current;
        bool CanWrite() => ReferenceEquals(platform, Platform.Current) &&
            canCreate() && !BlockSteelWrite(slot) && !_clearingUnifiedSlots.Contains(slot) && !HasPendingNativeSave(slot);
        if (platform is DesktopPlatform desktop && !UsesOnlineSlotStore) {
            SlotContinuation.WriteEmptySlot(() => CanWrite() &&
                SlotContinuation.IsMissingFile(desktop.GetSaveSlotPath(slot, Platform.SaveSlotFileNameUsage.Primary)) &&
                SlotContinuation.IsMissingFile(desktop.GetSaveSlotPath(slot, Platform.SaveSlotFileNameUsage.Backup)),
                Write, done);
            return;
        }

        if (recovering || !platform.IsSaveStoreMounted || !CanWrite()) {
            done(false);
            return;
        }
        platform.IsSaveSlotInUse(slot, occupied => ThreadUtil.RunActionOnMainThread(() => {
            try {
                SlotContinuation.WriteEmptySlot(() => !occupied && platform.IsSaveStoreMounted && CanWrite(), Write, done);
            } catch (Exception ex) {
                Logger.Warn($"Could not create co-op slot {slot}: {ex.Message}");
                done(false);
            }
        }));
    }

    private void ClearUnifiedSlot(int slot, Action<Action<bool>> clear, Action<bool> callback) {
        if (BlockSteelWrite(slot) || !_clearingUnifiedSlots.Add(slot)) {
            callback?.Invoke(false);
            return;
        }
        void Run() {
            void Finished(bool ok) {
                _clearingUnifiedSlots.Remove(slot);
                if (ok) {
                    _platformSlots.Remove(GetSlotKey(slot));
                    ForgetUnifiedSlot(slot);
                    ArchiveLegacySlot(slot);
                    RemoveMarker(slot);
                }
                callback?.Invoke(ok);
            }
            if (BlockSteelWrite(slot)) {
                Finished(false);
                return;
            }
            try {
                clear(Finished);
            } catch {
                _clearingUnifiedSlots.Remove(slot);
                throw;
            }
        }
        if (_unifiedWrites.TryGetValue(slot, out var pending)) {
            pending.Enqueue(() => {
                pending.Dequeue();
                _unifiedWrites.Remove(slot);
                Run();
            });
        } else Run();
    }

    private void ForgetUnifiedSlot(int slot) {
        WritesFor(slot).Reset();
        _unifiedCachedPath = null;
        _unifiedCachedDocument = null;
        _unifiedCachedAnchor = null;
        _quickSendCatalog = true;
    }

    private static void ArchiveLegacySlot(int slot) {
        try {
            if (GetSaveFolder() is { } folder) new QuickSaveStore(folder, slot).ArchiveLegacy();
        } catch (Exception e) {
            Logger.Warn("Could not archive superseded co-op files: " + e.Message);
        }
    }

    private QuickSaveRecord? FindLegacySave(int slot) {
        if (UsesOnlineSlotStore || GetSaveFolder() is not { } folder ||
            GetMarker(slot) is not { LastCheckUtc: not null } marker) return null;
        var old = new QuickSaveStore(folder, slot);
        if (!old.Exists(false) || ReadSlotDocument(slot) is not { } native || UnifiedSlotDocument.Extension(native) != null) return null;

        var roster = _playerData.Values.Select(p => p.SaveKey).Append(LocalKey).ToHashSet(StringComparer.Ordinal);
        if (roster.Count <= 1 || roster.Count != _playerData.Count + 1 || roster.Contains("") ||
            !roster.SetEquals(marker.Members.Select(m => m.Key).Append(LocalKey))) return null;
        var record = old.Read(false);
        if (!roster.SetEquals(record.Players.Keys)) return null;
        var host = DecodeAnchor(record, LocalKey);
        if (host.Slot != slot || host.Marker?.LastCheckUtc != marker.LastCheckUtc) return null;
        if (!UnifiedSlotDocument.LegacyIsNewer(native, host.Game!, GetUnifiedStamp(slot).Written, record.SavedUtc)) {
            ArchiveLegacySlot(slot);
            return null;
        }
        foreach (var player in roster.Where(k => k != LocalKey)) DecodeAnchor(record, player);
        return record;
    }

    private void TryMigrateUnifiedSlot(int slot, Action<bool> done) {
        QuickSaveRecord? candidate = null;
        try {
            candidate = FindLegacySave(slot);
        } catch (Exception e) {
            Logger.Warn("Keeping native slot during co-op save migration: " + e.Message);
        }
        if (candidate == null) {
            done(true);
            return;
        }
        CommitUnifiedSave(slot, candidate, saved => {
            if (saved) ArchiveLegacySlot(slot);
            done(saved);
        }, migration: true);
    }

    private void WriteUnifiedSlot(Action<DesktopPlatform, int, byte[], Action<bool>> orig, DesktopPlatform platform,
        int slot, byte[] bytes, Action<bool> callback) {
        if (_clearingUnifiedSlots.Contains(slot)) {
            callback?.Invoke(false);
            return;
        }
        var explicitWrite = ReferenceEquals(_unifiedExplicitWrite, bytes);
        var retire = ReferenceEquals(_unifiedSteelRetire, bytes);
        var key = GetSlotKey(slot);
        var writes = WritesFor(slot);
        var ticket = !explicitWrite && _encodingTicket?.Owner == writes ? _encodingTicket : writes.Issue();
        if (!_unifiedWrites.TryGetValue(slot, out var queue)) _unifiedWrites[slot] = queue = new Queue<Action>();
        var start = queue.Count == 0;
        queue.Enqueue(() => {
            var finished = false;
            void Finish(bool ok) {
                if (finished) return;
                finished = true;
                if (ok) {
                    _unifiedCachedPath = null;
                    _quickSendCatalog = true;
                }
                try {
                    callback?.Invoke(ok);
                } finally {
                    queue.Dequeue();
                    if (queue.Count == 0) _unifiedWrites.Remove(slot);
                    else queue.Peek()();
                }
            }
            try {
                if ((!retire && BlockSteelWrite(slot)) || !writes.CanWrite(ticket)) {
                    Finish(false);
                    return;
                }
                var clear = writes.MovesCheckpoint(ticket);
                var write = bytes;
                if (!explicitWrite && GetMarker(slot) != null &&
                    ReadSlotDocument(slot) is { } old) {
                    var previous = UnifiedSlotDocument.Extension(old);
                    var generation = ticket.GuestGeneration;
                    if (previous != null || generation > 0) {
                        var next = DecodeSlot(bytes);
                        UnifiedSlotDocument.Carry(old, next, generation, clear);
                        write = EncodeSlot(next);
                    }
                }
                orig(platform, slot, write, ok => {
                    if (ok) writes.Published(ticket);
                    if (ok && UsesOnlineSlotStore) _platformSlots[key] = (write, DateTime.UtcNow.Ticks);
                    Finish(ok);
                });
            } catch (Exception e) {
                Logger.Error("Could not write co-op slot: " + e.Message);
                Finish(false);
            }
        });
        if (start) queue.Peek()();
    }
}
