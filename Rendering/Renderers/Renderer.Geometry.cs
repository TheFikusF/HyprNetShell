using System.Numerics;

using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Rendering.Renderers;

public sealed unsafe partial class Renderer
{
    private const int MAX_PATH_SEGMENTS = RoundedUniforms.PATH_SEGMENTS_LENGTH;

    private readonly ColoredShader _coloredShader = new();
    private readonly Vector4[] _pathSegments = new Vector4[MAX_PATH_SEGMENTS];
    private readonly List<float> _coloredGeometry = [];

    public void FillRect(Rect rect, Color color) => DrawRect(rect.X, rect.Y, rect.Width, rect.Height, color);

    public void StrokeRect(Rect rect, float thickness, Color color)
        => DrawBorder(rect.X, rect.Y, rect.Width, rect.Height, thickness, color);

    public void StrokePath(ReadOnlySpan<Point> points, float thickness, Color color, float fill,
        Color shadowColor, float shadowRadius, Point shadowOffset)
    {
        if (points.Length > MAX_PATH_SEGMENTS + 1)
        {
            throw new ArgumentOutOfRangeException(nameof(points));
        }

        if (points.Length < 2 || thickness <= 0f || fill <= 0f)
        {
            return;
        }

        Span<float> lengths = stackalloc float[points.Length - 1];
        var totalLength = 0f;
        for (var i = 0; i < lengths.Length; i++)
        {
            var dx = points[i + 1].X - points[i].X;
            var dy = points[i + 1].Y - points[i].Y;
            lengths[i] = MathF.Sqrt(dx * dx + dy * dy);
            totalLength += lengths[i];
        }

        var remaining = totalLength * Math.Min(fill, 1f);
        var min = new Vector2(points[0].X, points[0].Y);
        var max = min;
        var count = 0;
        for (var i = 0; i < lengths.Length && remaining > 0f; i++)
        {
            if (lengths[i] <= 0f)
            {
                continue;
            }

            var start = new Vector2(points[i].X, points[i].Y);
            var end = new Vector2(points[i + 1].X, points[i + 1].Y);
            if (fill < 1f && remaining < lengths[i])
            {
                end = Vector2.Lerp(start, end, remaining / lengths[i]);
            }

            _pathSegments[count++] = new Vector4(start.X, start.Y, end.X, end.Y);
            min = Vector2.Min(min, end);
            max = Vector2.Max(max, end);
            remaining -= lengths[i];
        }

        if (count == 0)
        {
            return;
        }

        var radius = thickness * 0.5f;
        shadowRadius = Math.Max(0f, shadowRadius);
        var offset = new Vector2(shadowOffset.X, shadowOffset.Y);
        var outerMin = Vector2.Min(min - new Vector2(radius + 1f),
            min + offset - new Vector2(radius + shadowRadius + 1f));
        var outerMax = Vector2.Max(max + new Vector2(radius + 1f),
            max + offset + new Vector2(radius + shadowRadius + 1f));
        var size = outerMax - outerMin;
        var bounds = new Rect(outerMin.X, outerMin.Y, size.X, size.Y);

        var origin = new Vector4(outerMin.X, outerMin.Y, outerMin.X, outerMin.Y);
        for (var i = 0; i < count; i++)
        {
            _pathSegments[i] -= origin;
        }

        FlushPendingGeometry();
        _roundedProgramShader.Uniforms.SetPath(_pathSegments.AsSpan(0, count),
            new Vector4(radius, offset.X, offset.Y, shadowRadius),
            new Vector4(shadowColor.R, shadowColor.G, shadowColor.B, shadowColor.A));
        DrawRoundedShape(bounds, default, color, ROUNDED_MODE_PATH);
        FlushRoundedGeometry();
    }

    private void DrawRect(float x, float y, float width, float height, Color color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Span<float> vertices =
        [
            x, y, color.R, color.G, color.B, color.A,
            x + width, y, color.R, color.G, color.B, color.A,
            x + width, y + height, color.R, color.G, color.B, color.A,
            x, y, color.R, color.G, color.B, color.A,
            x + width, y + height, color.R, color.G, color.B, color.A,
            x, y + height, color.R, color.G, color.B, color.A,
        ];

        FlushRoundedGeometry();
        FlushTextureGeometry();
        RecordColoredDraw(6);
        _coloredGeometry.AddRange(vertices);
    }

    private void DrawBorder(float x, float y, float width, float height, float thickness, Color color)
    {
        DrawRect(x, y, width, thickness, color);
        DrawRect(x, y + height - thickness, width, thickness, color);
        DrawRect(x, y, thickness, height, color);
        DrawRect(x + width - thickness, y, thickness, height, color);
    }

    private void FlushColoredGeometry()
    {
        if (_coloredGeometry.Count != 0)
        {
            var bytes = _gpu.Draw(_coloredShader, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_coloredGeometry));
            RecordColoredFlush(bytes);
            _coloredGeometry.Clear();
        }
    }
}
