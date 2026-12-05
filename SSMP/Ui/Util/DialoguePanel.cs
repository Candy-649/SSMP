using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Util;

internal static class DialoguePanel {
    /// <summary>
    /// How many units of the game's message canvas one unit of the HUD camera is: the camera shows 17.42 of its units
    /// over the height of the screen (orthographic size 8.71), which the canvas fills with 1080 of its own.
    /// </summary>
    internal const float CanvasUnitsPerWorldUnit = 1080f / (2f * 8.710664f);

    private const float TopFleurDrop = 0.2f;
    private const float BottomFleurRise = 0.39f;

    /// <summary>
    /// Where the game's text box is under the HUD camera, whose backboard and fleurs are used.
    /// </summary>
    private const string DialogueBoxPath = "In-game/DialogueManager/DialogueBox";

    // Where the fleurs of the text box are in it: the ones it shows for any text that isn't a line of the player's own
    private const string TopFleurPath = "Fluers/Fluers/Fluers_Default/Dialogue_fleur_top_NPC0008";
    private const string BottomFleurPath = "Fluers/Fluers/Fluers_Default/Dialogue_fleur_bottom_NPC0008";

    /// <summary>
    /// The colour of the backboard: the game's text box draws it at 0.8 of its fade.
    /// </summary>
    private static readonly Color BackboardColor = new(1f, 1f, 1f, 0.8f);

    /// <summary>
    /// Gives the box the backboard and the fleurs of the game's text box. The plain dark panel of the error box stays
    /// where that box is not found.
    /// </summary>
    internal static bool TryStyle(Transform panel) {
        var cameras = GameCameras.instance;
        var hud = cameras != null ? cameras.hudCamera : null;
        var dialogueBox = hud != null ? hud.transform.Find(DialogueBoxPath) : null;
        if (dialogueBox == null) {
            return false;
        }

        var backboard = dialogueBox.Find("backboard")?.GetComponent<SpriteRenderer>();
        var image = panel.GetComponent<Image>();
        if (backboard != null && backboard.sprite != null && image != null) {
            image.sprite = backboard.sprite;
            image.type = Image.Type.Simple;
            image.color = BackboardColor;
        }

        AddFleur(panel, dialogueBox.Find(TopFleurPath)?.GetComponent<SpriteRenderer>(), true);
        AddFleur(panel, dialogueBox.Find(BottomFleurPath)?.GetComponent<SpriteRenderer>(), false);
        return true;
    }

    internal static void AddMenuCursors(RectTransform selection) {
        if (selection.childCount != 0) return;

        var ui = UIManager.instance;
        var template = ui?.pauseMenuScreen?.defaultHighlight as MenuSelectable;
        if (template == null || template.leftCursor == null || template.rightCursor == null) {
            template = ui?.GenericMessageCanvas?.transform.Find("Panel/Buttons/OkButton")?.GetComponent<MenuButton>();
        }
        if (template?.leftCursor?.transform is not RectTransform || template.rightCursor?.transform is not RectTransform) return;

        CopyCursor(template.leftCursor, selection, 0);
        CopyCursor(template.rightCursor, selection, 1);
    }

    private static void CopyCursor(Animator source, RectTransform selection, float anchorX) {
        var cursor = Object.Instantiate(source, selection, false);
        var rect = (RectTransform) cursor.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(anchorX, .5f);
        rect.anchoredPosition = Vector2.zero;
        foreach (var graphic in cursor.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        cursor.gameObject.SetActive(true);
        cursor.updateMode = AnimatorUpdateMode.UnscaledTime;
    }

    /// <summary>
    /// Draws a fleur of the game's text box as large as it is there, where it sits on the top or the bottom of the
    /// backboard.
    /// </summary>
    private static void AddFleur(Transform panel, SpriteRenderer? renderer, bool top) {
        if (renderer == null || renderer.sprite is not { } sprite) {
            return;
        }

        var fleur = new GameObject(top ? "Top Fleur" : "Bottom Fleur", typeof(RectTransform), typeof(Image));
        fleur.layer = panel.gameObject.layer;
        fleur.AddComponent<LayoutElement>().ignoreLayout = true;

        var rect = (RectTransform) fleur.transform;
        rect.SetParent(panel, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, top ? 1f : 0f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, (top ? -TopFleurDrop : BottomFleurRise) * CanvasUnitsPerWorldUnit);
        var size = Vector2.Scale(sprite.rect.size / sprite.pixelsPerUnit, renderer.transform.localScale);
        rect.sizeDelta = size * CanvasUnitsPerWorldUnit;

        var image = fleur.GetComponent<Image>();
        image.sprite = sprite;
        image.preserveAspect = true;
        image.raycastTarget = false;
    }
}
