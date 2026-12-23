using System.Runtime.InteropServices;

namespace HyprNetShell.Rendering;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class ShaderAttribute(string vertex, string fragment) : Attribute
{
    public string Vertex { get; } = vertex;
    public string Fragment { get; } = fragment;
}

internal abstract class Shader(Pipeline pipeline)
{
    internal Pipeline Pipeline { get; } = pipeline;
    internal virtual ReadOnlySpan<byte> Bytes => default;
}

internal abstract class Shader<T>(Pipeline pipeline) : Shader(pipeline) where T : unmanaged
{
    internal T Uniforms;

    internal override ReadOnlySpan<byte> Bytes =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Uniforms, 1));
}
