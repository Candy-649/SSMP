using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Save;

internal sealed class CreatureEntryLooks {
    private const float WaitSeconds = 0.75f;
    private readonly Dictionary<GameObject, Renderer> _held = new();
    private float _until;

    internal void Hold(GameObject creature, Renderer renderer, float now) {
        if (renderer.forceRenderingOff || !_held.TryAdd(creature, renderer)) return;

        if (_held.Count == 1) _until = now + WaitSeconds;
        renderer.forceRenderingOff = true;
    }

    internal void SnapshotApplied(GameObject creature, bool shown) {
        if (!_held.Remove(creature, out var renderer) || renderer == null) return;

        renderer.enabled = shown;
        renderer.forceRenderingOff = false;
    }

    internal void Release(GameObject creature) {
        if (_held.Remove(creature, out var renderer) && renderer != null) renderer.forceRenderingOff = false;
    }

    internal void Expire(float now) {
        if (_held.Count > 0 && now >= _until) Clear();
    }

    internal void Clear() {
        foreach (var renderer in _held.Values) {
            if (renderer != null) renderer.forceRenderingOff = false;
        }

        _held.Clear();
    }
}
