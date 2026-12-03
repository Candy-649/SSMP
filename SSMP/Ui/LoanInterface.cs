using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using InControl;
using SSMP.Game.Client;
using SSMP.Game.Client.Save;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static SSMP.Util.Lang;

namespace SSMP.Ui;

internal sealed class LoanInterface {
    private enum Page { Closed, Peers, Borrow, Repay, ConfirmRepay, Offer, Guidance }
    private enum Origin { Settings, Shop, Incoming }

    private readonly UiManager _ui;
    private readonly CoopSave _loans;
    private readonly NetClient _net;
    private readonly ModSettings _settings;
    private readonly GameObject _shade;
    private readonly Button _entry;
    private readonly Text _entryLabel;
    private readonly Text _notice, _title, _body, _amount, _message;
    private readonly RectTransform _panel, _selection;
    private bool _hasDialogueSkin;
    private readonly List<(Button Button, Text Label)> _buttons = [];
    private readonly List<(string Label, Action Press, bool Enabled)> _choices = [];
    private readonly List<EventSystem> _navigation = [];
    private HeroActions? _heroActions;
    private GameObject? _lastSelection;
    private bool _heroEnabled, _keysEnabled, _cursorVisible;
    private Origin _origin;
    private (Page Page, int Focus, string Error)? _underOffer;
    private bool _closing, _waitingForRelease;
    private bool FromShop => _origin == Origin.Shop;
    private int _focus, _value, _shortage, _shopCost, _openedFrame, _lastActionFrame;
    private int _guidePage;
    private float _nextRefresh, _toastUntil;
    private string _peer = "", _request = "", _error = "", _toast = "";
    private Page _page;
    internal bool IsOpen => _page != Page.Closed;

    public LoanInterface(UiManager ui, CoopSave loans, NetClient net, ModSettings settings) {
        _ui = ui;
        _loans = loans;
        _net = net;
        _settings = settings;

        var root = Rect("SSMP Rosary loans", UiManager.UiGameObject!.transform, 0, 0, 0, 0);
        Stretch(root);
        var canvas = root.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 31000;
        root.gameObject.AddComponent<GraphicRaycaster>();
        (_entry, _entryLabel) = MakeButton(root, 0, -425, 560, 52, OpenEntry);
        _notice = Label(root, 0, 335, 1000, 66, 24);
        _notice.gameObject.AddComponent<Outline>().effectColor = Color.black;
        _entry.gameObject.SetActive(false);

        var shade = Rect("Modal backdrop", root, 0, 0, 0, 0);
        Stretch(shade);
        shade.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, .64f);
        _shade = shade.gameObject;
        _panel = Rect("Dialogue", shade, 0, 0, 1180, 600);
        _panel.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, .86f);
        _title = Label(_panel, 0, 0, 870, 60, 44);
        _body = Label(_panel, 0, 0, 870, 78, 27);
        _amount = Label(_panel, 0, 0, 820, 60, 38);
        _message = Label(_panel, 0, 0, 920, 48, 22);
        _message.color = new Color(.83f, .83f, .83f);
        for (var i = 0; i < 8; i++) {
            var index = i;
            var action = MakeButton(_panel, 0, 0, 324, 48, () => Press(index));
            var hover = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
            hover.callback.AddListener(_ => {
                if (_closing || !action.Button.interactable || index >= _choices.Count) return;
                _focus = index;
                ShowFocus();
            });
            action.Button.gameObject.AddComponent<EventTrigger>().triggers.Add(hover);
            _buttons.Add(action);
        }
        _selection = Rect("Menu selection", _panel, 0, 0, 0, 48);
        _entryLabel.gameObject.AddComponent<Outline>().effectColor = Color.black;
        _shade.SetActive(false);
    }

    private static RectTransform Rect(string name, Transform parent, float x, float y, float w, float h) {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(w, h);
        return rect;
    }

    private static void Stretch(RectTransform rect) {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    private static Text Label(Transform parent, float x, float y, float w, float h, int size) {
        var text = Rect("Label", parent, x, y, w, h).gameObject.AddComponent<Text>();
        text.font = Resources.FontManager.UIFontRegular;
        text.fontSize = size;
        text.alignment = TextAnchor.MiddleCenter;
        text.supportRichText = false;
        text.raycastTarget = false;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 17;
        text.resizeTextMaxSize = size;
        return text;
    }

    private static (Button Button, Text Label) MakeButton(Transform parent, float x, float y, float w, float h, Action press) {
        var rect = Rect("Loan action", parent, x, y, w, h);
        rect.gameObject.AddComponent<Image>().color = Color.clear;
        var label = Label(rect, 0, 0, w - 36, h, 26);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = label;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() => press());
        return (button, label);
    }

    private static bool InSettings => UIManager.instance is {
        uiState: UIState.PAUSED, menuState: MainMenuState.OPTIONS_MENU
    };

    private static bool InReplyMenu => UIManager.instance is {
        uiState: UIState.PAUSED, menuState: MainMenuState.PAUSE_MENU or MainMenuState.OPTIONS_MENU
    };

    private static bool CanShowIncoming() {
        var game = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (game == null || game.IsInSceneTransition || hero == null || hero.cState.dead ||
            hero.cState.hazardDeath || hero.cState.hazardRespawning || hero.cState.transitioning ||
            PlayerTargetRegistry.IsPlayerDown(hero.gameObject) || CoopMessageBox.IsOpen ||
            PlayerData.instance is not { isInventoryOpen: false }) return false;
        return InReplyMenu || (UIManager.instance?.uiState == UIState.PLAYING && game.GameState == GameState.PLAYING &&
            hero.acceptingInput && !hero.controlReqlinquished);
    }

    private bool ContextValid() => Application.isFocused && !UiManager.InternalChatBox.IsOpen && (_origin switch {
        Origin.Shop => _ui.ShopLoanContextValid?.Invoke() == true,
        Origin.Settings => InSettings,
        _ => InReplyMenu && CanShowIncoming()
    });

    public void Tick() {
        if (!_net.IsConnected || global::GameManager.instance == null ||
            global::GameManager.instance.GameState == GameState.MAIN_MENU) {
            if (IsOpen || _entry.gameObject.activeSelf || _notice.text.Length != 0) Reset();
            return;
        }

        if (IsOpen && !ContextValid()) {
            Reset();
            return;
        }
        if (_closing) {
            if (!ClosingButtonHeld()) {
                if (_underOffer is { } previous) {
                    _underOffer = null;
                    _closing = false;
                    _lastActionFrame = Time.frameCount;
                    (_page, _focus, _error) = previous;
                    Render();
                } else Reset();
            }
            return;
        }

        if (Time.unscaledTime >= _nextRefresh) {
            _nextRefresh = Time.unscaledTime + .2f;
            if (!IsOpen) UpdateClosed();
            else if (_page != Page.Offer && _loans.NextLoanRequest is { } pending) {
                _underOffer = (_page, _focus, _error);
                _request = pending.Id;
                _openedFrame = _lastActionFrame = Time.frameCount;
                _waitingForRelease = ClosingButtonHeld();
                Go(Page.Offer);
            } else Render();
        }
        if (!IsOpen || _closing || Time.frameCount == _openedFrame || _choices.Count == 0) return;
        if (_waitingForRelease) {
            _waitingForRelease = ClosingButtonHeld();
            _lastActionFrame = Time.frameCount;
            return;
        }

        if (Input.GetKeyDown(KeyCode.Escape) || Pad(InputControlType.Action2)) {
            Back();
        } else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) ||
                   Input.GetKeyDown(KeyCode.Space) || Pad(InputControlType.Action1)) {
            Press(_focus);
        } else {
            var delta = Input.GetKeyDown(KeyCode.LeftArrow) || Pad(InputControlType.DPadLeft) || Pad(InputControlType.LeftStickLeft) ? -1 :
                Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.Tab) || Pad(InputControlType.DPadRight) || Pad(InputControlType.LeftStickRight) ? 1 :
                Input.GetKeyDown(KeyCode.UpArrow) || Pad(InputControlType.DPadUp) || Pad(InputControlType.LeftStickUp) ? -2 :
                Input.GetKeyDown(KeyCode.DownArrow) || Pad(InputControlType.DPadDown) || Pad(InputControlType.LeftStickDown) ? 2 : 0;
            if (delta != 0) {
                var next = Mathf.Clamp(_focus + delta, 0, _choices.Count - 1);
                while (next >= 0 && next < _choices.Count && !_choices[next].Enabled) {
                    next += System.Math.Sign(delta);
                }
                if (next >= 0 && next < _choices.Count) _focus = next;
                ShowFocus();
            }
        }
    }

    private static bool Pad(InputControlType control) => InputManager.ActiveDevice.GetControl(control).WasPressed;

    private static bool ClosingButtonHeld() => Input.GetKey(KeyCode.Escape) || Input.GetKey(KeyCode.Return) ||
        Input.GetKey(KeyCode.KeypadEnter) || Input.GetKey(KeyCode.Space) || Input.GetMouseButton(0) ||
        InputManager.ActiveDevice.GetControl(InputControlType.Action1).IsPressed ||
        InputManager.ActiveDevice.GetControl(InputControlType.Action2).IsPressed;

    private void UpdateClosed() {
        var available = Application.isFocused && !UiManager.InternalChatBox.IsOpen && !_ui.ConnectInterface.PersonalTextInputActive;
        var pending = available ? _loans.NextLoanRequest : null;
        if (pending != null && CanShowIncoming()) {
            if (InReplyMenu) {
                Begin(Origin.Incoming, pending);
                if (IsOpen) return;
            }
            _notice.text = Pick($"{pending.Name} asks for {pending.Amount} rosaries · Pause to reply",
                $"{pending.Name} 想借 {pending.Amount} 枚念珠 · 暂停即可答复");
        } else {
            _notice.text = Time.unscaledTime < _toastUntil ? _toast : "";
        }
        _shortage = available && UIManager.instance?.uiState != UIState.PAUSED ? _ui.ShopLoanShortage?.Invoke() ?? 0 : 0;
        _entry.gameObject.SetActive(_shortage > 0);
        if (_shortage > 0) _entryLabel.text = Pick($"Borrow the missing {_shortage}", $"借差额 {_shortage} 枚");
    }

    public void OpenFromSettings() {
        if (InSettings) Begin(Origin.Settings);
    }

    private void OpenEntry() {
        _shortage = _ui.ShopLoanShortage?.Invoke() ?? 0;
        if (_shortage > 0 && _ui.ShopLoanContextValid?.Invoke() == true) {
            _shopCost = _shortage + _loans.LooseRosaries;
            Begin(Origin.Shop);
        }
    }

    private void Begin(Origin origin, LoanRequest? incoming = null) {
        if (IsOpen || !_net.IsConnected || UiManager.InternalChatBox.IsOpen ||
            InputHandler.Instance?.inputActions is not { } actions) return;
        _origin = origin;
        _value = FromShop ? _shortage : 1;
        _waitingForRelease = ClosingButtonHeld();
        _openedFrame = Time.frameCount;
        _lastActionFrame = _openedFrame;
        _focus = 0;
        _error = "";
        _heroActions = actions;
        _heroEnabled = actions.Enabled;
        _keysEnabled = _settings.Keybinds.Enabled;
        actions.ClearInputState();
        actions.Enabled = false;
        _settings.Keybinds.ClearInputState();
        _settings.Keybinds.Enabled = false;
        _lastSelection = EventSystem.current?.currentSelectedGameObject;
        foreach (var system in UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None)) {
            if (!system.isActiveAndEnabled || !system.sendNavigationEvents) continue;
            _navigation.Add(system);
            system.sendNavigationEvents = false;
        }
        EventSystem.current?.SetSelectedGameObject(null);
        _cursorVisible = Cursor.visible;
        Cursor.visible = true;
        _entry.gameObject.SetActive(false);
        _notice.text = "";
        _shade.SetActive(true);

        var peers = _loans.LoanPeers;
        var first = peers.FirstOrDefault(p => p.Online) ?? peers.FirstOrDefault();
        _peer = first?.Key ?? "";
        _request = incoming?.Id ?? "";
        _page = incoming != null ? Page.Offer : FromShop && peers.Count(p => p.Online) == 1 ? Page.Borrow : Page.Peers;
        Render();
    }

    public void Reset() {
        if (IsOpen) {
            if (_heroActions != null) {
                _heroActions.ClearInputState();
                _heroActions.Enabled = _heroEnabled;
                _heroActions = null;
            }
            _settings.Keybinds.ClearInputState();
            _settings.Keybinds.Enabled = _keysEnabled;
            foreach (var system in _navigation) {
                if (system != null) system.sendNavigationEvents = true;
            }
            _navigation.Clear();
            if (_lastSelection != null && _lastSelection.activeInHierarchy) {
                EventSystem.current?.SetSelectedGameObject(_lastSelection);
            }
            _lastSelection = null;
            Cursor.visible = _cursorVisible;
        }
        _closing = false;
        _underOffer = null;
        _page = Page.Closed;
        _shade.SetActive(false);
        _entry.gameObject.SetActive(false);
        _notice.text = "";
        _nextRefresh = 0;
    }

    private void Go(Page page, int focus = 0) {
        _page = page;
        _focus = focus;
        _error = "";
        Render();
    }

    private void Back() {
        if (_page == Page.Offer) Decline();
        else if (_page == Page.ConfirmRepay) Go(Page.Repay);
        else if (!FromShop && _page != Page.Peers) Go(Page.Peers);
        else _closing = true;
    }

    private void Decline() => Complete(_loans.AnswerLoan(_request, false), Pick("Request declined", "已婉拒请求"));

    private void Complete(string? error, string success) {
        if (error != null) {
            _error = error;
            Render();
            return;
        }
        _toast = success;
        _toastUntil = Time.unscaledTime + 4;
        _closing = true;
    }

    private void Render() {
        var peers = _loans.LoanPeers;
        var peer = peers.FirstOrDefault(p => p.Key == _peer);
        var cash = _loans.LooseRosaries;
        if (FromShop && _page != Page.Offer) {
            var missing = System.Math.Max(0, _shopCost - cash);
            if (missing == 0) {
                Complete(null, Pick("You can afford the item now.", "身上的念珠已经够购买这件商品了。"));
                return;
            }
            if (_value == _shortage) _value = missing;
            _shortage = missing;
        }
        _choices.Clear();
        _amount.text = "";
        _message.text = _error.Length != 0 ? _error : InputHandler._controllerPressed
            ? Pick("D-pad to move · A to select · B to go back", "方向键移动 · A 确认 · B 返回")
            : Pick("Arrow keys to move · Enter to select · Esc to go back", "方向键移动 · 回车确认 · Esc 返回");

        if (_page == Page.Guidance) {
            ShowGuidance();
        } else if (_page == Page.Offer) {
            var offer = _loans.FindLoanRequest(_request);
            if (offer == null) {
                _closing = true;
                return;
            }
            if (_error.Length == 0) {
                _message.text = InputHandler._controllerPressed ? Pick("A to select · B to decline", "A 确认 · B 婉拒") :
                    Pick("Enter to select · Esc to decline", "回车确认 · Esc 婉拒");
            }
            ShowOffer(offer, cash);
        } else if (_page == Page.Peers) {
            ShowPeers(peers, peer, cash);
        } else if (peer == null || !peer.Online) {
            _title.text = Pick("Teammate unavailable", "队友已离线");
            _body.text = Pick("Choose another teammate or come back later.", "可以选择其他队友，或稍后再试。");
            Choice(Pick("Back", "返回"), () => Go(Page.Peers));
        } else if (_page == Page.ConfirmRepay) {
            ShowRepaymentConfirmation(peer, cash);
        } else {
            ShowAmount(peer, cash);
        }
        _focus = Mathf.Clamp(_focus, 0, _choices.Count - 1);
        if (!_choices[_focus].Enabled) _focus = _choices.FindIndex(choice => choice.Enabled);
        var height = 430 + 55 * ((_choices.Count + 1) / 2);
        _panel.sizeDelta = new Vector2(_panel.sizeDelta.x, height);
        var top = height / 2f - 90;
        _title.rectTransform.anchoredPosition = new Vector2(0, top);
        _body.rectTransform.anchoredPosition = new Vector2(0, top - 72);
        _amount.rectTransform.anchoredPosition = new Vector2(0, top - 144);
        _message.rectTransform.anchoredPosition = new Vector2(0, -height / 2f + 70);
        if (Time.frameCount == _openedFrame) PrepareDialogue();
        for (var i = 0; i < _buttons.Count; i++) {
            var (button, label) = _buttons[i];
            button.gameObject.SetActive(i < _choices.Count);
            if (i >= _choices.Count) continue;
            button.interactable = _choices[i].Enabled;
            label.text = _choices[i].Label;
            var x = i == _choices.Count - 1 && i % 2 == 0 ? 0 : i % 2 == 0 ? -174 : 174;
            ((RectTransform) button.transform).anchoredPosition = new Vector2(x, top - 218 - (i / 2) * 55);
        }
        ShowFocus();
    }

    private void ShowOffer(LoanRequest offer, int cash) {
        _title.text = Pick($"Lend to {offer.Name}?", $"借给{offer.Name}？");
        _amount.text = Pick($"{offer.Amount} rosaries", $"{offer.Amount} 枚念珠");
        _body.text = cash >= offer.Amount
            ? Pick($"Carrying {cash} · After lending {cash - offer.Amount}", $"身上有 {cash} 枚 · 借出后剩 {cash - offer.Amount} 枚")
            : Pick($"Carrying {cash} · Not enough loose rosaries", $"身上有 {cash} 枚 · 散装念珠不足");
        Choice(Pick("Decline", "婉拒"), Decline);
        Choice(Pick("Lend rosaries", "确认借出"), () => Complete(_loans.AnswerLoan(offer.Id, true), Pick("Loan approved", "已同意借出")), cash >= offer.Amount);
    }

    private void ShowPeers(IReadOnlyList<LoanPeer> peers, LoanPeer? peer, int cash) {
        var showGuide = !FromShop && _ui.NeedleSelection.HasChoices;
        _title.text = Pick("Rosary loans", "念珠往来");
        _body.text = peer == null ? Pick("No teammates available", "暂无队友") :
            Pick($"{peer.Name}{(peer.Online ? "" : " · Offline")}\nYou owe {peer.Owed} · Owed to you {peer.OwedToYou}",
                $"{peer.Name}{(peer.Online ? "" : " · 离线")}\n你欠对方 {peer.Owed} 枚 · 对方欠你 {peer.OwedToYou} 枚");
        _amount.text = Pick($"Carrying {cash}", $"身上有 {cash} 枚");
        var available = (FromShop ? peers.Where(p => p.Online) : peers).ToArray();
        if (available.Length > 1) {
            void Move(int delta) {
                var i = Array.FindIndex(available, p => p.Key == _peer);
                _peer = available[(i + delta + available.Length) % available.Length].Key;
                Render();
            }
            Choice(Pick("Previous teammate", "上一位队友"), () => Move(-1));
            Choice(Pick("Next teammate", "下一位队友"), () => Move(1));
        } else if (peer == null && available.Length == 1) {
            _peer = available[0].Key;
        }
        Choice(Pick("Borrow", "借念珠"), () => { _value = FromShop ? _shortage : 1; Go(Page.Borrow); }, peer?.Online == true);
        if (!FromShop) {
            Choice(Pick("Repay", "还念珠"), () => { _value = System.Math.Min(cash, peer!.Owed); Go(Page.Repay); },
                peer?.Online == true && peer.Owed > 0 && cash > 0);
        }
        if (showGuide) {
            Choice(Pick("Choose needle target", "选择绣针指引队友"), () => {
                _guidePage = 0;
                Go(Page.Guidance);
            });
        }
        Choice(Pick("Close", "关闭"), () => _closing = true);
    }

    private void ShowGuidance() {
        const int pageSize = 4;
        var selection = _ui.NeedleSelection;
        var players = selection.Choices();
        var current = selection.Target;
        var lastPage = System.Math.Max(0, (players.Length - 1) / pageSize);
        _guidePage = Mathf.Clamp(_guidePage, 0, lastPage);
        _title.text = Pick("Silk needle", "红丝绣针");
        _body.text = players.Length == 0 ? Pick("No visible teammates", "暂无可见队友")
            : current == null ? Pick("Choose a teammate to follow", "选择要跟随的队友")
            : Pick($"Following {current.Username}", $"正在指向 {current.Username}");
        for (var i = _guidePage * pageSize; i < players.Length && i < (_guidePage + 1) * pageSize; i++) {
            var player = players[i];
            var sameName = players.Count(other => other.Username == player.Username) > 1;
            var label = sameName ? $"{player.Username} (#{player.Id})" : player.Username;
            Choice(label, () => {
                selection.Select(player);
                Render();
            });
        }
        if (lastPage > 0) {
            Choice(Pick("Previous page", "上一页"), () => { _guidePage--; Go(Page.Guidance); }, _guidePage > 0);
            Choice(Pick("Next page", "下一页"), () => { _guidePage++; Go(Page.Guidance); }, _guidePage < lastPage);
        }
        Choice(Pick("Back", "返回"), Back);
    }

    private void ShowRepaymentConfirmation(LoanPeer peer, int cash) {
        _title.text = Pick($"Repay {peer.Name}?", $"归还给{peer.Name}？");
        _body.text = Pick($"Debt after repayment: {System.Math.Max(0, peer.Owed - _value)} · Wallet: {System.Math.Max(0, cash - _value)}",
            $"归还后还欠 {System.Math.Max(0, peer.Owed - _value)} 枚 · 身上剩 {System.Math.Max(0, cash - _value)} 枚");
        _amount.text = Pick($"{_value} rosaries", $"{_value} 枚念珠");
        Choice(Pick("Back", "返回"), Back);
        Choice(Pick("Confirm repayment", "确认归还"), () => Complete(_loans.RepayLoan(peer.Key, _value),
            Pick("Repayment submitted", "已提交还款")), _value > 0 && _value <= System.Math.Min(cash, peer.Owed));
    }

    private void ShowAmount(LoanPeer peer, int cash) {
        var repay = _page == Page.Repay;
        var max = repay ? System.Math.Min(cash, peer.Owed) : System.Math.Max(0, GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money) - cash);
        _value = max == 0 ? 0 : System.Math.Min(max, System.Math.Max(1, _value));
        _title.text = repay ? Pick($"Repay {peer.Name}", $"归还给{peer.Name}") : Pick($"Borrow from {peer.Name}", $"向{peer.Name}借念珠");
        _body.text = repay ? Pick($"Carrying {cash} · You owe {peer.Owed}", $"身上有 {cash} 枚 · 还欠 {peer.Owed} 枚") :
            FromShop ? Pick($"Carrying {cash} · Short {_shortage} at the shop", $"身上有 {cash} 枚 · 购买商品还差 {_shortage} 枚")
            : Pick($"Carrying {cash} loose rosaries", $"身上有 {cash} 枚散装念珠");
        _amount.text = Pick($"{_value} rosaries", $"{_value} 枚念珠");
        ChooseDelta(-10, max);
        ChooseDelta(10, max);
        ChooseDelta(-1, max);
        ChooseDelta(1, max);
        if (repay || FromShop) {
            Choice(repay ? Pick("Maximum repayment", "归还可还金额") : Pick("Shop shortfall", "借差额"),
                () => { _value = repay ? max : _shortage; Render(); });
        }
        if (FromShop && Time.frameCount == _openedFrame) _focus = _choices.Count;
        Choice(repay ? Pick("Review repayment", "核对还款") : Pick("Send request", "发送请求"), () => {
            if (repay) Go(Page.ConfirmRepay);
            else Complete(_loans.RequestLoan(peer.Key, _value), Pick("Loan request sent", "借款请求已发送"));
        }, _value > 0);
        Choice(Pick("Back", "返回"), Back);
    }

    private void ChooseDelta(int delta, int max) {
        Choice(delta > 0 ? $"+{delta}" : delta.ToString(), () => {
            _value = (int)System.Math.Min(max, System.Math.Max(1L, (long)_value + delta));
            Render();
        }, delta < 0 ? _value > 1 : _value < max);
    }

    private void Choice(string name, Action action, bool enabled = true) => _choices.Add((name, action, enabled));

    private void Press(int index) {
        if (_closing || _waitingForRelease || !IsOpen || Time.frameCount == _lastActionFrame || index < 0 ||
            index >= _choices.Count || !_choices[index].Enabled) return;
        _lastActionFrame = Time.frameCount;
        _focus = index;
        _choices[index].Press();
    }

    private void PrepareDialogue() {
        if (!_hasDialogueSkin) _hasDialogueSkin = DialoguePanel.TryStyle(_panel);
        var font = Resources.FontManager.UIFontRegular;
        foreach (var label in _panel.GetComponentsInChildren<Text>(true)) label.font = font;
        _entryLabel.font = _notice.font = font;
        if (_selection.childCount == 0) {
            var template = UIManager.instance?.pauseMenuScreen?.defaultHighlight as MenuSelectable;
            if (template == null || template.leftCursor == null || template.rightCursor == null) {
                template = UIManager.instance?.GenericMessageCanvas?.transform.Find("Panel/Buttons/OkButton")?.GetComponent<MenuButton>();
            }
            if (template?.leftCursor?.transform is not RectTransform || template.rightCursor?.transform is not RectTransform) return;
            CopyCursor(template.leftCursor, 0);
            CopyCursor(template.rightCursor, 1);
        }
        foreach (var cursor in _selection.GetComponentsInChildren<Animator>()) {
            cursor.SetTrigger("show");
        }
    }

    private void CopyCursor(Animator source, float anchorX) {
        var cursor = UnityEngine.Object.Instantiate(source, _selection, false);
        var rect = (RectTransform) cursor.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(anchorX, .5f);
        rect.anchoredPosition = Vector2.zero;
        foreach (var graphic in cursor.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        cursor.gameObject.SetActive(true);
        cursor.updateMode = AnimatorUpdateMode.UnscaledTime;
    }

    private void ShowFocus() {
        for (var i = 0; i < _choices.Count; i++) {
            var (button, label) = _buttons[i];
            var selected = i == _focus;
            label.color = !button.interactable ? Color.gray : selected ? Color.white : new Color(.84f, .84f, .84f);
            label.fontStyle = selected && _selection.childCount == 0 ? FontStyle.Bold : FontStyle.Normal;
            if (!selected) continue;
            _selection.anchoredPosition = ((RectTransform) button.transform).anchoredPosition;
            var width = Mathf.Min(label.preferredWidth, label.rectTransform.rect.width);
            _selection.sizeDelta = new Vector2(width + 34, 48);
        }
    }
}
