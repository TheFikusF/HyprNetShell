using System.Runtime.InteropServices;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Rendering;

// Order matches enum pipeline in hypr_vulkan.c.
internal enum Pipeline
{
    Colored, Rounded, Texture, Svg, Shadow, Crystal, Sphere, Alpha, Emoji
}

internal enum PixelLayout
{
    Rgba, Alpha, Bgra
}

// Borrowed from the owning Wayland layer or session lock.
internal sealed unsafe partial class VulkanRenderer
{
    private const string LIBRARY = "hypr_layer";
    private readonly nint _handle;

    public VulkanRenderer(nint handle)
    {
        ArgumentOutOfRangeException.ThrowIfZero(handle);
        _handle = handle;
        CreatePipelines();
    }

    private static byte[] Module(string name)
    {
        using var stream = typeof(VulkanRenderer).Assembly.GetManifestResourceStream($"HyprNetShell.Rendering.Shaders.{name}.spv")
            ?? throw new InvalidOperationException($"Missing shader module {name}");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private void Create(Pipeline pipeline, string vertex, string fragment)
    {
        var vert = Module(vertex);
        var frag = Module(fragment);
        fixed (byte* v = vert, f = frag)
        {
            if (hns_pipeline(_handle, pipeline, v, vert.Length, f, frag.Length) == 0)
            {
                throw new InvalidOperationException($"Failed to create Vulkan pipeline {pipeline}.");
            }
        }
    }

    public void Begin(Color color)
    {
        if (hns_begin(_handle, color.R, color.G, color.B, color.A) == 0)
        {
            throw new InvalidOperationException("Failed to begin Vulkan frame.");
        }
    }

    public void Viewport(float x, float y, float width, float height) => hns_viewport(_handle, x, y, width, height);

    public uint Upload(ReadOnlySpan<byte> pixels, int width, int height, PixelLayout layout = PixelLayout.Rgba)
    {
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * (layout == PixelLayout.Alpha ? 1 : 4)))
        {
            throw new ArgumentException("Invalid texture dimensions.");
        }

        fixed (byte* data = pixels)
        {
            var id = hns_texture(_handle, data, width, height, layout);
            return id != 0 ? id : throw new InvalidOperationException($"Failed to upload {width}x{height} Vulkan texture.");
        }
    }

    public void DeleteTexture(uint texture) => hns_release(_handle, texture);

    public int Draw(Shader shader, ReadOnlySpan<float> vertices, uint texture = 0)
    {
        var uniforms = shader.Bytes;
        var bytes = checked(vertices.Length * sizeof(float));
        fixed (float* v = vertices)
        fixed (byte* u = uniforms)
        {
            if (hns_draw(_handle, shader.Pipeline, v, bytes, u, uniforms.Length, texture) == 0)
            {
                throw new InvalidOperationException($"Failed to record Vulkan draw for {shader.Pipeline}.");
            }
        }

        return bytes;
    }

    [LibraryImport(LIBRARY)]
    private static partial int hns_pipeline(nint renderer, Pipeline pipeline, byte* vertex, int vertexSize, byte* fragment, int fragmentSize);

    [LibraryImport(LIBRARY)]
    private static partial int hns_begin(nint renderer, float red, float green, float blue, float alpha);

    [LibraryImport(LIBRARY)]
    private static partial void hns_viewport(nint renderer, float x, float y, float width, float height);

    [LibraryImport(LIBRARY)]
    private static partial int hns_draw(nint renderer, Pipeline pipeline, float* vertices, int bytes, byte* uniforms, int size, uint texture);

    [LibraryImport(LIBRARY)]
    private static partial uint hns_texture(nint renderer, byte* pixels, int width, int height, PixelLayout layout);

    [LibraryImport(LIBRARY)]
    private static partial void hns_release(nint renderer, uint texture);
}
