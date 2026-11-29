using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.GUI.Layout.Nodes;

public class ImageNode : Node
{
    private readonly record struct FileImage(string Path, bool LoadAsync);
    private union ImageSource(FileImage, RawImageData, EncodedImageData, SvgAsset);

    private readonly ImageSource _source;
    private readonly Color? _color;

    public override int Width { get; }
    public override int Height { get; }

    public float CornerRadius { get; init; }

    public float RotationRadians
    {
        get; init;
    }

    public ImageNode(
        string imagePath,
        int width,
        int height,
        Color? multiplicativeColor = null,
        bool loadAsync = false)
    {
        _source = new FileImage(imagePath, loadAsync);
        _color = multiplicativeColor ?? Color.White;
        Width = width;
        Height = height;
    }

    public ImageNode(SvgAsset svgAsset, int? width = null, int? height = null, Color? color = null)
    {
        _source = svgAsset;
        _color = color;
        Width = width ?? ThemeManager.Current.IconSize;
        Height = height ?? ThemeManager.Current.IconSize;
    }

    public ImageNode(RawImageData image, int width, int height, Color? multiplicativeColor = null)
    {
        _source = image;
        _color = multiplicativeColor ?? Color.White;
        Width = width;
        Height = height;
    }

    public ImageNode(EncodedImageData image, int width, int height, Color? multiplicativeColor = null)
    {
        _source = image;
        _color = multiplicativeColor ?? Color.White;
        Width = width;
        Height = height;
    }

    public override void Draw(IRenderApi renderer, int x, int y)
    {
        UpdateInteractionState(x, y);
        Layout.AddInputRegion(new Rect(x, y, Width, Height));
        var rect = new Rect(x, y, Width, Height);

        switch (_source)
        {
            case SvgAsset svg:
                renderer.DrawImage(svg, rect, _color, RotationRadians, Opacity);
                break;
            case RawImageData raw:
                renderer.DrawImage(raw, rect, _color!.Value.PushOpacity(Opacity), RotationRadians);
                break;
            case EncodedImageData encoded:
                renderer.DrawImage(encoded, rect, _color!.Value.PushOpacity(Opacity), RotationRadians);
                break;
            case FileImage file when file.Path is not null:
                renderer.DrawImage(file.Path, rect, _color!.Value.PushOpacity(Opacity), file.LoadAsync, RotationRadians, CornerRadius);
                break;
        }
    }
}
