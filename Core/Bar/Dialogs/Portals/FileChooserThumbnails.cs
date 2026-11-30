using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HyprNetShell.Core.Logging;
using HyprNetShell.Rendering;
using SkiaSharp;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

internal sealed class FileChooserThumbnails : IDisposable
{
    // Linux statx has a fixed ABI across architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStatus
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(40)] public ulong Size;
    }

    internal readonly record struct Preview(string? ContentType, EncodedImageData? Image);

    private const int MAX_JOBS = 2;
    private const int MAX_ENTRIES = 128;
    private const int MAX_EDGE = 128;
    private const int MAX_OUTPUT_BYTES = 96 * 1024;
    private const int CONTENT_PROBE_BYTES = 16 * 1024;
    private const int MAX_IMAGE_BYTES = 32 * 1024 * 1024;
    private const int MAX_IMAGE_PIXELS = 16 * 1024 * 1024;
    private const ulong MAX_VIDEO_BYTES = 1024UL * 1024 * 1024;
    private const string LOG_AREA = "FileChooserThumbnails";

    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Task<Preview>> _jobs = new(StringComparer.Ordinal);
    private readonly List<string> _finished = new(MAX_JOBS);
    private readonly Dictionary<string, LinkedListNode<(string Path, Preview Preview)>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Path, Preview Preview)> _recency = new();
    private bool _disposed;

    public Preview Get(string path)
    {
        lock (_gate)
        {
            return GetLocked(path);
        }
    }

    private Preview GetLocked(string path)
    {
        if (_disposed || !Path.IsPathFullyQualified(path))
        {
            return default;
        }

        CollectCompleted();
        if (_cache.TryGetValue(path, out var cached))
        {
            _recency.Remove(cached);
            _recency.AddFirst(cached);
            return cached.Value.Preview;
        }

        if (_jobs.Count < MAX_JOBS && !_jobs.ContainsKey(path))
        {
            var token = _shutdown.Token;
            _jobs.Add(path, Task.Run(() => LoadAsync(path, token)));
        }

        return default;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            DisposeLocked();
        }
    }

    private void DisposeLocked()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        // A worker may still be registering a linked token or unwinding Skia.
        var shutdown = _shutdown;
        _ = Task.WhenAll(_jobs.Values).ContinueWith(_ => shutdown.Dispose(), TaskScheduler.Default);
        _jobs.Clear();
        _cache.Clear();
        _recency.Clear();
    }

    private void CollectCompleted()
    {
        foreach (var (path, job) in _jobs)
        {
            if (!job.IsCompleted)
            {
                continue;
            }

            _finished.Add(path);
            _cache.Add(path, _recency.AddFirst((path, job.GetAwaiter().GetResult())));
            if (_cache.Count > MAX_ENTRIES && _recency.Last is { } oldest)
            {
                _cache.Remove(oldest.Value.Path);
                _recency.RemoveLast();
            }
        }

        foreach (var path in _finished)
        {
            _jobs.Remove(path);
        }

        _finished.Clear();
    }

    private static async Task<Preview> LoadAsync(string path, CancellationToken token)
    {
        string? contentType = null;
        try
        {
            token.ThrowIfCancellationRequested();
            // Nonblocking open prevents a symlink to a FIFO from stalling a worker.
            using var handle = Open(path, 0x800 | 0x80000);
            if (handle.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var descriptor = handle.DangerousGetHandle().ToInt32();
            var size = GetRegularFileSize(descriptor);
            if (size == 0)
            {
                return default;
            }

            using var stream = new FileStream(handle, FileAccess.Read);
            var prefix = new byte[(int)Math.Min(size, CONTENT_PROBE_BYTES)];
            stream.ReadExactly(prefix);
            contentType = ProbeContentType(prefix);
            token.ThrowIfCancellationRequested();
            if (contentType.StartsWith("image/", StringComparison.Ordinal) && size <= MAX_IMAGE_BYTES)
            {
                // Replay the sniffed bytes instead of rewinding the native file handle for Skia.
                var bytes = prefix;
                if (size > (ulong)prefix.Length)
                {
                    bytes = new byte[(int)size];
                    prefix.CopyTo(bytes, 0);
                    stream.ReadExactly(bytes.AsSpan(prefix.Length));
                }

                token.ThrowIfCancellationRequested();
                using var imageStream = new MemoryStream(bytes, writable: false);
                return new Preview(contentType, LoadImage(imageStream));
            }

            // Keep the inspected inode open so ffmpeg cannot follow a replacement path.
            var image = contentType.StartsWith("video/", StringComparison.Ordinal) && size <= MAX_VIDEO_BYTES
                ? await LoadVideoAsync($"/proc/{Environment.ProcessId}/fd/{descriptor}", token).ConfigureAwait(false)
                : null;
            return new Preview(contentType, image);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return default;
        }
        catch (Exception exception)
        {
            AppLogger.Warning(LOG_AREA, $"Could not inspect or create a thumbnail for '{path}'.", exception);
            return new Preview(contentType, null);
        }
    }

    private static ulong GetRegularFileSize(int descriptor)
    {
        const uint TYPE_AND_SIZE = 0x201;
        const int EMPTY_PATH = 0x1000;
        if (Statx(descriptor, "", EMPTY_PATH, TYPE_AND_SIZE, out var status) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return (status.Mask & TYPE_AND_SIZE) == TYPE_AND_SIZE && (status.Mode & 0xf000) == 0x8000 ? status.Size : 0;
    }

    private static string ProbeContentType(byte[] prefix)
    {
        var type = GuessContentType(IntPtr.Zero, prefix, (nuint)prefix.Length, out _);
        try
        {
            return Marshal.PtrToStringUTF8(type) ?? "";
        }
        finally
        {
            Free(type);
        }
    }

    private static EncodedImageData? LoadImage(Stream stream)
    {
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Unsupported or invalid image.");
        var size = codec.Info;
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MAX_IMAGE_PIXELS)
        {
            return null;
        }

        var scale = Math.Min(1f, (float)MAX_EDGE / Math.Max(size.Width, size.Height));
        var sampled = codec.GetScaledDimensions(scale);
        if (sampled.Width <= 0 || sampled.Height <= 0 || (long)sampled.Width * sampled.Height > MAX_IMAGE_PIXELS)
        {
            return null;
        }

        using var decoded = new SKBitmap(new SKImageInfo(sampled.Width, sampled.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var result = codec.GetPixels(decoded.Info, decoded.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"Image decode failed ({result}).");
        }

        var target = new SKImageInfo(Math.Max(1, (int)MathF.Round(size.Width * scale)),
            Math.Max(1, (int)MathF.Round(size.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var resized = sampled.Width == target.Width && sampled.Height == target.Height ? null
            : decoded.Resize(target, new SKSamplingOptions(SKCubicResampler.Mitchell))
                ?? throw new InvalidDataException("Could not resize image.");
        using var image = SKImage.FromBitmap(resized ?? decoded);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("Could not encode PNG.");
        return png.Size is > 0 and <= MAX_OUTPUT_BYTES ? new EncodedImageData("image/png", png.ToArray()) : null;
    }

    private static async Task<EncodedImageData?> LoadVideoAsync(string path, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var start = new ProcessStartInfo("ffmpeg") {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        string[] arguments = [
            "-nostdin", "-hide_banner", "-loglevel", "quiet", "-max_alloc", "67108864",
            "-protocol_whitelist", "file", "-format_whitelist", "mov,matroska,webm,avi,mpeg",
            "-probesize", "2097152", "-analyzeduration", "2000000", "-threads", "1", "-i", path,
            "-map", "0:V:0", "-frames:v", "1", "-filter_threads", "1", "-vf",
            $"scale=w='min(iw,{MAX_EDGE})':h='min(ih,{MAX_EDGE})':force_original_aspect_ratio=decrease",
            "-c:v", "png", "-threads", "1", "-f", "image2pipe", "pipe:1",
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = StartFfmpeg(start);
        if (process is null)
        {
            return null;
        }

        try
        {
            var buffer = new byte[MAX_OUTPUT_BYTES + 1];
            var length = await process.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token).ConfigureAwait(false);
            if (length > MAX_OUTPUT_BYTES)
            {
                throw new InvalidDataException("ffmpeg thumbnail exceeded the output limit.");
            }

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0 || length == 0)
            {
                throw new InvalidDataException($"ffmpeg produced no usable thumbnail (exit code {process.ExitCode}).");
            }

            return new EncodedImageData("image/png", buffer.AsSpan(0, length).ToArray());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("ffmpeg did not produce a thumbnail within 3 seconds.");
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
    }

    private static Process? StartFfmpeg(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            return null;
        }
    }

    [DllImport("gio-2.0", EntryPoint = "g_content_type_guess")]
    private static extern IntPtr GuessContentType(IntPtr filename, [In] byte[] data, nuint dataSize, out int uncertain);

    [DllImport("glib-2.0", EntryPoint = "g_free")]
    private static extern void Free(IntPtr pointer);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out FileStatus status);
}
