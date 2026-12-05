using System;
using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

internal class ButtonComponent : Component, IButtonComponent {
    private readonly Button _button;
    private readonly Text _label;
    private Color _labelColor = CenteredMenuStyle.Ivory;
    private Action? _onPress;

    public ButtonComponent(ComponentGroup group, Vector2 position, Vector2 size, string text, int fontSize)
        : base(group, position, size) {
        var hitArea = GameObject.AddComponent<Image>();
        hitArea.color = Color.clear;

        var label = new GameObject("Label", typeof(RectTransform));
        var rect = (RectTransform) label.transform;
        rect.SetParent(GameObject.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(6, 0);
        rect.offsetMax = new Vector2(-6, 0);
        _label = label.AddComponent<WrappingText>();
        _label.text = text;
        _label.font = Resources.FontManager.UIFontRegular;
        _label.fontSize = fontSize;
        _label.alignment = TextAnchor.MiddleCenter;
        _label.color = _labelColor;
        _label.supportRichText = false;
        _label.raycastTarget = false;

        _button = GameObject.AddComponent<Button>();
        _button.targetGraphic = hitArea;
        _button.transition = Selectable.Transition.None;
        _button.onClick.AddListener(() => _onPress?.Invoke());
        CenteredMenuStyle.AddFocus(_button, _label, CenteredMenuStyle.Trim);
    }

    public void SetText(string text) => _label.text = text;

    public void SetOnPress(Action action) => _onPress = action;

    public void SetInteractable(bool interactable) {
        _button.interactable = interactable;
        UpdateColor();
    }

    protected void SetLabelColor(Color color) {
        _labelColor = color;
        UpdateColor();
    }

    private void UpdateColor() {
        var color = _labelColor;
        if (!_button.interactable) color.a *= NotInteractableOpacity;
        _label.color = color;
    }
}
