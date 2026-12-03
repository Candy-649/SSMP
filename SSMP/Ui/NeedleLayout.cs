using System;
using System.Numerics;

namespace SSMP.Ui;

internal static class NeedleLayout {
    internal const float NeedleWidth = 136f;
    internal const float NeedleHeight = 36f;
    internal const float LabelHeight = 38f;
    internal const float Margin = 14f;
    private const float LabelGap = 6f;

    internal static bool TryPlace(Vector2 direction, Vector2 frameSize, float labelWidth,
        out Vector2 needle, out Vector2 label) {
        needle = label = default;
        var length = direction.Length();
        if (!(length > .0001f) || float.IsInfinity(length)) return false;
        var axis = direction / length;
        var x = MathF.Abs(axis.X);
        var y = MathF.Abs(axis.Y);
        var extent = new Vector2(x * NeedleWidth + y * NeedleHeight, y * NeedleWidth + x * NeedleHeight) * .5f;
        var frame = frameSize * .5f - new Vector2(Margin);
        var reach = frame - extent;
        if (reach.X <= 0 || reach.Y <= 0 || frame.X * 2 < labelWidth || frame.Y * 2 < LabelHeight) return false;

        var distance = MathF.Min(x > 0 ? reach.X / x : float.PositiveInfinity,
            y > 0 ? reach.Y / y : float.PositiveInfinity);
        needle = axis * distance;
        var labelExtent = new Vector2(labelWidth, LabelHeight) * .5f;
        label = x >= y
            ? needle - new Vector2(MathF.Sign(axis.X) * (extent.X + LabelGap + labelExtent.X), 0)
            : needle - new Vector2(0, MathF.Sign(axis.Y) * (extent.Y + LabelGap + labelExtent.Y));
        label = Vector2.Clamp(label, labelExtent - frame, frame - labelExtent);
        return true;
    }
}
