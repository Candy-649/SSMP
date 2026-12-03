using SSMP.Game.Client;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProtocolCheck {
    internal static class NeedleNavigationCheck {
        public static void Run() {
            var sample = new NeedleMapSample();
            Check(!sample.IsCurrent(long.MinValue, 0), "An icon needs an initial map sample");
            Check(sample.AcceptIcon(30) && !sample.AcceptIcon(20), "A resend cannot restore an older visibility flag");
            Check(sample.AcceptPosition(30, 0) && !sample.IsCurrent(29, 0), "A join snapshot can carry a cached position");
            Check(sample.AcceptPosition(32, 0) && sample.IsCurrent(31, 0), "A fresh position resolves the current room");
            Check(!sample.AcceptPosition(29, 2) && !sample.IsCurrent(31, 2.01f), "Late data cannot keep an old icon alive");
            Check(!sample.IsCurrent(33, 0), "Changing rooms hides the previous room position");
            Check(sample.AcceptPosition(34, 3) && sample.IsCurrent(33, 3), "The next room update restores tracking");
            Check(sample.AcceptIcon(35) && !sample.IsCurrent(33, 3), "Re-enabling sharing needs fresh coordinates");
            Check(!NeedleMapSample.IsMapPosition(-1000, -1000) && !NeedleMapSample.IsMapPosition(float.NaN, 0) &&
                  NeedleMapSample.IsMapPosition(0, 0), "Only the missing map sentinel and nonfinite coordinates are invalid");

            var scene = new Scene(1);
            TransitionPoint Exit(float x, float y) {
                var exit = new TransitionPoint();
                exit.gameObject.scene = scene;
                exit.Collider.bounds = new NeedleBounds(new Vector2(x, y));
                TransitionPoint.TransitionPoints.Add(exit);
                return exit;
            }
            try {
                Exit(-9, 0);
                var nearest = Exit(-4, -2);
                Exit(-1, 0).targetScene = "another room";
                Exit(-1, 0).entryPoint = "";
                Exit(-1, 0).gameObject.scene = new Scene(2);
                Exit(-1, 0).isInactive = true;
                Exit(-1, 0).isActiveAndEnabled = false;
                Exit(-1, 0).Collider.isActiveAndEnabled = false;
                var locked = Exit(-1, 0);
                locked.isADoor = locked.IsBlocked = true;
                Check(NeedleExit.TryFind(scene, "A", default, out var point) && point == new Vector2(-4, -2),
                    "Choose the nearest usable direct exit in this scene");
                nearest.targetScene = "maze changed";
                Check(NeedleExit.TryFind(scene, "A", default, out point) && point == new Vector2(-9, 0),
                    "A redirected door is no longer a route to A");
                TransitionPoint.IsTransitionBlocked = true;
                Check(!NeedleExit.TryFind(scene, "A", default, out _), "Skip exits during a global transition lock");
            } finally {
                TransitionPoint.IsTransitionBlocked = false;
                TransitionPoint.TransitionPoints.Clear();
            }
            Console.WriteLine("Needle navigation passed.");
        }

        private static void Check(bool passed, string message) {
            if (!passed) throw new InvalidOperationException(message);
        }
    }
}

internal sealed class TransitionPoint {
    public static List<TransitionPoint> TransitionPoints { get; } = [];
    public static bool IsTransitionBlocked { get; set; }
    public string targetScene = "A";
    public string entryPoint = "gate";
    public readonly GameObject gameObject = new();
    public bool isActiveAndEnabled = true;
    public bool isInactive;
    public bool isADoor;
    public bool IsBlocked;
    public bool IsDisabled { get; set; }
    public Collider2D Collider { get; } = new();
    public bool TryGetComponent<T>(out T result) where T : class {
        result = (Collider as T)!;
        return result != null;
    }
}

namespace UnityEngine.SceneManagement {
    internal readonly record struct Scene(int handle);
}

namespace UnityEngine {
    internal sealed partial class GameObject {
        public Scene scene;
    }
    internal sealed partial class Collider2D {
        public bool isActiveAndEnabled = true;
        public NeedleBounds bounds;
    }
    internal readonly record struct NeedleBounds(Vector2 center);
    internal readonly partial record struct Vector2 {
        public float sqrMagnitude => x * x + y * y;
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
    }
}
