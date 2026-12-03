using System.Numerics;
using SSMP.Ui;

namespace ProtocolCheck;

internal static class NeedleLayoutCheck {
    public static void Run() {
        foreach (var size in new[] { new Vector2(1920, 1080), new Vector2(3440, 1080), new Vector2(720, 1080) }) {
            for (var degrees = 0; degrees < 360; degrees++) {
                var radians = degrees * MathF.PI / 180;
                var axis = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
                if (!NeedleLayout.TryPlace(axis, size, 180, out var needle, out var label))
                    throw new InvalidOperationException($"Lost the needle at {degrees} degrees on {size}.");
                var across = new Vector2(-axis.Y, axis.X);
                var extent = (Vector2.Abs(axis) * NeedleLayout.NeedleWidth +
                              Vector2.Abs(across) * NeedleLayout.NeedleHeight) / 2;
                var frame = size / 2 - new Vector2(NeedleLayout.Margin);
                var remaining = frame - Vector2.Abs(needle) - extent;
                var labelExtent = new Vector2(90, NeedleLayout.LabelHeight / 2);
                var labelRemaining = frame - Vector2.Abs(label) - labelExtent;
                var gap = Vector2.Abs(label - needle) - labelExtent - extent;
                if (Vector2.Dot(needle, axis) <= 0 || Math.Abs(Vector2.Dot(needle, across)) > .01f ||
                    Math.Abs(Math.Min(remaining.X, remaining.Y)) > .01f ||
                    Math.Min(labelRemaining.X, labelRemaining.Y) < -.01f || Math.Max(gap.X, gap.Y) < 5.99f)
                    throw new InvalidOperationException($"Misplaced needle or label at {degrees} degrees on {size}.");
            }
        }
        if (NeedleLayout.TryPlace(Vector2.Zero, new Vector2(1920, 1080), 180, out _, out _) ||
            NeedleLayout.TryPlace(Vector2.UnitX, new Vector2(40, 40), 180, out _, out _))
            throw new InvalidOperationException("An undefined direction or empty viewport produced a needle.");
        Console.WriteLine("Teammate needle edge placement passed.");
    }
}
