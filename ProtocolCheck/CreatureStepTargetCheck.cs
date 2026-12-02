using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Save;

namespace ProtocolCheck;

internal static class CreatureStepTargetCheck {
    private sealed class Find(string output, bool byPlayer = true) : FsmStateAction {
        public FsmGameObject storeObject = new(output);
        public bool ByPlayer => byPlayer;
    }

    private sealed class ArrayGet(string output) : FsmStateAction {
        public FsmVar storeValue = new(output);
    }

    private static SetGameObject Copy(string destination, string source) => new() {
        variable = new FsmGameObject(destination),
        gameObject = new FsmGameObject(source)
    };

    private static bool LooksAtPlayer(FsmStateAction action) => action is Find { ByPlayer: true };

    public static void Run() {
        var pick = new FsmState("Pick",
            Copy("Too early", "Nearest"), new Find("Nearest"), Copy("Platform", "Nearest"), Copy("Floor", "Platform"),
            Copy("Explicit", "Floor"), Copy("Reused", "Floor"), new Find("Reused", byPlayer: false),
            Copy("Replaced", "Floor"), Copy("Replaced", "Unrelated"), new Find("Disabled") { Enabled = false }
        );
        var disabledCopy = Copy("Floor", "Other");
        disabledCopy.Enabled = false;
        var slam = new FsmState("Slam", new Find("Nearest"), Copy("Explicit", "Other"), new ArrayGet("Platform"),
            disabledCopy);
        var fsm = new Fsm { PreviousActiveState = pick, ActiveState = slam };
        var hostFields = ToldValues.PlayerTargetsIn(pick, LooksAtPlayer);
        Expect(hostFields.SetEquals(["Nearest", "Platform", "Floor", "Explicit"]), "Incorrect outgoing target fields");
        var lateFields = ToldValues.InheritedTargetsAt(fsm, "Pick", "Slam", true, LooksAtPlayer);
        Expect(lateFields != null && lateFields.SetEquals(["Floor"]), "Only the inherited floor should be corrected");

        var history = new CreatureStepHistory<string>();
        var guestFloor = 2;
        var entered = new List<string> { "Slam" };
        var local = new List<(string State, int Rolls)> { ("Slam", 1) };
        Receive(10, 1, 3);
        Expect(guestFloor == 3 && entered.Count == 1, "Correct the current slam without starting it again");

        entered.Add("Recover");
        entered.Add("Slam");
        local.AddRange([("Recover", 1), ("Slam", 2)]);
        guestFloor = 4;
        Receive(10, 1, 3);
        Receive(9, 1, 1);
        Expect(guestFloor == 4 && local.Count == 2 && entered.Count == 3, "An old step consumed a later slam");
        Receive(12, 2, 5);
        Receive(11, 1, 1);
        Expect(guestFloor == 5 && local.Count == 0 && entered.Count == 3, "Each slam must run once");

        Expect(ToldValues.InheritedTargetsAt(fsm, "Pick", "Slam", false, LooksAtPlayer) == null,
            "An older local occurrence of the same state must leave the current choice alone");
        Expect(ToldValues.InheritedTargetsAt(fsm, "Pick", "Recover", true, LooksAtPlayer) == null,
            "An advanced FSM must keep its own choice");
        Expect(ToldValues.InheritedTargetsAt(fsm, "Recover", "Slam", true, LooksAtPlayer) == null,
            "A step out of a different state must not supply inherited fields");
        CheckHistory();
        Console.WriteLine("Creature step targets passed: inherited floor, local reselection, repeated slams and ordering.");

        void Receive(int number, int rolls, int hostFloor) {
            if (!history.TryRecord("host", "arena", "boss", "control", number, "Slam", number, out _)) {
                return;
            }

            var index = CreatureStepOrder.FindLocalStep(local, "Slam", s => s.State, s => s.Rolls == rolls, _ => false);
            if (index < 0) {
                entered.Add("Slam");
                return;
            }

            var inherited = ToldValues.InheritedTargetsAt(fsm, "Pick", "Slam", index == local.Count - 1, LooksAtPlayer);
            local.RemoveRange(0, index + 1);
            if (inherited?.Contains("Floor") == true) {
                guestFloor = hostFloor;
            }
        }
    }

    private static void CheckHistory() {
        var history = new CreatureStepHistory<string>();
        Expect(history.TryRecord("A", "room", "boss", "move", int.MaxValue, "Pick", 1f, out var first) && first == null,
            "First numbered step");
        Expect(history.TryRecord("A", "room", "boss", "move", int.MinValue, "Slam", 2f, out var previous) &&
               previous == ("Pick", 1f), "Wrapped step number and previous arrival");
        Expect(!history.TryRecord("A", "room", "boss", "move", int.MaxValue, "Pick", 3f, out _), "Stale wrapped step");
        Expect(history.TryRecord("B", "room", "boss", "move", 1, "Pick", 4f, out first) && first == null,
            "Independent scene host");
        Expect(history.TryRecord("A", "room", "boss", "aim", 1, "Pick", 4f, out first) && first == null,
            "Independent FSM");
        Expect(history.TryRecord("A", "room", "boss", "move", null, "Recover", 5f, out previous) &&
               previous == ("Slam", 2f), "Unnumbered legacy step");
        history.Clear();
        Expect(history.TryRecord("A", "room", "boss", "move", 1, "Pick", 6f, out first) && first == null,
            "New replay session");
    }

    private static void Expect(bool condition, string message) {
        if (!condition) {
            throw new InvalidOperationException(message);
        }
    }
}
