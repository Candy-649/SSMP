using System;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using SSMP.Util;

namespace SSMP.Ui.Component;

/// <summary>
/// The room that this player lost the connection to, which the multiplayer menu shows in the place of its tabs as it
/// opens, while the room can be gone back to: whose room it was and whether it is open now, as far as that can be
/// told, with a button that goes back into it and one that forgets it. USER 12-09:
/// "感觉应该在联机界面里面（，比如说点进界面显示仍然在那个房间之类的", "改吧".
/// </summary>
internal class LastRoomPanel : IRootedComponent {
    /// <summary>The root GameObject for this panel.</summary>
    private GameObject GameObject { get; }

    /// <inheritdoc />
    public GameObject Root => GameObject;

    /// <summary>The line that says whose room the connection to was lost.</summary>
    private readonly Text _statusText;

    /// <summary>The line under it: that the room is open now, or what it is joined with.</summary>
    private readonly Text _detailText;

    /// <summary>The button that goes back into the room, which a gamepad starts on.</summary>
    public GameObject GoBackButton { get; }

    private Action? _onGoBack;
    private Action? _onForget;

    /// <summary>Tracks the panel's own active state.</summary>
    private bool _activeSelf;

    /// <summary>Parent component group for visibility management.</summary>
    private readonly ComponentGroup _componentGroup;

    private const float HeaderHeight = 32f;
    private const float LineHeight = 26f;
    private const float ButtonAreaHeight = 58f;

    /// <summary>
    /// Height of the panel: the header, the two lines, a gap and the buttons.
    /// </summary>
    public const float Height = HeaderHeight + 2 * LineHeight + 12f + ButtonAreaHeight;

    public LastRoomPanel(ComponentGroup parent, Vector2 position, Vector2 size) {
        GameObject = new GameObject("LastRoomPanel");
        var rect = GameObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
        rect.sizeDelta = size;
        rect.pivot = new Vector2(0.5f, 1f);

        WaitingRoomPanel.CreateLabel(
            GameObject.transform,
            "Header",
            Lang.Pick("LAST ROOM", "刚才的房间"),
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, HeaderHeight),
            Vector2.zero,
            18,
            WaitingRoomPanel.Accent,
            TextAnchor.MiddleCenter
        );

        _statusText = WaitingRoomPanel.CreateLabel(
            GameObject.transform,
            "Status",
            "",
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, LineHeight),
            new Vector2(0f, -HeaderHeight),
            15,
            new Color(0.75f, 0.75f, 0.75f, 1f),
            TextAnchor.MiddleCenter
        );

        _detailText = WaitingRoomPanel.CreateLabel(
            GameObject.transform,
            "Detail",
            "",
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, LineHeight),
            new Vector2(0f, -HeaderHeight - LineHeight),
            16,
            WaitingRoomPanel.Accent,
            TextAnchor.MiddleCenter
        );

        var buttonArea = new GameObject("ButtonArea");
        var buttonAreaRect = buttonArea.AddComponent<RectTransform>();
        buttonAreaRect.anchorMin = new Vector2(0f, 0f);
        buttonAreaRect.anchorMax = new Vector2(1f, 0f);
        buttonAreaRect.pivot = new Vector2(0.5f, 0f);
        buttonAreaRect.anchoredPosition = Vector2.zero;
        buttonAreaRect.sizeDelta = new Vector2(0f, ButtonAreaHeight);
        buttonArea.transform.SetParent(GameObject.transform, false);

        WaitingRoomPanel.CreateButton(
            buttonArea.transform,
            "ForgetButton",
            Lang.Pick("FORGET IT", "不回了"),
            new Vector2(0.02f, 0.12f),
            new Vector2(0.48f, 0.88f),
            new Color(0.15f, 0.15f, 0.18f, 1f),
            () => _onForget?.Invoke(),
            out _,
            out _
        );

        GoBackButton = WaitingRoomPanel.CreateButton(
            buttonArea.transform,
            "GoBackButton",
            Lang.Pick("GO BACK", "回到房间"),
            new Vector2(0.52f, 0.12f),
            new Vector2(0.98f, 0.88f),
            WaitingRoomPanel.ReadyOn,
            () => _onGoBack?.Invoke(),
            out _,
            out _
        );

        _componentGroup = parent;
        _activeSelf = false;
        parent.AddComponent(this);
        GameObject.transform.SetParent(UiManager.UiGameObject!.transform, false);
        Object.DontDestroyOnLoad(GameObject);
        GameObject.SetActive(false);
    }

    /// <summary>Sets what happens when the player goes back into the room.</summary>
    public void SetOnGoBack(Action callback) => _onGoBack = callback;

    /// <summary>Sets what happens when the player forgets the room.</summary>
    public void SetOnForget(Action callback) => _onForget = callback;

    /// <summary>
    /// Puts the room's lines into the panel.
    /// </summary>
    /// <param name="status">Whose room the connection to was lost.</param>
    /// <param name="detail">That the room is open now, or what it is joined with; empty for neither.</param>
    public void SetRoom(string status, string detail) {
        _statusText.text = status;
        _detailText.text = detail;
    }

    /// <summary>Shows the panel.</summary>
    public void Show() {
        _activeSelf = true;
        GameObject.SetActive(_componentGroup.IsActive());
    }

    /// <summary>Hides the panel.</summary>
    public void Hide() {
        _activeSelf = false;
        GameObject.SetActive(false);
    }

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
        var position = GameObject.GetComponent<RectTransform>().anchorMin;
        return new Vector2(position.x * 1920f, position.y * 1080f);
    }

    /// <inheritdoc />
    public void SetPosition(Vector2 position) {
        var rectTransform = GameObject.GetComponent<RectTransform>();
        rectTransform.anchorMin = rectTransform.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
    }

    /// <inheritdoc />
    public Vector2 GetSize() => GameObject.GetComponent<RectTransform>().sizeDelta;
}
