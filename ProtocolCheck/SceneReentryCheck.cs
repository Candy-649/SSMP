using SSMP.Networking.Packet;

namespace ProtocolCheck;

internal static class SceneReentryCheck {
    public static void Run() {
        Check(SceneReentryOrder.EnterFollowsLeave("cave", "cave", "cave"),
            "Re-entering in the same packet must leave the partner present when the next host sends the snapshot");
        Check(!SceneReentryOrder.EnterFollowsLeave("cave", "cave", ""),
            "A player who left last must stay out of the room");
        Check(!SceneReentryOrder.EnterFollowsLeave("cave", "hall", "cave"),
            "An unrelated room's leave must not defer the entry");
        Check(!SceneReentryOrder.EnterFollowsLeave("cave", "cave", null),
            "Reordering requires the room sent in this packet");
        Console.WriteLine("Scene reentry order passed: reentry, final departure, unrelated scene and missing room.");
    }

    private static void Check(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
