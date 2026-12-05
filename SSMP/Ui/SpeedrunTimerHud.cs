using System.Reflection;
using GlobalEnums;
using SSMP.Game.Settings;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui;

internal sealed class SpeedrunTimerHud(GameObject canvasRoot, ModSettings settings) {
    private static readonly FieldInfo? SessionPlayTimer =
        typeof(GameManager).GetField("sessionPlayTimer", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Color ElapsedColour = new Color32(235, 229, 220, 255);
    private static readonly Color FiveHourColour = new Color32(245, 213, 163, 255);
    private static readonly Color DayColour = new Color32(208, 204, 196, 255);
    private static readonly Color WarningColour = new Color32(255, 177, 92, 255);
    private static readonly Color OvertimeColour = new Color32(255, 136, 128, 255);

    private Canvas _canvas = null!;
    private RectTransform? _panel;
    private (Text Label, Text Value) _elapsed, _fiveHour, _day;
    private (SpeedrunTime Time, bool SteelSoul, bool Chinese)? _shown;

    internal void Tick() {
        if (!settings.ShowSpeedrunTimer || HudGlobalHide.IsHidden ||
            GameManager.SilentInstance is not { profileID: > 0, GameState: GameState.PLAYING, IsInSceneTransition: false } game ||
            game.playerData is not { isInventoryOpen: false, permadeathMode: PermadeathModes.Off or PermadeathModes.On } playerData ||
            UIManager.instance?.uiState != UIState.PLAYING ||
            GameCameras.SilentInstance is not { IsInCinematic: false, IsHudVisible: true, mainCamera: { } camera } ||
            camera == null || SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName()) ||
            !SpeedrunTime.TryRead(ReadPlayTime(game, playerData), out var time)) {
            if (_panel != null && _panel.gameObject.activeSelf) _panel.gameObject.SetActive(false);
            return;
        }

        if (_panel == null) CreatePanel();
        var corner = Vector2.Min(camera.pixelRect.max, Screen.safeArea.max);
        var position = (corner - _canvas.pixelRect.max) / _canvas.scaleFactor + new Vector2(-32, -32);
        if (_panel!.anchoredPosition != position) _panel.anchoredPosition = position;
        if (!_panel.gameObject.activeSelf) _panel.gameObject.SetActive(true);

        var steelSoul = playerData.permadeathMode == PermadeathModes.On;
        var chinese = Lang.IsChinese;
        if (_shown == (time, steelSoul, chinese)) return;
        if (_shown?.Chinese != chinese) {
            var font = Resources.FontManager.UIFontRegular;
            _elapsed.Label.font = _elapsed.Value.font = _fiveHour.Label.font = _fiveHour.Value.font =
                _day.Label.font = _day.Value.font = font;
        }
        _shown = (time, steelSoul, chinese);
        _elapsed.Label.text = steelSoul
            ? (chinese ? "钢魂 · 已用" : "Steel Soul · IGT")
            : (chinese ? "普通 · 已用" : "Normal · IGT");
        _elapsed.Value.text = SpeedrunTime.Format(time.Elapsed);
        var fiveHourColour = time.FiveHourRemaining > SpeedrunTime.FiveHourWarningSeconds
            ? FiveHourColour : WarningColour;
        ShowTarget(_fiveHour, "5H", time.FiveHourRemaining, fiveHourColour, chinese);
        ShowTarget(_day, "24H", time.DayRemaining, DayColour, chinese);
    }

    private static float ReadPlayTime(GameManager game, PlayerData playerData) {
        // Quick loads can restore the saved time before the game updates its session baseline.
        return SessionPlayTimer?.GetValue(game) is float sessionTime
            ? playerData.playTime + sessionTime
            : game.PlayTime;
    }

    private void CreatePanel() {
        _canvas = canvasRoot.GetComponent<Canvas>();
        var panel = new GameObject("SSMP speedrun timer", typeof(RectTransform));
        _panel = (RectTransform) panel.transform;
        _panel.SetParent(canvasRoot.transform, false);
        _panel.SetAsFirstSibling();
        var topRight = new Vector2(1f, 1f);
        _panel.anchorMin = _panel.anchorMax = _panel.pivot = topRight;
        _panel.sizeDelta = new Vector2(294, 108);
        var background = panel.AddComponent<Image>();
        background.color = new Color32(12, 12, 15, 175);
        background.raycastTarget = false;
        _elapsed = CreateRow("Elapsed", 9, ElapsedColour, 22);
        _fiveHour = CreateRow("Five-hour goal", 40, FiveHourColour, 26);
        _day = CreateRow("Twenty-four-hour goal", 72, DayColour, 22);
        _shown = null;
    }

    private (Text Label, Text Value) CreateRow(string name, float top, Color colour, int valueSize) {
        var anchor = new Vector2(.5f, 1f);
        var label = WaitingRoomPanel.CreateLabel(_panel!, name + " label", "", anchor, anchor,
            new Vector2(151, 28), new Vector2(-57, -top), 19, colour, TextAnchor.MiddleLeft);
        var value = WaitingRoomPanel.CreateLabel(_panel!, name + " time", "", anchor, anchor,
            new Vector2(132, 28), new Vector2(67, -top), valueSize, colour, TextAnchor.MiddleRight);
        label.raycastTarget = value.raycastTarget = false;
        return (label, value);
    }

    private static void ShowTarget((Text Label, Text Value) row, string target, long remaining, Color colour, bool chinese) {
        var status = remaining < 0
            ? (chinese ? "超时" : "Over")
            : remaining == 0 ? (chinese ? "到时限" : "At limit") : (chinese ? "剩余" : "Left");
        row.Label.text = $"{target}  {status}";
        row.Value.text = SpeedrunTime.Format(remaining);
        row.Label.color = row.Value.color = remaining < 0 ? OvertimeColour : colour;
    }
}
