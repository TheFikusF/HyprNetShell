#version 450
layout (location = 0) in vec2 aPosition;
layout (location = 1) in vec2 aTexCoord;

layout (location = 2) in vec4 aColor;
layout(push_constant) uniform Frame
{
    vec2 uViewport;
};
layout(location = 1) out vec4 vColor;
layout(location = 0) out vec2 vTexCoord;

void main()
{
    vec2 zeroToOne = aPosition / uViewport;
    vec2 clip = zeroToOne * 2.0 - 1.0;
    gl_Position = vec4(clip, 0.0, 1.0);
    vTexCoord = aTexCoord;
    vColor = aColor;
}
