using SSMP.Ui.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

internal sealed class TabButtonComponent : ButtonComponent {
    private readonly Image _underline;

    public TabButtonComponent(ComponentGroup group, Vector2 position, Vector2 size, string text, int fontSize)
        : base(group, position, size, text, fontSize) {
        _underline = CenteredMenuStyle.AddImage((RectTransform) GameObject.transform, "Active line",
            new Vector2(0f, -17f), new Vector2(36f, 1f), CenteredMenuStyle.Trim);
        SetTabActive(false);
    }

    public void SetTabActive(bool active) {
        _underline.gameObject.SetActive(active);
        SetLabelColor(active ? CenteredMenuStyle.Ivory : CenteredMenuStyle.Muted);
    }
}
