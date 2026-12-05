using System;
using System.Collections.Generic;
using SSMP.Networking.Matchmaking.Protocol;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using SSMP.Util;

namespace SSMP.Ui.Component;

/// <summary>
/// A full-screen overlay panel that displays public lobbies from MMS.
/// Includes Back and Refresh buttons at the bottom.
/// </summary>
internal class LobbyBrowserPanel : IRootedComponent {
    /// <summary>The root GameObject for this panel.</summary>
    private GameObject GameObject { get; }

    /// <inheritdoc />
    public GameObject Root => GameObject;

    /// <summary>Content container for the scrollable lobby list.</summary>
    private readonly RectTransform _content;

    /// <summary>Text displayed when no lobbies are available.</summary>
    private readonly Text _emptyText;

    /// <summary>List of instantiated lobby entry GameObjects.</summary>
    private readonly List<GameObject> _lobbyEntries = [];

    /// <summary>Callback invoked when a lobby is selected.</summary>
    private Action<PublicLobbyInfo>? _onLobbySelected;

    /// <summary>Callback invoked when Back is pressed.</summary>
    private Action? _onBack;

    /// <summary>Callback invoked when Refresh is pressed.</summary>
    private Action? _onRefresh;

    /// <summary>Tracks the panel's own active state.</summary>
    private bool _activeSelf;

    /// <summary>Parent component group for visibility management.</summary>
    private readonly ComponentGroup _componentGroup;

    /// <summary>Height of each lobby entry row.</summary>
    private const float EntryHeight = 50f;

    /// <summary>Vertical spacing between lobby entries.</summary>
    private const float EntrySpacing = 8f;

    /// <summary>Padding around panel edges.</summary>
    private const float Padding = 15f;

    /// <summary>Height of the header text.</summary>
    private const float HeaderHeight = 35f;

    /// <summary>Height of the bottom button area.</summary>
    private const float ButtonAreaHeight = 60f;

    public LobbyBrowserPanel(ComponentGroup parent, Vector2 position, Vector2 size) {
        // Create main container - no background, sits inside existing panel
        GameObject = new GameObject("LobbyBrowserPanel");
        var rect = GameObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
        rect.sizeDelta = size;
        rect.pivot = new Vector2(0.5f, 1f); // Top-center pivot to align with content area

        var heading = NativeMenuAction.CreateLabel(rect, "Header", Lang.Pick("Public Rooms", "公开房间"), 26);
        var headerRect = heading.rectTransform;
        headerRect.anchorMin = new Vector2(0f, 1f);
        headerRect.anchorMax = new Vector2(1f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = Vector2.zero;
        headerRect.sizeDelta = new Vector2(0f, HeaderHeight);

        // Scroll view for lobby list (between header and buttons)
        var scrollView = new GameObject("ScrollView");
        var scrollRect = scrollView.AddComponent<ScrollRect>();
        var scrollRectTransform = scrollView.GetComponent<RectTransform>();
        scrollRectTransform.anchorMin = new Vector2(0f, 0f);
        scrollRectTransform.anchorMax = new Vector2(1f, 1f);
        scrollRectTransform.offsetMin = new Vector2(Padding, ButtonAreaHeight);
        scrollRectTransform.offsetMax = new Vector2(-Padding, -HeaderHeight - Padding);
        scrollView.transform.SetParent(GameObject.transform, false);

        // Viewport
        var viewport = new GameObject("Viewport");
        var viewportRect = viewport.AddComponent<RectTransform>();
        viewportRect.anchorMin = Vector2.zero;
        viewportRect.anchorMax = Vector2.one;
        viewportRect.offsetMin = Vector2.zero;
        viewportRect.offsetMax = Vector2.zero;
        var scrollHitArea = viewport.AddComponent<Image>();
        scrollHitArea.color = Color.clear;
        scrollHitArea.canvasRenderer.cullTransparentMesh = false;
        viewport.AddComponent<RectMask2D>();
        viewport.transform.SetParent(scrollView.transform, false);

        // Content container
        var content = new GameObject("Content");
        _content = content.AddComponent<RectTransform>();
        _content.anchorMin = new Vector2(0f, 1f);
        _content.anchorMax = new Vector2(1f, 1f);
        _content.pivot = new Vector2(0.5f, 1f);
        _content.anchoredPosition = Vector2.zero;
        _content.sizeDelta = new Vector2(0f, 0f);
        content.transform.SetParent(viewport.transform, false);

        scrollRect.viewport = viewportRect;
        scrollRect.content = _content;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.scrollSensitivity = 25f;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;

        // Empty message
        var emptyObj = new GameObject("EmptyText");
        var emptyRect = emptyObj.AddComponent<RectTransform>();
        emptyRect.anchorMin = new Vector2(0.5f, 0.5f);
        emptyRect.anchorMax = new Vector2(0.5f, 0.5f);
        emptyRect.pivot = new Vector2(0.5f, 0.5f);
        emptyRect.sizeDelta = new Vector2(size.x - 60f, 80f);
        _emptyText = emptyObj.AddComponent<WrappingText>();
        _emptyText.text = Lang.Pick(
            "No public lobbies found.\nClick Refresh to check again.",
            "没有找到公开房间。\n点刷新再看一次。"
        );
        _emptyText.font = Resources.FontManager.UIFontRegular;
        _emptyText.fontSize = 16;
        _emptyText.alignment = TextAnchor.MiddleCenter;
        _emptyText.color = new Color(0.5f, 0.5f, 0.5f, 1f);
        emptyObj.transform.SetParent(content.transform, false);

        // Bottom button area
        var buttonArea = new GameObject("ButtonArea");
        var buttonAreaRect = buttonArea.AddComponent<RectTransform>();
        buttonAreaRect.anchorMin = new Vector2(0f, 0f);
        buttonAreaRect.anchorMax = new Vector2(1f, 0f);
        buttonAreaRect.pivot = new Vector2(0.5f, 0f);
        buttonAreaRect.anchoredPosition = Vector2.zero;
        buttonAreaRect.sizeDelta = new Vector2(0f, ButtonAreaHeight);
        buttonArea.transform.SetParent(GameObject.transform, false);

        CreateAction(buttonAreaRect, "BackButton", Lang.Pick("Back", "返回"),
            new Vector2(.02f, .12f), new Vector2(.48f, .88f), () => _onBack?.Invoke(), 23);
        CreateAction(buttonAreaRect, "RefreshButton", Lang.Pick("Refresh", "刷新"),
            new Vector2(.52f, .12f), new Vector2(.98f, .88f), () => _onRefresh?.Invoke(), 23);

        _componentGroup = parent;
        _activeSelf = false;
        parent.AddComponent(this);
        GameObject.transform.SetParent(UiManager.UiGameObject!.transform, false);
        Object.DontDestroyOnLoad(GameObject);
        GameObject.SetActive(false);
    }

    private static void CreateAction(RectTransform parent, string name, string text,
        Vector2 anchorMin, Vector2 anchorMax, Action onClick, int fontSize) {
        var action = NativeMenuAction.Create(parent, name, text, onClick, fontSize);
        var btnRect = (RectTransform) action.Root.transform;
        btnRect.anchorMin = anchorMin;
        btnRect.anchorMax = anchorMax;
        btnRect.offsetMin = Vector2.zero;
        btnRect.offsetMax = Vector2.zero;

    }

    /// <summary>
    /// Sets the callback invoked when a lobby is selected for joining.
    /// </summary>
    /// <param name="callback">Callback receiving the selected lobby info.</param>
    public void SetOnLobbySelected(Action<PublicLobbyInfo> callback) => _onLobbySelected = callback;

    /// <summary>
    /// Sets the callback invoked when the Back button is pressed.
    /// </summary>
    /// <param name="callback">Callback to invoke on back.</param>
    public void SetOnBack(Action callback) => _onBack = callback;

    /// <summary>
    /// Does what the Back button does, for the back button of a gamepad.
    /// </summary>
    public void Back() => _onBack?.Invoke();

    /// <summary>
    /// Sets the callback invoked when the Refresh button is pressed.
    /// </summary>
    /// <param name="callback">Callback to invoke on refresh.</param>
    public void SetOnRefresh(Action callback) => _onRefresh = callback;

    /// <summary>
    /// Populates the panel with the given list of public lobbies.
    /// </summary>
    /// <param name="lobbies">List of lobbies to display, or null/empty to show the empty message.</param>
    public void SetLobbies(List<PublicLobbyInfo>? lobbies) {
        foreach (var entry in _lobbyEntries) {
            Object.Destroy(entry);
        }
        _lobbyEntries.Clear();

        if (lobbies == null || lobbies.Count == 0) {
            _emptyText.gameObject.SetActive(true);
            _content.sizeDelta = new Vector2(0f, 100f);
            return;
        }

        _emptyText.gameObject.SetActive(false);

        var yPos = -5f;
        foreach (var lobby in lobbies) {
            var entry = CreateLobbyEntry(lobby, yPos);
            _lobbyEntries.Add(entry);
            yPos -= EntryHeight + EntrySpacing;
        }

        _content.sizeDelta = new Vector2(0f, -yPos + 10f);
    }

    private GameObject CreateLobbyEntry(PublicLobbyInfo lobby, float yPos) {
        var entry = new GameObject($"Lobby_{lobby.ConnectionData}");
        var rect = entry.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, yPos);
        rect.sizeDelta = new Vector2(0f, EntryHeight);

        // Row background
        var bg = entry.AddComponent<Image>();
        bg.color = new Color(.09f, .10f, .13f, .55f);
        bg.raycastTarget = false;

        // Lobby name (left, 50%)
        var nameObj = new GameObject("Name");
        var nameRect = nameObj.AddComponent<RectTransform>();
        nameRect.anchorMin = new Vector2(0f, 0f);
        nameRect.anchorMax = new Vector2(0.5f, 1f);
        nameRect.offsetMin = new Vector2(15f, 0f);
        nameRect.offsetMax = Vector2.zero;
        var nameText = nameObj.AddComponent<WrappingText>();
        nameText.supportRichText = false;
        nameText.text = BreakStringAtUppercase(lobby.Name, 2);
        nameText.font = Resources.FontManager.UIFontRegular;
        nameText.fontSize = 16;
        nameText.alignment = TextAnchor.MiddleLeft;
        nameText.color = Color.white;
        nameText.raycastTarget = false;
        nameObj.transform.SetParent(entry.transform, false);

        // Lobby type indicator (center)
        var typeObj = new GameObject("Type");
        var typeRect = typeObj.AddComponent<RectTransform>();
        typeRect.anchorMin = new Vector2(0.5f, 0f);
        typeRect.anchorMax = new Vector2(0.7f, 1f);
        typeRect.offsetMin = Vector2.zero;
        typeRect.offsetMax = Vector2.zero;
        var typeText = typeObj.AddComponent<WrappingText>();
        typeText.text = lobby.LobbyType == PublicLobbyType.Matchmaking
            ? Lang.Pick("Matchmaking", "自动匹配")
            : "Steam";
        typeText.font = Resources.FontManager.UIFontRegular;
        typeText.fontSize = 14;
        typeText.alignment = TextAnchor.MiddleCenter;
        typeText.color = CenteredMenuStyle.Muted;
        typeText.raycastTarget = false;
        typeObj.transform.SetParent(entry.transform, false);

        CreateAction(rect, "JoinButton", Lang.Pick("Join", "加入"),
            new Vector2(.72f, .15f), new Vector2(.98f, .85f), () => _onLobbySelected?.Invoke(lobby), 19);

        entry.transform.SetParent(_content.transform, false);
        Object.DontDestroyOnLoad(entry);
        return entry;
    }

    /// <summary>
    /// Shows the panel.
    /// </summary>
    public void Show() => GameObject.SetActive(true);

    /// <summary>
    /// Hides the panel.
    /// </summary>
    public void Hide() => GameObject.SetActive(false);

    /// <summary>
    /// Gets whether the panel is currently visible.
    /// </summary>
    public bool IsVisible => GameObject.activeSelf;

    /// <inheritdoc />
    public void SetGroupActive(bool groupActive) {
        if (GameObject == null) return;
        GameObject.SetActive(_activeSelf && groupActive);
    }

    /// <inheritdoc />
    public void SetActive(bool active) {
        _activeSelf = active;
        GameObject.SetActive(_activeSelf && _componentGroup.IsActive());
    }

    /// <inheritdoc />
    public Vector2 GetPosition() {
        var rectTransform = GameObject.GetComponent<RectTransform>();
        var position = rectTransform.anchorMin;
        return new Vector2(position.x * 1920f, position.y * 1080f);
    }

    /// <inheritdoc />
    public void SetPosition(Vector2 position) {
        var rectTransform = GameObject.GetComponent<RectTransform>();
        rectTransform.anchorMin = rectTransform.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
    }

    /// <inheritdoc />
    public Vector2 GetSize() => GameObject.GetComponent<RectTransform>().sizeDelta;

    /// <summary>
    /// Breaks the given string by inserting a newline character just before the next uppercase character after a
    /// given number have been encountered. This is used for formatting generated lobby names. For example:
    /// "SharpenedNeedleStrikesSwiftly" will become "SharpenedNeedle\nStrikesSwiftly"
    /// </summary>
    /// <param name="s">The string to break.</param>
    /// <param name="numUppercaseBeforeBreak">The number of uppercase characters after which to break.</param>
    /// <returns>The string with the newline character inserted or the input string if no character was inserted.
    /// </returns>
    private static string BreakStringAtUppercase(string s, int numUppercaseBeforeBreak) {
        var chars = s.ToCharArray();
        var upperCount = 0;
        for (var i = 0; i < chars.Length; i++) {
            if (!char.IsUpper(chars[i])) continue;

            if (upperCount++ < numUppercaseBeforeBreak) continue;

            return s[..i] + "\n" + s.Substring(i, s.Length - i);
        }

        return s;
    }
}
