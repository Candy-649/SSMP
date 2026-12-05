using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Util;

internal sealed class NativeMenuOption {
    private static bool _loggedFallback;
    private readonly MenuOptionHorizontal _option;
    private readonly NativeMenuOptionBinding _binding;
    private readonly Text[] _fallbackArrows;

    private NativeMenuOption(GameObject root, MenuOptionHorizontal option, NativeMenuOptionBinding binding,
        Text[] fallbackArrows) {
        Root = root;
        _option = option;
        _binding = binding;
        _fallbackArrows = fallbackArrows;
    }

    internal GameObject Root { get; }
    internal Selectable Selectable => _option;

    internal static NativeMenuOption Create(
        Transform parent, string name, string[] values, int index, Action<int> change, int fontSize = 15
    ) {
        if (values.Length == 0) throw new ArgumentException("A menu option needs at least one value.", nameof(values));

        var root = new GameObject(name, typeof(RectTransform));
        root.SetActive(false);
        root.transform.SetParent(parent, false);

        var control = new GameObject("Native menu option", typeof(RectTransform));
        control.transform.SetParent(root.transform, false);
        var rect = (RectTransform) control.transform;
        Stretch(rect);
        var option = control.AddComponent<MenuOptionHorizontal>();
        option.optionText = NativeMenuAction.CreateLabel(rect, "Value", "", fontSize);

        var template = FindTemplate();
        if (template != null) {
            option.leftCursor = MountArrow(template.leftCursor, rect, 0f, fontSize);
            option.rightCursor = MountArrow(template.rightCursor, rect, 1f, fontSize);
        } else if (!_loggedFallback) {
            _loggedFallback = true;
            Logging.Logger.Warn("Silksong option template is unavailable. The option uses compact text arrows.");
        }
        option.localizeText = false;
        option.transition = UnityEngine.UI.Selectable.Transition.None;
        option.navigation = new Navigation { mode = Navigation.Mode.Automatic };
        option.targetGraphic = null;
        option.SetOptionList(values);
        option.SetOptionTo(Mathf.Clamp(index, 0, values.Length - 1));

        Text[] fallbackArrows = template == null
            ? [CreateArrow(rect, "‹", 0f, fontSize), CreateArrow(rect, "›", 1f, fontSize)]
            : [];
        var hit = new GameObject("Option input", typeof(RectTransform), typeof(Image));
        var hitRect = (RectTransform) hit.transform;
        hitRect.SetParent(rect, false);
        Stretch(hitRect);
        var hitImage = hit.GetComponent<Image>();
        hitImage.color = Color.clear;
        hitImage.canvasRenderer.cullTransparentMesh = false;
        hit.AddComponent<NativeMenuOptionPointer>().Initialize(option);

        var binding = option.gameObject.AddComponent<NativeMenuOptionBinding>();
        binding.Initialize(option, change);
        root.SetActive(true);
        return new NativeMenuOption(root, option, binding, fallbackArrows);
    }

    internal void SetIndex(int index) {
        var valid = Mathf.Clamp(index, 0, _option.optionList.Length - 1);
        _binding.SetCurrentIndex(valid);
        if (_option.selectedOptionIndex != valid) _option.SetOptionTo(valid);
    }

    internal void SetValues(string[] values) {
        if (values.Length == 0) throw new ArgumentException("A menu option needs at least one value.", nameof(values));
        var old = _option.optionList;
        if (old.AsSpan().SequenceEqual(values)) return;

        var valid = Mathf.Clamp(_option.selectedOptionIndex, 0, values.Length - 1);
        _binding.SetCurrentIndex(valid);
        _option.SetOptionList(values);
        _option.SetOptionTo(valid);
    }

    internal void SetInteractable(bool interactable) {
        _option.interactable = interactable;
        _option.optionText.color = interactable ? Color.white : new Color(1f, 1f, 1f, .66f);
        foreach (var arrow in _fallbackArrows) arrow.enabled = interactable;
    }

    private static MenuOptionHorizontal? FindTemplate() {
        var ui = UIManager.instance;
        if (ui == null) return null;
        if (CanReuse(ui.fullscreenMenuOption)) return ui.fullscreenMenuOption;

        var gameOptions = ui.gameOptionsMenuScreen;
        if (gameOptions != null) {
            foreach (var option in gameOptions.GetComponentsInChildren<MenuOptionHorizontal>(true)) {
                if (CanReuse(option)) return option;
            }
        }

        return null;
    }

    private static bool CanReuse(MenuOptionHorizontal? option) =>
        option != null && option.optionText != null &&
        option.leftCursor != null && option.leftCursor.transform is RectTransform &&
        option.rightCursor != null && option.rightCursor.transform is RectTransform;

    private static Animator? MountArrow(Animator? source, RectTransform parent, float side, int fontSize) {
        if (source == null) return null;
        var arrow = Object.Instantiate(source, parent, false);
        var rect = (RectTransform) arrow.transform;
        var size = rect.rect.size;
        var container = new GameObject("Option arrow", typeof(RectTransform), typeof(CanvasGroup));
        container.GetComponent<CanvasGroup>().blocksRaycasts = false;
        var slot = (RectTransform) container.transform;
        slot.SetParent(parent, false);
        slot.anchorMin = slot.anchorMax = new Vector2(side, .5f);
        slot.anchoredPosition = new Vector2(side == 0f ? 11f : -11f, 0f);
        slot.localScale = Vector3.one * Mathf.Clamp(fontSize / 30f, .30f, .8f);
        rect.SetParent(slot, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = Vector2.zero;
        arrow.updateMode = AnimatorUpdateMode.UnscaledTime;
        foreach (var graphic in arrow.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
        return arrow;
    }

    private static Text CreateArrow(RectTransform parent, string value, float side, int fontSize) {
        var label = NativeMenuAction.CreateLabel(parent, "Option arrow", value, fontSize);
        var rect = label.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(side, .5f);
        rect.sizeDelta = new Vector2(22f, 26f);
        rect.anchoredPosition = new Vector2(side == 0f ? 11f : -11f, 0f);
        return label;
    }

    private static void Stretch(RectTransform rect) {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;
    }
}

internal sealed class NativeMenuOptionBinding : MonoBehaviour {
    private static readonly MethodInfo? Register =
        typeof(Selectable).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? Unregister =
        typeof(Selectable).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);

    private MenuOptionHorizontal _option = null!;
    private Action<int> _change = null!;
    private int _index;

    internal void Initialize(MenuOptionHorizontal option, Action<int> change) {
        _option = option;
        _change = change;
        _index = option.selectedOptionIndex;
    }

    internal void SetCurrentIndex(int index) => _index = index;

    private void OnEnable() {
        Register?.Invoke(_option, null);
        if (_option.navigation.mode == Navigation.Mode.Explicit) {
            var navigation = _option.navigation;
            if (navigation.selectOnUp == null && navigation.selectOnDown == null &&
                navigation.selectOnLeft == null && navigation.selectOnRight == null) {
                navigation.mode = Navigation.Mode.Automatic;
                _option.navigation = navigation;
            }
        }
    }

    private void OnDisable() {
        if (_option != null) Unregister?.Invoke(_option, null);
    }

    private void LateUpdate() {
        var index = _option.selectedOptionIndex;
        if (_index == index) return;
        _index = index;
        if (_option.IsInteractable()) _change(index);
    }
}

internal sealed class NativeMenuOptionPointer : MonoBehaviour, IPointerEnterHandler, IPointerDownHandler,
    IPointerClickHandler {
    private MenuOptionHorizontal _option = null!;

    internal void Initialize(MenuOptionHorizontal option) => _option = option;

    public void OnPointerEnter(PointerEventData eventData) {
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected != null && selected.TryGetComponent<InputField>(out var input) && input.isFocused) return;
        Focus();
    }

    public void OnPointerDown(PointerEventData eventData) {
        if (eventData.button == PointerEventData.InputButton.Left) Focus();
    }

    public void OnPointerClick(PointerEventData eventData) {
        var system = EventSystem.current;
        if (system == null || !_option.IsInteractable() || eventData.button != PointerEventData.InputButton.Left) return;

        var rect = (RectTransform) transform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, eventData.position, eventData.pressEventCamera,
                out var point)) return;

        var move = new AxisEventData(system) {
            moveDir = point.x < rect.rect.center.x ? MoveDirection.Left : MoveDirection.Right
        };
        _option.OnMove(move);
    }

    private void Focus() {
        if (_option.IsInteractable()) _option.Select();
    }
}
