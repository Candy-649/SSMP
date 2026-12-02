using HutongGames.PlayMaker;
using UnityEngine;

namespace HutongGames.PlayMaker.Actions {
    internal sealed class GetScale : FsmStateAction;
    internal sealed class ContinuousLook : FsmStateAction;
}

namespace UnityEngine {
    internal sealed partial class GameObject {
        private static int _nextId;
        private readonly int _id = ++_nextId;
        public int GetInstanceID() => _id;
    }
}

namespace SSMP.Game.Client.Entity {
    internal static class OwnCreatures {
        internal static GameObject? TargetStood { get; set; }
        internal static (GameObject Creature, GameObject There)? TargetThere { get; set; }
        internal static GameObject Owning(GameObject creature) => creature;
    }
}

namespace SSMP.Game.Client {
    internal partial class GamePatcher {
        internal static readonly Dictionary<int, GameObject> SetOffByEnemy = new();
        internal static readonly Dictionary<int, GameObject> SetOffForPlayer = new();
        private static bool LooksOnce(FsmStateAction action) => action is not HutongGames.PlayMaker.Actions.ContinuousLook;
        private static GameObject? GetFsmActionTarget(GameObject requester) => Target;
        internal static GameObject? RoomHazardAim(FsmStateAction action) => LooksWhereStood(action);
    }
}
