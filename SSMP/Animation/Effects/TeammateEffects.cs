using System;
using System.Collections.Generic;
using SSMP.Game.Settings;
using UnityEngine;

namespace SSMP.Animation.Effects;

internal static class TeammateEffects {
    public static readonly (string Name, float Strength)[] Choices = [
        ("normal", 1f), ("faint", 0.4f), ("fainter", 0.15f)
    ];

    private static readonly HashSet<FaintLook> Active = [];
    private static ModSettings? _settings;
    private static float _strength = 1f;

    public static int IndexOf(string? choice) {
        for (var i = 0; i < Choices.Length; i++) {
            if (string.Equals(Choices[i].Name, choice, StringComparison.OrdinalIgnoreCase)) {
                return i;
            }
        }

        return 0;
    }

    public static void Start(ModSettings settings) {
        if (_settings != settings) {
            if (_settings != null) {
                _settings.ChangedEvent -= OnSettingChanged;
            }

            _settings = settings;
            settings.ChangedEvent += OnSettingChanged;
        }

        OnSettingChanged(nameof(ModSettings.TeammateEffects));
    }

    private static void OnSettingChanged(string property) {
        if (property != nameof(ModSettings.TeammateEffects)) {
            return;
        }

        var strength = Choices[IndexOf(_settings?.TeammateEffects)].Strength;
        if (_strength == strength) {
            return;
        }

        _strength = strength;
        foreach (var look in Active) {
            look.Redraw(strength);
        }
    }

    public static void Faint(GameObject thing, bool keepsBody) {
        thing.AddComponentIfNotPresent<FaintLook>().Show(keepsBody);
    }

    public static void FaintEachTime(GameObject skill, string? leave = null) {
        skill.AddComponentIfNotPresent<FaintLook>().ShowEachTime(leave);
    }

    internal static void Show(FaintLook look) {
        Active.Add(look);
        look.Redraw(_strength);
    }

    internal static void Hide(FaintLook look) => Active.Remove(look);
}

internal partial class FaintLook : MonoBehaviour {
    private bool _keepsBody;
    private bool _eachTime;
    private bool _oneShot;
    private string? _leave;

    public void Show(bool keepsBody) {
        _keepsBody = keepsBody;
        _leave = null;
        _eachTime = false;
        _oneShot = true;
        if (isActiveAndEnabled) {
            TeammateEffects.Show(this);
        }
    }

    public void ShowEachTime(string? leave) {
        _keepsBody = false;
        _leave = leave;
        _eachTime = true;
        _oneShot = false;
        if (isActiveAndEnabled) {
            TeammateEffects.Show(this);
        }
    }

    private void OnEnable() {
        if (_eachTime || _oneShot) {
            TeammateEffects.Show(this);
        }
    }

    private void OnDisable() {
        _oneShot = false;
        TeammateEffects.Hide(this);
        Restore();
    }

    internal void Redraw(float strength) {
        Restore();
        if (strength < 1f) {
            Apply(strength);
        }
    }
}
