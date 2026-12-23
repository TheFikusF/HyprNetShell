using System.Numerics;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Rendering;

internal partial struct RoundedUniforms
{
    public void SetPath(ReadOnlySpan<Vector4> segments, Vector4 parameters, Vector4 shadow)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(segments.Length, PATH_SEGMENTS_LENGTH);
        for (var i = 0; i < segments.Length; i++)
        {
            PathSegments[i].Value = segments[i];
        }

        PathSegmentCount = segments.Length;
        PathParameters = parameters;
        PathShadowColor = shadow;
    }

    public void UploadGradient(Gradient gradient, GradientDirection direction, float offset)
    {
        GradientDirection = (int)direction;
        GradientOffset = offset;
        GradientStopCount = gradient.Stops.Count;
        for (var i = 0; i < GradientStopCount; i++)
        {
            var stop = gradient.Stops[i];
            GradientPositions[i].Value = stop.Percent;
            GradientColors[i].Value = new Vector4(stop.Color.R, stop.Color.G, stop.Color.B, stop.Color.A);
        }
    }
}
