#version 450
const vec2 QUAD[6] = vec2[](vec2(0,0), vec2(1,0), vec2(1,1), vec2(0,0), vec2(1,1), vec2(0,1));
layout (location = 1) in vec4 aRect;
layout (location = 2) in vec4 aRadii;
layout (location = 3) in vec4 aColor;
layout (location = 4) in vec4 aThickness;
layout (location = 5) in vec4 aInnerRadii;
layout (location = 6) in vec4 aParameters;

layout(push_constant) uniform Frame
{
    vec2 uViewport;
};
layout(location = 0) out vec2 vLocalPosition;
layout(location = 1) flat out vec2 vSize;
layout(location = 2) flat out vec4 vRadii;
layout(location = 3) flat out vec4 vColor;
layout(location = 4) flat out int vMode;
layout(location = 5) flat out vec4 vThickness;
layout(location = 6) flat out vec4 vInnerRadii;
layout(location = 7) flat out float vShadowDistance;

void main()
{
    float padding = aParameters.z;
    vLocalPosition = QUAD[gl_VertexIndex] * (aRect.zw + 2.0 * padding) - padding;
    vec2 clip = (aRect.xy + vLocalPosition) / uViewport * 2.0 - 1.0;
    gl_Position = vec4(clip, 0.0, 1.0);
    vSize = aRect.zw;
    vRadii = aRadii;
    vColor = aColor;
    vMode = int(aParameters.x);
    vThickness = aThickness;
    vInnerRadii = aInnerRadii;
    vShadowDistance = aParameters.y;
}
