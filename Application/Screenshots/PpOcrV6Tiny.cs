using System.Text;
using System.Text.Json;
using HyprNetShell.Native.Managed;


namespace HyprNetShell.Application.Screenshots;

internal static class PpOcrV6Tiny
{
    private const int DETECTOR_MAX_SIDE = 1536;
    private const int RECOGNIZER_HEIGHT = 48;
    private const int RECOGNIZER_MIN_WIDTH = 320;
    private const int RECOGNIZER_MAX_WIDTH = 3200;
    private const float MIN_TEXT_CONFIDENCE = 0.5f;
    private const string RESOURCE_PREFIX = "HyprNetShell.PpOcrV6Tiny.";

    internal static string? Recognize(HyprLayer.CapturedImage image, OcrRegion selection)
    {
        double scale = Math.Min(1, DETECTOR_MAX_SIDE / (double)Math.Max(selection.Width, selection.Height));
        int width = Math.Max(32, (int)Math.Round(selection.Width * scale / 32) * 32);
        int height = Math.Max(32, (int)Math.Round(selection.Height * scale / 32) * 32);
        var pixels = new float[3 * width * height];
        PpOcrImage.Resize(image, selection, pixels, width, height, width, detection: true);

        List<OcrRegion> lines;
        using (var detector = OpenModel("det"))
        {
            var map = detector.Run(pixels, width, height, detector: true, out int mapWidth, out int mapHeight);
            lines = PpOcrImage.FindLines(map, mapWidth, mapHeight, selection);
        }

        if (lines.Count == 0)
        {
            return null;
        }

        using var recognizer = OpenModel("rec");
        using var dictionary = OpenResource("characters.json");
        using var document = JsonDocument.Parse(dictionary);
        var characters = document.RootElement.EnumerateArray().Select(entry => entry.GetString()!).ToArray();
        var text = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            string? value = ReadLine(image, line, recognizer, characters);
            if (!string.IsNullOrWhiteSpace(value))
            {
                text.Add(value);
            }
        }

        return text.Count == 0 ? null : string.Join('\n', text);
    }

    private static string? ReadLine(HyprLayer.CapturedImage image, OcrRegion line, OcrModel recognizer, string[] characters)
    {
        int width = (int)Math.Clamp(Math.Ceiling(line.Width * (double)RECOGNIZER_HEIGHT / line.Height), 1, RECOGNIZER_MAX_WIDTH);
        int stride = Math.Max(RECOGNIZER_MIN_WIDTH, (width + 7) / 8 * 8);
        var pixels = new float[3 * RECOGNIZER_HEIGHT * stride];
        PpOcrImage.Resize(image, line, pixels, width, RECOGNIZER_HEIGHT, stride, detection: false);
        var probabilities = recognizer.Run(pixels, stride, RECOGNIZER_HEIGHT, detector: false, out int classes, out _);
        if (classes != characters.Length + 2)
        {
            throw new InvalidDataException($"PP-OCRv6 Tiny returned {classes} classes for a {characters.Length}-entry dictionary.");
        }


        var text = new StringBuilder();
        int previous = 0;
        float confidence = 0;
        int decoded = 0;
        for (int offset = 0; offset < probabilities.Length; offset += classes)
        {
            int best = 0;
            for (int id = 1; id < classes; id++)
            {
                if (probabilities[offset + id] > probabilities[offset + best])
                {
                    best = id;
                }
            }

            // Paddle's CTC vocabulary prepends blank and appends space to the YAML dictionary.
            if (best != 0 && best != previous)
            {
                text.Append(best == classes - 1 ? " " : characters[best - 1]);
                confidence += probabilities[offset + best];
                decoded++;
            }

            previous = best;
        }

        return decoded != 0 && confidence / decoded >= MIN_TEXT_CONFIDENCE ? text.ToString().Trim() : null;
    }

    private static OcrModel OpenModel(string name)
    {
        try
        {
            return OcrModel.Load(ReadResource(name + ".param"), ReadResource(name + ".bin"));
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Could not load PP-OCRv6 Tiny model '{name}': {exception.Message}", exception);
        }
    }

    private static byte[] ReadResource(string name)
    {
        using var stream = OpenResource(name);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static Stream OpenResource(string name)
    {
        return typeof(PpOcrV6Tiny).Assembly.GetManifestResourceStream(RESOURCE_PREFIX + name)
            ?? throw new FileNotFoundException($"Missing embedded PP-OCRv6 Tiny resource: {name}.");
    }
}
