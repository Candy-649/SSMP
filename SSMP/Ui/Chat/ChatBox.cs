using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using GlobalEnums;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Chat;

/// <summary>
/// The message box in the bottom left of the screen that shows information related to SSMP.
/// </summary>
internal class ChatBox {
    /// <summary>
    /// The maximum number of messages being tracked in the chat box.
    /// </summary>
    private const int MaxMessages = 100;
    /// <summary>
    /// The maximum number of messages shown when the chat box is closed.
    /// </summary>
    private const int MaxShownMessages = 10;
    /// <summary>
    /// The maximum number of messages shown when the chat box is opened.
    /// </summary>
    private const int MaxShownMessagesWhenOpen = 20;
    /// <summary>
    /// The width of the chat input and chat box component.
    /// </summary>
    private const float ChatWidth = 500f;
    /// <summary>
    /// The height of a single message component.
    /// </summary>
    private const float MessageHeight = 25f;
    /// <summary>
    /// The margin of the chat box with the bottom of the screen.
    /// </summary>
    private const float BoxInputMargin = 30f;
    /// <summary>
    /// The height of the chat input component.
    /// </summary>
    private const float InputHeight = 30f;
    /// <summary>
    /// The margin of the chat input component with the bottom of the screen.
    /// </summary>
    private const float InputMarginBottom = 20f;
    /// <summary>
    /// The margin of the chat with the left side of the screen.
    /// </summary>
    private const float MarginLeft = 25f;
    /// <summary>
    /// The margin of a chat message within the chat.
    /// </summary>
    private const float TextMargin = 10f;
    /// <summary>
    /// The maximum number of passes to wrap a single text message.
    /// </summary>
    private const int MaxWrapPasses = 200;

    /// <summary>
    /// The color of a chat line that no player typed, what the mod or the server says: the gold of the color code
    /// &amp;6 (the user, 11-09). A color that a part of the line names shows over it.
    /// </summary>
    private static readonly Color SaidColor = new Color32(0xFF, 0xAA, 0x00, 0xFF);

    /// <summary>
    /// A vector for the size of new chat messages.
    /// </summary>
    public static Vector2 MessageSize { get; private set; }

    /// <summary>
    /// The component group of this chat box and all messages in it.
    /// </summary>
    private readonly ComponentGroup _chatBoxGroup;
    /// <summary>
    /// A line of the chat that is never shown, used to figure out the width of to-be created text.
    /// </summary>
    private readonly ChatTextComponent _textMeasure;
    /// <summary>
    /// Array containing all the messages.
    /// </summary>
    private readonly ChatMessage?[] _messages;
    /// <summary>
    /// The chat input component.
    /// </summary>
    private readonly ChatInputComponent _chatInput;
    /// <summary>
    /// The mod settings, which hold the keys of this mod so they can be switched off while someone is typing.
    /// </summary>
    private readonly ModSettings _modSettings;
    /// <summary>
    /// The hooks, which stay for as long as the game runs.
    /// </summary>
    private readonly HookSet _hooks = new();
    /// <summary>
    /// Whether the chat is currently open.
    /// </summary>
    public bool IsOpen { get; private set; }
    /// <summary>
    /// The current scroll offset based on how much the user has scrolled the chat when opened.
    /// </summary>
    private int _scrollOffset;
    /// <summary>
    /// The frame in which the chat was last closed. The key that closed it went down in that frame, and a cutscene
    /// takes any key that went down as a skip.
    /// </summary>
    private int _closedOnFrame = -1;

    /// <summary>
    /// Event that is called when the user submits a message in the chat input.
    /// </summary>
    public event Action<string>? ChatInputEvent;

    /// <summary>
    /// Construct the chat box in the given group and with the given mod settings.
    /// </summary>
    /// <param name="chatBoxGroup">The component group it should be in.</param>
    /// <param name="modSettings">The current mod settings.</param>
    public ChatBox(ComponentGroup chatBoxGroup, ModSettings modSettings) {
        _chatBoxGroup = chatBoxGroup;
        _messages = new ChatMessage[MaxMessages];
        _modSettings = modSettings;

        _chatInput = CreateChatInput(chatBoxGroup);
        MessageSize = new Vector2(ChatWidth + TextMargin, MessageHeight);
        _textMeasure = new ChatTextComponent(chatBoxGroup, Vector2.zero, MessageSize, "", UiManager.ChatFontSize);
        _textMeasure.SetActive(false);

        MonoBehaviourUtil.Instance.OnUpdateEvent += CheckKeyBinds;

        // In play the game hides the mouse and pins it to the middle of the screen, every frame. The emoji panel
        // Windows opens with Win+. is a window of its own that is picked from with the mouse, so while the chat is
        // open the mouse is left free to reach it
        _hooks.Add(
            typeof(InputHandler).GetMethod("SetCursorEnabled", BindingFlags.NonPublic | BindingFlags.Static),
            (Action<Action<bool>, bool>) ((orig, isEnabled) => orig(isEnabled || IsOpen))
        );

        // In a cutscene the game takes any key at all as its skip: the first press offers to skip and the next one
        // skips, or the first one already in the travel scene. The key that opens the chat, the letters typed into it
        // and the key that sends or closes it are all left out of that, so that the players can talk through a
        // cutscene without skipping it.
        HookCutsceneInput("CutsceneInput");
        HookCutsceneInput("StagCutsceneInput");

        // While the chat is open the keyboard types into it and the gamepad goes on playing, and what was held as it
        // opened stays held (see ChatHeldKeys)
        ChatHeldKeys.Register();
    }

    /// <summary>
    /// Keeps a method of the game that skips a cutscene on any key from running while the chat is open, in the frame it
    /// was closed in, or while the key that opens it is down.
    /// </summary>
    /// <param name="methodName">The name of the method of <see cref="InputHandler"/>.</param>
    private void HookCutsceneInput(string methodName) {
        _hooks.Add(
            typeof(InputHandler).GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            ),
            (Action<Action<InputHandler>, InputHandler>) ((orig, self) => {
                if (!IsOpen && Time.frameCount != _closedOnFrame && !_modSettings.Keybinds.OpenChat.IsPressed) {
                    orig(self);
                }
            }),
            "the chat key may still skip a cutscene"
        );
    }

    /// <summary>
    /// Create the chat input component for the chat box in the given component group.
    /// </summary>
    private ChatInputComponent CreateChatInput(ComponentGroup chatBoxGroup) {
        var input = new ChatInputComponent(
            chatBoxGroup,
            new Vector2(ChatWidth / 2f + MarginLeft, InputMarginBottom + InputHeight / 2f),
            new Vector2(ChatWidth, InputHeight),
            UiManager.ChatFontSize
        );
        input.SetActive(false);
        input.OnSubmit += OnChatSubmit;
        return input;
    }

    /// <summary>
    /// Callback method for when the user inputs a message into the chat.
    /// </summary>
    /// <param name="chatInput">The string message that was input.</param>
    private void OnChatSubmit(string chatInput) {
        if (chatInput.Length > 0) {
            ChatInputEvent?.Invoke(chatInput);
        }

        HideChatInput();
    }

    /// <summary>
    /// Check whether key-binds for the chat box are pressed.
    /// </summary>
    private void CheckKeyBinds() {
        if (!_chatBoxGroup.IsActive()) return;

        if (IsOpen) {
            HandleOpenChatInput();
        } else if (_modSettings.Keybinds.OpenChat.IsPressed && CanOpenChat()) {
            ShowChatInput();
        }
    }

    /// <summary>
    /// Handles key-bind input when the chat box is open.
    /// </summary>
    private void HandleOpenChatInput() {
        // Quitting to the main menu takes the game's input away for a moment, and the chat closes with it
        if (InputHandler.Instance == null) {
            HideChatInput();
            return;
        }

        // A chat opened in a cutscene can still be open as the game begins a level and allows pausing again, and the
        // key that closes the chat would then also open the pause menu
        if (InputHandler.Instance.PauseAllowed) InputHandler.Instance.PreventPause();

        if (InputHandler.Instance.inputActions.Pause.IsPressed) {
            HideChatInput();
            return;
        }

        var scroll = Input.GetAxis("Mouse ScrollWheel");
        if (scroll != 0) {
            HandleScroll(scroll);
        }
    }

    /// <summary>
    /// Handles mouse scrolling when the chat box is open.
    /// </summary>
    /// <param name="scrollDelta">The difference in mouse scroll as a float.</param>
    private void HandleScroll(float scrollDelta) {
        var messageCount = CountMessages();
        var maxScroll = Mathf.Max(0, messageCount - MaxShownMessagesWhenOpen);

        if (maxScroll >= 0) {
            var oldOffset = _scrollOffset;
            _scrollOffset = Mathf.Clamp(_scrollOffset + (scrollDelta > 0 ? 1 : -1), 0, maxScroll);

            if (_scrollOffset != oldOffset) {
                UpdateMessageVisibility();
            }
        }
    }

    /// <summary>
    /// Get the number of non-null messages currently in the chat.
    /// </summary>
    /// <returns>The number of non-null messages.</returns>
    private int CountMessages() {
        var count = 0;
        for (var i = 0; i < MaxMessages; i++) {
            if (_messages[i] != null) count++;
        }

        return count;
    }

    /// <summary>
    /// Check whether the chat can be opened. Is based on various game state and UI checks.
    /// </summary>
    /// <returns>True if the chat can be opened, otherwise false.</returns>
    private bool CanOpenChat() {
        // A charging needle used to keep it shut, as switching off every key let go of the charge and loosed it. The
        // attack key held for it now stays held while the chat is open (see ChatHeldKeys), so the charge keeps
        if (!IsGameStateValid()) return false;
        if (IsInventoryOpen()) return false;
        if (IsGodHomeMenuOpen()) return false;
        if (IsAnyInputFieldFocused()) return false;
        return true;
    }

    /// <summary>
    /// Check whether the game state is valid for opening the chat: in play, in the main menu, or in a cutscene, such as
    /// the one that begins a new save.
    /// </summary>
    /// <returns>True if the game state is valid, otherwise false.</returns>
    private static bool IsGameStateValid() {
        var gameManager = GameManager.instance;
        if (gameManager == null) return false;

        var validGameStates = gameManager.GameState == GameState.PLAYING ||
                              gameManager.GameState == GameState.MAIN_MENU ||
                              gameManager.GameState == GameState.CUTSCENE;
        if (!validGameStates) return false;

        var uiManager = UIManager.instance;
        if (uiManager == null) return false;

        return uiManager.uiState == UIState.PLAYING ||
               uiManager.uiState == UIState.MAIN_MENU_HOME ||
               uiManager.uiState == UIState.CUTSCENE;
    }

    /// <summary>
    /// Check whether any input field is currently focused.
    /// </summary>
    /// <returns>True if any input field is focused, otherwise false.</returns>
    private static bool IsAnyInputFieldFocused() {
        foreach (var selectable in Selectable.allSelectablesArray) {
            var inputField = selectable.gameObject.GetComponent<InputField>();
            if (inputField && inputField.isFocused) return true;
        }

        return false;
    }

    /// <summary>
    /// Show the chat input.
    /// </summary>
    private void ShowChatInput() {
        IsOpen = true;
        _scrollOffset = 0;

        UpdateMessageVisibility();

        _chatInput.SetActive(true);
        _chatInput.Focus();

        InputHandler.Instance.StopMouseInput();
        InputHandler.Instance.PreventPause();
        SetEnabledMenuActions(false);

        // The keyboard presses no key of the game or of this mod while it types into the chat, as a letter typed into
        // it would otherwise also be a key press: typing "ok" pressed the key that gives up on being pulled back up
        // after a death, and a "j" asked the other player for a two-player save. Every key of the keyboard is left
        // out, so that a key added later cannot be forgotten here. The gamepad, which types nothing, goes on playing,
        // and what was held as the chat opened stays held until it closes (see ChatHeldKeys)
        ChatHeldKeys.Open(InputHandler.Instance.inputActions);
    }

    /// <summary>
    /// Hide the chat input.
    /// </summary>
    private void HideChatInput() {
        IsOpen = false;
        _closedOnFrame = Time.frameCount;
        _scrollOffset = 0;

        UpdateMessageVisibility();

        _chatInput.SetActive(false);

        var inputHandler = InputHandler.Instance;
        if (inputHandler != null) {
            inputHandler.EnableMouseInput();
            inputHandler.inputActions.Pause.ClearInputState();
            inputHandler.AllowPause();
            SetEnabledMenuActions(true);
        }

        ChatHeldKeys.Close();
    }

    /// <summary>
    /// Updates the visibility of messages in the chat. Checks whether the message is in the scrolled view and whether
    /// the chat is open so it should be displayed.
    /// </summary>
    private void UpdateMessageVisibility() {
        var messageCount = CountMessages();
        var visibleCount = IsOpen ? MaxShownMessagesWhenOpen : MaxShownMessages;
        var maxScroll = Mathf.Max(0, messageCount - visibleCount);

        _scrollOffset = Mathf.Clamp(_scrollOffset, 0, maxScroll);

        var displayPosition = 0;
        for (var i = 0; i < MaxMessages; i++) {
            var message = _messages[i];
            if (message == null) continue;

            var isVisible = displayPosition >= _scrollOffset &&
                            displayPosition < _scrollOffset + visibleCount;

            if (isVisible) {
                var visualSlot = displayPosition - _scrollOffset;
                var yPos = InputMarginBottom + InputHeight + BoxInputMargin +
                           (visualSlot * MessageHeight);

                message.SetPosition(new Vector2(MessageSize.x / 2f + MarginLeft, yPos));
                message.OnChatToggle(IsOpen);
            } else {
                message.Hide();
            }

            displayPosition++;
        }
    }

    /// <summary>
    /// Add a message to the chat that no player typed, which shows in gold (see <see cref="SaidColor"/>) and goes into
    /// the log. What a player typed never does.
    /// </summary>
    /// <param name="messageText">The text that the message should have.</param>
    public void AddMessage(string messageText) {
        Logger.Info($"[Chat] {messageText}");
        AddLines(messageText, SaidColor);
    }

    /// <summary>
    /// Add a message that a player typed to the chat, which shows in the chat's own color.
    /// </summary>
    /// <param name="messageText">The text that the message should have.</param>
    public void AddTypedMessage(string messageText) {
        AddLines(messageText, null);
    }

    /// <summary>
    /// Add a message to the chat, in as many lines as it takes.
    /// </summary>
    /// <param name="messageText">The text that the message should have.</param>
    /// <param name="color">The color of its text where it names none itself, or null for the chat's own.</param>
    private void AddLines(string messageText, Color? color) {
        var remaining = messageText;

        for (var pass = 0; pass < MaxWrapPasses && !string.IsNullOrEmpty(remaining); pass++) {
            var result = WrapTextLine(remaining, color);

            if (result.wrapped) {
                remaining = result.remainder;
            } else {
                var sanitized = RemoveEmptyColorTags(remaining);
                if (HasVisibleContent(sanitized)) {
                    AddTrimmedMessage(sanitized, color);
                }

                break;
            }
        }
    }

    /// <summary>
    /// Wrap the given text for adding to the chat. The non-wrapped part will be added to the chat and the result will
    /// be returned as a tuple.
    /// </summary>
    /// <param name="text">The string text for the message that needs to be wrapped.</param>
    /// <param name="color">The color of the line's text (see <see cref="AddLines"/>).</param>
    /// <returns>A tuple containing whether the text was wrapped and if wrapped, the remaining string.</returns>
    private (bool wrapped, string remainder) WrapTextLine(string text, Color? color) {
        var lastSpaceIndex = -1;

        for (var i = 0; i < text.Length; i++) {
            i = SkipHtmlTag(text, i);

            if (text[i] == ' ') {
                lastSpaceIndex = i;
            }

            // Most emoji are two characters of a string, and a line split between them draws neither half. They are
            // measured at the second one only, so a split, which comes after the character measured, falls after both
            if (char.IsHighSurrogate(text[i])) {
                continue;
            }

            var currentText = text.Substring(0, i + 1);
            var width = _textMeasure.GetPreferredWidth(StripRichTextTags(currentText));

            if (width > ChatWidth) {
                return SplitAndWrapLine(text, lastSpaceIndex, i, color);
            }
        }

        return (false, text);
    }

    /// <summary>
    /// Calculate the index to continue from after skipping HTML tags within the given text. If the text does not
    /// contain an HTML tag at the given index, the entire text is returned.
    /// </summary>
    /// <param name="text">The text to check and calculate with.</param>
    /// <param name="index">The starting index to read from.</param>
    /// <returns>The index of the closing character of the HTML tag that was skipped.</returns>
    private static int SkipHtmlTag(string text, int index) {
        if (text[index] == '<') {
            var closing = text.IndexOf('>', index + 1);
            if (closing != -1) {
                var tagContent = text.Substring(index + 1, closing - index - 1).Trim().ToLowerInvariant();
                // Only skip recognized Unity rich-text tags; otherwise treat '<' as a literal character
                if (IsTrackableTag(tagContent) || IsClosingTagTrackable(tagContent)) {
                    return closing;
                }
            }
        }

        return index;
    }

    /// <summary>
    /// Split and wrap the given text to add to the chat. The first part will be added to the chat and the remainder
    /// will be returned as a tuple for further splitting.
    /// </summary>
    /// <param name="text">The text of the message.</param>
    /// <param name="lastSpace">The last space in the text that was encountered before deciding to split the line.
    /// </param>
    /// <param name="currentIndex">The current index of scanning through the text upon deciding to split the line.
    /// </param>
    /// <param name="color">The color of the line's text (see <see cref="AddLines"/>).</param>
    /// <returns>A tuple consisting of whether the text was wrapped and if so, a string of the remainder of the text.
    /// </returns>
    private (bool wrapped, string remainder) SplitAndWrapLine(string text, int lastSpace, int currentIndex,
        Color? color) {
        var splitIndex = lastSpace != -1 ? lastSpace : currentIndex + 1;

        var firstPart = text.Substring(0, splitIndex);
        var openTags = GetUnclosedRichTextTags(firstPart);
        var firstComplete = firstPart + BuildClosingTags(openTags);

        var sanitized = RemoveEmptyColorTags(firstComplete);
        if (HasVisibleContent(sanitized)) {
            AddTrimmedMessage(sanitized, color);
        }

        var removedSpace = splitIndex == lastSpace && lastSpace != -1;
        var remainderStart = splitIndex + (removedSpace ? 1 : 0);

        var remainderTail = text.Substring(remainderStart);
        remainderTail = CleanRemainderText(remainderTail);

        var startsWithColor = StartsWithColorAfterSkippablePrefix(remainderTail);
        var reopenTags = startsWithColor ? FilterOutColorTags(openTags) : openTags;
        var remainder = BuildOpeningTags(reopenTags) + remainderTail;
        remainder = RemoveEmptyColorTags(remainder);

        // Prevent infinite loops
        if (StripRichTextTags(remainder).Length >= StripRichTextTags(text).Length) {
            if (HasVisibleContent(remainder)) {
                AddTrimmedMessage(remainder, color);
            }

            return (false, string.Empty);
        }

        return (true, remainder);
    }

    /// <summary>
    /// Clean the remainder text by trimming leading closing tags, leading dangling angle brackets, and normalizing
    /// leading open tags for colors.
    /// </summary>
    /// <param name="text">The text to clean.</param>
    /// <returns>A string of the cleaned text.</returns>
    private static string CleanRemainderText(string text) {
        text = TrimLeadingClosingTags(text);
        text = TrimLeadingDanglingAngles(text);
        text = NormalizeLeadingColorOpens(text);
        return text;
    }

    /// <summary>
    /// Add a trimmed message to the chat.
    /// </summary>
    /// <param name="messageText">The text of the message.</param>
    /// <param name="color">The color of its text (see <see cref="AddLines"/>).</param>
    private void AddTrimmedMessage(string messageText, Color? color) {
        messageText = EnsureLeadingCharForRichText(messageText);
        if (!HasVisibleContent(messageText)) return;

        _messages[MaxMessages - 1]?.Destroy();
        Logger.Debug($"[ChatLine] {messageText}");

        ShiftMessagesUp();

        var newMessage = new ChatMessage(
            _chatBoxGroup,
            new Vector2(MessageSize.x / 2f + MarginLeft,
                InputMarginBottom + InputHeight + BoxInputMargin),
            messageText,
            color
        );
        newMessage.Display(IsOpen);
        _messages[0] = newMessage;

        _scrollOffset = 0;
        UpdateMessageVisibility();
    }

    /// <summary>
    /// Shift all chat messages up by one and set the message at the first index to null.
    /// </summary>
    private void ShiftMessagesUp() {
        for (var i = MaxMessages - 2; i >= 0; i--) {
            _messages[i + 1] = _messages[i];
        }

        _messages[0] = null;
    }

    #region Rich Text Tag Utilities

    /// <summary>
    /// Get a list of unclosed rich-text tags from the given text.
    /// </summary>
    /// <param name="text">The text to compose a list for.</param>
    /// <returns>A list of strings that each represent a rich-text tag.</returns>
    private static List<string> GetUnclosedRichTextTags(string text) {
        var stack = new List<string>();

        for (var i = 0; i < text.Length; i++) {
            if (text[i] != '<') continue;

            var end = text.IndexOf('>', i + 1);
            if (end == -1) break;

            var tagContent = text.Substring(i + 1, end - i - 1).ToLowerInvariant();

            if (tagContent.StartsWith("/")) {
                CloseMatchingTag(stack, tagContent.Substring(1).Trim());
            } else if (IsTrackableTag(tagContent)) {
                stack.Add(text.Substring(i, end - i + 1));
            }

            i = end;
        }

        return stack;
    }

    /// <summary>
    /// Whether the content of a tag is trackable (i.e. a color or formatting tag that this chat supports).
    /// </summary>
    /// <param name="tagContent">The tag content as a string.</param>
    /// <returns>True if the tag is trackable, otherwise false.</returns>
    private static bool IsTrackableTag(string tagContent) {
        return tagContent.StartsWith("color=") || tagContent == "b" || tagContent == "i";
    }

    /// <summary>
    /// Whether the given tag is closing and trackable. <seealso cref="IsTrackableTag"/>
    /// </summary>
    /// <param name="tagContent">The tag content as a string.</param>
    /// <returns>True if the tag is closing and trackable.</returns>
    private static bool IsClosingTagTrackable(string tagContent) {
        if (!tagContent.StartsWith("/")) return false;
        var closeName = tagContent.Substring(1).Trim();
        return closeName.StartsWith("color") || closeName == "b" || closeName == "i";
    }

    /// <summary>
    /// Close a matching tag in the given stack. This will remove the last occurrence of a tag in the stack if it
    /// matches the given closing tag name.
    /// </summary>
    /// <param name="stack">The stack containing open tags as strings.</param>
    /// <param name="closeName">The name of the closing tag.</param>
    private static void CloseMatchingTag(List<string> stack, string closeName) {
        for (var s = stack.Count - 1; s >= 0; s--) {
            if (IsMatching(stack[s], closeName)) {
                stack.RemoveAt(s);
                break;
            }
        }
    }

    /// <summary>
    /// Whether the given opening tag matches the given closing tag.
    /// </summary>
    /// <param name="openTag">The open tag as a string.</param>
    /// <param name="closeTag">The closing tag as a string.</param>
    /// <returns>True if the tags match, false otherwise.</returns>
    private static bool IsMatching(string openTag, string closeTag) {
        if (openTag.StartsWith("<color", StringComparison.OrdinalIgnoreCase))
            return closeTag.StartsWith("color");
        if (openTag.Equals("<b>", StringComparison.OrdinalIgnoreCase))
            return closeTag == "b";
        if (openTag.Equals("<i>", StringComparison.OrdinalIgnoreCase))
            return closeTag == "i";
        return false;
    }

    /// <summary>
    /// Build a string containing closing tags that match the given open tags.
    /// </summary>
    /// <param name="openTags">The open tags as a list of strings.</param>
    /// <returns>A string of concatenated closing tags.</returns>
    private static string BuildClosingTags(List<string> openTags) {
        var sb = new StringBuilder();
        for (var i = openTags.Count - 1; i >= 0; i--) {
            if (openTags[i].StartsWith("<color", StringComparison.OrdinalIgnoreCase))
                sb.Append("</color>");
            else if (openTags[i].Equals("<b>", StringComparison.OrdinalIgnoreCase))
                sb.Append("</b>");
            else if (openTags[i].Equals("<i>", StringComparison.OrdinalIgnoreCase))
                sb.Append("</i>");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Build a string containing the open tags given in the list.
    /// </summary>
    /// <param name="openTags">The open tags as a list of strings.</param>
    /// <returns>A string of concatenated open tags.</returns>
    private static string BuildOpeningTags(List<string> openTags) {
        var sb = new StringBuilder();
        foreach (var tag in openTags) {
            sb.Append(tag);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Filter out all color tags from the given list.
    /// </summary>
    /// <param name="openTags">The open tags as a list of strings.</param>
    /// <returns>A new list of strings containing only non-color tags.</returns>
    private static List<string> FilterOutColorTags(List<string> openTags) {
        var filtered = new List<string>(openTags.Count);
        foreach (var tag in openTags) {
            if (!tag.StartsWith("<color", StringComparison.OrdinalIgnoreCase)) {
                filtered.Add(tag);
            }
        }

        return filtered;
    }

    /// <summary>
    /// Removes empty color tags from the given text.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>A new string that has all empty color tags removed.</returns>
    private static string RemoveEmptyColorTags(string text) {
        var searchFrom = 0;
        while (searchFrom < text.Length) {
            var open = text.IndexOf("<color", searchFrom, StringComparison.OrdinalIgnoreCase);
            if (open == -1) break;

            var openEnd = text.IndexOf('>', open + 1);
            if (openEnd == -1) break;

            var close = text.IndexOf("</color>", openEnd + 1, StringComparison.OrdinalIgnoreCase);
            if (close == -1) break;

            var inner = text.Substring(openEnd + 1, close - openEnd - 1);

            if (string.IsNullOrWhiteSpace(inner)) {
                text = text.Remove(close, 8); // "</color>".Length
                text = text.Remove(open, openEnd - open + 1);
                searchFrom = open;
            } else {
                searchFrom = close + 8;
            }
        }

        return text;
    }

    /// <summary>
    /// Trims all leading closing tags from the given text.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>A new string that has all leading closing tags removed or the same string as the input.</returns>
    private static string TrimLeadingClosingTags(string text) {
        var index = 0;
        while (index + 2 < text.Length && text[index] == '<' && text[index + 1] == '/') {
            var end = text.IndexOf('>', index + 2);
            if (end == -1) break;

            var name = text.Substring(index + 2, end - index - 2).Trim().ToLowerInvariant();
            if (name == "color" || name == "b" || name == "i") {
                index = end + 1;
            } else {
                break;
            }
        }

        return index > 0 ? text.Substring(index) : text;
    }

    /// <summary>
    /// Trims all leading dangling angle brackets from the given text.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>A new string with leading dangling angle brackets removed or the same string as the input.</returns>
    private static string TrimLeadingDanglingAngles(string text) {
        var idx = 0;
        while (idx < text.Length && text[idx] == '>') idx++;
        return idx > 0 ? text.Substring(idx) : text;
    }

    /// <summary>
    /// Normalize all leading color open tags at the start of the given text. This means that if multiple leading
    /// color opening tags are found, only the last will be included in the returned value, because all others would
    /// be overridden anyway.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns></returns>
    private static string NormalizeLeadingColorOpens(string text) {
        var idx = 0;
        string? lastOpen = null;

        while (idx < text.Length && text[idx] == '<') {
            var end = text.IndexOf('>', idx + 1);
            if (end == -1) break;

            var content = text.Substring(idx + 1, end - idx - 1).Trim().ToLowerInvariant();
            if (content.StartsWith("color=")) {
                lastOpen = text.Substring(idx, end - idx + 1);
                idx = end + 1;
            } else {
                break;
            }
        }

        return lastOpen != null ? lastOpen + text.Substring(idx) : text;
    }

    /// <summary>
    /// Whether the given text starts with a color tag after skipping prefixes (whitespace and certain other
    /// characters).
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>True if the text starts with a color tag after skipping prefixes, false otherwise.</returns>
    private static bool StartsWithColorAfterSkippablePrefix(string text) {
        var i = 0;
        while (i < text.Length) {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == '-' || c == ':' ||
                c == '•' || c == '–' || c == '—') {
                i++;
            } else {
                break;
            }
        }

        return i < text.Length &&
               text.IndexOf("<color", i, StringComparison.OrdinalIgnoreCase) == i;
    }

    /// <summary>
    /// Ensure that the given text starts with a zero-width space before the first angled bracket. This is to ensure
    /// that Unity does not see the angled bracket as a start for rich-text.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>The string with a zero-width space prefixed if necessary.</returns>
    private static string EnsureLeadingCharForRichText(string text) {
        if (string.IsNullOrEmpty(text) || text[0] != '<') return text;
        return "\u200B" + text; // Zero-width space
    }

    /// <summary>
    /// Whether the given text has any visible content (i.e. not only tags).
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>True if the text has visible content, false otherwise.</returns>
    private static bool HasVisibleContent(string text) {
        return StripRichTextTags(text).Trim().Length > 0;
    }

    /// <summary>
    /// Strips rich-text tags from the given text.
    /// </summary>
    /// <param name="text">The text as a string.</param>
    /// <returns>A new string with the rich-text tags removed.</returns>
    private static string StripRichTextTags(string text) {
        if (string.IsNullOrEmpty(text)) return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++) {
            var c = text[i];
            if (c == '<') {
                var end = text.IndexOf('>', i + 1);
                if (end != -1) {
                    var content = text.Substring(i + 1, end - i - 1).Trim().ToLowerInvariant();
                    // Skip only recognized rich-text tags; otherwise treat '<' as literal
                    if (IsTrackableTag(content) || IsClosingTagTrackable(content)) {
                        i = end; // jump past closing '>'
                        continue;
                    }
                }

                sb.Append('<');
            } else {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    #endregion

    #region Game State Checks

    /// <summary>
    /// Switches the game's actions that move through menus or open the backpack on or off, on the keyboard and the
    /// gamepad alike: off while the chat is open, so that nothing opens over it. The actions that play the game stay on
    /// (see ChatHeldKeys).
    /// </summary>
    /// <param name="enabled">Whether the actions should be enabled or not.</param>
    private static void SetEnabledMenuActions(bool enabled) {
        var inputHandler = InputHandler.Instance;
        if (inputHandler?.inputActions == null) return;

        var actions = inputHandler.inputActions;
        actions.MenuSubmit.Enabled = enabled;
        actions.MenuCancel.Enabled = enabled;
        actions.MenuExtra.enabled = enabled;
        actions.MenuSuper.enabled = enabled;
        actions.PaneRight.Enabled = enabled;
        actions.PaneLeft.Enabled = enabled;
        actions.OpenInventory.Enabled = enabled;
        actions.OpenInventoryMap.Enabled = enabled;
        actions.OpenInventoryJournal.Enabled = enabled;
        actions.OpenInventoryTools.Enabled = enabled;
        actions.OpenInventoryQuests.Enabled = enabled;
        actions.SwipeInventoryMap.Enabled = enabled;
        actions.SwipeInventoryJournal.Enabled = enabled;
        actions.SwipeInventoryTools.Enabled = enabled;
        actions.SwipeInventoryQuests.Enabled = enabled;
    }

    /// <summary>
    /// Whether the inventory is open.
    /// </summary>
    /// <returns>True if the inventory is open, otherwise false.</returns>
    private static bool IsInventoryOpen() {
        var gameManager = GameManager.instance;
        if (gameManager == null) return false;

        var invFsm = gameManager.inventoryFSM;
        if (invFsm == null || !invFsm.Active) return false;
        var stateName = invFsm.ActiveStateName;
        return stateName != "Closed" && stateName != "Can Open Inventory?";
    }

    /// <summary>
    /// Whether a boss challenge menu is open.
    /// </summary>
    /// <returns>True if a boss challenge menu is open, otherwise false.</returns>
    private static bool IsGodHomeMenuOpen() {
        var bossChallengeUi = Object.FindObjectsByType<BossChallengeUI>(FindObjectsSortMode.None);
        var bossDoorChallengeUi = Object.FindObjectsByType<BossDoorChallengeUI>(FindObjectsSortMode.None);
        return bossChallengeUi.Length != 0 || bossDoorChallengeUi.Length != 0;
    }

    #endregion
}
