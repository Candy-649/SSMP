using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Networking.Packet;

internal static class SceneReentryOrder {
    public static void OrderRooms<T>(List<T> rooms, Func<T, int> offset) {
        if (rooms.Count < 2) {
            return;
        }

        var ordered = rooms.OrderBy(offset).ToArray();
        rooms.Clear();
        rooms.AddRange(ordered);
    }

    public static bool EnterFollowsLeave(string entered, string left, string? latestRoom) =>
        entered == left && entered == latestRoom;
}
