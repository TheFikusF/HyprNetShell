using System.Text.Json;
using HyprNetShell.Core.Logging;
using HyprNetShell.Native.Managed;


namespace HyprNetShell.Application.Screenshots;

internal static class OcrService
{
    internal static string? TryRecognize(HyprLayer.CapturedImage image, int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width <= 0 || height <= 0 || width > image.Width - x || height > image.Height - y)
        {
            return null;
        }

        try
        {
            return PpOcrV6Tiny.Recognize(image, new OcrRegion(x, y, width, height));
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException
            or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
        {
            AppLogger.Warning("Screenshots", "PP-OCRv6 Tiny failed. Check the embedded model resources and hypr_ocr native library.", exception);
            return null;
        }
    }
}
