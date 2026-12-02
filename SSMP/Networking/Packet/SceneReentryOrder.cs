namespace SSMP.Networking.Packet;

internal static class SceneReentryOrder {
    public static bool EnterFollowsLeave(string entered, string left, string? latestRoom) =>
        entered == left && entered == latestRoom;
}
