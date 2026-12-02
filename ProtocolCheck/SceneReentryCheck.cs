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
        var current = Enumerable.Range(0, 41).Select(room => (Offset: 0, Room: room)).ToArray();
        var rooms = current.ToList();
        rooms.Add((-1, 41));
        rooms.Add((-3, 42));
        SceneReentryOrder.OrderRooms(rooms, room => room.Offset);
        Check(rooms.SequenceEqual(new[] { (-3, 42), (-1, 41) }.Concat(current)),
            "A retransmitted room precedes newer rooms, preserving the order within each source packet");
        Console.WriteLine("Scene reentry order passed: reentry, departure, mixed retransmissions and stable room order.");
    }

    private static void Check(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
