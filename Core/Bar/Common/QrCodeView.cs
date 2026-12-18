using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using QRCoder;

namespace HyprNetShell.Core.Bar.Common;

internal static class QrCodeView
{
    private static long _revision;

    public static BoxNode Build(RawImageData image) => new() {
        Style = new Style { BackgroundColor = Color.White, Padding = 12, BorderRadius = 8 },
        Children = [new ImageNode(image, 320, 320)],
    };

    public static RawImageData Create(string payload, string cacheKey)
    {
        const int QUIET_ZONE_MODULES = 4;
        const int PIXELS_PER_MODULE = 8;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var moduleCount = data.ModuleMatrix.Count;
        var imageSize = (moduleCount + QUIET_ZONE_MODULES * 2) * PIXELS_PER_MODULE;
        var pixels = new byte[imageSize * imageSize * 4];
        Array.Fill(pixels, byte.MaxValue);

        for (var moduleY = 0; moduleY < moduleCount; moduleY++)
        {
            for (var moduleX = 0; moduleX < moduleCount; moduleX++)
            {
                if (!data.ModuleMatrix[moduleY][moduleX])
                {
                    continue;
                }

                var startX = (moduleX + QUIET_ZONE_MODULES) * PIXELS_PER_MODULE;
                var startY = (moduleY + QUIET_ZONE_MODULES) * PIXELS_PER_MODULE;
                for (var pixelY = 0; pixelY < PIXELS_PER_MODULE; pixelY++)
                {
                    for (var pixelX = 0; pixelX < PIXELS_PER_MODULE; pixelX++)
                    {
                        var offset = ((startY + pixelY) * imageSize + startX + pixelX) * 4;
                        pixels[offset] = 0;
                        pixels[offset + 1] = 0;
                        pixels[offset + 2] = 0;
                    }
                }
            }
        }

        // Keyed textures are evicted when the share view closes. Never use the payload as a key.
        return new RawImageData(imageSize, imageSize, pixels, cacheKey, Interlocked.Increment(ref _revision));
    }
}
