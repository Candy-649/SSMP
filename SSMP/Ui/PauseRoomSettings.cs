using SSMP.Game.Settings;
using SSMP.Ui.Component;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SSMP.Ui;

internal sealed class PauseRoomSettings {
    private readonly GameObject _root;
    private readonly RoomSettingsView _view;
    private readonly Text _title, _backLabel;
    private CanvasGroup? _options;
    private MenuButton? _returnTo;
    private bool _wasInteractable, _closing;
    private int _openedFrame;

    internal bool IsOpen => _root.activeSelf;

    internal PauseRoomSettings(GameObject canvasRoot, ModSettings settings, RoomSettingsLink link) {
        var root = Rect("SSMP Room settings", canvasRoot.transform, Vector2.zero, Vector2.one);
        root.offsetMin = root.offsetMax = Vector2.zero;
        _root = root.gameObject;
        _root.SetActive(false);
        var canvas = _root.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 30000;
        _root.AddComponent<GraphicRaycaster>();
        _root.AddComponent<Image>().color = new Color(0, 0, 0, .92f);

        var centre = new Vector2(.5f, .5f);
        var panel = Rect("Room rules", root, centre, centre);
        panel.sizeDelta = new Vector2(660, 468);
        panel.localScale = Vector3.one * 1.6f;
        panel.gameObject.AddComponent<Image>().color = new Color(.12f, .12f, .12f);
        DialoguePanel.TryStyle(panel);
        var top = new Vector2(.5f, 1);
        _title = WaitingRoomPanel.CreateLabel(panel, "Title", "", top, top, new Vector2(520, 40),
            new Vector2(0, -25), 25, Color.white, TextAnchor.MiddleCenter);

        var box = Rect("Settings", panel, Vector2.zero, Vector2.one);
        box.offsetMin = new Vector2(42, 72);
        box.offsetMax = new Vector2(-42, -74);
        _view = new RoomSettingsView(box, settings, allowOfflineChanges: false);
        _view.SetRoomSettings(link);

        var back = WaitingRoomPanel.CreateButton(panel, "Back", "", new Vector2(.5f, 0), new Vector2(.5f, 0),
            WaitingRoomPanel.ReadyOff, () => _closing = true, out _, out _backLabel);
        var backRect = (RectTransform) back.transform;
        backRect.sizeDelta = new Vector2(120, 29);
        backRect.anchoredPosition = new Vector2(0, 44);
        PadFocusFrame.Create(_root);
    }

    private static RectTransform Rect(string name, Transform parent, Vector2 min, Vector2 max) {
        var rect = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchorMin = min;
        rect.anchorMax = max;
        return rect;
    }

    internal void Open(GameObject options, MenuButton returnTo) {
        if (IsOpen) return;
        _returnTo = returnTo;
        _options = options.GetComponent<CanvasGroup>() ?? options.AddComponent<CanvasGroup>();
        _wasInteractable = _options.interactable;
        _options.interactable = false;
        _title.text = Lang.Pick("Room settings", "房间设置");
        _backLabel.text = Lang.Pick("Back", "返回");
        _openedFrame = Time.frameCount;
        _closing = false;
        _root.SetActive(true);
        PadNavigation.KeyboardMenu = _root.transform;
        _view.Refresh();
        EventSystem.current?.SetSelectedGameObject(null);
        PadNavigation.StartOver();
    }

    internal void Tick() {
        if (Time.frameCount == _openedFrame) return;
        var actions = InputHandler.Instance.inputActions;
        if (actions.MenuCancel.WasPressed && !PadNavigation.StopTyping()) _closing = true;
        if (_closing) {
            if (!actions.MenuCancel.IsPressed && !actions.MenuSubmit.IsPressed && !Input.GetMouseButton(0)) Close();
            return;
        }
        PadNavigation.KeepSelection(_root.transform);
    }

    internal void Close() {
        if (!IsOpen) return;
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
