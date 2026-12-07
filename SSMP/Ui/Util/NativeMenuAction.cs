using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Util;

internal sealed class NativeMenuAction {
    private static bool _loggedFallback;

    internal GameObject Root { get; }
    internal Selectable Selectable { get; }
    private readonly Text _label;
    private Color _color;

    private NativeMenuAction(GameObject root, Selectable selectable, Text label) {
        Root = root;
        Selectable = selectable;
        _label = label;
        _color = label.color;
    }

    internal static NativeMenuAction Create(Transform parent, string name, string text, Action activate, int fontSize = 29) {
        var root = new GameObject(name, typeof(RectTransform));
        root.SetActive(false);
        root.transform.SetParent(parent, false);
        var template = FindTemplate();
        var action = template != null
            ? CloneAction(template, root, text, activate, fontSize)
            : CreateFallback(root, text, activate, fontSize);
        root.SetActive(true);
        return action;
    }

    internal static Text CreateLabel(RectTransform parent, string name, string text, int fontSize) {
        var source = FindTemplate();
        var sourceLabel = source != null ? FindLabel(source) : null;
        var label = sourceLabel != null
            ? Object.Instantiate(sourceLabel, parent, false)
            : new GameObject(name, typeof(RectTransform), typeof(Text)).GetComponent<Text>();
        label.gameObject.name = name;
        if (sourceLabel == null) {
            label.transform.SetParent(parent, false);
            label.font = Resources.FontManager.UIFontRegular;
            label.color = Color.white;
        }
        foreach (Transform child in label.transform) {
            child.gameObject.SetActive(false);
            Object.Destroy(child.gameObject);
        }
        DetachTemplateTypography(label.gameObject);
        Stretch(label.rectTransform);
        ConfigureLabel(label, text, fontSize);
        label.gameObject.SetActive(true);
        return label;
    }

    private static MenuButton? FindTemplate() {
        var ui = UIManager.instance;
        if (ui == null) return null;
        var title = ui.mainMenuButtons != null ? ui.mainMenuButtons.startButton : null;
        var options = ui.optionsMenuScreen != null ? ui.optionsMenuScreen.defaultHighlight as MenuButton : null;
        var pause = ui.pauseMenuScreen != null ? ui.pauseMenuScreen.defaultHighlight as MenuButton : null;
        foreach (var candidate in new[] { title, options, pause }) {
            if (candidate != null && FindLabel(candidate) != null &&
                candidate.leftCursor != null && candidate.rightCursor != null) return candidate;
        }
        return null;
    }

    private static NativeMenuAction CloneAction(MenuButton template, GameObject root, string text, Action activate, int fontSize) {
        var button = Object.Instantiate(template, root.transform, false);
        button.gameObject.name = "Native Menu Button";
        Stretch((RectTransform) button.transform);
        button.transform.localScale = Vector3.one;
        button.transform.localRotation = Quaternion.identity;
        button.leftCursor = KeepLocalAnimator(button.leftCursor, button.transform);
        button.rightCursor = KeepLocalAnimator(button.rightCursor, button.transform);
        button.flashEffect = KeepLocalAnimator(button.flashEffect, button.transform);
        button.selectHighlight = KeepLocalAnimator(button.selectHighlight, button.transform);
        DetachTemplateTypography(button.gameObject);
        foreach (var trigger in button.GetComponentsInChildren<EventTrigger>(true)) trigger.triggers.Clear();
        foreach (var graphic in button.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;

        var label = FindLabel(button)!;
        Stretch(label.rectTransform);
        ConfigureLabel(label, text, fontSize);
        var hitArea = button.GetComponent<Graphic>();
        if (hitArea == null) {
            var image = button.gameObject.AddComponent<Image>();
            image.color = Color.clear;
            hitArea = image;
        }
        hitArea.raycastTarget = true;
        hitArea.canvasRenderer.cullTransparentMesh = false;
        button.targetGraphic = hitArea;
        button.cancelAction = default;
        button.descriptionText = null;
        button.buttonType = MenuButton.MenuButtonType.Activate;
        button.OnSubmitPressed = new UnityEvent();
        button.OnSubmitPressed.AddListener(() => activate());
        button.navigation = new Navigation { mode = Navigation.Mode.Explicit };
        button.interactable = true;
        button.enabled = true;
        button.gameObject.AddComponent<NativeMenuActionFocus>().Initialize(button, label);
        button.gameObject.SetActive(true);
        return new NativeMenuAction(root, button, label);
    }

    private static Animator? KeepLocalAnimator(Animator? animator, Transform parent) =>
        animator == null || animator.transform.IsChildOf(parent) ? animator : Object.Instantiate(animator, parent, false);

    private static void DetachTemplateTypography(GameObject root) {
        foreach (var localizer in root.GetComponentsInChildren<AutoLocalizeTextUI>(true)) localizer.enabled = false;
        foreach (var scaler in root.GetComponentsInChildren<ChangeTextFontScaleOnHandHeld>(true)) scaler.enabled = false;
    }

    private static NativeMenuAction CreateFallback(GameObject root, string text, Action activate, int fontSize) {
        if (!_loggedFallback) {
            _loggedFallback = true;
            Logging.Logger.Warn("Silksong menu button template unavailable; using plain text buttons.");
        }
        var image = root.AddComponent<Image>();
        image.color = Color.clear;
        image.canvasRenderer.cullTransparentMesh = false;
        var label = CreateLabel((RectTransform) root.transform, "Label", text, fontSize);
        var button = root.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => activate());
        return new NativeMenuAction(root, button, label);
    }

    private static Text? FindLabel(MenuButton button) =>
        button.transform.Find("Menu Button Text")?.GetComponent<Text>()
        ?? button.GetComponentInChildren<Text>(true);

    private static void ConfigureLabel(Text label, string text, int fontSize) {
        label.text = text;
        label.supportRichText = false;
        label.resizeTextForBestFit = false;
        label.fontSize = fontSize;
        label.alignment = TextAnchor.MiddleCenter;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.raycastTarget = false;
    }

    private static void Stretch(RectTransform rect) {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    internal void SetText(string text) => _label.text = text;

    internal void SetColor(Color color) {
        _color = color;
        RefreshColor();
    }

    internal void SetInteractable(bool interactable) {
        Selectable.interactable = interactable;
        RefreshColor();
    }

    private void RefreshColor() {
        var color = _color;
        if (!Selectable.interactable) color.a *= .5f;
        _label.color = color;
    }
}

internal sealed class NativeMenuActionFocus : MonoBehaviour, IPointerEnterHandler {
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly MethodInfo? HookUpAudioPlayer = typeof(MenuSelectable).GetMethod("HookUpAudioPlayer", InstanceMembers);
    private static readonly FieldInfo? MenuAudioSource = typeof(MenuAudioController).GetField("audioSource", InstanceMembers);
    private MenuButton _button = null!;
    private Text _label = null!;
    private RectTransform? _left;
    private RectTransform? _right;
    private Graphic[] _leftGraphics = [];
    private Graphic[] _rightGraphics = [];
    private readonly Vector3[] _corners = new Vector3[4];
    private bool _playSubmitSound;
    private bool _dontPlaySelectSound;
    private bool _selected;
    private float _animateUntil;

    internal void Initialize(MenuButton button, Text label) {
        _button = button;
        _label = label;
        _playSubmitSound = button.playSubmitSound;
        _dontPlaySelectSound = button.DontPlaySelectSound;
        _left = MountCursor(button.leftCursor);
        _right = MountCursor(button.rightCursor);
        if (_left != null) _leftGraphics = _left.GetComponentsInChildren<Graphic>(true);
        if (_right != null) _rightGraphics = _right.GetComponentsInChildren<Graphic>(true);
    }

    private void OnEnable() {
        var ui = UIManager.instance;
        var audio = ui != null ? ui.uiAudioPlayer : null;
        var canPlayAudio = HookUpAudioPlayer != null && audio != null &&
                           MenuAudioSource?.GetValue(audio) is AudioSource source && source != null;
        if (canPlayAudio) HookUpAudioPlayer!.Invoke(_button, null);
        _button.playSubmitSound = _playSubmitSound && canPlayAudio;
        _button.DontPlaySelectSound = _dontPlaySelectSound || !canPlayAudio;
        var nav = _button.navigation;
        if (nav.mode == Navigation.Mode.Explicit && nav.selectOnUp == null && nav.selectOnDown == null &&
            nav.selectOnLeft == null && nav.selectOnRight == null) {
            nav.mode = Navigation.Mode.Automatic;
            _button.navigation = nav;
        }
        _animateUntil = Time.unscaledTime + .5f;
    }

    public void OnPointerEnter(PointerEventData eventData) {
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        if (!_button.IsInteractable() || selected != null &&
            selected.TryGetComponent<InputField>(out var input) && input.isFocused) return;
        _button.Select();
    }

    private void LateUpdate() {
        var selection = EventSystem.current;
        var selected = selection != null && selection.currentSelectedGameObject == gameObject;
        if (_selected != selected) _animateUntil = Time.unscaledTime + .5f;
        _selected = selected;
        if (!selected && Time.unscaledTime > _animateUntil) return;

        var buttonRect = ((RectTransform) transform).rect;
        var scale = Mathf.Clamp(Mathf.Min(buttonRect.width / 300f, _label.fontSize / 32f), .16f, 1f);
        var labelRect = _label.rectTransform;
        var labelCenter = transform.InverseTransformPoint(labelRect.TransformPoint(labelRect.rect.center))
                          - (Vector3) buttonRect.center;
        var labelHalfWidth = _label.preferredWidth * Mathf.Abs(labelRect.localScale.x) / 2f;
        var edge = labelHalfWidth + 4f + 4f * scale;
        PositionCursor(_left, _leftGraphics, labelCenter, -1f, edge, scale);
        PositionCursor(_right, _rightGraphics, labelCenter, 1f, edge, scale);
    }

    private RectTransform? MountCursor(Animator? cursor) {
        if (cursor == null || cursor.transform is not RectTransform rect) return null;
        var size = rect.rect.size;
        var slot = new GameObject("Focus position", typeof(RectTransform)).GetComponent<RectTransform>();
        slot.SetParent(transform, false);
        slot.anchorMin = slot.anchorMax = new Vector2(.5f, .5f);
        rect.SetParent(slot, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = Vector2.zero;
        return slot;
    }

    private void PositionCursor(
        RectTransform? slot, Graphic[] graphics, Vector3 labelCenter, float side, float edge, float scale
    ) {
        if (slot == null) return;
        slot.localScale = Vector3.one * scale;
        var inwardEdge = float.NegativeInfinity;
        foreach (var graphic in graphics) {
            if (!graphic.isActiveAndEnabled || graphic.color.a <= 0f) continue;
            graphic.rectTransform.GetWorldCorners(_corners);
            foreach (var corner in _corners) {
                inwardEdge = Mathf.Max(inwardEdge, -side * slot.InverseTransformPoint(corner).x);
            }
        }
        if (float.IsNegativeInfinity(inwardEdge)) inwardEdge = 25f;
        var distance = edge + inwardEdge * scale;
        slot.anchoredPosition = new Vector2(labelCenter.x + side * distance, labelCenter.y);
    }
}
