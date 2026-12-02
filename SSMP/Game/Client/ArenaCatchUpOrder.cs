using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client;

internal static class ArenaCatchUpOrder {
    public static bool IsCompletedOnArrival(BattleSceneStatus status, bool started, bool localSceneHost) =>
        status == BattleSceneStatus.Won && !started && !localSceneHost;

    public static bool IsStaleWave(
        BattleSceneStatus? current, int currentWave, BattleSceneStatus incoming, int incomingWave
    ) => incoming == BattleSceneStatus.Running &&
         (current is BattleSceneStatus.Won or BattleSceneStatus.AlreadyWon ||
          current == BattleSceneStatus.Running && incomingWave < currentWave);

    public static bool StartsNewWave(int current, int incoming) => incoming > current;
}
