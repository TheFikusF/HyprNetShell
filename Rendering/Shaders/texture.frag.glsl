#version 450
layout(location = 0) in vec2 vTexCoord;
layout(set = 0, binding = 0) uniform sampler2D uTexture;
layout(std140, set = 0, binding = 1) uniform Draw
{
    float uCornerRadius;
    vec2 uImageSize;
};
layout(location = 1) in vec4 vColor;
layout(location = 0) out vec4 FragColor;

void main()
{
    FragColor = texture(uTexture, vTexCoord) * vColor;
    if (uCornerRadius > 0.0)
    {
        vec2 position = (vTexCoord - 0.5) * uImageSize;
        vec2 edge = abs(position) - uImageSize * 0.5 + uCornerRadius;
        float distance = length(max(edge, 0.0)) + min(max(edge.x, edge.y), 0.0) - uCornerRadius;
        FragColor.a *= 1.0 - smoothstep(-0.5, 0.5, distance);
    }
}
