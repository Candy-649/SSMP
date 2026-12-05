using System;
using System.Collections;
using SSMP.Game.Server;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Util;

/// <summary>
/// Helper methods for creating and managing UI components in the ConnectInterface.
/// </summary>
internal static class ConnectInterfaceHelpers {
    /// <summary>
    /// The time in seconds to hide the feedback text after it appeared.
    /// </summary>
    private const float FeedbackTextHideTime = 10f;

    private const float PanelWidth = 620f;
    public const float PanelFooterHeight = 42f;
    private const float PanelHeight = 686f;

    internal static RectTransform CreateMenuRoot(float x, float y) {
        var rect = new GameObject("Multiplayer menu", typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(UiManager.UiGameObject!.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(x / 1920f, y / 1080f);
        rect.pivot = new Vector2(.5f, 1f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(PanelWidth, PanelHeight);
        rect.gameObject.SetActive(false);
        return rect;
    }

    internal static Animator? AddNativeFleur(RectTransform parent, float y) {
        var ui = UIManager.instance;
        if (ui == null || ui.optionsMenuScreen == null ||
            ui.optionsMenuScreen.topFleur is not { } template || template == null ||
            template.transform is not RectTransform) return null;

        var ornament = UnityEngine.Object.Instantiate(template, parent, false);
        var rect = (RectTransform) ornament.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, y);
        foreach (var graphic in ornament.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        ornament.updateMode = AnimatorUpdateMode.UnscaledTime;
        ornament.gameObject.SetActive(true);
        return ornament;
    }

    /// <summary>
    /// Sets the feedback text with the given color and content, and starts the hide coroutine.
    /// </summary>
    /// <param name="feedbackText">The feedback text component.</param>
    /// <param name="color">The color of the text.</param>
    /// <param name="text">The content of the text.</param>
    /// <param name="currentCoroutine">The current hide coroutine (will be stopped if not null).</param>
    /// <param name="hidesItself">Whether the text goes away by itself after a while. A text that says a connection is
    /// still being made, or why one failed, stays until something else is shown: gone after ten seconds, it left a
    /// player looking at an empty screen for the rest of a thirty-second wait, and missing why it failed.</param>
    /// <returns>The new hide coroutine, or null for a text that stays.</returns>
    public static Coroutine? SetFeedbackText(
        ITextComponent feedbackText,
        Color color,
        string text,
        Coroutine? currentCoroutine,
        bool hidesItself = true
    ) {
        feedbackText.SetColor(color);
        feedbackText.SetText(text);
        feedbackText.SetActive(true);

        if (currentCoroutine != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(currentCoroutine);
        }

        return hidesItself ? MonoBehaviourUtil.Instance.StartCoroutine(WaitHideFeedbackText(feedbackText)) : null;
    }

    /// <summary>
    /// Coroutine for hiding the feedback text after a delay.
    /// </summary>
    /// <param name="feedbackText">The feedback text component to hide.</param>
    /// <returns>An enumerator for the coroutine.</returns>
    private static IEnumerator WaitHideFeedbackText(ITextComponent feedbackText) {
        yield return new WaitForSeconds(FeedbackTextHideTime);
        feedbackText.SetActive(false);
    }

    /// <summary>
    /// Validates a username input.
    /// </summary>
    /// <param name="usernameInput">The username input component.</param>
    /// <param name="feedbackText">The feedback text component for displaying errors.</param>
    /// <param name="username">The validated username.</param>
    /// <param name="currentCoroutine">The current feedback hide coroutine.</param>
    /// <param name="newCoroutine">The new feedback hide coroutine (if validation fails).</param>
    /// <returns>True if the username is valid, false otherwise.</returns>
    public static bool ValidateUsername(IInputComponent usernameInput, ITextComponent feedbackText,
        out string username, Coroutine? currentCoroutine, out Coroutine? newCoroutine) {
        newCoroutine = currentCoroutine;
        username = usernameInput.GetInput();

        if (username.Length == 0) {
            newCoroutine = SetFeedbackText(
                feedbackText,
                Color.red,
                Lang.Pick("Failed to connect:\nYou must enter a username", "连接失败：\n必须填写昵称"),
                currentCoroutine
            );
            return false;
        }

        if (username.Length > ServerManager.MaxUsernameLength) {
            newCoroutine = SetFeedbackText(
                feedbackText,
                Color.red,
                Lang.Pick("Failed to connect:\nUsername is too long", "连接失败：\n昵称太长了"),
                currentCoroutine
            );
            return false;
        }

        return true;
    }

    /// <summary>
    /// Resets connect buttons to their default state.
    /// </summary>
    /// <param name="directConnectButton">The direct connect button.</param>
    /// <param name="lobbyConnectButton">The lobby connect button.</param>
    public static void ResetConnectButtons(IButtonComponent directConnectButton, IButtonComponent lobbyConnectButton) {
        directConnectButton.SetText(ConnectInterface.DirectConnectButtonText);
        directConnectButton.SetInteractable(true);
        lobbyConnectButton.SetText(ConnectInterface.DirectConnectButtonText);
        lobbyConnectButton.SetInteractable(true);
    }
}
