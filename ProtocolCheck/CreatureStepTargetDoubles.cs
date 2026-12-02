namespace HutongGames.PlayMaker {
    internal class FsmStateAction {
        public bool Enabled { get; set; } = true;
        public Fsm? Fsm { get; set; }
    }

    internal sealed class FsmGameObject(string name) {
        public bool UseVariable => true;
        public string Name => name;
    }

    internal enum VariableType { GameObject }

    internal sealed class FsmVar(string name) {
        public VariableType Type => VariableType.GameObject;
        public bool useVariable = true;
        public string variableName = name;
    }

    internal sealed class FsmState(string name, params FsmStateAction[] actions) {
        public string Name => name;
        public FsmStateAction[] Actions => actions;
    }

    internal sealed class Fsm {
        public UnityEngine.GameObject? GameObject { get; init; }
        public FsmState? PreviousActiveState { get; set; }
        public FsmState? ActiveState { get; set; }
    }
}

namespace HutongGames.PlayMaker.Actions {
    internal sealed class SetGameObject : FsmStateAction {
        public FsmGameObject? variable;
        public FsmGameObject? gameObject;
    }
}
