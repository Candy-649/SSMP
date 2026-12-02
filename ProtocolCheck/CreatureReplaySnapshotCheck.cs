using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class CreatureReplaySnapshotCheck {
    public static void Run() {
        var queue = new Dictionary<string, List<string>> {
            ["first"] = ["queued action"],
            ["consumed"] = ["old death"],
            ["replaced"] = ["old attack"]
        };

        using var pending = CreatureReplaySnapshot.Copy(queue);
        var played = new List<string>();
        foreach (var pair in pending.Items) {
            if (!CreatureReplaySnapshot.IsCurrent(queue, pair)) {
                continue;
            }

            queue.Remove(pair.Key);
            played.AddRange(pair.Value);
            if (pair.Key == "first") {
                queue.Remove("consumed");
                queue["replaced"] = ["new attack"];

                using var nested = CreatureReplaySnapshot.Copy(queue.Keys);
                Expect(nested.Items.SequenceEqual(new[] { "replaced" }),
                    "A reentrant snapshot must see the current work");
                Expect(pending.Items.Length == 3, "The outer snapshot must remain intact");
            }
        }

        Expect(played.SequenceEqual(new[] { "queued action" }), "Removed or replaced work must not replay");
        Expect(queue["replaced"].Single() == "new attack", "Replacement work must survive until the next update");
        Console.WriteLine("Creature replay snapshot passed: nested copy, removed entry and replacement entry.");
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
