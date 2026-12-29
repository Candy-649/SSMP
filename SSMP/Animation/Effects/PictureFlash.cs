using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The colour that a picture flashes up in, which the game sets on its renderer alone (see its SpriteFlash), like that
/// of a blow or of what makes one stronger. It is as opaque as the flash is strong.
/// </summary>
internal static class PictureFlash {
    /// <summary>
    /// What a shader of the game lets a picture flash up with: how strongly, and in which colour.
    /// </summary>
    private static readonly int AmountId = Shader.PropertyToID("_FlashAmount"),
        ColourId = Shader.PropertyToID("_FlashColor");

    /// <summary>
    /// What is set on one renderer alone, kept to be filled again.
    /// </summary>
    private static MaterialPropertyBlock? _block;

    /// <summary>
    /// The colour that a picture flashes up in now, clear for one that doesn't.
    /// </summary>
    public static Color Of(Renderer renderer) {
        _block ??= new MaterialPropertyBlock();
        renderer.GetPropertyBlock(_block);
        var amount = _block.isEmpty ? 0f : _block.GetFloat(AmountId);
        if (amount <= 0f) {
            return Color.clear;
        }

        var colour = _block.GetColor(ColourId);
        colour.a = amount;
        return colour;
    }

    /// <summary>
    /// Has a picture flash up in a colour, or not at all with a clear one.
    /// </summary>
    public static void Set(Renderer renderer, Color colour) {
        _block ??= new MaterialPropertyBlock();
        renderer.GetPropertyBlock(_block);
        _block.SetFloat(AmountId, colour.a);
        _block.SetColor(ColourId, colour);
        renderer.SetPropertyBlock(_block);
    }
}
