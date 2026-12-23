#version 450
const int MODE_SOLID = 0;
const int MODE_BORDER = 1;
const int MODE_GRADIENT = 2;
const int MODE_SHADOW = 3;
const int MODE_PATH = 4;
const int MODE_DASHED_BORDER = 5;
const int MAX_PATH_SEGMENTS = 32;
const int MAX_GRADIENT_STOPS = 64;

layout(location = 0) in vec2 vLocalPosition;
layout(location = 1) flat in vec2 vSize;
layout(location = 2) flat in vec4 vRadii;
layout(location = 3) flat in vec4 vColor;
layout(location = 4) flat in int vMode;
layout(location = 5) flat in vec4 vThickness;
layout(location = 6) flat in vec4 vInnerRadii;
layout(location = 7) flat in float vShadowDistance;
layout(std140, set = 0, binding = 1) uniform Draw
{
    int uGradientDirection;
    float uGradientOffset;
    int uGradientStopCount;
    float uGradientPositions[MAX_GRADIENT_STOPS];
    vec4 uGradientColors[MAX_GRADIENT_STOPS];
    vec4 uPathSegments[MAX_PATH_SEGMENTS];
    int uPathSegmentCount;
    vec4 uPathParameters;
    vec4 uPathShadowColor;
};
layout(location = 0) out vec4 FragColor;

float boxDistance(vec2 point, vec2 size)
{
    vec2 centered = point - size * 0.5;
    vec2 distanceToEdge = abs(centered) - size * 0.5;
    return length(max(distanceToEdge, 0.0)) + min(max(distanceToEdge.x, distanceToEdge.y), 0.0);
}

float roundedRectDistance(vec2 point, vec2 size, vec4 radii)
{
    float radius;
    vec2 center;
    if (point.x < radii.x && point.y < radii.x)
    {
        radius = radii.x;
        center = vec2(radius);
    }
    else if (point.x > size.x - radii.y && point.y < radii.y)
    {
        radius = radii.y;
        center = vec2(size.x - radius, radius);
    }
    else if (point.x > size.x - radii.z && point.y > size.y - radii.z)
    {
        radius = radii.z;
        center = vec2(size.x - radius, size.y - radius);
    }
    else if (point.x < radii.w && point.y > size.y - radii.w)
    {
        radius = radii.w;
        center = vec2(radius, size.y - radius);
    }
    else
    {
        return boxDistance(point, size);
    }

    return length(point - center) - radius;
}

float dashCoverage()
{
    // Mirror each corner between edge midpoints and fit whole periods so the seams meet.
    vec2 halfSize = vSize * 0.5;
    vec2 p = vLocalPosition - halfSize;
    float radius = p.y < 0.0
        ? (p.x < 0.0 ? vRadii.x : vRadii.y)
        : (p.x < 0.0 ? vRadii.w : vRadii.z);
    vec2 straight = halfSize - radius;
    vec2 corner = abs(p) - straight;
    float arc = radius * 1.57079633;
    float span = straight.x + arc + straight.y;
    float along;
    if (corner.x > 0.0 && corner.y > 0.0)
    {
        along = straight.x + radius * atan(corner.x, corner.y);
    }
    else
    {
        along = corner.y >= corner.x ? abs(p.x) : span - abs(p.y);
    }

    float period = span / max(1.0, round(span / 10.0));
    float phase = abs(fract(along / period + 0.5) - 0.5);
    return clamp(0.5 + (0.3 - phase) * period, 0.0, 1.0);
}

float coverage(float signedDistance)
{
    float antialiasWidth = max(fwidth(signedDistance), 0.0001);
    return clamp(0.5 - signedDistance / antialiasWidth, 0.0, 1.0);
}

vec4 gradientColor(float position)
{
    if (uGradientStopCount <= 1 || position <= uGradientPositions[0])
    {
        return uGradientColors[0];
    }

    for (int i = 1; i < MAX_GRADIENT_STOPS; ++i)
    {
        if (i >= uGradientStopCount || position <= uGradientPositions[i])
        {
            int upperIndex = min(i, uGradientStopCount - 1);
            float lowerPosition = uGradientPositions[upperIndex - 1];
            float upperPosition = uGradientPositions[upperIndex];
            float amount = upperPosition == lowerPosition
                ? 1.0
                : (position - lowerPosition) / (upperPosition - lowerPosition);
            return mix(uGradientColors[upperIndex - 1], uGradientColors[upperIndex], amount);
        }
    }

    return uGradientColors[uGradientStopCount - 1];
}

float pathDistance(vec2 point)
{
    float distanceSquared = 1e10;
    for (int i = 0; i < uPathSegmentCount; ++i)
    {
        vec4 segment = uPathSegments[i];
        vec2 delta = segment.zw - segment.xy;
        vec2 relative = point - segment.xy;
        float t = clamp(dot(relative, delta) / max(dot(delta, delta), 1e-12), 0.0, 1.0);
        vec2 nearest = relative - t * delta;
        distanceSquared = min(distanceSquared, dot(nearest, nearest));
    }

    return sqrt(distanceSquared) - uPathParameters.x;
}

vec4 pathColor()
{
    float stroke = coverage(pathDistance(vLocalPosition)) * vColor.a;
    float shadowDistance = pathDistance(vLocalPosition - uPathParameters.yz);
    float shadow = (1.0 - smoothstep(-0.5, uPathParameters.w + 0.5, shadowDistance)) * uPathShadowColor.a;
    shadow *= 1.0 - stroke;
    float alpha = stroke + shadow;
    vec3 rgb = (vColor.rgb * stroke + uPathShadowColor.rgb * shadow) / max(alpha, 1e-6);
    return vec4(rgb, alpha);
}

void main()
{
    if (vMode == MODE_PATH)
    {
        FragColor = pathColor();
        return;
    }

    float outerDistance = roundedRectDistance(vLocalPosition, vSize, vRadii);
    float alpha;
    vec4 color = vColor;

    if (vMode == MODE_SHADOW)
    {
        float antialiasWidth = max(fwidth(outerDistance), 0.0001);
        float outside = smoothstep(-antialiasWidth, antialiasWidth, outerDistance);
        float falloff = clamp(1.0 - max(outerDistance, 0.0) / vShadowDistance, 0.0, 1.0);
        alpha = outside * falloff * falloff;
    }
    else
    {
        alpha = coverage(outerDistance);
        if (vMode == MODE_BORDER || vMode == MODE_DASHED_BORDER)
        {
            vec2 innerOffset = vec2(vThickness.w, vThickness.x);
            vec2 innerSize = vSize - vec2(
                vThickness.w + vThickness.y,
                vThickness.x + vThickness.z);
            float innerDistance = roundedRectDistance(
                vLocalPosition - innerOffset,
                innerSize,
                vInnerRadii);
            alpha *= 1.0 - coverage(innerDistance);
            if (vMode == MODE_DASHED_BORDER)
            {
                alpha *= dashCoverage();
            }
        }
        else if (vMode == MODE_GRADIENT)
        {
            float position = uGradientDirection == 0
                ? vLocalPosition.x / vSize.x
                : vLocalPosition.y / vSize.y;
            if (uGradientOffset != 0.0)
            {
                position = fract(position + uGradientOffset);
            }
            color = gradientColor(clamp(position, 0.0, 1.0));
        }
    }

    FragColor = vec4(color.rgb, color.a * alpha);
}
