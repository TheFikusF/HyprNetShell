using HyprNetShell.Native.Managed;

namespace HyprNetShell.Application.Screenshots;

internal static class ScreenshotColor
{
    internal readonly record struct Rgb(byte Red, byte Green, byte Blue)
    {
        internal string ToHex() => ScreenshotColor.ToHex(Red, Green, Blue);
    }

    internal static Rgb ReadPixel(HyprLayer.CapturedImage image, int x, int y)
    {
        var offset = y * image.Stride + x * 4;
        var pixels = image.BgraPixels;
        return new Rgb(pixels[offset + 2], pixels[offset + 1], pixels[offset]);
    }

    internal static string Mean(HyprLayer.CapturedImage image, int x, int y, int width, int height)
    {
        long red = 0;
        long green = 0;
        long blue = 0;
        var pixels = image.BgraPixels;
        for (var row = 0; row < height; row++)
        {
            var start = (y + row) * image.Stride + x * 4;
            var end = start + width * 4;
            for (var offset = start; offset < end; offset += 4)
            {
                blue += pixels[offset];
                green += pixels[offset + 1];
                red += pixels[offset + 2];
            }
        }

        var count = (long)width * height;
        var half = count / 2;
        return ToHex((red + half) / count, (green + half) / count, (blue + half) / count);
    }

    private static string ToHex(long red, long green, long blue) => $"#{red:X2}{green:X2}{blue:X2}";
}
