extern alias production;

using Newtonsoft.Json.Linq;
using SSMP.Game.Client.Save;
using CoopHostSync = production::SSMP.Game.Client.Save.CoopHostSync;
using CoopHostSyncData = production::SSMP.Game.Client.Save.CoopHostSyncData;

namespace ProtocolCheck;

internal static class SlotContinuationCheck {
    public static void Run() {
        JObject Game(int money) => new() {
            ["playerData"] = new JObject { ["permadeathMode"] = 0, ["health"] = 5, ["geo"] = money },
            ["sceneData"] = new JObject()
        };
        const string scene = "Boss_Entrance";
        var host = Game(10);
        var guest = Game(50);
        byte[] Capture(string key, int slot, float x, JObject game) => QuickSaveTransfer.Pack(new JObject {
            ["Version"] = 1, ["Player"] = key, ["Slot"] = slot, ["Scene"] = scene, ["X"] = x,
            ["Y"] = 5, ["Game"] = game, ["Marker"] = new JObject()
        }.ToString());
        var record = new QuickSaveRecord(scene, DateTime.UtcNow, new() {
            ["host"] = Capture("host", 1, 2, host), ["guest"] = Capture("guest", 3, 6, guest)
        });
        UnifiedSlotDocument.PutAnchor(host, record);
        var reopened = JObject.Parse(host.ToString());
        var anchor = SlotContinuation.ForTeam(UnifiedSlotDocument.ReadAnchor(reopened), ["guest", "host"], false);
        if (anchor?.Scene != scene || (float?) UnifiedSlotDocument.Member(anchor, "host")["X"] != 2 ||
            (float?) UnifiedSlotDocument.Member(anchor, "guest")["X"] != 6) {
            throw new Exception("Reopening the original team lost their saved positions.");
        }
        var captured = (JObject) UnifiedSlotDocument.Member(anchor, "guest")["Game"]!;
        var latest = Game(80);
        JObject? Pick(int slot, string key, bool coOp, JObject? native, JObject? stamped = null) =>
            SlotContinuation.MemberProgress(slot, 3, key, "guest", coOp, native, captured, stamped);
        if (!JToken.DeepEquals(Pick(3, "guest", true, guest), guest) || Pick(3, "guest", true, latest, latest) != latest ||
            Pick(1, "guest", true, guest) != null || Pick(3, "other", true, guest) != null ||
            Pick(3, "guest", false, guest) != null) {
            throw new Exception("The selected player's slot and generation must match the stored continuation.");
        }
        if (Pick(3, "guest", true, null, latest) != null) {
            throw new Exception("An unreadable existing slot was replaced by cached progress.");
        }
        var ended = Game(50);
        ended["playerData"]!["permadeathMode"] = 2;
        if (Pick(3, "guest", true, ended) != null || SlotContinuation.ForTeam(anchor, ["host", "other"], false) != null) {
            throw new Exception("An unrelated or ended slot was accepted.");
        }
        latest["playerData"]!["permadeathMode"] = 1;
        if (Pick(3, "guest", true, latest) != null) {
            throw new Exception("An existing slot switched modes to continue.");
        }
        var generation = anchor.SavedUtc.Ticks;
        JObject? Recover(int slot = 3, string key = "guest", string sender = "host", bool authoritative = true,
            long? stamp = null, JObject? snapshot = null) =>
            SlotContinuation.RecoverEmptySlot(slot, 3, key, "guest", stamp ?? generation,
                authoritative, sender, ["host"], snapshot ?? captured);
        var recovered = Recover();
        if (recovered != captured || Recover(slot: 1) != null || Recover(key: "other") != null ||
            Recover(sender: "other") != null || Recover(authoritative: false) != null ||
            Recover(stamp: 0) != null || Recover(stamp: DateTime.MaxValue.Ticks + 1) != null ||
            Recover(snapshot: ended) != null || Recover(snapshot: new JObject()) != null) {
            throw new Exception("Empty-slot recovery must use the original member, slot, host and valid checkpoint.");
        }

        host["playerData"]!["respawnScene"] = "Host_Bench";
        host["playerData"]!["permadeathMode"] = 1;
        var rules = new CoopHostSyncData { Fields = new() { ["host"] = ["respawnScene"] } };
        var merged = CoopHostSync.Merge(host, recovered!, rules, out _, "test", 0);
        if ((int?) merged?["playerData"]?["geo"] != 50 ||
            (int?) merged["playerData"]?["permadeathMode"] != 0 ||
            (string?) merged["playerData"]?["respawnScene"] != "Host_Bench") {
            throw new Exception("Recovery lost personal progress or failed to align host progress.");
        }
        CheckEmptySlotWrites(merged, generation, Game(0));

        reopened[UnifiedSlotDocument.Key] = UnifiedSlotDocument.Stamp(0);
        if (SlotContinuation.ForTeam(UnifiedSlotDocument.ReadAnchor(reopened), ["host", "guest"], false) != null) {
            throw new Exception("Sitting at a bench must use the native continue position.");
        }
        Console.WriteLine("Slot continuation passed: saved positions, personal progress, slot and host identity, empty-slot writes and failures.");
    }

    private static void CheckEmptySlotWrites(JObject recovered, long generation, JObject newGuest) {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var primary = Path.Combine(folder.FullName, "slot.dat");
            var backup = Path.Combine(folder.FullName, "slot.dat.bak");
            bool Missing() => SlotContinuation.IsMissingFile(primary) && SlotContinuation.IsMissingFile(backup);

            var writes = 0;
            var loads = 0;
            void Attempt(Func<bool> probe, JObject game, long stamp, bool writeSucceeds) =>
                SlotContinuation.WriteEmptySlot(probe, done => {
                    writes++;
                    if (writeSucceeds) {
                        game[UnifiedSlotDocument.Key] = UnifiedSlotDocument.Stamp(stamp);
                        File.WriteAllText(primary, game.ToString());
                    }
                    done(writeSucceeds);
                }, success => {
                    if (success) loads++;
                });

            Attempt(() => throw new IOException("read failed"), recovered, generation, true);
            Attempt(() => throw new UnauthorizedAccessException("access denied"), recovered, generation, true);
            File.WriteAllText(backup, "unreadable backup");
            Attempt(Missing, recovered, generation, true);
            File.Delete(backup);
            File.WriteAllBytes(primary, []);
            Attempt(Missing, recovered, generation, true);
            if (writes != 0 || loads != 0 || new FileInfo(primary).Length != 0) {
                throw new Exception("An occupied or unreadable slot was used as an empty target.");
            }

            File.Delete(primary);
            Attempt(Missing, recovered, generation, false);
            if (writes != 1 || loads != 0 || !Missing()) {
                throw new Exception("A failed write was published or loaded.");
            }

            Attempt(Missing, recovered, generation, true);
            var stored = JObject.Parse(File.ReadAllText(primary));
            if (writes != 2 || loads != 1 || (long?) UnifiedSlotDocument.Extension(stored)?["generation"] != generation ||
                (int?) stored["playerData"]?["geo"] != 50) {
                throw new Exception("The empty slot did not publish the restored member's progress and generation.");
            }

            File.Delete(primary);
            Attempt(Missing, newGuest, 0, true);
            stored = JObject.Parse(File.ReadAllText(primary));
            if (writes != 3 || loads != 2 || (long?) UnifiedSlotDocument.Extension(stored)?["generation"] != 0 ||
                (int?) stored["playerData"]?["geo"] != 0) {
                throw new Exception("A normal new guest could not publish a fresh save.");
            }
        } finally {
            folder.Delete(recursive: true);
        }
    }
}
