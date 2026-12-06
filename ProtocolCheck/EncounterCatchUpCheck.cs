using SSMP.Game.Client;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using SSMP.Networking.Packet.Data;

namespace ProtocolCheck;

internal static class EncounterCatchUpCheck {
    public static void Run() {
        CheckArena();
        CheckArenaHostTransfer();
        CheckDelayedArenaCallbacks();
        CheckBoss();
        Console.WriteLine(
            "Encounter catch-up passed: arena host transfer, late victory, stale waves and callbacks, last hit and phase reset."
        );
    }

    private static void CheckArenaHostTransfer() {
        const string arenaRoom = "arena room";
        const string nextRoom = "next room";
        const long transferOrder = 2;
        const float requestedAt = 10f;
        const float transferAt = 14f;
        const float deadline = 15f;

        var formerHost = new SceneAuthority();
        var waitingPlayer = new SceneAuthority();
        var newHost = new SceneAuthority();
        formerHost.Set(host: true, order: 1, transfer: false);
        waitingPlayer.Set(host: false, order: 1, transfer: false);
        newHost.Set(host: false, order: 1, transfer: false);

        var request = new ArenaStartRequest();
        request.Begin(requestedAt);
        Check(!CanAnswer(nextRoom, formerHost) && !CanAnswer(arenaRoom, newHost),
            "The original request reaches neither the departed host nor the next host before promotion");

        Check(waitingPlayer.CanApply(transferOrder, transfer: true) &&
              !waitingPlayer.Set(host: false, order: transferOrder, transfer: true),
            "An accepted transfer to another player keeps the waiting player a follower");
        Check(newHost.Set(host: true, order: transferOrder, transfer: true),
            "The remaining player outside the gates takes over before handling the retry");
        Check(request.CanRetry(transferAt) && CanAnswer(arenaRoom, newHost),
            "The follower's pending request reaches the scene host after the handover");
        Check(!waitingPlayer.CanApply(transferOrder, transfer: true) &&
              !waitingPlayer.CanApply(1, transfer: true),
            "Duplicate and older transfers cannot retry the request");

        var unanswered = request;
        request = default;
        Check(!request.Pending && !request.CanRetry(transferAt) && !request.Expire(deadline),
            "An answered or cleared request can neither retry nor release the gates on timeout");
        Check(!unanswered.Expire(transferAt) && unanswered.CanRetry(transferAt) &&
              !unanswered.CanRetry(deadline) && unanswered.Expire(deadline) && !unanswered.Expire(deadline),
            "A silent new host leaves the original deadline in place and releases the waiting player once");

        static bool CanAnswer(string scene, SceneAuthority authority) => scene == arenaRoom && authority.Role == true;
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

        Check(progress.IsStaleWaveEnd("spikes", startedWave),
            "A previous wave's machine must not skip the survivor or win the final wave");
        Check(!progress.IsStaleWaveEnd("current machine", startedWave) &&
              !progress.IsStaleWaveEnd("unknown machine", startedWave),
            "Only a machine known to belong to an earlier wave is stale");

        living.Remove("survivor");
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
