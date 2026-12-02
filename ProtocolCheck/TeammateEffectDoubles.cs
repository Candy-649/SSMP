using SSMP.Animation.Effects;
using UnityEngine;

namespace SSMP.Game.Settings {
    internal sealed class ModSettings {
        public event Action<string>? ChangedEvent;
        private string _teammateEffects = "normal";

        public string TeammateEffects {
            get => _teammateEffects;
            set {
                _teammateEffects = value;
                ChangedEvent?.Invoke(nameof(TeammateEffects));
            }
        }
    }
}

namespace UnityEngine {
    internal class MonoBehaviour {
        public bool isActiveAndEnabled { get; protected set; } = true;
    }

    internal sealed partial class GameObject {
        private MonoBehaviour? _effect;
        public FaintLook Effect => (FaintLook) _effect!;

        public T AddComponentIfNotPresent<T>() where T : MonoBehaviour, new() {
            if (_effect == null) {
                _effect = new T();
                Effect.EnableForCheck();
            }
            return (T) _effect;
        }
    }
}

namespace SSMP.Animation.Effects {
    internal partial class FaintLook {
        public float Alpha { get; private set; } = 0.8f;
        public (bool Body, string? Part) ProtectedAtDraw { get; private set; }
        private float? _original;

        public void EnableForCheck() {
            isActiveAndEnabled = true;
            OnEnable();
        }

        public void DisableForCheck() {
            isActiveAndEnabled = false;
            OnDisable();
        }

        private void Apply(float strength) {
            ProtectedAtDraw = (_keepsBody, _leave);
            _original = Alpha;
            Alpha *= strength;
        }

        private void Restore() {
            if (_original is { } original) {
                Alpha = original;
                _original = null;
            }
        }
    }
}
