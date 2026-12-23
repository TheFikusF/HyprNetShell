using System.Text;
using HyprNetShell.Native.Managed;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Rendering.Renderers;

using var layer = new HyprLayer(1);
using var renderer = new Renderer(60, layer.RendererHandle);
var frames = new Dictionary<ulong, int>();
var tint = new Color(1, 1, 1, 0.01f);
var rect = new Rect(0, 0, 24, 24);
var gradient = new Gradient([new(0, tint), new(1, tint)]);
const string SVG = """<svg xmlns="http://www.w3.org/2000/svg" width="8" height="8"><circle cx="4" cy="4" r="3"/></svg>""";
var icon = new SvgAsset("circle.svg", Convert.ToBase64String(Encoding.UTF8.GetBytes(SVG)));

for (var i = 0; i < 16 && layer.Update(); i++)
{
    foreach (var output in layer.Outputs)
    {
        if (!layer.SelectOutput(output.Id))
        {
            continue;
        }

        layer.SetInputRegions(output.Id, []);
        renderer.BeginFrame(output.Width, output.Height);
        renderer.FillRect(rect, tint);
        renderer.FillRoundedRect(rect, 4, tint);
        renderer.FillRoundedRectGradient(rect, new BorderRadius(3), gradient, GradientDirection.Vertical);
        renderer.StrokePath([new(0, 0), new(12, 12)], 1, tint, 1, tint, 2, default);
        renderer.DrawCrystalSphere(rect, 0, 0.01f);
        renderer.DrawText("Vulkan", 0, 0, 12, tint, 0);
        renderer.DrawImage(icon, rect, tint);
        renderer.DrawImageShadow(icon, rect, tint, 2);
        var image = new RawImageData(1, 1, new byte[] { (byte)i, 0, 0, 255 }, "test", i);
        renderer.DrawRoundedImage(image, rect, 2, tint);
        renderer.DrawSphericalImage(image, rect, rect, tint, 0);
        renderer.EndFrame();
        if (!layer.Present(output.Id))
        {
            throw new InvalidOperationException($"Failed to present on {output.Name}.");
        }

        frames[output.Id] = frames.GetValueOrDefault(output.Id) + 1;
    }

    renderer.EndApplicationFrame();
    layer.PaceFrame();
}

Console.WriteLine($"Presented {frames.Values.Sum()} frames across {frames.Count} outputs.");
return layer.ReturnCode == 0 && layer.Outputs.Count > 0 &&
    layer.Outputs.All(output => frames.GetValueOrDefault(output.Id) >= 3) ? 0 : 1;
