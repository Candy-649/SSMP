using SSMP.Game.Client;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;

namespace ProtocolCheck;

internal static class EncounterCatchUpCheck {
    public static void Run() {
        CheckArena();
        CheckDelayedArenaCallbacks();
        CheckBoss();
        Console.WriteLine("Encounter catch-up passed: late victory, stale waves and callbacks, last hit and phase reset.");
    }

    private static void CheckArena() {
        Check(ArenaCatchUpOrder.IsCompletedOnArrival(BattleSceneStatus.Won, started: false, localSceneHost: false),
            "An arena won before the local fight started requires a completed snapshot");
        Check(!ArenaCatchUpOrder.IsCompletedOnArrival(BattleSceneStatus.Won, started: true, localSceneHost: false),
            "A player already fighting must receive the live victory");
        Check(!ArenaCatchUpOrder.IsCompletedOnArrival(BattleSceneStatus.Won, started: false, localSceneHost: true),
            "A following player's result cannot replace the local host's start decision");
        foreach (var terminal in new[] { BattleSceneStatus.Won, BattleSceneStatus.AlreadyWon }) {
            Check(ArenaCatchUpOrder.IsStaleWave(terminal, 1, BattleSceneStatus.Running, 2),
                "An arena's result must survive a later arrival of an old running snapshot");
        }
        Check(ArenaCatchUpOrder.IsStaleWave(BattleSceneStatus.Running, 2, BattleSceneStatus.Running, 1),
            "An older wave snapshot must not restore its enemy count");
        Check(!ArenaCatchUpOrder.IsStaleWave(BattleSceneStatus.Running, 2, BattleSceneStatus.Running, 2) &&
              !ArenaCatchUpOrder.StartsNewWave(2, 2) && ArenaCatchUpOrder.StartsNewWave(2, 3),
            "Same-wave enemy counts can change, but only a later wave starts");
    }

    private static void CheckDelayedArenaCallbacks() {
        const int waveAtDeath = 3;
        const int startedWave = 4;
        var living = new HashSet<string> { "big enemy" };
        var progress = new ArenaWaveProgress<string, string>(living.Contains);
        progress.AddCreature("big enemy");
        progress.AddMachine("spikes", waveAtDeath);
        living.Remove("big enemy");
        living.Add("survivor");
        progress.AddCreature("survivor");
        progress.AddCreature("survivor");
        progress.AddMachine("current machine", startedWave);

        Check(progress.DeathAlreadyCounted(waveAtDeath, startedWave, enemies: 1),
            "The delayed death must leave the one counted survivor alive after a newer wave starts");
        Check(!progress.DeathAlreadyCounted(waveAtDeath, startedWave, enemies: 2),
            "An outstanding death still reduces the count to one even if the survivor was registered twice");
        Check(progress.IsStaleWaveEnd("spikes", startedWave),
            "A previous wave's machine must not skip the survivor or win the final wave");
        Check(!progress.IsStaleWaveEnd("current machine", startedWave) &&
              !progress.IsStaleWaveEnd("unknown machine", startedWave),
            "Only a machine known to belong to an earlier wave is stale");

        living.Remove("survivor");
        Check(!progress.DeathAlreadyCounted(startedWave, startedWave, enemies: 1),
            "The current wave's last big enemy must decrement its counter");
        Check(!progress.IsStaleWaveEnd("spikes", startedWave),
            "The old spikes may deliver the last blow and end the cleared wave");
    }

    private static void CheckBoss() {
        const string boss = "phase boss";
        var phase = new BossPhaseHealth<string>();
        var lastHit = new CreatureBlow(1, 21);
        var other = new CreatureBlow(2, 21);

        Check(!phase.ReportEmpty(boss, 2, lastHit), "A zero-health notice waits for its replay");
        phase.ReportReplay(boss, 0, other);
        Check(!phase.ConsumeAtZero(boss, 0), "Another player's same strike number cannot trigger the phase");
        phase.ReportReplay(boss, 0, lastHit);
        Check(!phase.ConsumeAtZero(boss, 1) && phase.ConsumeAtZero(boss, 0) && !phase.ConsumeAtZero(boss, 0),
            "The matching zero-health compare consumes the phase permission once");

        phase.Clear();
        phase.ReportReplay(boss, 0, lastHit);
        Check(phase.ReportEmpty(boss, 0, lastHit) && phase.IsEmptyAsTold(boss, 0),
            "A last hit already replayed needs no second replay");
        Check(phase.ForgetIfHealed(boss, 50, out _) && !phase.ConsumeAtZero(boss, 0),
            "The next phase's restored health discards the old permission");

        phase.Clear();
        phase.ReportEmpty(boss, 2, lastHit);
        phase.ReportReplay(boss, 0, lastHit with { Number = 22 });
        Check(!phase.ConsumeAtZero(boss, 0), "A newer replay cannot apply a missing older hit's notification");
    }

    private static void Check(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
