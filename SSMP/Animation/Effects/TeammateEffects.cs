using System;
using System.Collections.Generic;
using SSMP.Game.Settings;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// How strongly this game draws what the tools and the silk skills of the other players let out: explosions, lightning,
/// glows, smoke and sparks, several of which at once are as bright as a flash over the screen (USER 12-01 "我朋友的电枢球特效
/// 跟闪光弹一样，能不能出个淡化队友特效功能"). Each player chooses it for their own screen (see
/// <see cref="ModSettings.TeammateEffects"/>). Not what a player has to see as it is: the others themselves and their
/// slashes, the things that they threw as those fly, the moves of creatures and the signs that one was hit.
/// </summary>
internal static class TeammateEffects {
    /// <summary>
    /// The choices by the word they have in the settings, each with how strongly it draws the effects.
    /// </summary>
    public static readonly (string Name, float Strength)[] Choices = [
        ("normal", 1f), ("faint", 0.4f), ("fainter", 0.15f)
    ];

    /// <summary>
    /// The settings of this machine.
    /// </summary>
    private static ModSettings? _settings;

    /// <summary>
    /// Takes the choice from the settings of this machine.
    /// </summary>
    public static void Start(ModSettings settings) {
        _settings = settings;
    }

    /// <summary>
    /// Which of the choices is taken: the first if the settings hold another word.
    /// </summary>
    public static int Taken => Mathf.Max(
        Array.FindIndex(
            Choices,
            choice => string.Equals(choice.Name, _settings?.TeammateEffects, StringComparison.OrdinalIgnoreCase)
        ),
        0
    );

    /// <summary>
    /// How strongly the effects are drawn, 1 for as they are.
    /// </summary>
    public static float Strength => Choices[Taken].Strength;

    /// <summary>
    /// Draws something that came out fainter until it goes, as the choice is now.
    /// </summary>
    /// <param name="thing">What came out, which may be the game's own and come out for this player the next
    /// time.</param>
    /// <param name="keepsBody">Whether its own picture stays as it is, like that of a thing that was thrown, and only
    /// what glows, smokes and sparks on it is faint.</param>
    public static void Faint(GameObject thing, bool keepsBody) {
        if (Strength < 1f) {
            thing.AddComponentIfNotPresent<FaintLook>().Show(keepsBody);
        }
    }

    /// <summary>
    /// Draws something that another player's skill shows again and again fainter each time, as the choice is then. So
    /// is each copy that the game makes of it, as the pieces of a trail are made of the one their spawner is given.
    /// </summary>
    /// <param name="skill">What the skill shows.</param>
    /// <param name="leave">The name of a part of it that stays as it is, like the needle that it throws.</param>
    public static void FaintEachTime(GameObject skill, string? leave = null) {
        skill.AddComponentIfNotPresent<FaintLook>().ShowEachTime(leave);
    }
}

/// <summary>
/// Draws something of another player's fainter while it is out (see <see cref="TeammateEffects"/>), by what its
/// pictures and particles are multiplied with, so that they still fade and change as the game has them do.
/// </summary>
internal class FaintLook : MonoBehaviour {
    /// <summary>
    /// The layer of the holes that lights make in the darkness of a room, which aren't drawn on the screen.
    /// </summary>
    private const int DarknessLayer = 1;

    /// <summary>
    /// What a material multiplies its picture with, by the two names that the shaders of the game have for it.
    /// </summary>
    private static readonly int[] TintIds = [Shader.PropertyToID("_Color"), Shader.PropertyToID("_TintColor")];

    /// <summary>
    /// What is set on one renderer alone.
    /// </summary>
    private static MaterialPropertyBlock? _block;

    /// <summary>
    /// Whether the thing's own picture stays as it is. Like the two below, a copy that the game makes of the thing
    /// takes it along (see <see cref="TeammateEffects.FaintEachTime"/>).
    /// </summary>
    [SerializeField] private bool _keepsBody;

    /// <summary>
    /// Whether it is drawn fainter each time it comes out, and not once.
    /// </summary>
    [SerializeField] private bool _eachTime;

    /// <summary>
    /// The name of a part that stays as it is, or null for none.
    /// </summary>
    [SerializeField] private string? _leave;

    /// <summary>
    /// The pictures that are drawn fainter now, each with what it is multiplied with otherwise, and whether anything
    /// was set on its renderer alone before.
    /// </summary>
    private readonly List<(Renderer Renderer, int Tint, Color Own, bool HadBlock)> _pictures = [];

    /// <summary>
    /// The particles that start fainter now, as their material multiplies with nothing, each with how they start
    /// otherwise.
    /// </summary>
    private readonly List<(ParticleSystem Particles, ParticleSystem.MinMaxGradient Own)> _particles = [];

    /// <inheritdoc cref="TeammateEffects.Faint"/>
    public void Show(bool keepsBody) {
        _keepsBody = keepsBody;
        Draw();
    }

    /// <inheritdoc cref="TeammateEffects.FaintEachTime"/>
    public void ShowEachTime(string? leave) {
        _eachTime = true;
        _leave = leave;

        // One that is off is drawn as it comes out; a thing the game makes copies of stays as it is itself, so that
        // the copies, drawn as they come out, start from the game's own strength (review of 00c306c, 12-06)
        if (isActiveAndEnabled) {
            Draw();
        }
    }

    private void OnEnable() {
        if (_eachTime) {
            Draw();
        }
    }

    private void OnDisable() {
        DrawAsItIs();
    }

    /// <summary>
    /// Draws the thing as strongly as the choice is now.
    /// </summary>
    private void Draw() {
        DrawAsItIs();
        var strength = TeammateEffects.Strength;
        if (strength >= 1f) {
            return;
        }

        foreach (var each in GetComponentsInChildren<Renderer>(true)) {
            if (each.gameObject.layer == DarknessLayer || each.name == _leave || each.sharedMaterial == null ||
                _keepsBody && (each.gameObject == gameObject || each.TryGetComponent<tk2dBaseSprite>(out _))) {
                continue;
            }

            var tint = Array.FindIndex(TintIds, each.sharedMaterial.HasProperty);
            if (tint >= 0) {
                var own = each.sharedMaterial.GetColor(TintIds[tint]);
                _pictures.Add((each, TintIds[tint], own, each.HasPropertyBlock()));
                SetTint(each, TintIds[tint], Fainter(own, strength));
            } else if (each.TryGetComponent<ParticleSystem>(out var particles)) {
                var main = particles.main;
                _particles.Add((particles, main.startColor));
                main.startColor = Fainter(main.startColor, strength);
            }
        }
    }

    /// <summary>
    /// Draws the thing as the game has it again.
    /// </summary>
    private void DrawAsItIs() {
        foreach (var (picture, tint, own, hadBlock) in _pictures) {
            if (picture != null && hadBlock) {
                SetTint(picture, tint, own);
            } else if (picture != null) {
                picture.SetPropertyBlock(null);
            }
        }

        foreach (var (particles, own) in _particles) {
            if (particles != null) {
                var main = particles.main;
                main.startColor = own;
            }
        }

        _pictures.Clear();
        _particles.Clear();
    }

    /// <summary>
    /// Sets what one renderer multiplies its picture with, next to what else is set on it.
    /// </summary>
    private static void SetTint(Renderer renderer, int tint, Color color) {
        _block ??= new MaterialPropertyBlock();
        renderer.GetPropertyBlock(_block);
        _block.SetColor(tint, color);
        renderer.SetPropertyBlock(_block);
    }

    /// <summary>
    /// A colour drawn fainter.
    /// </summary>
    private static Color Fainter(Color color, float strength) {
        return new Color(color.r, color.g, color.b, color.a * strength);
    }

    /// <summary>
    /// The colours that particles start with drawn fainter.
    /// </summary>
    private static ParticleSystem.MinMaxGradient Fainter(ParticleSystem.MinMaxGradient own, float strength) {
        var faint = own;
        faint.colorMin = Fainter(own.colorMin, strength);
        faint.colorMax = Fainter(own.colorMax, strength);
        faint.gradientMin = Fainter(own.gradientMin, strength);
        faint.gradientMax = Fainter(own.gradientMax, strength);
        return faint;
    }

    /// <inheritdoc cref="Fainter(ParticleSystem.MinMaxGradient, float)"/>
    private static Gradient? Fainter(Gradient? own, float strength) {
        if (own == null) {
            return null;
        }

        var alphas = own.alphaKeys;
        for (var i = 0; i < alphas.Length; i++) {
            alphas[i].alpha *= strength;
        }

        var faint = new Gradient { mode = own.mode };
        faint.SetKeys(own.colorKeys, alphas);
        return faint;
    }
}
