using System.Collections.Generic;
using System.Text;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Save;

internal static class WorldStateParts {
    public static List<CoopSaveUpdate> Build(
        List<string> defeats, List<(string Scene, string Id)> items, List<(string Name, int Value)> wishes,
        List<(string Name, int Value)> flags, bool direct
    ) {
        const int maxEntries = 64;
        // The same 900-byte data allowance as a host-save chunk leaves room for both update envelopes and the epoch.
        const int maxEntryBytes = 900;
        var parts = new List<CoopSaveUpdate> { new() { Kind = CoopSaveUpdateKind.WorldState } };
        var entries = 0;
        var bytes = 0;
        CoopSaveUpdate Next(int size) {
            if (entries == maxEntries || direct && entries > 0 && bytes + size > maxEntryBytes) {
                parts.Add(new CoopSaveUpdate { Kind = CoopSaveUpdateKind.WorldState });
                entries = 0;
                bytes = 0;
            }
            entries++;
            bytes += size;
            return parts[^1];
        }

        int StringBytes(string value) => direct ? sizeof(ushort) + Encoding.UTF8.GetByteCount(value) : 0;
        foreach (var defeat in defeats) Next(StringBytes(defeat)).Records.Add(defeat);
        foreach (var (scene, id) in items) {
            var part = Next(StringBytes(scene) + StringBytes(id));
            part.ItemScenes.Add(scene);
            part.ItemIds.Add(id);
        }
        foreach (var (name, value) in wishes) {
            var part = Next(StringBytes(name) + sizeof(int));
            part.WishNames.Add(name);
            part.WishValues.Add(value);
        }
        foreach (var (name, value) in flags) {
            var part = Next(StringBytes(name) + sizeof(int));
            part.FlagNames.Add(name);
            part.FlagValues.Add(value);
        }
        if (parts.Count > ushort.MaxValue && direct) return Build(defeats, items, wishes, flags, direct: false);
        return parts;
    }
}
