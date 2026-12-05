using System;
using System.Linq;
using GlobalEnums;
using InControl;
using SSMP.Game.Client;
using SSMP.Game.Client.Save;
using SSMP.Game.Settings;
using SSMP.Ui.Component;
using SSMP.Ui.Util;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static SSMP.Util.Lang;

namespace SSMP.Ui;

internal sealed partial class QuickSaveInterface {
    private enum Page { Saves, Bindings, Request, Steel, ConfirmSteelDeath }
    private const float HoldTime = .8f;
    private readonly CoopSave _save;
    private readonly ModSettings _settings;
    private readonly GameObject _shade;
    private readonly Image _shadeImage, _panelImage;
    private readonly RectTransform _panel;
    private readonly Text _title, _notice, _hint;
    private readonly (Button Button, Image Background, Text Label, Text Detail)[] _rows = new (Button, Image, Text, Text)[6];
    private readonly Action?[] _commands = new Action?[6];
    private readonly CanvasGroup _menuInput;
    private Page _page;
    private CanvasGroup? _vanilla;
    private MenuButton? _entry;
    private bool _vanillaInput, _waitForRelease, _leave, _hasDialogueSkin;
    private int _rowsUsed, _openedFrame;
    private string _toast = "", _holdPlace = "", _holdRequest = "", _shownRequester = "";
    private float _toastUntil, _holdStart = -1, _refreshAt, _resumeBy;
    private Action? _afterResume;
    private PlayerAction? _listening;
    private string _bindingFeedback = "";
    private bool _listenOnPad, _listenStarted;
    private float _listenUntil;

    internal bool IsOpen => _shade.activeSelf;
    private static bool InPause => UIManager.instance is { uiState: UIState.PAUSED, menuState: MainMenuState.PAUSE_MENU };

    internal QuickSaveInterface(GameObject root, CoopSave save, ModSettings settings) {
        _save = save;
        _settings = settings;
        var layer = Rect("SSMP Quick save", root.transform);
        layer.anchorMin = Vector2.zero;
        layer.anchorMax = Vector2.one;
        layer.offsetMin = layer.offsetMax = Vector2.zero;
        var canvas = layer.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 30500;
        layer.gameObject.AddComponent<GraphicRaycaster>();
        var shade = Rect("Backdrop", layer);
        shade.anchorMin = Vector2.zero;
        shade.anchorMax = Vector2.one;
        shade.offsetMin = shade.offsetMax = Vector2.zero;
        _shade = shade.gameObject;
        _shadeImage = _shade.AddComponent<Image>();
        _panel = Rect("Dialogue", shade);
        _panel.sizeDelta = new Vector2(1040, 680);
        _panelImage = _panel.gameObject.AddComponent<Image>();
        _panelImage.color = new Color(.08f, .08f, .08f, .96f);
        _menuInput = _panel.gameObject.AddComponent<CanvasGroup>();
        _title = Label(_panel, "Title", 260, 42);
        _hint = Label(_panel, "Message", 181, 25);
        _hint.resizeTextForBestFit = true;
        _hint.resizeTextMinSize = 15;
        _hint.resizeTextMaxSize = 25;
        for (var i = 0; i < _rows.Length; i++) {
            var index = i;
            var row = WaitingRoomPanel.CreateButton(_panel, "Choice " + i, "", Vector2.one * .5f,
                Vector2.one * .5f, Color.clear, () => Choose(index), out var background, out var label);
            label.supportRichText = false;
            var detail = Label(row.transform, "Checkpoint", -16, 21);
            detail.rectTransform.sizeDelta = new Vector2(806, 26);
            detail.resizeTextForBestFit = true;
            detail.resizeTextMinSize = 16;
            detail.resizeTextMaxSize = 21;
            var hover = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            hover.callback.AddListener(_ => {
                if (ShowsSteel) SetSteelFocus(index, 0);
            });
            row.AddComponent<EventTrigger>().triggers.Add(hover);
            _rows[i] = (row.GetComponent<Button>(), background, label, detail);
        }
        _steelSelection = Rect("Steel Soul selection", _panel);
        _steelSelection.gameObject.SetActive(false);
        PadFocusFrame.Create(_shade);
        _notice = Label(layer, "Checkpoint notice", 416, 30);
        _notice.gameObject.AddComponent<Outline>().effectColor = Color.black;
        _shade.SetActive(false);
        _save.QuickNotice += Toast;
    }

    private static RectTransform Rect(string name, Transform parent) {
        var rect = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static Text Label(Transform parent, string name, float y, int size) {
        var label = WaitingRoomPanel.CreateLabel(parent, name, "", Vector2.one * .5f, Vector2.one * .5f,
            new Vector2(970, 80), new Vector2(0, y), size, Color.white, TextAnchor.MiddleCenter);
        label.rectTransform.pivot = Vector2.one * .5f;
        label.raycastTarget = false;
        label.supportRichText = false;
        return label;
    }

    internal void Open(MenuButton entry) {
        if (IsOpen || !InPause || _afterResume != null) return;
        _entry = entry;
        var screen = UIManager.instance.pauseMenuScreen.gameObject;
        _vanilla = screen.GetComponent<CanvasGroup>() ?? screen.AddComponent<CanvasGroup>();
        _vanillaInput = _vanilla.interactable;
        _vanilla.interactable = false;
        ShowPanel();
        ChangePage(_save.QuickRequester.Length == 0 ? Page.Saves : Page.Request);
    }

    private void ShowPanel(bool steel = false) {
        _shade.SetActive(true);
        if (!_hasDialogueSkin) _hasDialogueSkin = DialoguePanel.TryStyle(_panel);
        foreach (var label in _panel.GetComponentsInChildren<Text>(true)) label.font = Resources.FontManager.UIFontRegular;
        ApplyMenuStyle(steel);
        PadNavigation.KeyboardMenu = _panel;
    }

    private void ChangePage(Page page) {
        _page = page;
        _openedFrame = Time.frameCount;
        _waitForRelease = true;
        _bindingFeedback = "";
        EventSystem.current?.SetSelectedGameObject(null);
        PadNavigation.StartOver();
        Render();
    }

    private void Close() {
        if (!IsOpen) return;
        EndBinding();
        if (ShowsSteel) ReleaseSteelInput();
        _shade.SetActive(false);
        PadNavigation.KeyboardMenu = null;
        if (_vanilla != null) _vanilla.interactable = _vanillaInput;
        if (InPause && _entry != null && _entry.IsInteractable()) _entry.Select();
        _vanilla = null;
        _entry = null;
        _leave = false;
    }

    internal void Reset() {
        Close();
        _afterResume = null;
        _holdStart = -1;
        _toast = _notice.text = "";
        _shownRequester = "";
    }

    private void Toast(string text) {
        _toast = text;
        _toastUntil = Time.unscaledTime + 4;
        _notice.font = Resources.FontManager.UIFontRegular;
    }

    internal void Tick(bool online, bool otherModal, MenuButton? entry) {
        var game = global::GameManager.SilentInstance;
        if (game != null && game.GameState != GameState.MAIN_MENU && _save.SteelPending) {
            TickSteel(online);
            return;
        }
        if (ShowsSteel) {
            Close();
            return;
        }
        if (!online || game == null || game.GameState == GameState.MAIN_MENU) {
            Reset();
            return;
        }
        if (IsOpen && (!InPause || otherModal)) Close();
        var now = Time.unscaledTime;
        if (_afterResume is { } action) {
            if (UIManager.instance?.uiState == UIState.PLAYING && game.GameState == GameState.PLAYING && !game.isPaused &&
                !game.IsInSceneTransition) {
                _afterResume = null;
                action();
            } else if (now > _resumeBy) {
                _afterResume = null;
                Toast(Pick("Couldn't resume the game", "未能退出暂停"));
            }
        }
        var pending = _save.QuickRequester;
        if (pending.Length == 0) _shownRequester = "";
        if (!otherModal && Application.isFocused && pending.Length > 0 && _shownRequester != pending && InPause &&
            entry != null && _listening == null) {
            _shownRequester = pending;
            if (!IsOpen) Open(entry);
            else ChangePage(Page.Request);
        }
        if (!IsOpen && pending.Length != 0) {
            var binding = _settings.Keybinds.QuickLoad;
            var pad = binding.GetControllerButtonBinding();
            var shortcut = InputHandler._controllerPressed && pad != InputControlType.None ? pad.ToString() : binding.GetKeyOrMouseBinding().ToString();
            _notice.text = Pick($"Load request · {pending} · Hold {shortcut} to accept or pause to reply",
                $"读档请求 · {pending} · 长按 {shortcut} 同意，或暂停答复");
        } else _notice.text = now < _toastUntil ? _toast : "";
        if (!Application.isFocused || otherModal) {
            _holdStart = -1;
            return;
        }
        if (IsOpen) {
            _holdStart = -1;
            TickMenu();
            return;
        }
        if (!CanUseShortcut() || _afterResume != null || _save.QuickBusy) {
            _holdStart = -1;
            return;
        }
        var keys = _settings.Keybinds;
        if (keys.QuickSave.WasPressed && _save.QuickIsHost) _save.QuickSaveNow();
        if (keys.QuickLoad.WasPressed) {
            _holdRequest = pending;
            _holdPlace = pending.Length != 0 ? pending : _save.QuickSlotLabel(false);
            if (_holdPlace.Length == 0) {
                Toast(Pick("No team quick save yet", "暂无全队快速档"));
                return;
            }
            _holdStart = now;
        }
        if (!keys.QuickLoad.IsPressed || pending != _holdRequest) _holdStart = -1;
        if (_holdStart < 0) return;
        var fraction = Mathf.Clamp01((now - _holdStart) / HoldTime);
        if (fraction >= 1f) {
            _holdStart = -1;
            if (_holdRequest.Length != 0) _save.QuickAnswerRequest(true);
            else _save.QuickLoadNow(false);
        } else {
            _notice.text = Pick($"Quick load · {_holdPlace} · {fraction:P0}", $"快速读档 · {_holdPlace} · {fraction:P0}");
        }
    }

    private static bool CanUseShortcut() {
        if (PlayerData.instance is not { isInventoryOpen: false }) return false;
        if (UIManager.instance?.uiState == UIState.PLAYING) return true;
        var hero = HeroController.SilentInstance;
        return hero != null && (hero.cState.dead || PlayerTargetRegistry.IsPlayerDown(hero.gameObject));
    }

    private static bool ButtonsHeld() {
        var actions = InputHandler.Instance.inputActions;
        return actions.MenuSubmit.IsPressed || actions.MenuCancel.IsPressed || Input.GetMouseButton(0);
    }

    private void TickMenu() {
        if (_listening != null) {
            TickBinding();
            return;
        }
        var actions = InputHandler.Instance.inputActions;
        if (Time.frameCount == _openedFrame) return;
        if (_waitForRelease) {
            _waitForRelease = ButtonsHeld();
            return;
        }
        if (_leave) {
            if (!ButtonsHeld()) Close();
            return;
        }
        if (actions.MenuCancel.WasPressed) {
            if (_page == Page.Bindings) ChangePage(Page.Saves);
            else _leave = true;
            return;
        }
        if (_page == Page.Request && _save.QuickRequester.Length == 0) ChangePage(Page.Saves);
        if (Time.unscaledTime >= _refreshAt) Render();
        PadNavigation.KeepSelection(_panel);
    }

    private void Render() {
        _refreshAt = Time.unscaledTime + .25f;
        _rowsUsed = 0;
        _hint.text = "";
        if (ShowsSteel) {
            foreach (var row in _rows) row.Detail.text = "";
            RenderSteel();
        } else if (_page == Page.Request) {
            _title.text = Pick("Teammate requests a load", "队友请求读档");
            var requester = _save.QuickRequester;
            _hint.text = requester;
            Add(Pick("Decline", "拒绝"), () => { _save.QuickAnswerRequest(false); ChangePage(Page.Saves); });
            Add(Pick("Load for everyone", "确认全队读档"), () => FromMenu(() => {
                if (_save.QuickRequester == requester) _save.QuickAnswerRequest(true);
            }));
        } else if (_page == Page.Bindings) {
            _title.text = Pick("Shortcut bindings", "快捷键设置");
            _hint.text = _bindingFeedback;
            BindRow(_settings.Keybinds.QuickSave, false);
            BindRow(_settings.Keybinds.QuickLoad, false);
            BindRow(_settings.Keybinds.QuickSave, true);
            BindRow(_settings.Keybinds.QuickLoad, true);
            Add(Pick("Restore F5 / F9 defaults", "恢复默认 F5 / F9"), () => {
                _settings.Keybinds.QuickSave.ResetBindings();
                _settings.Keybinds.QuickLoad.ResetBindings();
                _settings.Save();
                Render();
            });
            Add(Pick("Back", "返回"), () => ChangePage(Page.Saves));
        } else {
            _title.text = Pick("Team quick save", "全队快速存档");
            if (_save.QuickIsHost) Add(Pick("Quick save", "快速存档"), () => FromMenu(_save.QuickSaveNow), !_save.QuickBusy);
            else _hint.text = Pick("The host confirms team loads.", "全队读档由房主确认。");
            AddLoad(false);
            AddLoad(true);
            if (_save.QuickRequester.Length != 0) Add(Pick("Reply to load request", "答复读档请求"), () => ChangePage(Page.Request));
            Add(Pick("Shortcut bindings", "快捷键设置"), () => ChangePage(Page.Bindings));
            Add(Pick("Back", "返回"), () => _leave = true);
        }
        for (var i = _rowsUsed; i < _rows.Length; i++) _rows[i].Button.gameObject.SetActive(false);
        if (ShowsSteel) LayoutSteelChoices();
    }

    private void AddLoad(bool previous) {
        var slot = _save.QuickSlotLabel(previous);
        var label = previous ? Pick("Load previous", "读取上一次") : Pick("Quick load", "读取快速档");
        if (!_save.QuickIsHost) label = previous ? Pick("Request previous save", "请求读取上一次") : Pick("Request quick load", "请求读取快速档");
        Add(label + " · " + (slot.Length == 0 ? Pick("Empty", "暂无存档") : slot),
            () => FromMenu(() => _save.QuickLoadNow(previous)), !_save.QuickBusy && slot.Length != 0);
    }

    private void Add(string label, Action action, bool enabled = true) {
        var index = _rowsUsed++;
        var row = _rows[index];
        row.Button.gameObject.SetActive(true);
        row.Button.interactable = enabled;
        row.Label.color = enabled ? Color.white : Color.gray;
        row.Label.text = label;
        _commands[index] = action;
    }

    private void Choose(int index) {
        if (_waitForRelease || _leave || Time.frameCount == _openedFrame || _listening != null ||
            index >= _rowsUsed || !_rows[index].Button.IsInteractable()) return;
        if (ShowsSteel && (!Application.isFocused || !_save.SteelPending ||
            _steelRevision != _save.SteelRevision || _steelChoiceFrame == Time.frameCount)) return;
        _steelChoiceFrame = Time.frameCount;
        _commands[index]?.Invoke();
    }

    private void FromMenu(Action action) {
        Close();
        _afterResume = action;
        _resumeBy = Time.unscaledTime + 4;
        UIManager.instance.TogglePauseGame();
    }

    private void BindRow(PlayerAction action, bool pad) {
        var name = action == _settings.Keybinds.QuickSave ? Pick("Quick save", "快速存档") : Pick("Quick load", "快速读档");
        var binding = pad ? action.GetControllerButtonBinding().ToString() : action.GetKeyOrMouseBinding().ToString();
        if (binding == "None" || binding.Length == 0) binding = Pick("Unbound", "未绑定");
        Add(name + " · " + (pad ? Pick("Gamepad", "手柄") : Pick("Keyboard", "键盘")) + " · " + binding, () => {
            _listening = action;
            _listenOnPad = pad;
            _listenStarted = false;
            _listenUntil = Time.unscaledTime + 12;
            _menuInput.interactable = false;
            _hint.text = Pick("Press a new binding · Esc or wait to cancel", "按下新的按键 · Esc 或等待即可取消");
        });
    }

    private void TickBinding() {
        var action = _listening!;
        if (Input.GetKeyDown(KeyCode.Escape) || Time.unscaledTime >= _listenUntil) {
            EndBinding();
            return;
        }
        if (_listenStarted || ButtonsHeld()) return;
        _listenStarted = true;
        var type = _listenOnPad ? BindingSourceType.DeviceBindingSource : BindingSourceType.KeyBindingSource;
        action.ListenOptions = new BindingListenOptions {
            IncludeKeys = !_listenOnPad,
            IncludeControllers = _listenOnPad,
            IncludeNonStandardControls = false,
            OnBindingFound = (_, source) => source is DeviceBindingSource ||
                source is KeyBindingSource { Control.IncludeCount: 1 } key && key.Control.GetInclude(0) != Key.Escape,
            OnBindingAdded = (_, _) => {
                _settings.Save();
                EndBinding();
            },
            OnBindingRejected = (_, _, _) => {
                _bindingFeedback = Pick("Binding already in use", "该按键已被占用");
                EndBinding();
            }
        };
        action.ListenForBindingReplacing(action.Bindings.FirstOrDefault(b => b.BindingSourceType == type));
    }

    private void EndBinding() {
        if (_listening == null) return;
        var action = _listening;
        _listening = null;
        action.StopListeningForBinding();
        action.ListenOptions = null;
        _menuInput.interactable = true;
        _openedFrame = Time.frameCount;
        _waitForRelease = true;
        Render();
    }
}
