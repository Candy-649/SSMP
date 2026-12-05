using SSMP.Ui.Resources;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SSMP.Ui.Util;

internal static class CenteredMenuStyle {
    internal static readonly Color Ivory = new(.96f, .91f, .83f);
    internal static readonly Color Muted = new(.78f, .73f, .67f);
    internal static readonly Color Trim = new(.76f, .67f, .54f);
    private static Sprite? _gradient;
    private static MultiStateSprite? _inputSprites;

    private static Sprite Gradient => _gradient ??= Sprite.Create(
        UiUtils.CreateHorizontalGradientTexture(256, 1),
        new Rect(0, 0, 256, 1),
        new Vector2(.5f, .5f)
    );

    internal static MultiStateSprite InputSprites => _inputSprites ??= new MultiStateSprite {
        Neutral = CreateFieldSprite(new Color(.052f, .044f, .045f, .83f), new Color(.48f, .41f, .35f)),
        Hover = CreateFieldSprite(new Color(.09f, .071f, .061f, .94f), Trim),
        Active = CreateFieldSprite(new Color(.10f, .079f, .066f, .95f), Ivory),
        Disabled = CreateFieldSprite(new Color(.052f, .044f, .045f, .53f), new Color(.29f, .25f, .22f))
    };

    private static Sprite CreateFieldSprite(Color fill, Color line) {
        const int size = 8;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[size * size];
        for (var i = 0; i < pixels.Length; i++) {
            pixels[i] = i < size ? line : fill;
        }
        texture.SetPixels(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), 100f, 0,
            SpriteMeshType.FullRect, new Vector4(0, 1, 0, 0));
    }

    internal static void AddFocus(Button button, Text label, Color color) {
        var root = (RectTransform) button.transform;
        var halo = AddImage(root, "Focus glow", Vector2.zero, Vector2.zero, color);
        halo.rectTransform.anchorMin = Vector2.zero;
        halo.rectTransform.anchorMax = Vector2.one;
        halo.sprite = Gradient;
        halo.color = new Color(color.r, color.g, color.b, .14f);
        halo.transform.SetAsFirstSibling();

        var left = AddDiamond(root, "Left focus", Vector2.zero, 7f, color);
        var right = AddDiamond(root, "Right focus", Vector2.zero, 7f, color);
        button.gameObject.AddComponent<CenteredMenuFocus>().Initialize(button, label, halo.gameObject, left, right);
    }

    internal static void AddOrnament(RectTransform parent, Vector2 position, Color color, float width) {
        var line = AddImage(parent, "Ornament line", position, new Vector2(width, 1f), color);
        line.sprite = Gradient;
        AddDiamond(parent, "Ornament center", position, 10f, color);
        AddDiamond(parent, "Ornament left", position + new Vector2(-17, 0), 5f, color);
        AddDiamond(parent, "Ornament right", position + new Vector2(17, 0), 5f, color);
    }

    internal static Image AddImage(RectTransform parent, string name, Vector2 position, Vector2 size, Color color) {
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        var rect = image.rectTransform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    internal static RectTransform AddDiamond(RectTransform parent, string name, Vector2 position, float size, Color color) {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(size, size);
        rect.localRotation = Quaternion.Euler(0, 0, 45);
        var edge = (size - 1f) / 2f;
        AddImage(rect, "Top", new Vector2(0, edge), new Vector2(size, 1), color);
        AddImage(rect, "Bottom", new Vector2(0, -edge), new Vector2(size, 1), color);
        AddImage(rect, "Left", new Vector2(-edge, 0), new Vector2(1, size), color);
        AddImage(rect, "Right", new Vector2(edge, 0), new Vector2(1, size), color);
        return rect;
    }
}

internal sealed class CenteredMenuFocus : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler {
    private Button _button = null!;
    private Text _label = null!;
    private GameObject _halo = null!;
    private RectTransform _left = null!;
    private RectTransform _right = null!;
    private bool _hovered;
    private bool _shown;
    private string? _lastText;
    private float _lastWidth;

    internal void Initialize(Button button, Text label, GameObject halo, RectTransform left, RectTransform right) {
        _button = button;
        _label = label;
        _halo = halo;
        _left = left;
        _right = right;
        SetShown(false);
    }

    public void OnPointerEnter(PointerEventData eventData) => _hovered = true;

    public void OnPointerExit(PointerEventData eventData) => _hovered = false;

    private void OnDisable() => _hovered = false;

    private void LateUpdate() {
        var selected = EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject;
        var show = _button.IsInteractable() && (_hovered || selected && InputHandler._controllerPressed);
        if (_shown != show) SetShown(show);
        if (!show) return;

        var width = ((RectTransform) transform).rect.width;
        if (_lastText == _label.text && Mathf.Approximately(_lastWidth, width)) return;
        _lastText = _label.text;
        _lastWidth = width;
        var offset = Mathf.Min(width / 2f - 7f, _label.preferredWidth / 2f + 18f);
        _left.anchoredPosition = new Vector2(-offset, 0f);
        _right.anchoredPosition = new Vector2(offset, 0f);
    }

    private void SetShown(bool show) {
        _shown = show;
        _halo.SetActive(show);
        _left.gameObject.SetActive(show);
        _right.gameObject.SetActive(show);
    }
}
