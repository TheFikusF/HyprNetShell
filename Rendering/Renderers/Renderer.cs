using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Rendering.Renderers;

public sealed unsafe partial class Renderer : IRenderApi, IDisposable
{
    private readonly VulkanRenderer _gpu;

    private bool _disposed;
    private (int X, int Y, uint Width, uint Height)? _scaledViewport;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public static int TargetFramerate { get; private set; }

    public static float DeltaTime { get; private set; }

    public static event Action? OnFrameStart;
    public static event Action? OnFrameEnd;

    public Renderer(int targetFramerate, nint rendererHandle)
    {
        TargetFramerate = targetFramerate;
        DeltaTime = 1.0f / TargetFramerate;

        _gpu = new VulkanRenderer(rendererHandle);
        _font = new FontRenderer(_gpu);
        _textureRepository = new TextureRepository(_gpu);
    }

    public void BeginFrame(int width, int height) => BeginFrame(width, height, new Color(0, 0, 0, 0));

    public void BeginFrame(int width, int height, Color clearColor)
    {
        FlushPendingGeometry();
        ResetFrameMetrics();
        _textureRepository.RemoveUnusedPathResources();

        Width = Math.Max(width, 1);
        Height = Math.Max(height, 1);

        _gpu.Begin(clearColor);

        OnFrameStart?.Invoke();
    }

    public void EndFrame()
    {
        OnFrameEnd?.Invoke();
        FlushPendingGeometry();
    }

    /// <summary>
    /// Call once after all output and overlay frames.
    /// Evicts keyed images unused across the entire application frame.
    /// </summary>
    public void EndApplicationFrame()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FlushPendingGeometry();
        _textureRepository.RemoveUnusedLiveResources();
    }

    public void DrawScaled(float scale, float originX, float originY, Action draw)
    {
        var previous = _scaledViewport;
        var (x, y, width, height) = previous ?? (0, 0, (uint)Width, (uint)Height);
        var scaledWidth = (uint)MathF.Round(width * scale);
        var scaledHeight = (uint)MathF.Round(height * scale);
        if (scaledWidth == 0 || scaledHeight == 0)
        {
            return;
        }

        x += (int)MathF.Round((width - (float)scaledWidth) * originX / Width);
        y += (int)MathF.Round((height - (float)scaledHeight) * originY / Height);

        FlushPendingGeometry();
        _scaledViewport = (x, y, scaledWidth, scaledHeight);
        _gpu.Viewport(x, y, scaledWidth, scaledHeight);
        try
        {
            draw();
        }
        finally
        {
            FlushPendingGeometry();
            _scaledViewport = previous;
            _gpu.Viewport(previous?.X ?? 0, previous?.Y ?? 0, width, height);
        }
    }

    private void FlushPendingGeometry()
    {
        FlushColoredGeometry();
        FlushRoundedGeometry();
        FlushTextureGeometry();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _textureRepository.Dispose();
        _font.Dispose();
        _disposed = true;
    }
}
