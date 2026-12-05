using System;
using SSMP.Game.Settings;
using SSMP.Ui.Util;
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
    private readonly NativeMenuOption _toggle, _target;
    private readonly Text _customDuration;
    private readonly GameObject _customRow;

    internal float Height => (_settings.SpeedrunTarget == SpeedrunTarget.Custom ? CustomRowTop : RowStep) + RowHeight;

    internal SpeedrunTimerSettings(RectTransform parent, ModSettings settings, Action refresh) {
        _settings = settings;
        _refresh = refresh;
        _toggle = SettingsPanel.CreateOptionRow(parent, "Speedrun timer", Lang.Pick("Speedrun timer", "速通计时"),
            0f, [Lang.Pick("Off", "关"), Lang.Pick("On", "开")], index => {
                _settings.ShowSpeedrunTimer = index != 0;
                SaveAndRefresh();
            });
        _target = SettingsPanel.CreateOptionRow(parent, "Speedrun target", Lang.Pick("Time goal", "计时目标"),
            RowStep, ["5H", "24H", Lang.Pick("Custom", "自定义")], index => Select((SpeedrunTarget) index));

        _customRow = new GameObject("Custom duration", typeof(RectTransform));
        var row = (RectTransform) _customRow.transform;
        row.SetParent(parent, false);
        row.anchorMin = new Vector2(0f, 1f);
        row.anchorMax = new Vector2(1f, 1f);
        row.offsetMin = new Vector2(0f, -CustomRowTop - RowHeight);
        row.offsetMax = new Vector2(0f, -CustomRowTop);

        CreateButton(row, "Subtract hour", "-1H", .03f, .19f, () => Adjust(-60));
        CreateButton(row, "Subtract minute", "-1M", .21f, .37f, () => Adjust(-1));
        _customDuration = WaitingRoomPanel.CreateLabel(row, "Goal duration", "",
            new Vector2(.38f, 1f), new Vector2(.62f, 1f), new Vector2(0f, RowHeight),
            Vector2.zero, 15, Color.white, TextAnchor.MiddleCenter);
        _customDuration.raycastTarget = false;
        CreateButton(row, "Add minute", "+1M", .63f, .79f, () => Adjust(1));
        CreateButton(row, "Add hour", "+1H", .81f, .97f, () => Adjust(60));
    }

    internal void Refresh() {
        var selected = _settings.SpeedrunTarget;
        var custom = selected == SpeedrunTarget.Custom;
        _toggle.SetIndex(_settings.ShowSpeedrunTimer ? 1 : 0);
        _target.SetIndex(selected is SpeedrunTarget.TwentyFourHours or SpeedrunTarget.Custom ? (int) selected : 0);
        _customRow.SetActive(custom);
        if (custom) {
            _customDuration.font = Resources.FontManager.UIFontRegular;
            _customDuration.text = SpeedrunTime.FormatTarget(_settings.SpeedrunTargetMinutes);
        }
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

    private static void CreateButton(Transform parent, string name, string text, float start, float end, Action click) {
        var action = SettingsPanel.CreateAction(parent, name, text, new Vector2(start, 1f), new Vector2(end, 1f), click);
        SettingsPanel.PlaceInRow(action.Root, 0f, RowHeight);
    }
}
