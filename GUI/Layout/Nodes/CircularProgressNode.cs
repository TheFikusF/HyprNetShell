using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.GUI.Layout.Nodes;

public sealed class CircularProgressNode(int size, float fraction, string label, Color accent) : Node
{
    private const int ARC_SEGMENTS = 32;
    private const float RING_WIDTH = 3f;

    public override int Width => size;
    public override int Height => size;

    public override void Draw(IRenderApi renderer, int x, int y)
    {
        var theme = ThemeManager.Current;
        var half = size * 0.5f;
        var centerX = x + half;
        var centerY = y + half;
        var bounds = new Rect(x, y, size, size);
        renderer.FillRoundedRect(bounds, half, theme.Panel);
        renderer.FillRoundedBorder(bounds, half, RING_WIDTH, theme.Text.MutedColor.PushOpacity(0.45f));

        var fill = Math.Clamp(fraction, 0f, 1f);
        if (fill > 0f)
        {
            Span<Point> points = stackalloc Point[ARC_SEGMENTS + 1];
            var radius = half - RING_WIDTH * 0.5f;
            for (var i = 0; i < points.Length; i++)
            {
                var angle = MathF.Tau * i / ARC_SEGMENTS;
                points[i] = new Point(centerX + radius * MathF.Sin(angle), centerY - radius * MathF.Cos(angle));
            }

            renderer.StrokePath(points, RING_WIDTH, accent, fill, Color.Transparent, 0, default);
        }

        var fontSize = theme.Text.Size;
        var textWidth = renderer.MeasureText(label, fontSize);
        renderer.DrawText(label, centerX - textWidth * 0.5f, centerY + fontSize * 0.3f, fontSize, theme.Text);
    }
}
