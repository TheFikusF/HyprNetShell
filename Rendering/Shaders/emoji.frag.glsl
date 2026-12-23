#version 450
layout(location = 0) in vec2 vTexCoord;
layout(set = 0, binding = 0) uniform sampler2D atlas;
layout(std140, set = 0, binding = 1) uniform Draw
{
    vec4 color;
};
layout(location = 0) out vec4 result;

void main()
{
    result = texture(atlas, vTexCoord) * color;
}
