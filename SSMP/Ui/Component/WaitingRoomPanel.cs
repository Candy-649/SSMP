using System;
using System.Collections.Generic;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using SSMP.Util;

namespace SSMP.Ui.Component;

/// <summary>
/// One player in the waiting room, and whether they have said they are ready.
/// </summary>
internal readonly struct WaitingRoomMember {
    /// <summary>The name shown for this player.</summary>
    public string Name { get; }

    /// <summary>Whether this player has said they are ready to choose a save.</summary>
    public bool Ready { get; }

    public WaitingRoomMember(string name, bool ready) {
        Name = name;
        Ready = ready;
    }
}

/// <summary>
/// How the host's teammates get into the room, which decides what the room offers for bringing them in.
/// </summary>
internal enum WaitingRoomEntry {
    /// <summary>The local player joined someone else's game and brings nobody in.</summary>
    Joined,

    /// <summary>A Steam lobby, which Steam's invite dialog invites to and friends join from Steam.</summary>
    SteamLobby,

    /// <summary>A lobby of the matchmaking tab, which teammates join with its lobby ID.</summary>
    LobbyId,

    /// <summary>A server that teammates connect to with the host's IP and port.</summary>
    DirectIp
}

/// <summary>
/// The screen both players wait on before either of them chooses a save, listing who is in and who has said they are
/// ready.
///
/// Hosting used to go from creating a lobby straight into choosing a save, which loaded the game before anyone could
/// join and left nowhere obvious to invite from. Worse, whoever joined was dropped into their own save menu while the
/// other player was still waiting - the two sides were never looking at the same thing. Both sides wait here instead,
/// and neither save menu opens until both have said they are ready.
/// </summary>
internal class WaitingRoomPanel : IRootedComponent {
    /// <summary>The root GameObject for this panel.</summary>
    private GameObject GameObject { get; }

    /// <inheritdoc />
    public GameObject Root => GameObject;

    private readonly Text _statusText;
    private readonly Text _readyText;
    private readonly GameObject _inviteButton;
    private readonly Text _entryText;
    private readonly GameObject _copyButton;
    private readonly GameObject _leaveButton;
    private readonly Text _leaveText;
    private readonly GameObject _pageControls;
    private readonly Text _pageLabel;
    private readonly PlayerCard[] _cards;
    private IReadOnlyList<WaitingRoomMember> _members = [];
    private WaitingRoomEntry _entry;
    private int _page;

    private Action? _onInvite;
    private Action? _onCopy;
    private Action? _onReady;
    private Action? _onLeave;

    /// <summary>Tracks the panel's own active state.</summary>
    private bool _activeSelf;

    /// <summary>Parent component group for visibility management.</summary>
    private readonly ComponentGroup _componentGroup;

    public const float Height = 347f;
    private const float CardHeight = 139f;
    private const float CardTop = 88f;
    private const int MembersPerPage = 2;

    /// <summary>The colour of headings, shared with the settings page.</summary>
    internal static readonly Color Accent = new(1f, 0.85f, 0.6f, 1f);

    /// <summary>The colour of a button that is on, shared with the settings page.</summary>
    internal static readonly Color ReadyOn = new(0.2f, 0.5f, 0.3f, 1f);

    /// <summary>The colour of a button that is off, shared with the settings page.</summary>
    internal static readonly Color ReadyOff = new(0.35f, 0.3f, 0.15f, 1f);
    private static readonly Color Ivory = CenteredMenuStyle.Ivory;
    private static readonly Color Muted = new(.82f, .74f, .77f);
    private static readonly Color Rose = new(.81f, .62f, .67f);
    private static readonly Color Trim = new(.81f, .62f, .67f, .4f);
    private static readonly Color CardFill = new(.43f, .25f, .31f, .27f);
    private static readonly Color ReadyMark = new(.80f, .87f, .72f);

    private readonly record struct PlayerCard(
        GameObject Root, Text Name, Text Role, Text State, RectTransform Outline, Image Mark
    );

    public WaitingRoomPanel(
        ComponentGroup parent,
        Vector2 position,
        Vector2 size
    ) {
        GameObject = new GameObject("WaitingRoomPanel");
        var rect = GameObject.AddComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(position.x / 1920f, position.y / 1080f);
        rect.sizeDelta = size;
        rect.pivot = new Vector2(0.5f, 1f);

        CenteredMenuStyle.AddOrnament(rect, new Vector2(0f, size.y / 2f - 13f), Rose, size.x * .62f);
        CreateLabel(
            rect,
            "Header",
            Lang.Pick("Waiting Room", "等待房间"),
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, 42f),
            new Vector2(0f, -24f),
            33,
            Ivory,
            TextAnchor.MiddleCenter
        );

        _entryText = CreateLabel(
            rect,
            "Entry",
            "",
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, 18f),
            new Vector2(0f, -67f),
            16,
            Muted,
            TextAnchor.MiddleCenter
        );

        _cards = [CreateCard(rect, size.x, true), CreateCard(rect, size.x, false)];
        CenteredMenuStyle.AddDiamond(rect, "Join", new Vector2(0f, size.y / 2f - CardTop - CardHeight / 2f), 8f, Rose);

        var pager = new GameObject("Member Pages", typeof(RectTransform));
        var pagerRect = (RectTransform) pager.transform;
        pagerRect.SetParent(rect, false);
        pagerRect.anchorMin = pagerRect.anchorMax = new Vector2(.5f, 0f);
        pagerRect.anchoredPosition = new Vector2(0f, 105f);
        pagerRect.sizeDelta = new Vector2(size.x, 30f);
        _pageControls = pager;
        _pageLabel = CreateLabel(
            pagerRect,
            "Page Number",
            "",
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(0f, 30f),
            Vector2.zero,
            15,
            Muted,
            TextAnchor.MiddleCenter
        );
        _pageLabel.raycastTarget = false;
        CreateRoomAction(pagerRect, "Previous", Lang.Pick("Previous", "上一组"), new Vector2(-112f, 15f),
            new Vector2(110f, 28f), () => MovePage(-1), out _);
        CreateRoomAction(pagerRect, "Next", Lang.Pick("Next", "下一组"), new Vector2(112f, 15f),
            new Vector2(110f, 28f), () => MovePage(1), out _);

        var auxiliarySize = new Vector2(156f, 28f);
        var auxiliaryPosition = new Vector2(-86f, 38f);
        _inviteButton = CreateRoomAction(rect, "InviteButton", Lang.Pick("Invite Friend", "邀请好友"),
            auxiliaryPosition, auxiliarySize, () => _onInvite?.Invoke(), out _);
        _copyButton = CreateRoomAction(rect, "CopyButton", Lang.Pick("Copy Lobby ID", "复制房间 ID"),
            auxiliaryPosition, auxiliarySize, () => _onCopy?.Invoke(), out _);
        _leaveButton = CreateRoomAction(rect, "LeaveButton", "", new Vector2(86f, 38f), auxiliarySize,
            () => _onLeave?.Invoke(), out _leaveText);
        var readyAction = CreateRoomAction(rect, "ReadyButton", "", new Vector2(0f, 68f), new Vector2(206f, 33f),
            () => _onReady?.Invoke(), out _readyText);
        readyAction.GetComponent<Image>().color = new Color(.54f, .30f, .38f, .15f);
        _readyText.fontSize = 22;

        _statusText = CreateLabel(
            rect,
            "Status",
            "",
            Vector2.zero,
            Vector2.right,
            new Vector2(0f, 22f),
            new Vector2(0f, 22f),
            15,
            Muted,
            TextAnchor.MiddleCenter
        );

        _componentGroup = parent;
        _activeSelf = false;
        parent.AddComponent(this);
        GameObject.transform.SetParent(UiManager.UiGameObject!.transform, false);
        Object.DontDestroyOnLoad(GameObject);
        GameObject.SetActive(false);

        SetRoom([], localReady: false, WaitingRoomEntry.Joined, "");
    }

    /// <summary>
    /// Makes a line of text. Shared with the settings page.
    /// </summary>
    internal static Text CreateLabel(
        Transform parent,
        string name,
        string text,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 sizeDelta,
        Vector2 anchoredPosition,
        int fontSize,
        Color color,
        TextAnchor alignment
    ) {
        var obj = new GameObject(name);
        var rect = obj.AddComponent<RectTransform>();
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = sizeDelta;

        var textComponent = obj.AddComponent<WrappingText>();
        textComponent.text = text;
        textComponent.font = Resources.FontManager.UIFontRegular;
        textComponent.fontSize = fontSize;
        textComponent.alignment = alignment;
        textComponent.color = color;
        obj.transform.SetParent(parent, false);

        return textComponent;
    }

    /// <summary>
    /// Makes a button with a coloured background and a label. Shared with the settings page.
    /// </summary>
    internal static GameObject CreateButton(
        Transform parent,
        string name,
        string text,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Color backgroundColor,
        Action onClick,
        out Image image,
        out Text label
    ) {
        var obj = new GameObject(name);
        var rect = obj.AddComponent<RectTransform>();
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        image = obj.AddComponent<Image>();
        image.color = backgroundColor;

        var textObj = new GameObject("Text");
        var textRect = textObj.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        label = textObj.AddComponent<WrappingText>();
        label.text = text;
        label.font = Resources.FontManager.UIFontRegular;
        label.fontSize = 15;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = Color.white;
        textObj.transform.SetParent(obj.transform, false);

        var button = obj.AddComponent<Button>();
        button.onClick.AddListener(() => onClick());

        obj.transform.SetParent(parent, false);
        Object.DontDestroyOnLoad(obj);
        return obj;
    }

    /// <summary>Sets what happens when the host asks to invite someone.</summary>
    public void SetOnInvite(Action callback) => _onInvite = callback;

    /// <summary>Sets what happens when the host asks to copy the lobby ID.</summary>
    public void SetOnCopy(Action callback) => _onCopy = callback;

    /// <summary>Sets what happens when the local player says they are ready, or takes it back.</summary>
    public void SetOnReady(Action callback) => _onReady = callback;

    /// <summary>Sets what happens when the waiting is given up on.</summary>
    public void SetOnLeave(Action callback) => _onLeave = callback;

    /// <summary>
    /// Shows who is in and who is ready.
    /// </summary>
    /// <param name="members">Everyone in, the local player included.</param>
    /// <param name="localReady">Whether the local player has said they are ready.</param>
    /// <param name="entry">How teammates get in, which is <see cref="WaitingRoomEntry.Joined"/> for a player who
    /// joined someone else's game.</param>
    /// <param name="entryDetail">The lobby ID for <see cref="WaitingRoomEntry.LobbyId"/>, the port for
    /// <see cref="WaitingRoomEntry.DirectIp"/>.</param>
    public void SetRoom(
        IReadOnlyList<WaitingRoomMember> members,
        bool localReady,
        WaitingRoomEntry entry,
        string entryDetail
    ) {
        _entryText.text = entry switch {
            WaitingRoomEntry.SteamLobby => "Steam",
            WaitingRoomEntry.LobbyId => Lang.Pick($"Lobby ID: {entryDetail}", $"房间 ID：{entryDetail}"),
            WaitingRoomEntry.DirectIp => Lang.Pick($"Port: {entryDetail}", $"端口：{entryDetail}"),
            _ => ""
        };
        _members = members;
        _entry = entry;
        _page = Mathf.Min(_page, PageCount - 1);
        DrawMembers();

        _inviteButton.SetActive(entry == WaitingRoomEntry.SteamLobby);
        _copyButton.SetActive(entry == WaitingRoomEntry.LobbyId);
        ((RectTransform) _leaveButton.transform).anchoredPosition = new Vector2(
            entry is WaitingRoomEntry.SteamLobby or WaitingRoomEntry.LobbyId ? 86f : 0f, 38f
        );
        _leaveText.text = entry == WaitingRoomEntry.Joined
            ? Lang.Pick("Leave Room", "离开房间")
            : Lang.Pick("Stop Waiting", "停止等待");
        _readyText.text = localReady
            ? Lang.Pick("Cancel Ready", "取消准备")
            : Lang.Pick("I'm Ready", "我准备好了");

        var alone = members.Count < 2;
        var waitingOn = 0;
        foreach (var member in members) {
            if (!member.Ready) {
                waitingOn++;
            }
        }

        // Each line is picked whole rather than assembled from translated pieces: a sentence stitched together from
        // fragments reads like one in English and like nothing at all in Chinese, and it is how the other half of
        // this panel ended up half-translated.
        _statusText.text = alone
            ? entry switch {
                WaitingRoomEntry.SteamLobby => Lang.Pick(
                    "Waiting for your teammate. Invite them, or have them join your lobby.",
                    "正在等队友。邀请他们，或者让他们自己进你的房间。"
                ),
                WaitingRoomEntry.LobbyId => Lang.Pick(
                    "Waiting for your teammate. Send them the lobby ID.",
                    "正在等队友。把房间 ID 发给他们。"
                ),
                WaitingRoomEntry.DirectIp => Lang.Pick(
                    "Waiting for your teammate. Give them your IP and this port.",
                    "正在等队友。把你的 IP 和这个端口告诉他们。"
                ),
                _ => Lang.Pick("Waiting for your teammate.", "正在等队友。")
            }
            : waitingOn == 0
                ? Lang.Pick("Everyone is ready. Choose your saves.", "都准备好了，挑存档吧。")
                : localReady
                    ? members.Count <= 2
                        ? Lang.Pick("Waiting for your teammate to be ready.", "正在等队友准备。")
                        : Lang.Pick("Waiting for your teammates to be ready.", "正在等队友们准备。")
                    : Lang.Pick("When everyone is ready, each player chooses a save.", "所有人准备后，各自选择存档。");
    }

    private static GameObject CreateRoomAction(
        RectTransform parent, string name, string text, Vector2 position, Vector2 size, Action onClick, out Text label
    ) {
        var bottomCenter = new Vector2(.5f, 0f);
        var action = CreateButton(parent, name, text, bottomCenter, bottomCenter, Color.clear, onClick, out _, out label);
        var rect = (RectTransform) action.transform;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        label.color = Ivory;
        label.raycastTarget = false;
        var button = action.GetComponent<Button>();
        button.transition = Selectable.Transition.None;
        CenteredMenuStyle.AddFocus(button, label, Rose);
        return action;
    }

    private static PlayerCard CreateCard(RectTransform parent, float panelWidth, bool left) {
        var width = panelWidth / MembersPerPage - 20f;
        var face = CenteredMenuStyle.AddImage(parent, left ? "Left Player" : "Right Player", Vector2.zero,
            new Vector2(width, CardHeight), CardFill);
        var rect = face.rectTransform;
        rect.pivot = new Vector2(.5f, 1f);
        rect.anchorMin = rect.anchorMax = new Vector2(left ? .25f : .75f, 1f);
        rect.anchoredPosition = new Vector2(0f, -CardTop);
        var ruleSize = new Vector2(width, 1f);
        CenteredMenuStyle.AddImage(rect, "Top Rule", new Vector2(0f, CardHeight / 2f - .5f), ruleSize, Trim);
        CenteredMenuStyle.AddImage(rect, "Bottom Rule", new Vector2(0f, -CardHeight / 2f + .5f), ruleSize, Trim);

        var crestPosition = new Vector2(0f, 42f);
        CenteredMenuStyle.AddDiamond(rect, "Emblem", crestPosition, 26f, Trim);
        var accentSize = left ? new Vector2(4f, 11f) : new Vector2(11f, 4f);
        var crest = CenteredMenuStyle.AddImage(rect, "Emblem Detail", crestPosition, accentSize, Rose);
        crest.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);

        var nameLabel = CreateCardLabel(rect, "Name", 50f, 26f, 21, Ivory);
        nameLabel.supportRichText = false;
        nameLabel.resizeTextForBestFit = true;
        nameLabel.resizeTextMinSize = 12;
        nameLabel.resizeTextMaxSize = 21;
        var roleLabel = CreateCardLabel(rect, "Role", 80f, 20f, 15, Muted);
        var stateLabel = CreateCardLabel(rect, "Readiness", 103f, 24f, 17, Muted);
        var outline = CenteredMenuStyle.AddDiamond(stateLabel.rectTransform, "State Outline", Vector2.zero, 7f, Muted);
        var mark = CenteredMenuStyle.AddImage(stateLabel.rectTransform, "Ready Mark", Vector2.zero, new Vector2(7f, 7f), ReadyMark);
        mark.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);

        return new PlayerCard(face.gameObject, nameLabel, roleLabel, stateLabel, outline, mark);
    }

    private static Text CreateCardLabel(RectTransform parent, string name, float top, float height, int fontSize, Color color) {
        var label = CreateLabel(parent, name, "", new Vector2(0, 1), new Vector2(1, 1), new Vector2(-20f, height),
            new Vector2(0f, -top), fontSize, color, TextAnchor.MiddleCenter);
        label.raycastTarget = false;
        return label;
    }

    private int PageCount => Mathf.Max(1, (_members.Count + MembersPerPage - 1) / MembersPerPage);

    private void MovePage(int direction) {
        _page = (_page + direction + PageCount) % PageCount;
        DrawMembers();
    }

    private void DrawMembers() {
        var pages = PageCount;
        _pageControls.SetActive(pages > 1);
        _pageLabel.text = $"{_page + 1} / {pages}";
        for (var i = 0; i < _cards.Length; i++) {
            var card = _cards[i];
            var index = _page * MembersPerPage + i;
            var occupied = index < _members.Count;
            card.Root.SetActive(occupied || _page == 0);
            if (!occupied) {
                card.Name.text = Lang.Pick("Waiting for a Teammate", "等待队友");
                card.Role.text = "";
                card.State.gameObject.SetActive(false);
                continue;
            }

            var member = _members[index];
            card.Name.text = member.Name;
            card.Role.text = index == 0
                ? _entry == WaitingRoomEntry.Joined ? Lang.Pick("Guest · You", "访客 · 你") : Lang.Pick("Host · You", "房主 · 你")
                : Lang.Pick("Teammate", "队友");
            card.State.gameObject.SetActive(true);
            card.State.text = member.Ready ? Lang.Pick("Ready", "已准备") : Lang.Pick("Not Ready", "未准备");
            card.State.color = member.Ready ? ReadyMark : Muted;
            var markX = -card.State.preferredWidth / 2f - 14f;
            var markPosition = new Vector2(markX, 0f);
            card.Mark.rectTransform.anchoredPosition = markPosition;
            card.Outline.anchoredPosition = markPosition;
            card.Mark.gameObject.SetActive(member.Ready);
            card.Outline.gameObject.SetActive(!member.Ready);
        }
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

    /// <summary>Gets whether the panel is currently visible.</summary>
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
