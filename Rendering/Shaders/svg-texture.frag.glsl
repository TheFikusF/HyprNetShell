#version 450
layout(location = 0) in vec2 vTexCoord;
layout(set = 0, binding = 0) uniform sampler2D uTexture;
layout(location = 1) in vec4 vColor;
layout(location = 0) out vec4 FragColor;

void main()
{
    float alpha = texture(uTexture, vTexCoord).a;
    FragColor = vec4(vColor.rgb, vColor.a * alpha);
}
