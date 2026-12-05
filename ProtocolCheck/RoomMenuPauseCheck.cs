using SSMP.Game.Client;

namespace ProtocolCheck;

internal static class RoomMenuPauseCheck {
    public static void Run() {
        var menus = new RoomMenuPause();
        menus.Receive(10, 1, true);
        Expect(!menus.AnyOpen, "a pause arriving before its owner's connection does not freeze");
        menus.Connect(10);
        Expect(menus.AnyOpen, "a delayed connection accepts the pending pause");
        menus.Connect(11);
        menus.Receive(11, 1, true);
        menus.Receive(10, 2, false);
        Expect(menus.AnyOpen, "closing one menu leaves the other player's menu paused");
        menus.Receive(11, 2, false);
        menus.Receive(11, 1, true);
        Expect(!menus.AnyOpen, "a delayed pause cannot undo a newer unpause");
        menus.Receive(10, 3, true);
        menus.Disconnect(10);
        menus.Receive(10, 4, true);
        menus.Connect(10);
        Expect(!menus.AnyOpen, "stale packets from a departed player do not freeze the room");
        menus.Connect(12);
        menus.Receive(12, 1, true);
        Expect(menus.AnyOpen, "a rejoining player can pause with their new ID");
        menus.Clear();
        Expect(!menus.AnyOpen, "leaving the room releases all remote pauses");
        menus.Connect(10);
        menus.Receive(10, 1, true);
        Expect(menus.AnyOpen, "a subsequent room can start the same ID and sequence again");

        Console.WriteLine("Room menu pause checks passed.");
    }

    private static void Expect(bool condition, string scenario) {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
