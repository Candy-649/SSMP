using UnityEngine;
using UnityEngine.UI;

namespace SSMP.Ui.Component;

/// <summary>
/// A picture in the menus drawn from a sprite of a tk2d sheet the way tk2d draws it, from the sprite's own corners and
/// their places on its atlas, so that a sprite that the atlas holds turned or cut to its shape shows as it does in the
/// game. It keeps the sprite's proportions, as large as fits its rectangle, centred.
/// </summary>
internal class Tk2dSpriteImage : MaskableGraphic {
    /// <summary>
    /// The atlas of the sprite, or null before one is shown.
    /// </summary>
    private Texture? _atlas;

    /// <summary>
    /// The corners of the sprite, as tk2d places them.
    /// </summary>
    private Vector3[] _positions = [];

    /// <summary>
    /// The place of each corner on the atlas.
    /// </summary>
    private Vector2[] _uvs = [];

    /// <summary>
    /// The triangles between the corners, three to a triangle.
    /// </summary>
    private int[] _indices = [];

    /// <inheritdoc />
    public override Texture mainTexture => _atlas != null ? _atlas : s_WhiteTexture;

    /// <summary>
    /// Shows the given sprite.
    /// </summary>
    /// <param name="sprite">The sprite.</param>
    public void Show(tk2dSpriteDefinition sprite) {
        var material = sprite.materialInst != null ? sprite.materialInst : sprite.material;
        _atlas = material != null ? material.mainTexture : null;
        _positions = sprite.positions;
        _uvs = sprite.uvs;
        _indices = sprite.indices;
        SetAllDirty();
    }

    /// <inheritdoc />
    protected override void OnPopulateMesh(VertexHelper toFill) {
        toFill.Clear();
        if (_atlas == null) {
            return;
        }

        var min = (Vector2) _positions[0];
        var max = min;
        foreach (var position in _positions) {
            min = Vector2.Min(min, position);
            max = Vector2.Max(max, position);
        }

        var size = max - min;
        var rect = GetPixelAdjustedRect();
        var scale = Mathf.Min(rect.width / size.x, rect.height / size.y);
        var offset = rect.center - (min + size / 2f) * scale;
        for (var i = 0; i < _positions.Length; i++) {
            toFill.AddVert((Vector2) _positions[i] * scale + offset, color, _uvs[i]);
        }

        for (var i = 0; i + 2 < _indices.Length; i += 3) {
            toFill.AddTriangle(_indices[i], _indices[i + 1], _indices[i + 2]);
        }
    }
}
