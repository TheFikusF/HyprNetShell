using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.GUI.Layout.Nodes;

public sealed class ColorInputNode(SvgAsset chevron, Func<Style> popupStyle, Action<string> onChanged, Action? onOpened = null) : Node
{
    private enum DragTarget
    {
        None,
        SaturationValue,
        Hue,
    }

    private const int TRIGGER_SPACING = 4;
    private const int TRACK_HEIGHT = 16;
    private static readonly Gradient Spectrum = new(
        new Gradient.Stop(0, Color.Red),
        new Gradient.Stop(1f / 6, Color.Yellow),
        new Gradient.Stop(2f / 6, Color.Green),
        new Gradient.Stop(3f / 6, Color.FromRgb(0, 255, 255)),
        new Gradient.Stop(4f / 6, Color.Blue),
        new Gradient.Stop(5f / 6, Color.FromRgb(255, 0, 255)),
        new Gradient.Stop(1, Color.Red));
    private static readonly Gradient Shade = new(new Gradient.Stop(0, Color.Transparent), new Gradient.Stop(1, Color.Black));

    private DragTarget _drag;
    private float _hue;
    private float _saturation;
    private float _value = 1;
    private Color _color = Color.White;
    private Gradient? _tint;

    public override int Width => 88;
    public override int Height => 36;
    public bool IsOpen { get; private set; }
    public string Hex { get; private set; } = "#FFFFFF";

    public void SetHex(string hex)
    {
        if (string.Equals(hex, Hex, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _color = Color.FromHex(hex);
        Hex = hex.ToUpperInvariant();
        var (r, g, b, _) = _color;
        _value = Math.Max(r, Math.Max(g, b));
        var chroma = _value - Math.Min(r, Math.Min(g, b));
        _saturation = _value == 0 ? 0 : chroma / _value;
        if (chroma > 0)
        {
            var sector = _value == r ? (g - b) / chroma : _value == g ? 2 + (b - r) / chroma : 4 + (r - g) / chroma;
            _hue = (sector < 0 ? sector + 6 : sector) / 6;
            _tint = null;
        }
    }

    public void Close()
    {
        IsOpen = false;
        _drag = DragTarget.None;
    }

    public override void Draw(IRenderApi renderer, int x, int y)
    {
        var opacity = Opacity;
        Opacity = 1;
        var trigger = new Rect(x, y, Width, Height);
        var hovered = Layout.Input.Contains(trigger) && !Layout.IsLowerLayerClickBlocked;
        var clicked = hovered && Layout.Input.PointerPressed;
        SetInteractionState(hovered, false, clicked, false);
        Layout.AddInputRegion(trigger);
        if (clicked)
        {
            if (IsOpen)
            {
                Close();
            }
            else
            {
                IsOpen = true;
                onOpened?.Invoke();
            }
        }

        var theme = ThemeManager.Current;
        var style = popupStyle();
        var background = hovered || IsOpen ? Color.Lighten(theme.Panel, 0.18f) : theme.Panel;
        renderer.FillRoundedRect(trigger, style.BorderRadius, background.PushOpacity(opacity));
        renderer.FillRoundedBorder(trigger, style.BorderRadius, style.BorderWidth, theme.Border.Color.PushOpacity(opacity));
        var iconSize = theme.IconSize;
        var inset = style.Padding.Left + style.BorderWidth.Left;
        var swatch = new Rect(x + inset, y + inset, Width - 2 * inset - iconSize - style.Spacing, Height - 2 * inset);
        renderer.FillRoundedRect(swatch, style.BorderRadius, _color.PushOpacity(opacity));
        renderer.DrawImage(chevron, new Rect(x + Width - inset - iconSize, y + (Height - iconSize) / 2, iconSize, iconSize),
            theme.Text.Color, IsOpen ? MathF.PI : 0, opacity);
        if (!IsOpen)
        {
            return;
        }

        var below = y + Height + TRIGGER_SPACING;
        var above = y - TRIGGER_SPACING;
        var available = Math.Max(above, renderer.Height - below);
        var footerHeight = (int)MathF.Ceiling(Math.Max(theme.Text.Size, theme.Text.SmallSize));
        var padding = (int)MathF.Ceiling(style.Padding.Max + style.BorderWidth.Max);
        var extra = 2 * padding + 2 * style.Spacing + TRACK_HEIGHT + footerHeight;
        var size = Math.Min(240, Math.Min(renderer.Width - 2 * padding, available - extra));
        if (size < 100)
        {
            Close();
            return;
        }

        var width = size + 2 * padding;
        var height = size + extra;
        var left = Math.Clamp(x + Width - width, 0, renderer.Width - width);
        var top = below + height <= renderer.Height ? below : above - height;
        var popup = new Rect(left, top, width, height);
        if (Layout.Input.PointerPressed && !clicked && !Layout.Input.Contains(popup))
        {
            Close();
            return;
        }

        Layout.RegisterLayerInputRegion(RenderLayer.OptionsSelector, popup);
        Layout.DrawOnLayer(RenderLayer.OptionsSelector, api => DrawPopup(api, popup, size, opacity, style));
    }

    private void DrawPopup(IRenderApi renderer, Rect popup, int size, float opacity, Style style)
    {
        if (!IsOpen)
        {
            Layout.UnregisterNextLayerInputRegion(RenderLayer.OptionsSelector, popup);
            return;
        }

        var panel = new BoxNode((int)popup.Width, (int)popup.Height) { Style = style, Opacity = opacity };
        panel.Draw(renderer, (int)popup.X, (int)popup.Y);
        var padding = (popup.Width - size) / 2;
        var square = new Rect(popup.X + padding, popup.Y + padding, size, size);
        var track = new Rect(square.X, square.Y + size + style.Spacing, size, TRACK_HEIGHT);
        HandlePointer(square, track);
        var theme = ThemeManager.Current;

        var hueColor = Spectrum.Evaluate(_hue);
        _tint ??= new Gradient(new Gradient.Stop(0, Color.White), new Gradient.Stop(1, hueColor));
        renderer.FillRoundedRectGradient(square, style.BorderRadius, _tint, GradientDirection.Horizontal);
        renderer.FillRoundedRectGradient(square, style.BorderRadius, Shade, GradientDirection.Vertical);
        renderer.FillRoundedRectGradient(track, style.BorderRadius, Spectrum, GradientDirection.Horizontal);
        DrawThumb(renderer, square.X + size * _saturation, square.Y + size * (1 - _value), _color);
        DrawThumb(renderer, track.X + size * _hue, track.Y + TRACK_HEIGHT / 2, hueColor);

        var footer = new BoxNode(size) {
            HorizontalAlignment = ItemsAlignment.Spread,
            VerticalAlignment = ItemsAlignment.Center,
            Opacity = opacity,
        };
        var hex = new TextNode(Hex, maxWidth: size, wrapping: TextWrapping.Ellipsis);
        var hsv = new TextNode($"{_hue * 360:0}°  {_saturation:P0}  {_value:P0}", theme.Text.SmallSize, theme.Text.MutedColor);
        footer.Add(hex);
        if (hex.Width + style.Spacing + hsv.Width <= size)
        {
            footer.Add(hsv);
        }

        footer.Draw(renderer, (int)square.X, (int)track.Y + TRACK_HEIGHT + style.Spacing);
    }

    private void HandlePointer(Rect square, Rect track)
    {
        var input = Layout.Input;
        if (Layout.IsLowerLayerClickBlocked || !input.HasPointer || (!input.PointerDown && !input.PointerPressed))
        {
            _drag = DragTarget.None;
            return;
        }

        if (input.PointerPressed)
        {
            _drag = input.Contains(square.Inset(-5)) ? DragTarget.SaturationValue
                : input.Contains(track.Inset(-5)) ? DragTarget.Hue : DragTarget.None;
        }

        if (_drag == DragTarget.None)
        {
            return;
        }

        var horizontal = Math.Clamp((input.PointerX - square.X) / square.Width, 0, 1);
        if (_drag == DragTarget.Hue)
        {
            if (_hue != horizontal)
            {
                _hue = horizontal;
                _tint = null;
            }
        }
        else
        {
            _saturation = horizontal;
            _value = 1 - Math.Clamp((input.PointerY - square.Y) / square.Height, 0, 1);
        }

        _color = Color.Lerp(Color.Black, Color.Lerp(Color.White, Spectrum.Evaluate(_hue), _saturation), _value);
        var hex = $"#{(int)MathF.Round(_color.R * 255):X2}{(int)MathF.Round(_color.G * 255):X2}{(int)MathF.Round(_color.B * 255):X2}";
        if (hex != Hex)
        {
            Hex = hex;
            onChanged(hex);
        }
    }

    private static void DrawThumb(IRenderApi renderer, float x, float y, Color color)
    {
        var theme = ThemeManager.Current;
        var radius = theme.IconSize / 2f;
        var thumb = new Rect(x - radius, y - radius, theme.IconSize, theme.IconSize);
        renderer.FillRoundedShadow(thumb, radius, Color.Black.PushOpacity(0.65f), 4);
        renderer.FillRoundedRect(thumb, radius, color);
        renderer.FillRoundedBorder(thumb, radius, theme.Border.Width, theme.Border.Color);
    }
}
