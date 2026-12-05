using System;
using SSMP.Ui.Util;
using UnityEngine;

namespace SSMP.Ui.Component;

internal sealed class ButtonComponent : Component, IButtonComponent {
    private readonly NativeMenuAction _action;
    private Action? _onPress;

    public ButtonComponent(ComponentGroup group, Vector2 position, Vector2 size, string text, int fontSize)
        : base(group, position, size) {
        _action = NativeMenuAction.Create(GameObject.transform, text, text, () => _onPress?.Invoke(), fontSize);
        var rect = (RectTransform) _action.Root.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    public void SetText(string text) => _action.SetText(text);

    public void SetOnPress(Action action) => _onPress = action;

    public void SetInteractable(bool interactable) => _action.SetInteractable(interactable);
}
