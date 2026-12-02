using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Save;

namespace HutongGames.PlayMaker {
    internal sealed class FsmOwnerDefault { }
    internal sealed record FsmTransition(string EventName, FsmState ToFsmState);
}

namespace HutongGames.PlayMaker.Actions {
    internal sealed class GetRandomChild : FsmStateAction {
        public FsmGameObject storeResult = new("picked");
        public FsmOwnerDefault gameObject = new();
    }
}

namespace ProtocolCheck {
    internal static class RoomPickPathCheck {
        private sealed class Tell : FsmStateAction { }

        internal static void Run() {
            var pick = new GetRandomChild();
            var cast = new FsmState("cast", pick, new Tell());
            var local = new FsmState("local");
            var choice = new FsmState("choice") {
                Transitions = [new("FINISHED", local), new("OTHER", cast)]
            };
            var external = new FsmState("wait") { Transitions = [new("OUTSIDE", cast)] };
            var send = new FsmState("send", new Tell());
            var select = new FsmState("select", pick) { Transitions = [new("FINISHED", send)] };
            var replace = new GetRandomChild();
            var overwrite = new FsmState("replace", replace, new Tell());
            var cycle = new FsmState("loop", pick);
            cycle.Transitions = [new("FINISHED", cycle)];

            var failures = new List<string>();
            Check(choice);
            Check(local);
            Check(cast, pick.gameObject);
            Check(external);
            Check(select, pick.gameObject);
            select.Transitions = [new("FINISHED", overwrite)];
            Check(select, replace.gameObject);
            select.Transitions = [new("FINISHED", new FsmState("clear",
                new SetGameObject { variable = new("picked") }, new Tell()))];
            Check(select);
            Check(cycle);
            if (failures.Count != 0) {
                throw new InvalidOperationException("Room pick path failed: " + string.Join(", ", failures));
            }
            Console.WriteLine("Room pick path passed: mixed exits, local branches, external events, split sends, overwrites and loops.");

            void Check(FsmState first, params FsmOwnerDefault[] expected) {
                var sources = RoomPickPath.FindSources(first, action => action is Tell ? "picked" : null,
                    state => state.Transitions.All(exit => exit.EventName != "FINISHED"));
                if (!sources.SequenceEqual(expected)) {
                    failures.Add(first.Name + " -> " + first.Transitions.FirstOrDefault()?.ToFsmState.Name);
                }
            }
        }
    }
}
