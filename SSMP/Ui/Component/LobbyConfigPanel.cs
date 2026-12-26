using System;
using SSMP.Game.Settings;
using SSMP.Networking.Matchmaking.Protocol;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using SSMP.Util;

namespace SSMP.Ui.Component;

/// <summary>
/// A modal panel for configuring lobby settings before creation.
/// Shows lobby name, max players, visibility toggle, and create/cancel buttons, and where this game runs
/// KnightInSilksong, the switch of the room rule that only players whose game runs it may join (see KnightMod), with
/// that of how their Knights get what they can do under it while it is on (see Game.Client.KnightProgress).
/// </summary>
internal class LobbyConfigPanel : IRootedComponent {
    /// <summary>The root GameObject for this panel.</summary>
    private GameObject GameObject { get; }

    /// <inheritdoc />
    public GameObject Root => GameObject;

    /// <summary>Text displaying the current visibility option (Steam only).</summary>
    private readonly Text _visibilityText;

    /// <summary>Currently selected lobby visibility.</summary>
    private LobbyVisibility _visibility = LobbyVisibility.Public;

    /// <summary>Callback invoked when Create is pressed.</summary>
    private Action<LobbyVisibility>? _onCreate;

    /// <summary>Callback invoked when Cancel is pressed.</summary>
    private Action? _onCancel;

    /// <summary>Tracks the panel's own active state.</summary>
    private bool _activeSelf;

    /// <summary>Parent component group for visibility management.</summary>
    private readonly ComponentGroup _componentGroup;

    /// <summary>The lobby type: Steam or Matchmaking.</summary>
    private readonly PublicLobbyType _lobbyType;

    /// <summary>The settings of this game, which keep the room rules that it hosts by, the Knight's among them.</summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// The row of the room rule of the Knight: whether, while this player hosts, only players whose game runs
    /// KnightInSilksong may join. Shown only where this game runs it, with pictures of Hornet and the Knight and few
    /// words (the user, 12-19).
    /// </summary>
    private readonly GameObject _knightRow;

    /// <summary>
    /// The picture of Hornet in the row of the Knight: her head on the map, from the game. The Knight's head on the map
    /// beside it comes with this mod (the user, 12-20).
    /// </summary>
    private readonly Tk2dSpriteImage _hornetIcon;

    /// <summary>Whether the picture of Hornet has been drawn.</summary>
    private bool _hornetDrawn;

    /// <summary>The background of the switch of the room rule of the Knight, coloured by whether it is on.</summary>
    private readonly Image _knightSwitchImage;

    /// <summary>The word of the switch of the room rule of the Knight: on or off.</summary>
    private readonly Text _knightSwitchText;

    /// <summary>
    /// The row of how the Knights get what they can do, shown while the room rule of the Knight is on.
    /// </summary>
    private readonly GameObject _progressRow;

    /// <summary>The background of the switch of how the Knights get what they can do.</summary>
    private readonly Image _progressSwitchImage;

    /// <summary>The word of the switch of how the Knights get what they can do: on or off.</summary>
    private readonly Text _progressSwitchText;

    /// <summary>Height of the header text.</summary>
    private const float HeaderHeight = 35f;

    /// <summary>Height of each configuration row.</summary>
    private const float RowHeight = 40f;

    /// <summary>Vertical spacing between rows.</summary>
    private const float RowSpacing = 12f;

    /// <summary>Height of action buttons.</summary>
    private const float ButtonHeight = 45f;

    /// <summary>Padding around panel edges.</summary>
    private const float Padding = 15f;

    /// <summary>Space between the pictures of Hornet and the Knight.</summary>
    private const float IconSpacing = 8f;

    /// <summary>
    /// The first row of the white of the Knight's head in its picture, counted from the top. Measured 12-20 on
    /// knight_map_head.png (98 rows): the white fills rows 9 to 75, with 9 rows of shadow above it and 22 below, while
    /// Hornet's head has as much shadow above as below and so sits in the middle of hers.
    /// </summary>
    private const float KnightHeadTopRow = 9f;

    /// <summary>The first row under the white of the Knight's head in its picture (see <see cref="KnightHeadTopRow"/>).</summary>
    private const float KnightHeadEndRow = 76f;

    /// <summary>
    /// Creates a new lobby configuration panel.
    /// </summary>
    /// <param name="parent">Parent component group</param>
    /// <param name="position">Center position</param>
    /// <param name="size">Panel size</param>
    /// <param name="modSettings">The settings of this game, which keep the room rules that it hosts by.</param>
    /// <param name="lobbyType">Type of lobby.</param>
    public LobbyConfigPanel(
        ComponentGroup parent,
        Vector2 position,
        Vector2 size,
        ModSettings modSettings,
        PublicLobbyType lobbyType = PublicLobbyType.Matchmaking
    ) {
        _lobbyType = lobbyType;
        _modSettings = modSettings;

        // Create main container
        GameObject = new GameObject("LobbyConfigPanel");
        var rect = GameObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
        rect.sizeDelta = size;
        rect.pivot = new Vector2(0.5f, 1f);

        var currentY = 0f;

        // Header
        var header = CreateText(
            Lang.Pick("HOST LOBBY", "创建房间"),
            new Vector2(0f, currentY),
            size.x,
            HeaderHeight,
            18,
            new Color(1f, 0.85f, 0.6f, 1f)
        );
        header.transform.SetParent(GameObject.transform, false);
        currentY -= HeaderHeight + RowSpacing;

        // Visibility row (for all lobby types)
        var visLabel = CreateText(
            Lang.Pick("Visibility:", "可见性："),
            new Vector2(-size.x / 4f - 10f, currentY),
            size.x / 2f - 20f,
            RowHeight,
            14,
            Color.white,
            TextAnchor.MiddleLeft
        );
        visLabel.transform.SetParent(GameObject.transform, false);

        var visSelector = new GameObject("VisibilitySelector");
        var vRect = visSelector.AddComponent<RectTransform>();
        vRect.anchorMin = vRect.anchorMax = new Vector2(0.5f, 1f);
        vRect.pivot = new Vector2(0.5f, 0.5f);
        vRect.anchoredPosition = new Vector2(size.x / 4f - 10f, currentY - RowHeight / 2f);
        vRect.sizeDelta = new Vector2(size.x / 2f, RowHeight);

        // < button
        var prevVisBtn = CreateButton("<", new Vector2(-70f, 0f), new Vector2(30f, 30f), OnPrevVisibility);
        prevVisBtn.transform.SetParent(visSelector.transform, false);

        // Visibility text
        var visTextGo = CreateText(
            Lang.Pick("Public", "公开"), Vector2.zero, 100f, RowHeight, 14, new Color(0.5f, 1f, 0.5f, 1f)
        );
        visTextGo.transform.SetParent(visSelector.transform, false);
        _visibilityText = visTextGo.GetComponent<Text>();

        // > button
        var nextVisBtn = CreateButton(">", new Vector2(70f, 0f), new Vector2(30f, 30f), OnNextVisibility);
        nextVisBtn.transform.SetParent(visSelector.transform, false);

        visSelector.transform.SetParent(GameObject.transform, false);

        // The row of the Knight, under the visibility, in the room that the buttons below leave: Hornet and the Knight
        // on the left, where the visibility has its word, and the switch where the visibility has its choice
        var knightY = currentY - RowHeight - RowSpacing;
        _knightRow = CreateSwitchRow(
            "KnightRow", knightY, OnKnightSwitch, out _knightSwitchImage, out _knightSwitchText
        );

        _hornetIcon = CreateIconPlace("HornetIcon", -size.x / 2f + RowHeight / 2f).AddComponent<Tk2dSpriteImage>();
        _hornetIcon.transform.SetParent(_knightRow.transform, false);
        var knightIcon = CreateIconPlace("KnightIcon", -size.x / 2f + RowHeight * 1.5f + IconSpacing).AddComponent<Image>();
        knightIcon.sprite = Resources.TextureManager.KnightMapHead;
        knightIcon.preserveAspect = true;
        knightIcon.transform.SetParent(_knightRow.transform, false);

        // The picture is drawn in the middle of its place, but the Knight's head sits above the middle of the picture:
        // the place goes down by that much, so that both heads have their middles in the middle of the row (the user,
        // 12-20)
        var picture = knightIcon.sprite.rect;
        var scale = Mathf.Min(RowHeight / picture.width, RowHeight / picture.height);
        var headAboveMiddle = (picture.height / 2f - (KnightHeadTopRow + KnightHeadEndRow) / 2f) * scale;
        knightIcon.rectTransform.anchoredPosition += new Vector2(0f, -headAboveMiddle);

        _progressRow = CreateSwitchRow(
            "ProgressRow", knightY - RowHeight - RowSpacing, OnProgressSwitch, out _progressSwitchImage,
            out _progressSwitchText
        );
        var progressLabel = CreateText(
            Lang.Pick("Skills by progress:", "按进度给能力："),
            new Vector2(-size.x / 4f - 10f, 0f),
            size.x / 2f - 20f,
            RowHeight,
            14,
            Color.white,
            TextAnchor.MiddleLeft
        );
        progressLabel.transform.SetParent(_progressRow.transform, false);

        currentY -= RowHeight + RowSpacing * 2;

        // Buttons row
        var buttonWidth = (size.x - Padding * 3) / 2f;

        var cancelBtn = CreateButton(
            Lang.Pick("CANCEL", "取消"),
            new Vector2(-buttonWidth / 2f - Padding / 2f, currentY - ButtonHeight / 2f),
            new Vector2(buttonWidth, ButtonHeight),
            () => _onCancel?.Invoke(),
            new Color(0.4f, 0.4f, 0.4f, 1f)
        );
        cancelBtn.transform.SetParent(GameObject.transform, false);

        var createBtn = CreateButton(
            Lang.Pick("CREATE", "创建"),
            new Vector2(buttonWidth / 2f + Padding / 2f, currentY - ButtonHeight / 2f),
            new Vector2(buttonWidth, ButtonHeight),
            OnCreatePressed,
            new Color(0.2f, 0.6f, 0.3f, 1f)
        );
        createBtn.transform.SetParent(GameObject.transform, false);

        // Component group setup - same pattern as LobbyBrowserPanel
        _componentGroup = parent;
        _activeSelf = false;
        parent.AddComponent(this);
        GameObject.transform.SetParent(UiManager.UiGameObject!.transform, false);
        Object.DontDestroyOnLoad(GameObject);
        GameObject.SetActive(false);
    }

    #region Public API

    /// <summary>
    /// Sets the callback invoked when the Create button is pressed.
    /// </summary>
    /// <param name="callback">Callback receiving the lobby name and visibility.</param>
    public void SetOnCreate(Action<LobbyVisibility> callback) => _onCreate = callback;

    /// <summary>
    /// Sets the callback invoked when the Cancel button is pressed.
    /// </summary>
    /// <param name="callback">Callback to invoke on cancel.</param>
    public void SetOnCancel(Action callback) => _onCancel = callback;

    /// <summary>
    /// Does what the Cancel button does, for the back button of a gamepad.
    /// </summary>
    public void Cancel() => _onCancel?.Invoke();

    /// <summary>
    /// Whether the panel is shown.
    /// </summary>
    public bool IsVisible => GameObject.activeSelf;

    /// <summary>
    /// Shows the panel, with the rows of the Knight where this game runs KnightInSilksong.
    /// </summary>
    public void Show() {
        var knight = KnightMod.IsLoaded;
        _knightRow.SetActive(knight);
        if (knight) {
            DrawHornet();
            RefreshKnightRows();
        }

        GameObject.SetActive(true);
        _activeSelf = true;
    }

    /// <summary>
    /// Hides the panel.
    /// </summary>
    public void Hide() {
        GameObject.SetActive(false);
        _activeSelf = false;
    }

    #endregion

    #region IComponent

    public void SetGroupActive(bool groupActive) {
        if (GameObject == null) return;
        GameObject.SetActive(_activeSelf && groupActive);
    }

    public void SetActive(bool active) {
        _activeSelf = active;
        GameObject.SetActive(_activeSelf && _componentGroup.IsActive());
    }

    public Vector2 GetPosition() {
        var rectTransform = GameObject.GetComponent<RectTransform>();
        var position = rectTransform.anchorMin;
        return new Vector2(position.x * 1920f, position.y * 1080f);
    }

    public void SetPosition(Vector2 position) {
        var rect = GameObject.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
    }

    public Vector2 GetSize() {
        var rect = GameObject.GetComponent<RectTransform>();
        return rect.sizeDelta;
    }

    #endregion

    #region Private Helpers

    private void OnCreatePressed() {
        _onCreate?.Invoke(_visibility);
    }

    private void OnPrevVisibility() {
        // For matchmaking, skip FriendsOnly (Steam-specific)
        if (_lobbyType == PublicLobbyType.Matchmaking) {
            _visibility = _visibility == LobbyVisibility.Public 
                ? LobbyVisibility.Private 
                : LobbyVisibility.Public;
        } else {
            _visibility = _visibility switch {
                LobbyVisibility.Public => LobbyVisibility.Private,
                LobbyVisibility.FriendsOnly => LobbyVisibility.Public,
                LobbyVisibility.Private => LobbyVisibility.FriendsOnly,
                _ => LobbyVisibility.Public
            };
        }
        UpdateVisibilityText();
    }

    private void OnNextVisibility() {
        // For matchmaking, skip FriendsOnly (Steam-specific)
        if (_lobbyType == PublicLobbyType.Matchmaking) {
            _visibility = _visibility == LobbyVisibility.Public 
                ? LobbyVisibility.Private 
                : LobbyVisibility.Public;
        } else {
            _visibility = _visibility switch {
                LobbyVisibility.Public => LobbyVisibility.FriendsOnly,
                LobbyVisibility.FriendsOnly => LobbyVisibility.Private,
                _ => LobbyVisibility.Public
            };
        }
        UpdateVisibilityText();
    }

    /// <summary>
    /// Draws the picture of Hornet if it is not drawn yet, from the art that the game has loaded by its main menu.
    /// </summary>
    private void DrawHornet() {
        if (_hornetDrawn) {
            return;
        }

        var hornet = KnightMod.HornetIcon();
        if (hornet == null) {
            Logger.Warn("The sprite of Hornet's head on the map was not found: the row of the Knight shows no Hornet");
            return;
        }

        _hornetIcon.Show(hornet);
        _hornetDrawn = true;
    }

    /// <summary>
    /// Turns the room rule of the Knight on or off, which this game keeps as the rule of the rooms it hosts from now on.
    /// </summary>
    private void OnKnightSwitch() {
        var settings = _modSettings.ServerSettings!;
        settings.RequireKnightMod = !settings.RequireKnightMod;
        _modSettings.Save();
        RefreshKnightRows();
    }

    /// <summary>
    /// Has the Knights of the rooms that this game hosts from now on get what they can do the other way.
    /// </summary>
    private void OnProgressSwitch() {
        var settings = _modSettings.ServerSettings!;
        settings.KnightByProgress = !settings.KnightByProgress;
        _modSettings.Save();
        RefreshKnightRows();
    }

    /// <summary>
    /// Shows the room rules of the Knight as they stand.
    /// </summary>
    private void RefreshKnightRows() {
        var settings = _modSettings.ServerSettings!;
        ShowSwitch(_knightSwitchImage, _knightSwitchText, settings.RequireKnightMod);
        _progressRow.SetActive(settings.RequireKnightMod);
        ShowSwitch(_progressSwitchImage, _progressSwitchText, settings.KnightByProgress);
    }

    /// <summary>
    /// Shows a switch as on or off.
    /// </summary>
    private static void ShowSwitch(Image image, Text text, bool on) {
        image.color = on ? WaitingRoomPanel.ReadyOn : WaitingRoomPanel.ReadyOff;
        text.text = on ? Lang.Pick("ON", "开") : Lang.Pick("OFF", "关");
    }

    private void UpdateVisibilityText() {
        _visibilityText.text = _visibility switch {
            LobbyVisibility.Public => Lang.Pick("Public", "公开"),
            LobbyVisibility.FriendsOnly => Lang.Pick("Friends", "仅好友"),
            LobbyVisibility.Private => Lang.Pick("Private", "私密"),
            _ => Lang.Pick("Public", "公开")
        };
        _visibilityText.color = _visibility switch {
            LobbyVisibility.Public => new Color(0.5f, 1f, 0.5f, 1f),
            LobbyVisibility.FriendsOnly => new Color(0.5f, 0.7f, 1f, 1f),
            LobbyVisibility.Private => new Color(1f, 0.7f, 0.5f, 1f),
            _ => Color.white
        };
    }

    private static GameObject CreateText(
        string text,
        Vector2 pos,
        float width,
        float height,
        int fontSize,
        Color color,
        TextAnchor alignment = TextAnchor.MiddleCenter
    ) {
        var go = new GameObject("Text");
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(pos.x, pos.y - height / 2f);
        rect.sizeDelta = new Vector2(width, height);

        var txt = go.AddComponent<WrappingText>();
        txt.text = text;
        txt.font = Resources.FontManager.UIFontRegular;
        txt.fontSize = fontSize;
        txt.alignment = alignment;
        txt.color = color;

        return go;
    }

    /// <summary>
    /// Makes a row of the panel with a switch where the visibility has its choice, not shown yet.
    /// </summary>
    /// <param name="name">The name of the row.</param>
    /// <param name="y">Where its top is, from the top of the panel.</param>
    /// <param name="onSwitch">Called as the switch is pressed.</param>
    /// <param name="switchImage">The background of the switch.</param>
    /// <param name="switchText">The word of the switch.</param>
    private GameObject CreateSwitchRow(
        string name,
        float y,
        Action onSwitch,
        out Image switchImage,
        out Text switchText
    ) {
        var width = GetSize().x;
        var row = new GameObject(name);
        var rect = row.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, y - RowHeight / 2f);
        rect.sizeDelta = new Vector2(width, RowHeight);

        var button = CreateButton("", new Vector2(width / 4f - 10f, 0f), new Vector2(100f, 30f), onSwitch);
        button.transform.SetParent(row.transform, false);
        switchImage = button.GetComponent<Image>();
        switchText = button.GetComponentInChildren<Text>();

        row.transform.SetParent(GameObject.transform, false);
        row.SetActive(false);
        return row;
    }

    /// <summary>
    /// Makes the place of a picture of the row of the Knight, as tall as the row and as wide.
    /// </summary>
    /// <param name="name">The name of the picture.</param>
    /// <param name="x">Where its middle is, from the middle of the row.</param>
    private static GameObject CreateIconPlace(string name, float x) {
        var go = new GameObject(name);
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(x, 0f);
        rect.sizeDelta = new Vector2(RowHeight, RowHeight);
        return go;
    }

    private static GameObject CreateButton(
        string text,
        Vector2 pos,
        Vector2 size,
        Action onClick,
        Color? bgColor = null
    ) {
        var go = new GameObject("Button");
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;

        var bg = go.AddComponent<Image>();
        bg.color = bgColor ?? new Color(0.25f, 0.25f, 0.28f, 1f);

        var textGo = new GameObject("Text");
        var textRect = textGo.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        var txt = textGo.AddComponent<WrappingText>();
        txt.text = text;
        txt.font = Resources.FontManager.UIFontRegular;
        txt.fontSize = 14;
        txt.color = Color.white;
        txt.alignment = TextAnchor.MiddleCenter;
        textGo.transform.SetParent(go.transform, false);

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = bg;
        btn.onClick.AddListener(onClick.Invoke);

        return go;
    }

    #endregion
}

/// <summary>
/// Visibility options for lobbies.
/// </summary>
public enum LobbyVisibility {
    /// <summary>
    /// Anyone can find and join via browser.
    /// </summary>
    Public,

    /// <summary>
    /// Only friends can see and join.
    /// </summary>
    FriendsOnly,

    /// <summary>
    /// Invite-only, not discoverable.
    /// </summary>
    Private
}
