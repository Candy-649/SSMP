using System;
using SSMP.Game.Settings;
using SSMP.Ui.Component;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SSMP.Ui;

internal sealed class PauseSettingsMenu {
    private readonly GameObject _root;
    private readonly RoomSettingsView _view;
    private readonly ConnectInterface _connect;
    private readonly RectTransform _roomBox, _personalBox;
    private readonly Text _title, _backLabel, _reportLabel;
    private readonly RectTransform _backButton, _reportButton;
    private CanvasGroup? _options;
    private MenuButton? _returnTo;
    private bool _wasInteractable, _closing;
    private int _openedFrame;

    internal bool IsOpen => _root.activeSelf;
    internal bool IsPersonal => _personalBox.gameObject.activeSelf;

    internal PauseSettingsMenu(GameObject canvasRoot, ModSettings settings, RoomSettingsLink link, ConnectInterface connect,
        Action<GameObject> reportBug) {
        _connect = connect;
        var root = Rect("SSMP Pause settings", canvasRoot.transform, Vector2.zero, Vector2.one);
        root.offsetMin = root.offsetMax = Vector2.zero;
        _root = root.gameObject;
        _root.SetActive(false);
        var canvas = _root.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 30000;
        _root.AddComponent<GraphicRaycaster>();
        _root.AddComponent<Image>().color = new Color(0, 0, 0, .92f);

        var centre = new Vector2(.5f, .5f);
        var panel = Rect("Settings panel", root, centre, centre);
        panel.sizeDelta = new Vector2(660, 468);
        panel.localScale = Vector3.one * 1.6f;
        panel.gameObject.AddComponent<Image>().color = new Color(.12f, .12f, .12f);
        DialoguePanel.TryStyle(panel);
        var top = new Vector2(.5f, 1);
        _title = WaitingRoomPanel.CreateLabel(panel, "Title", "", top, top, new Vector2(520, 40),
            new Vector2(0, -25), 25, Color.white, TextAnchor.MiddleCenter);

        _roomBox = Rect("Room settings", panel, Vector2.zero, Vector2.one);
        _personalBox = Rect("Personal settings", panel, Vector2.zero, Vector2.one);
        _roomBox.offsetMin = _personalBox.offsetMin = new Vector2(42, 72);
        _roomBox.offsetMax = _personalBox.offsetMax = new Vector2(-42, -74);
        _view = new RoomSettingsView(_roomBox, settings, allowOfflineChanges: false);
        _view.SetRoomSettings(link);

        var back = WaitingRoomPanel.CreateButton(panel, "Back", "", new Vector2(.5f, 0), new Vector2(.5f, 0),
            WaitingRoomPanel.ReadyOff, () => _closing = true, out _, out _backLabel);
        _backButton = (RectTransform) back.transform;
        _backButton.sizeDelta = new Vector2(120, 29);
        var report = WaitingRoomPanel.CreateButton(panel, "Report a bug", "", new Vector2(.5f, 0), new Vector2(.5f, 0),
            WaitingRoomPanel.ReadyOff, () => reportBug(_root), out _, out _reportLabel);
        _reportButton = (RectTransform) report.transform;
        _reportButton.sizeDelta = new Vector2(136, 29);
        _reportButton.anchoredPosition = new Vector2(90, 44);
        PadFocusFrame.Create(_root);
    }

    private static RectTransform Rect(string name, Transform parent, Vector2 min, Vector2 max) {
        var rect = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchorMin = min;
        rect.anchorMax = max;
        return rect;
    }

    internal void Open(GameObject options, MenuButton returnTo, bool personal = false) {
        if (IsOpen) return;
        _returnTo = returnTo;
        _options = options.GetComponent<CanvasGroup>() ?? options.AddComponent<CanvasGroup>();
        _wasInteractable = _options.interactable;
        _options.interactable = false;
        _title.text = personal ? Lang.Pick("Personal settings", "个人设置") : Lang.Pick("Room settings", "房间设置");
        _personalBox.gameObject.SetActive(personal);
        _roomBox.gameObject.SetActive(!personal);
        _backLabel.text = Lang.Pick("Back", "返回");
        _backButton.anchoredPosition = new Vector2(personal ? -90 : 0, 44);
        _reportButton.gameObject.SetActive(personal);
        _reportLabel.text = BugReportMenu.ButtonText;
        _openedFrame = Time.frameCount;
        _closing = false;
        _root.SetActive(true);
        PadNavigation.KeyboardMenu = _root.transform;
        if (personal) _connect.ShowPersonalSettings(_personalBox);
        else _view.Refresh();
        EventSystem.current?.SetSelectedGameObject(null);
        PadNavigation.StartOver();
    }

    internal void Tick() {
        _view.TickCheckpoint();
        if (Time.frameCount == _openedFrame) return;
        var actions = InputHandler.Instance.inputActions;
        if (_connect.PersonalTextInputActive) {
            if (actions.MenuCancel.WasPressed && actions.MenuCancel.LastInputType == InControl.BindingSourceType.DeviceBindingSource) {
                PadNavigation.StopTyping();
            }
            return;
        }
        if (actions.MenuCancel.WasPressed) _closing = true;
        if (_closing) {
            if (!actions.MenuCancel.IsPressed && !actions.MenuSubmit.IsPressed && !Input.GetMouseButton(0)) Close();
            return;
        }
        PadNavigation.KeepSelection(_root.transform);
    }

    internal void Close() {
        if (!IsOpen) return;
        _connect.HidePersonalSettings();
        PadNavigation.KeyboardMenu = null;
        _root.SetActive(false);
        if (_options != null) _options.interactable = _wasInteractable;
        if (_returnTo != null && _returnTo.isActiveAndEnabled && _returnTo.IsInteractable() &&
            UIManager.instance is { uiState: GlobalEnums.UIState.PAUSED, menuState: GlobalEnums.MainMenuState.OPTIONS_MENU }) {
            _returnTo.Select();
        }
        _options = null;
        _returnTo = null;
    }
}
