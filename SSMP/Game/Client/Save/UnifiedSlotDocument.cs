using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SSMP.Game.Client.Save;

internal static class UnifiedSlotDocument {
    internal const string Key = "ssmpCoopSlot";

    internal static JObject? Extension(JObject document) {
        if (document[Key] is not JObject data) return null;
        if ((int?) data["version"] != 1) throw new InvalidDataException("Unsupported co-op slot version");
        return data;
    }

    internal static JObject Stamp(long generation) => new() { ["version"] = 1, ["generation"] = generation };

    internal static void PutAnchor(JObject game, QuickSaveRecord record) {
        var info = Stamp(record.SavedUtc.Ticks);
        info["anchor"] = Convert.ToBase64String(QuickSaveStore.Encode(record));
        game[Key] = info;
    }

    internal static QuickSaveRecord? ReadAnchor(JObject game) {
        var info = Extension(game);
        if (info?["anchor"] is not { } payload) return null;
        var text = (string?) payload;
        if (text == null || text.Length > ((QuickSaveStore.MaxFileBytes + 2) / 3) * 4) {
            throw new InvalidDataException("Invalid co-op anchor size");
        }
        using var stream = new MemoryStream(Convert.FromBase64String(text), false);
        var record = QuickSaveStore.Decode(stream);
        if (record.SavedUtc.Ticks != (long?) info["generation"]) throw new InvalidDataException("Co-op anchor generation mismatch");
        return record;
    }

    internal static bool SameRespawn(JObject oldGame, JObject newGame) {
        var old = oldGame["playerData"];
        var next = newGame["playerData"];
        return old is JObject && next is JObject && JToken.DeepEquals(old["respawnScene"], next["respawnScene"]) &&
            JToken.DeepEquals(old["respawnMarkerName"], next["respawnMarkerName"]) &&
            JToken.DeepEquals(old["respawnType"], next["respawnType"]);
    }

    internal static bool LegacyIsNewer(JObject native, JObject captured, long written, DateTime saved) {
        return written > 0 && saved.Ticks > written &&
            (double?) captured["playerData"]?["playTime"] > (double?) native["playerData"]?["playTime"] &&
            SameRespawn(native, captured) &&
            JToken.DeepEquals(native["playerData"]?["permadeathMode"], captured["playerData"]?["permadeathMode"]);
    }

    internal static bool Carry(JObject oldGame, JObject next, long guestGeneration, bool newCheckpoint) {
        var previous = Extension(oldGame);
        if ((bool?) previous?["retired"] == true) {
            next[Key] = previous.DeepClone();
            return true;
        }
        if (guestGeneration > 0) {
            next[Key] = Stamp(guestGeneration);
            return false;
        }
        if (newCheckpoint || !SameRespawn(oldGame, next)) {
            next[Key] = Stamp(0);
            return true;
        }
        if (previous != null) next[Key] = previous.DeepClone();
        return false;
    }

    internal static JObject Game(JObject document) {
        var game = (JObject) document.DeepClone();
        game.Remove(Key);
        return game;
    }

    internal static JObject Member(QuickSaveRecord record, string player) {
        var member = JObject.Parse(QuickSaveTransfer.Unpack(record.Players[player]));
        if ((int?) member["Version"] != 1 || (string?) member["Player"] != player ||
            (string?) member["Scene"] != record.Scene || (int?) member["Slot"] is not > 0 ||
            member["Game"]?["playerData"] is not JObject || member["Game"]?["sceneData"] is not JObject ||
            member["Marker"] is not JObject) throw new InvalidDataException("Invalid co-op member in slot");
        return member;
    }

    internal static void RebindHost(JObject game, string host, int from, int target) {
        if (ReadAnchor(game) is not { } record) return;
        var member = Member(record, host);
        if ((int?) member["Slot"] != from) throw new InvalidDataException("Co-op copy source slot mismatch");
        member["Slot"] = target;
        record.Players[host] = QuickSaveTransfer.Pack(member.ToString(Formatting.None));
        PutAnchor(game, record);
    }
}
