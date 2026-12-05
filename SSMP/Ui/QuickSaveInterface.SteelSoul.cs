using System.Collections.Generic;
using InControl;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using static SSMP.Util.Lang;

namespace SSMP.Ui;

internal sealed partial class QuickSaveInterface {
    private static readonly Color SteelChoice = new(.85f, .83f, .79f);
    private static readonly Color SteelDetail = new(.7f, .68f, .64f);
    private static readonly Color SteelDanger = new(1f, .72f, .66f);
    private readonly RectTransform _steelSelection;
    private ulong _steelRevision;
    private (bool Online, bool Ready, bool MayDecline, bool MayLeave, bool Loading, bool CanReconnect) _steelChoices;
    private bool _steelOnline, _steelCursor, _steelKeysEnabled, _steelActionsEnabled;
    private int _steelFocus, _steelChoiceFrame = -1;
    private HeroActions? _steelActions;
    private readonly List<EventSystem> _steelNavigation = new();

    internal bool ShowsSteel => IsOpen && _page is Page.Steel or Page.ConfirmSteelDeath;

    private void TickSteel(bool online) {
        _steelOnline = online;
        _afterResume = null;
        _holdStart = -1;
        _notice.text = "";
        var choices = (online, _save.SteelCanDecide, _save.SteelCanAcceptDeath, _save.SteelCanLeave, _save.QuickBusy,
            _save.SteelCanReconnect);
        var changed = choices != _steelChoices;
        _steelChoices = choices;
        if (!ShowsSteel) {
            Close();
            TakeSteelInput();
            ShowPanel(steel: true);
            OpenSteelPage(Page.Steel);
        } else if (_steelRevision != _save.SteelRevision || changed) {
            OpenSteelPage(Page.Steel);
        }
        if (Time.unscaledTime >= _refreshAt) Render();
        if (!Application.isFocused) {
            _waitForRelease = true;
            return;
        }
        if (Time.frameCount == _openedFrame) return;
        if (_waitForRelease) {
            _waitForRelease = SteelButtonHeld();
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) || PadPressed(InputControlType.Action2)) {
            if (_page == Page.ConfirmSteelDeath) OpenSteelPage(Page.Steel);
            return;
        }
        if (Input.GetKeyDown(KeyCode.UpArrow) || PadPressed(InputControlType.DPadUp) || PadPressed(InputControlType.LeftStickUp)) {
            SetSteelFocus(_steelFocus - 1, -1);
        } else if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.Tab) ||
                   PadPressed(InputControlType.DPadDown) || PadPressed(InputControlType.LeftStickDown)) {
            SetSteelFocus(_steelFocus + 1, 1);
        } else if (_steelFocus >= 0 && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) ||
                   Input.GetKeyDown(KeyCode.Space) || PadPressed(InputControlType.Action1))) {
            Choose(_steelFocus);
        }
    }

    private static bool PadPressed(InputControlType key) => InputManager.ActiveDevice.GetControl(key).WasPressed;

    private static bool SteelButtonHeld() =>
        Input.GetMouseButton(0) || Input.GetKey(KeyCode.Escape) || Input.GetKey(KeyCode.Space) ||
        Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter) ||
        InputManager.ActiveDevice.GetControl(InputControlType.Action1).IsPressed ||
        InputManager.ActiveDevice.GetControl(InputControlType.Action2).IsPressed;

    private void TakeSteelInput() {
        _steelActions = InputHandler.Instance?.inputActions;
        if (_steelActions != null) {
            _steelActionsEnabled = _steelActions.Enabled;
            _steelActions.ClearInputState();
            _steelActions.Enabled = false;
        }
        _steelKeysEnabled = _settings.Keybinds.Enabled;
        _settings.Keybinds.ClearInputState();
        _settings.Keybinds.Enabled = false;
        foreach (var system in UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None)) {
            if (!system.isActiveAndEnabled || !system.sendNavigationEvents) continue;
            system.sendNavigationEvents = false;
            _steelNavigation.Add(system);
        }
        _steelCursor = Cursor.visible;
        Cursor.visible = true;
    }

    private void ReleaseSteelInput() {
        if (_steelActions != null) {
            _steelActions.ClearInputState();
            _steelActions.Enabled = _steelActionsEnabled;
            _steelActions = null;
        }
        _settings.Keybinds.ClearInputState();
        _settings.Keybinds.Enabled = _steelKeysEnabled;
        foreach (var system in _steelNavigation) {
            if (system != null) system.sendNavigationEvents = true;
        }
        _steelNavigation.Clear();
        Cursor.visible = _steelCursor;
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OpenSteelPage(Page page) {
        _steelFocus = -1;
        _steelRevision = _save.SteelRevision;
        ChangePage(page);
    }

    private void SetSteelFocus(int index, int step) {
        while (index >= 0 && index < _rowsUsed && !_rows[index].Button.IsInteractable()) {
            if (step == 0) return;
            index += step;
        }
        if (index < 0 || index >= _rowsUsed) return;
        _steelFocus = index;
        EventSystem.current?.SetSelectedGameObject(_rows[index].Button.gameObject);
        DrawSteelFocus();
    }

    private void ApplyMenuStyle(bool steel) {
        _shadeImage.color = new Color(0, 0, 0, steel ? .89f : .72f);
        _panelImage.enabled = !steel;
        _title.rectTransform.anchoredPosition = new Vector2(0, steel ? 241 : 260);
        _title.fontSize = steel ? 48 : 42;
        _hint.rectTransform.anchoredPosition = new Vector2(0, steel ? 157 : 181);
        _hint.rectTransform.sizeDelta = new Vector2(970, steel ? 94 : 80);
        _hint.color = steel ? SteelChoice : Color.white;
        _steelSelection.gameObject.SetActive(false);

        for (var i = 0; i < _rows.Length; i++) {
            var (button, background, label, detail) = _rows[i];
            var rect = (RectTransform) button.transform;
            rect.sizeDelta = new Vector2(854, steel ? 62 : 54);
            rect.anchoredPosition = new Vector2(0, 105 - 68 * i);
            background.color = steel ? Color.clear : new Color(.12f, .12f, .12f, .75f);
            label.fontSize = steel ? 32 : 26;
            label.resizeTextForBestFit = steel;
            label.resizeTextMinSize = 22;
            label.resizeTextMaxSize = 32;
            label.fontStyle = FontStyle.Normal;
            label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
            detail.color = SteelDetail;
            detail.gameObject.SetActive(false);
        }
    }

    private void LayoutSteelChoices() {
        for (var i = 0; i < _rowsUsed; i++) {
            var row = _rows[i];
            var y = _page == Page.ConfirmSteelDeath ? (i == 0 ? 46 : -155) : 50 - 66 * i;
            ((RectTransform) row.Button.transform).anchoredPosition = new Vector2(0, y);
            var hasDetail = row.Detail.text.Length != 0;
            row.Detail.gameObject.SetActive(hasDetail);
            row.Label.rectTransform.offsetMin = new Vector2(20, hasDetail ? 24 : 0);
            row.Label.rectTransform.offsetMax = new Vector2(-20, 0);
        }
        if (_steelFocus < 0 || _steelFocus >= _rowsUsed || !_rows[_steelFocus].Button.IsInteractable()) {
            _steelFocus = -1;
            SetSteelFocus(0, 1);
        }
        DrawSteelFocus();
    }

    private void DrawSteelFocus() {
        if (_steelFocus >= 0) DialoguePanel.AddMenuCursors(_steelSelection);
        var hasCursors = _steelSelection.childCount != 0;
        var showCursors = _steelFocus >= 0 && hasCursors;
        if (showCursors != _steelSelection.gameObject.activeSelf) {
            _steelSelection.gameObject.SetActive(showCursors);
            if (showCursors) {
                foreach (var cursor in _steelSelection.GetComponentsInChildren<Animator>()) cursor.SetTrigger("show");
            }
        }

        for (var i = 0; i < _rowsUsed; i++) {
            var (button, _, label, detail) = _rows[i];
            var selected = i == _steelFocus;
            var danger = _page == Page.ConfirmSteelDeath && i == 1;
            label.color = !button.IsInteractable() ? Color.gray : danger ? SteelDanger : selected ? Color.white : SteelChoice;
            label.fontStyle = selected && !hasCursors ? FontStyle.Bold : FontStyle.Normal;
            if (!selected) continue;
            var y = ((RectTransform) button.transform).anchoredPosition.y + (detail.gameObject.activeSelf ? 12 : 0);
            _steelSelection.anchoredPosition = new Vector2(0, y);
            _steelSelection.sizeDelta = new Vector2(Mathf.Min(label.preferredWidth, label.rectTransform.rect.width) + 34, 48);
        }
    }

    private void RenderSteel() {
        var victims = _save.SteelVictims;
        var status = _save.SteelStatus;
        if (_page == Page.ConfirmSteelDeath) {
            _title.text = Pick("End the Steel Soul run?", "确认让钢魂存档碎裂？");
            _hint.text = Pick($"Permanent death will resume for {victims}.", $"确认后将继续 {victims} 的原版永久死亡结算。");
            Add(Pick("Back", "返回"), () => OpenSteelPage(Page.Steel));
            Add(Pick("Confirm permanent death", "确认碎档"), () => {
                if (_steelOnline && _save.QuickIsHost && _save.SteelCanAcceptDeath) _save.SteelAcceptDeath(_steelRevision);
            });
            return;
        }

        _title.text = Pick("Steel Soul death paused", "钢魂死亡结算已暂停");
        var fatal = Pick($"{victims} took a fatal hit.", $"{victims} 受到了致命伤。");
        _hint.text = fatal + "\n" + status;
        var host = _steelOnline && _save.QuickIsHost;
        if (host && !_save.QuickBusy) {
            var current = _save.SteelSlotLabel(false);
            var previous = _save.SteelSlotLabel(true);
            var canLoad = _save.SteelCanDecide;
            if (current.Length > 0) AddSteelLoad(false, current, canLoad);
            if (previous.Length > 0) AddSteelLoad(true, previous, canLoad);
            if (current.Length == 0 && previous.Length == 0) {
                _hint.text = fatal + "\n" + Pick("No team checkpoint is available.", "暂无可恢复的全队快速档。") +
                    (status.Length == 0 ? "" : " " + status);
            }
            if (_save.SteelCanAcceptDeath) {
                Add(Pick("Give up recovery…", "放弃回档…"), () => OpenSteelPage(Page.ConfirmSteelDeath));
            }
        } else if (status.Length == 0) {
            _hint.text = fatal + "\n" + (_save.QuickBusy
                ? Pick("Restoring the team checkpoint…", "正在恢复全队快速档…")
                : Pick("Waiting for the host.", "等待房主决定。"));
        }
        if (_save.SteelCanReconnect) {
            Add(Pick("Reconnect to original room", "重连原房间"), _save.ReconnectSteelRoom);
        }
        if (_save.SteelCanLeave) {
            Add(Pick("Return to title without saving", "安全返回标题（不保存）"), () => {
                if (_save.SteelCanLeave) _save.LeaveSteelWithoutSaving();
            });
        }
    }

    private void AddSteelLoad(bool previous, string location, bool enabled) {
        var label = previous ? Pick("Return to previous checkpoint", "全队回到上一份快速档") :
            Pick("Return to checkpoint", "全队回档");
        Add(label, () => {
            if (_steelOnline && _save.SteelCanDecide && _save.SteelSlotLabel(previous) == location) _save.SteelLoad(previous);
        }, enabled);
        _rows[_rowsUsed - 1].Detail.text = location;
    }
}
