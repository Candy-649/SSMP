using SSMP.Ui.Resources;
using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Util;

internal static class CenteredMenuStyle {
    internal static readonly Color Ivory = new(.96f, .91f, .83f);
    internal static readonly Color Muted = new(.78f, .73f, .67f);
    internal static readonly Color Trim = new(.76f, .67f, .54f);
    private static MultiStateSprite? _inputSprites;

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
