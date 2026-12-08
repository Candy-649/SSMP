using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class UnifiedSlotDocumentCheck {
    public static void Run() {
        var writes = new UnifiedSlotWrites();
        var early = writes.Issue();
        writes.Capture();
        writes.Checkpoint();
        if (writes.CaptureIsCurrent || writes.MovesCheckpoint(early)) throw new Exception("Stale save consumed a later bench");
        writes.Published(early);
        var benchWrite = writes.Issue();
        if (!writes.MovesCheckpoint(benchWrite)) throw new Exception("Bench checkpoint was lost");
        writes.Published(benchWrite);
        if (writes.CanWrite(early)) throw new Exception("Older serialization overwrote newer save");
        writes.Capture();
        if (!writes.CaptureIsCurrent) throw new Exception("Unchanged capture became stale");
        writes.Issue();
        if (writes.CaptureIsCurrent) throw new Exception("F5 committed across a concurrent native save");
        writes.Join(32);
        writes.Checkpoint();
        writes.Published(writes.Issue());
        if (writes.Issue().GuestGeneration != 32) throw new Exception("Guest bench lost authority generation");

        var game = JObject.Parse("""{"playerData":{"respawnScene":"A","respawnMarkerName":"Bench","respawnType":1,"coins":1},"sceneData":{}}""");
        byte[] Member(string key, int slot) => QuickSaveTransfer.Pack(new JObject {
            ["Version"] = 1, ["Scene"] = "B", ["Player"] = key, ["Slot"] = slot,
            ["X"] = 10, ["Y"] = 20, ["Game"] = game, ["Marker"] = new JObject()
        }.ToString(Formatting.None));
        var older = (JObject) game.DeepClone();
        var legacy = (JObject) game.DeepClone();
        older["playerData"]!["playTime"] = 250;
        legacy["playerData"]!["playTime"] = 300;
        var saved = DateTime.UtcNow;
        if (!UnifiedSlotDocument.LegacyIsNewer(older, legacy, saved.AddSeconds(-1).Ticks, saved) ||
            UnifiedSlotDocument.LegacyIsNewer(older, legacy, saved.Ticks, saved) ||
            UnifiedSlotDocument.LegacyIsNewer(legacy, older, saved.AddSeconds(-1).Ticks, saved))
            throw new Exception("Legacy migration ignored conflicting progress or write order");
        legacy["playerData"]!["respawnScene"] = "Different run";
        if (UnifiedSlotDocument.LegacyIsNewer(older, legacy, saved.AddSeconds(-1).Ticks, saved))
            throw new Exception("Unrelated checkpoint was eligible for migration");
        var generation = DateTime.UtcNow;
        var anchor = new QuickSaveRecord("B", generation, new() { ["host"] = Member("host", 1), ["guest"] = Member("guest", 3) });
        UnifiedSlotDocument.PutAnchor(game, anchor);
        var exit = UnifiedSlotDocument.Game(game);
        exit["playerData"]!["coins"] = 2;
        if (UnifiedSlotDocument.Carry(game, exit, 0, false) ||
            UnifiedSlotDocument.ReadAnchor(exit)?.SavedUtc != generation || (int?) exit["playerData"]?["coins"] != 2) {
            throw new Exception("Exit save lost the F5 anchor or newer persisted progress");
        }

        var copy = (JObject) exit.DeepClone();
        UnifiedSlotDocument.RebindHost(copy, "host", 1, 2);
        var copied = UnifiedSlotDocument.ReadAnchor(copy)!;
        if ((int?) UnifiedSlotDocument.Member(copied, "guest")["Slot"] != 3 ||
            (int?) UnifiedSlotDocument.Member(copied, "host")["Slot"] != 2 ||
            (int?) UnifiedSlotDocument.Member(UnifiedSlotDocument.ReadAnchor(exit)!, "host")["Slot"] != 1) {
            throw new Exception("Copy changed the source or rebound the wrong team member");
        }
        foreach (var sameBench in new[] { false, true }) {
            var bench = UnifiedSlotDocument.Game(exit);
            if (!sameBench) bench["playerData"]!["respawnMarkerName"] = "Other bench";
            if (!UnifiedSlotDocument.Carry(exit, bench, 0, sameBench) || UnifiedSlotDocument.ReadAnchor(bench) != null)
                throw new Exception("New bench did not replace F5");
        }
        var guest = UnifiedSlotDocument.Game(exit);
        guest["playerData"]!["respawnScene"] = "GuestBench";
        UnifiedSlotDocument.Carry(exit, guest, generation.Ticks + 1, true);
        if ((long?) UnifiedSlotDocument.Extension(guest)?["generation"] != generation.Ticks + 1 ||
            UnifiedSlotDocument.ReadAnchor(guest) != null) throw new Exception("Guest progress has wrong generation");

        var damaged = (JObject) exit.DeepClone();
        damaged[UnifiedSlotDocument.Key]!["generation"] = generation.Ticks + 1;
        try {
            UnifiedSlotDocument.ReadAnchor(damaged);
            throw new Exception("Mismatched anchor accepted");
        } catch (InvalidDataException) { }
        Console.WriteLine("Unified native slot passed: F5, persisted progress, same/new bench, copy, generation and corruption.");
    }
}
