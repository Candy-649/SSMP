using System.Collections.Generic;
using InControl;
using UnityEngine;
using UnityEngine.EventSystems;
using static SSMP.Util.Lang;

namespace SSMP.Ui;

internal sealed partial class QuickSaveInterface {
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
            ShowPanel();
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
        SetSteelButtonY(1, 37);
        EventSystem.current?.SetSelectedGameObject(null);
    }

    private void OpenSteelPage(Page page) {
        _steelFocus = -1;
        _steelRevision = _save.SteelRevision;
        SetSteelButtonY(1, page == Page.ConfirmSteelDeath ? -215 : 37);
        ChangePage(page);
        SetSteelFocus(0, 1);
    }

    private void SetSteelButtonY(int index, float y) =>
        ((RectTransform) _rows[index].Button.transform).anchoredPosition = new Vector2(0, y);

    private void SetSteelFocus(int index, int step) {
        while (index >= 0 && index < _rowsUsed && !_rows[index].Button.IsInteractable()) index += step;
        if (index < 0 || index >= _rowsUsed) return;
        _steelFocus = index;
        EventSystem.current?.SetSelectedGameObject(_rows[index].Button.gameObject);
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
        if (_steelFocus < 0 || _steelFocus >= _rowsUsed || !_rows[_steelFocus].Button.IsInteractable()) {
            _steelFocus = -1;
            SetSteelFocus(0, 1);
        }
    }

    private void AddSteelLoad(bool previous, string location, bool enabled) {
        var label = previous ? Pick("Return to previous checkpoint", "全队回到上一份快速档") :
            Pick("Return to checkpoint", "全队回档");
        Add(label + " · " + location, () => {
            if (_steelOnline && _save.SteelCanDecide && _save.SteelSlotLabel(previous) == location) _save.SteelLoad(previous);
        }, enabled);
    }
}
