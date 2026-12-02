using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Animation.Effects;

internal partial class FaintLook {
    private const int DarknessLayer = 1;
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int TintColorId = Shader.PropertyToID("_TintColor");
    private static readonly List<Renderer> Renderers = [];
    private static readonly List<Material> Materials = [];
    private static MaterialPropertyBlock? _block;

    private readonly List<(Renderer Renderer, int Slot, MaterialPropertyBlock? Original)> _pictures = [];
    private readonly List<(ParticleSystem System, bool Enabled, ParticleSystem.MinMaxGradient Original)> _particles = [];

    private void Apply(float strength) {
        for (var parent = transform.parent; parent != null; parent = parent.parent) {
            if (parent.TryGetComponent<FaintLook>(out var outer)) {
                outer.Restore(transform);
            }
        }

        GetComponentsInChildren(true, Renderers);
        foreach (var renderer in Renderers) {
            if (Protects(renderer)) {
                continue;
            }

            renderer.GetSharedMaterials(Materials);
            var tinted = false;
            for (var i = 0; i < Materials.Count; i++) {
                var material = Materials[i];
                if (material == null) {
                    continue;
                }

                var tint = material.HasProperty(ColorId) ? ColorId : TintColorId;
                if (material.HasProperty(tint)) {
                    ApplyTint(renderer, material, i, tint, strength);
                    tinted = true;
                }
            }

            if (!tinted && renderer.TryGetComponent<ParticleSystem>(out var particles)) {
                var lifetime = particles.colorOverLifetime;
                var original = lifetime.color;
                _particles.Add((particles, lifetime.enabled, original));
                lifetime.color = lifetime.enabled ? Fainter(original, strength) : Fainter(Color.white, strength);
                lifetime.enabled = true;
            }
        }
        Renderers.Clear();
        Materials.Clear();
    }

    private bool Protects(Renderer renderer) {
        if (renderer.gameObject.layer == DarknessLayer || _keepsBody &&
            (renderer.gameObject == gameObject || renderer is SpriteRenderer || renderer.TryGetComponent<tk2dBaseSprite>(out _))) {
            return true;
        }

        for (var part = renderer.transform; part != transform; part = part.parent) {
            if (part.name == _leave || part.TryGetComponent<FaintLook>(out _)) {
                return true;
            }
        }

        return false;
    }

    private void ApplyTint(Renderer renderer, Material material, int slot, int tint, float strength) {
        _block ??= new MaterialPropertyBlock();
        renderer.GetPropertyBlock(_block, slot);
        MaterialPropertyBlock? original = null;
        if (!_block.isEmpty) {
            original = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(original, slot);
        } else {
            renderer.GetPropertyBlock(_block);
        }

        var color = _block.HasColor(tint) ? _block.GetColor(tint) : material.GetColor(tint);
        _pictures.Add((renderer, slot, original));
        _block.SetColor(tint, Fainter(color, strength));
        renderer.SetPropertyBlock(_block, slot);
    }

    private void Restore(Transform? branch = null) {
        for (var i = _pictures.Count - 1; i >= 0; i--) {
            var (renderer, slot, original) = _pictures[i];
            if (renderer != null) {
                if (branch != null && !renderer.transform.IsChildOf(branch)) {
                    continue;
                }
                renderer.SetPropertyBlock(original, slot);
            }
            _pictures.RemoveAt(i);
        }

        for (var i = _particles.Count - 1; i >= 0; i--) {
            var (system, enabledBefore, original) = _particles[i];
            if (system != null) {
                if (branch != null && !system.transform.IsChildOf(branch)) {
                    continue;
                }
                var lifetime = system.colorOverLifetime;
                lifetime.color = original;
                lifetime.enabled = enabledBefore;
            }
            _particles.RemoveAt(i);
        }
    }

    private static Color Fainter(Color color, float strength) => new(color.r, color.g, color.b, color.a * strength);

    private static ParticleSystem.MinMaxGradient Fainter(ParticleSystem.MinMaxGradient original, float strength) {
        switch (original.mode) {
            case ParticleSystemGradientMode.Color:
                original.color = Fainter(original.color, strength);
                break;
            case ParticleSystemGradientMode.TwoColors:
                original.colorMin = Fainter(original.colorMin, strength);
                original.colorMax = Fainter(original.colorMax, strength);
                break;
            case ParticleSystemGradientMode.TwoGradients:
                original.gradientMin = Fainter(original.gradientMin, strength);
                original.gradientMax = Fainter(original.gradientMax, strength);
                break;
            case ParticleSystemGradientMode.RandomColor:
            case ParticleSystemGradientMode.Gradient:
                original.gradient = Fainter(original.gradient, strength);
                break;
        }
        return original;
    }

    private static Gradient? Fainter(Gradient? original, float strength) {
        if (original == null) {
            return null;
        }

        var alphas = original.alphaKeys;
        for (var i = 0; i < alphas.Length; i++) {
            alphas[i].alpha *= strength;
        }

        var gradient = new Gradient { mode = original.mode, colorSpace = original.colorSpace };
        gradient.SetKeys(original.colorKeys, alphas);
        return gradient;
    }
}
