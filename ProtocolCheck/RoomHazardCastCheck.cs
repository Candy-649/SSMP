using System.Text.Json;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;
using UnityEngine;

namespace ProtocolCheck;

internal static class RoomHazardCastCheck {
    public static void Run() {
        CheckRegistry();
        CheckNeedleAim();
        CheckFallingRocks();
        CheckPickedParts();
        Console.WriteLine("Room hazards passed: local needles and rocks, one-shot aim and duplicate cast steps.");
    }

    private static void CheckRegistry() {
        using var resource = typeof(RoomHazardCastCheck).Assembly.GetManifestResourceStream("entity-registry.json")!;
        using var registry = JsonDocument.Parse(resource);
        string[] types = [
            "WeaverPin", "WeaverLoosePin", "BattleBoneBoulder", "FourthChorusLavaRock", "MossboneStalactite",
            "SavageBeastfly"
        ];
        foreach (var type in types) {
            var entry = registry.RootElement.EnumerateArray().Single(e => e.GetProperty("type").GetString() == type);
            var local = entry.TryGetProperty("each_game_alone", out var flag) && flag.GetBoolean();
            Expect(local == (type != "SavageBeastfly"), $"Wrong room simulation mode for {type}");
        }
    }

    private static void CheckNeedleAim() {
        var weaver = new GameObject();
        var controller = new GameObject();
        var hostAim = new GameObject();
        var guestPlayer = new GameObject();
        var fsm = new Fsm { GameObject = controller };
        var aim = new FsmStateAction { Fsm = fsm };
        var previousHero = HeroController.instance;
        GamePatcher.SetOffByEnemy.Add(controller.GetInstanceID(), weaver);
        OwnCreatures.TargetThere = (weaver, new GameObject());
        OwnCreatures.TargetStood = hostAim;
        try {
            Expect(GamePatcher.RoomHazardAim(aim) == hostAim, "The needle layout needs the host's snapshot");
            Expect(GamePatcher.RoomHazardAim(new ContinuousLook { Fsm = fsm }) == null, "Tracking needs the live player");
            Expect(GamePatcher.RoomHazardAim(new SetGameObject { Fsm = fsm }) == null, "Do not store the snapshot as a player");
            Expect(GamePatcher.RoomHazardAim(new GetScale { Fsm = fsm }) == null, "Keep the player's actual facing");
            GamePatcher.Target = guestPlayer;
            Expect(GamePatcher.RoomHazardAim(aim) == null, "Keep an explicit combat target");
            GamePatcher.Target = null;
            HeroController.instance = new HeroController(guestPlayer);
            GamePatcher.SetOffForPlayer[controller.GetInstanceID()] = guestPlayer;
            Expect(GamePatcher.RoomHazardAim(aim) == null, "A reused controller must honor its assigned player");
            GamePatcher.SetOffForPlayer.Clear();
            OwnCreatures.TargetThere = (new GameObject(), new GameObject());
            Expect(GamePatcher.RoomHazardAim(aim) == null, "A different boss cannot lend its target");
            OwnCreatures.TargetThere = (weaver, new GameObject());
            OwnCreatures.TargetStood = null;
            Expect(GamePatcher.RoomHazardAim(aim) == null, "A later read must not reuse the last cast's snapshot");
        } finally {
            HeroController.instance = previousHero;
            GamePatcher.SetOffForPlayer.Clear();
            GamePatcher.SetOffByEnemy.Clear();
            GamePatcher.Target = null;
            OwnCreatures.TargetThere = null;
            OwnCreatures.TargetStood = null;
        }
    }

    private static void CheckFallingRocks() {
        var steps = new CreatureStepHistory<string>();
        var casts = 0;
        void Receive(string host, string room, int number) {
            if (steps.TryRecord(host, room, "boss", "control", number, "Drop Rocks", number, out _)) {
                casts++;
            }
        }

        Receive("A", "arena", 41);
        Receive("A", "arena", 41);
        Expect(casts == 1, "Retransmitting a cast must not release another wave");
        Receive("A", "arena", 42);
        Receive("A", "arena", 41);
        Expect(casts == 2, "Consecutive waves from the same attack must each run once");
        Receive("B", "arena", 1);
        Receive("A", "next arena", 1);
        Expect(casts == 4, "An old cast cannot suppress a different scene host or room");
    }

    private static void CheckPickedParts() {
        var steps = new CreatureStepHistory<string>();
        Expect(steps.TryRecordPick("A", 12) && !steps.TryRecordPick("A", 12),
            "Only the first delivery should tell the picked part");
        Expect(steps.TryRecordPick("A", 11) && !steps.TryRecordPick("A", 11),
            "An earlier distinct cast may arrive late, but still runs once");
        Expect(steps.TryRecordPick("A", 13), "Back-to-back casts may pick the same part");
        Expect(steps.TryRecord("A", "arena", "boss", "control", 14, "Recover", 1f, out var previous) &&
               previous == null, "A picked part does not act as a previous boss state");
        Expect(steps.TryRecordPick("B", 12), "Cast identities must be independent between scene hosts");

        steps.BeginReplay();
        Expect(!steps.TryRecordPick("A", 13) && !steps.TryRecordPick("A", 10),
            "A restarted replay must reject prior casts, even one that arrived late");
        Expect(!steps.TryRecord("A", "arena", "boss", "control", 14, "Recover", 4f, out _),
            "A retransmitted boss step after handover cannot trigger the same rocks again");
        Expect(steps.TryRecord("A", "arena", "boss", "control", 15, "Cast", 5f, out previous) && previous == null,
            "A fresh replay must not inherit the previous scene's state or time");
        Expect(steps.TryRecordPick("A", 16), "Accept the first new cast after handover");
        steps.Forget("A");
        Expect(steps.TryRecordPick("A", 1) && !steps.TryRecordPick("B", 12),
            "A reconnect resets the returning player only");
        Expect(steps.TryRecordPick("A", null), "Keep legacy unnumbered casts playable");
        steps.Clear();
        Expect(steps.TryRecordPick("B", 1), "A fresh session starts with no cast history");
        Expect(steps.TryRecordPick("A", int.MaxValue), "Accept the last cast before number wrap");
        steps.BeginReplay();
        Expect(steps.TryRecordPick("A", int.MinValue) && !steps.TryRecordPick("A", int.MaxValue),
            "A sequence wrap across handover must not suppress the next cast or revive the previous one");
        steps.Clear();
        Expect(steps.TryRecordPick("A", 1) && steps.TryRecordPick("A", 65) &&
               steps.TryRecordPick("A", 2) && !steps.TryRecordPick("A", 2) && !steps.TryRecordPick("A", 1),
            "The oldest cast inside the 64-cast window runs once and an expired cast stays expired");
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
