#version 450
layout(location = 0) in vec2 position;
layout(location = 1) in vec2 uv;
layout(push_constant) uniform Frame
{
    vec2 viewport;
};
layout(location = 0) out vec2 vTexCoord;

void main()
{
    gl_Position = vec4(position / viewport * 2.0 - 1.0, 0.0, 1.0);
    vTexCoord = uv;
}
