#version 450
layout(location = 0) in vec2 vTexCoord;
layout(set = 0, binding = 0) uniform sampler2D uAtlas;
layout(std140, set = 0, binding = 1) uniform Draw
{
    vec4 uColor;
};
layout(location = 0) out vec4 FragColor;

void main()
{
    float alpha = texture(uAtlas, vTexCoord).r;
    FragColor = vec4(uColor.rgb, uColor.a * alpha);
}
