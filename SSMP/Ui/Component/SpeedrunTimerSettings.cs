using System;
using SSMP.Game.Settings;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

internal sealed class SpeedrunTimerSettings {
    private const float RowHeight = 28f;
    private const float RowStep = RowHeight + 4f;
    private const float CustomRowTop = 2f * RowStep;

    private readonly ModSettings _settings;
    private readonly Action _refresh;
    private readonly Image _toggle, _fiveHours, _twentyFourHours, _custom;
    private readonly Text _toggleLabel, _customLabel, _customDuration;
    private readonly GameObject _customRow;

    internal float Height => (_settings.SpeedrunTarget == SpeedrunTarget.Custom ? CustomRowTop : RowStep) + RowHeight;

    internal SpeedrunTimerSettings(RectTransform parent, ModSettings settings, Action refresh) {
        _settings = settings;
        _refresh = refresh;
        _toggle = CreateButton(parent, "Speedrun timer", "", .03f, .97f, 0f, () => {
            _settings.ShowSpeedrunTimer = !_settings.ShowSpeedrunTimer;
            SaveAndRefresh();
        }, out _toggleLabel);
        _fiveHours = CreateButton(parent, "Five hours", "5H", .03f, .33f, RowStep,
            () => Select(SpeedrunTarget.FiveHours), out _);
        _twentyFourHours = CreateButton(parent, "Twenty-four hours", "24H", .35f, .65f, RowStep,
            () => Select(SpeedrunTarget.TwentyFourHours), out _);
        _custom = CreateButton(parent, "Custom goal", "", .67f, .97f, RowStep,
            () => Select(SpeedrunTarget.Custom), out _customLabel);

        _customRow = new GameObject("Custom duration", typeof(RectTransform));
        var row = (RectTransform) _customRow.transform;
        row.SetParent(parent, false);
        row.anchorMin = new Vector2(0f, 1f);
        row.anchorMax = new Vector2(1f, 1f);
        row.offsetMin = new Vector2(0f, -CustomRowTop - RowHeight);
        row.offsetMax = new Vector2(0f, -CustomRowTop);

        CreateButton(row, "Subtract hour", "-1H", .03f, .19f, 0f, () => Adjust(-60), out _);
        CreateButton(row, "Subtract minute", "-1M", .21f, .37f, 0f, () => Adjust(-1), out _);
        _customDuration = WaitingRoomPanel.CreateLabel(row, "Goal duration", "",
            new Vector2(.38f, 1f), new Vector2(.62f, 1f), new Vector2(0f, RowHeight),
            Vector2.zero, 15, Color.white, TextAnchor.MiddleCenter);
        _customDuration.raycastTarget = false;
        CreateButton(row, "Add minute", "+1M", .63f, .79f, 0f, () => Adjust(1), out _);
        CreateButton(row, "Add hour", "+1H", .81f, .97f, 0f, () => Adjust(60), out _);
    }

    internal void Refresh() {
        var selected = _settings.SpeedrunTarget;
        var custom = selected == SpeedrunTarget.Custom;
        var twentyFourHours = selected == SpeedrunTarget.TwentyFourHours;
        var font = Resources.FontManager.UIFontRegular;
        _toggleLabel.font = _customLabel.font = _customDuration.font = font;
        _toggleLabel.text = _settings.ShowSpeedrunTimer
            ? Lang.Pick("SPEEDRUN TIMER: ON", "速通计时：开")
            : Lang.Pick("SPEEDRUN TIMER: OFF", "速通计时：关");
        _customLabel.text = Lang.Pick("CUSTOM", "自定义");
        _toggle.color = ChoiceColour(_settings.ShowSpeedrunTimer);
        _fiveHours.color = ChoiceColour(!custom && !twentyFourHours);
        _twentyFourHours.color = ChoiceColour(twentyFourHours);
        _custom.color = ChoiceColour(custom);
        _customRow.SetActive(custom);
        if (custom) _customDuration.text = SpeedrunTime.FormatTarget(_settings.SpeedrunTargetMinutes);
    }

    private void Select(SpeedrunTarget target) {
        if (_settings.SpeedrunTarget == target) return;
        _settings.SpeedrunTarget = target;
        SaveAndRefresh();
    }

    private void Adjust(int minutes) {
        var next = SpeedrunGoal.ClampCustomMinutes(_settings.SpeedrunTargetMinutes + minutes);
        if (_settings.SpeedrunCustomMinutes == next) return;
        _settings.SpeedrunCustomMinutes = next;
        SaveAndRefresh();
    }

    private void SaveAndRefresh() {
        _settings.Save();
        _refresh();
    }

    private static Color ChoiceColour(bool selected) => selected ? WaitingRoomPanel.ReadyOn : WaitingRoomPanel.ReadyOff;

    private static Image CreateButton(Transform parent, string name, string text, float start, float end, float top,
        Action action, out Text label) {
        WaitingRoomPanel.CreateButton(parent, name, text, new Vector2(start, 1f), new Vector2(end, 1f),
            WaitingRoomPanel.ReadyOff, action, out var image, out label);
        image.rectTransform.offsetMin = new Vector2(0f, -top - RowHeight);
        image.rectTransform.offsetMax = new Vector2(0f, -top);
        return image;
    }
}
