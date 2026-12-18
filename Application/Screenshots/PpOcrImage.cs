using HyprNetShell.Native.Managed;

namespace HyprNetShell.Application.Screenshots;

internal readonly record struct OcrRegion(int X, int Y, int Width, int Height)
{
    internal int CenterY => Y + Height / 2;
}

internal static class PpOcrImage
{
    internal static void Resize(HyprLayer.CapturedImage image, OcrRegion source, Span<float> output,
        int width, int height, int stride, bool detection)
    {
        double dx = source.Width / (double)width;
        double dy = source.Height / (double)height;
        int planeSize = stride * height;
        for (int row = 0; row < height; row++)
        {
            double y = Math.Clamp((row + 0.5) * dy - 0.5, 0, source.Height - 1);
            int y0 = (int)y;
            int y1 = Math.Min(y0 + 1, source.Height - 1);
            float fy = (float)(y - y0);
            for (int column = 0; column < width; column++)
            {
                double x = Math.Clamp((column + 0.5) * dx - 0.5, 0, source.Width - 1);
                int x0 = (int)x;
                int x1 = Math.Min(x0 + 1, source.Width - 1);
                float fx = (float)(x - x0);
                int top = (source.Y + y0) * image.Stride + (source.X + x0) * 4;
                int bottom = (source.Y + y1) * image.Stride + (source.X + x0) * 4;
                int step = (x1 - x0) * 4;
                int index = row * stride + column;
                float b = Interpolate(image.BgraPixels, top, bottom, step, fx, fy) / 255;
                float g = Interpolate(image.BgraPixels, top + 1, bottom + 1, step, fx, fy) / 255;
                float r = Interpolate(image.BgraPixels, top + 2, bottom + 2, step, fx, fy) / 255;
                output[index] = detection ? (b - 0.485f) / 0.229f : 2 * b - 1;
                output[planeSize + index] = detection ? (g - 0.456f) / 0.224f : 2 * g - 1;
                output[2 * planeSize + index] = detection ? (r - 0.406f) / 0.225f : 2 * r - 1;
            }
        }
    }

    internal static List<OcrRegion> FindLines(ReadOnlySpan<float> probabilities, int width, int height, OcrRegion selection)
    {
        const float PIXEL_THRESHOLD = 0.2f;
        const float BOX_THRESHOLD = 0.4f;
        const double UNCLIP_RATIO = 1.4;
        const int MAX_CANDIDATES = 3000;
        var mask = new bool[probabilities.Length];
        for (int i = 0; i < mask.Length; i++)
        {
            mask[i] = probabilities[i] > PIXEL_THRESHOLD;
        }

        var boxes = new List<OcrRegion>();
        var queue = new Queue<int>();
        double sx = selection.Width / (double)width;
        double sy = selection.Height / (double)height;
        int candidates = 0;
        for (int i = 0; i < mask.Length && candidates < MAX_CANDIDATES; i++)
        {
            if (!mask[i])
            {
                continue;
            }

            int left = width, right = 0, top = height, bottom = 0, count = 0;
            float score = 0;
            Visit(i);
            while (queue.TryDequeue(out int pixel))
            {
                int x = pixel % width;
                int y = pixel / width;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                count++;
                score += probabilities[pixel];
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                {
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        Visit(ny * width + nx);
                    }
                }
            }

            int boxWidth = right - left + 1;
            int boxHeight = bottom - top + 1;
            if (Math.Min(boxWidth, boxHeight) < 3 || score / count < BOX_THRESHOLD)
            {
                continue;
            }

            candidates++;
            // Approximate DB polygon expansion with an axis-aligned rectangle for screenshot text.
            double padding = boxWidth * (double)boxHeight * UNCLIP_RATIO / (2 * (boxWidth + boxHeight));
            int x0 = Math.Max(0, (int)Math.Floor((left - padding) * sx));
            int x1 = Math.Min(selection.Width, (int)Math.Ceiling((right + 1 + padding) * sx));
            int y0 = Math.Max(0, (int)Math.Floor((top - padding) * sy));
            int y1 = Math.Min(selection.Height, (int)Math.Ceiling((bottom + 1 + padding) * sy));
            boxes.Add(new OcrRegion(selection.X + x0, selection.Y + y0, x1 - x0, y1 - y0));
        }

        var ordered = new List<OcrRegion>();
        var row = new List<OcrRegion>();
        foreach (var box in boxes.OrderBy(box => box.CenterY))
        {
            if (row.Count != 0 && box.CenterY - row[0].CenterY > Math.Min(box.Height, row[0].Height) / 2)
            {
                AppendRow();
            }

            row.Add(box);
        }

        AppendRow();
        return ordered;

        void Visit(int index)
        {
            if (mask[index])
            {
                mask[index] = false;
                queue.Enqueue(index);
            }
        }

        void AppendRow()
        {
            ordered.AddRange(row.OrderBy(box => box.X));
            row.Clear();
        }
    }

    private static float Interpolate(byte[] pixels, int top, int bottom, int step, float x, float y)
    {
        float a = pixels[top] + (pixels[top + step] - pixels[top]) * x;
        float b = pixels[bottom] + (pixels[bottom + step] - pixels[bottom]) * x;
        return a + (b - a) * y;
    }
}
