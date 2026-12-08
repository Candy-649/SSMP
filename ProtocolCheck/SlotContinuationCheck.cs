using Newtonsoft.Json.Linq;
using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class SlotContinuationCheck {
    public static void Run() {
        JObject Game(int money) => new() {
            ["playerData"] = new JObject { ["permadeathMode"] = 0, ["money"] = money },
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
            Pick(3, "guest", false, guest) != null || Pick(3, "guest", true, null) != null) {
            throw new Exception("The selected player's slot and generation must match the stored continuation.");
        }
        var ended = Game(50);
        ended["playerData"]!["permadeathMode"] = 2;
        if (Pick(3, "guest", true, ended) != null || SlotContinuation.ForTeam(anchor, ["host", "other"], false) != null) {
            throw new Exception("An unrelated or ended slot was accepted.");
        }
        reopened[UnifiedSlotDocument.Key] = UnifiedSlotDocument.Stamp(0);
        if (SlotContinuation.ForTeam(UnifiedSlotDocument.ReadAnchor(reopened), ["host", "guest"], false) != null) {
            throw new Exception("Sitting at a bench must use the native continue position.");
        }
        Console.WriteLine("Slot continuation passed: first-scene positions, individual progress, native checkpoints and slot identity.");
    }
}
