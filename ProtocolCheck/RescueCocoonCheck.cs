using SSMP.Game.Client.Save;
using UnityEngine;

namespace UnityEngine {
    internal readonly partial record struct Vector2(float x, float y);
}

namespace ProtocolCheck {
    internal static class RescueCocoonCheck {
        public static void Run() {
            var downed = new Vector2(40, 60);
            var standUp = new Vector2(36, 45);
            var nearby = new Vector2(42, 62);
            var topLeft = new Vector2(30, 65);
            var bottomRight = new Vector2(50, 55);

            Check("same screen", nearby, nearby, blocked: false);
            Check("top left edge", topLeft, topLeft, blocked: false);
            Check("bottom right edge", bottomRight, bottomRight, blocked: false);
            Check("closed arena gate", nearby, standUp, blocked: true);
            Check("floor above", new Vector2(40, 65.01f), standUp);
            Check("floor below near the stand-up point", new Vector2(40, 54.99f), standUp);
            Check("past horizontal edge", new Vector2(29.99f, 60), standUp);
            Check("no marker", null, standUp);
            Check("uninitialized camera", downed, standUp, halfWidth: 0, halfHeight: 0);
            Check("invalid height", nearby, standUp, halfHeight: float.NaN);
            Check("invalid width", nearby, standUp, halfWidth: float.PositiveInfinity);
            Check("invalid marker", new Vector2(40, float.NaN), standUp);
            Console.WriteLine("Rescue cocoon placement passed.");

            void Check(string name, Vector2? marker, Vector2 expected, bool? blocked = null,
                float halfWidth = 10, float halfHeight = 5) {
                var checkedGate = false;
                var actual = RescueCocoonPlacement.Select(downed, standUp, marker, halfWidth, halfHeight, (from, to) => {
                    if (blocked == null || from != standUp || to != marker) {
                        throw new InvalidOperationException($"{name}: unexpected arena check from {from} to {to}");
                    }
                    checkedGate = true;
                    return blocked.Value;
                });
                if (actual != expected || checkedGate != blocked.HasValue) {
                    throw new InvalidOperationException($"{name}: expected {expected}, got {actual}, gate checked {checkedGate}");
                }
            }
        }
    }
}
