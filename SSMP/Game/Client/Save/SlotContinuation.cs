using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace SSMP.Game.Client.Save;

internal static class SlotContinuation {
    internal static QuickSaveRecord? ForTeam(QuickSaveRecord? anchor, IEnumerable<string> members, bool steelDecision) {
        if (anchor == null) return null;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members) {
            if (member.Length == 0 || !keys.Add(member)) return null;
        }
        if (keys.SetEquals(anchor.Players.Keys)) return anchor;
        if (steelDecision) throw new InvalidDataException("The saved team is different.");
        return null;
    }

    internal static JObject? MemberProgress(int slot, int savedSlot, string player, string savedPlayer,
        bool coOpSlot, JObject? native, JObject captured, JObject? stamped) {
        if (!coOpSlot || slot <= 0 || slot != savedSlot || player != savedPlayer ||
            native?["playerData"] is not JObject pd || captured["playerData"] is not JObject previous) return null;
        var mode = (int?) pd["permadeathMode"] ?? 0;
        return mode is 0 or 1 && mode == ((int?) previous["permadeathMode"] ?? 0) ? stamped ?? captured : null;
    }
}
