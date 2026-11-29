using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.GUI.Layout.Nodes;

public sealed class ScrollbarNode : Node
{
    public sealed class DragState
    {
        internal float? Offset { get; set; }

        public void Reset() => Offset = null;
    }

    private const int MINIMUM_THUMB_HEIGHT = 20;

    private readonly int _firstItem;
    private readonly int _totalItems;
    private readonly int _visibleItems;
    private readonly Color _trackColor;
    private readonly Color _thumbColor;
    private readonly DragState _drag;
    private readonly Action<int> _onFirstItemChanged;

    public override int Width
    {
        get;
    }
    public override int Height
    {
        get;
    }

    public ScrollbarNode(
        int height,
        int firstItem,
        int totalItems,
        int visibleItems,
        Color trackColor,
        Color thumbColor,
        Action<int> onFirstItemChanged,
        DragState drag,
        int width = 8)
    {
        Width = width;
        Height = Math.Max(0, height);
        _firstItem = Math.Max(0, firstItem);
        _totalItems = Math.Max(0, totalItems);
        _visibleItems = Math.Max(0, visibleItems);
        _trackColor = trackColor;
        _thumbColor = thumbColor;
        _onFirstItemChanged = onFirstItemChanged;
        _drag = drag;
    }

    public override void Draw(IRenderApi renderer, int x, int y)
    {
        SetInteractionState(false, false, false, false);
        if (Width <= 0 || Height <= 0 || _totalItems <= _visibleItems)
        {
            _drag.Offset = null;
            return;
        }

        var radius = Width / 2.0f;
        renderer.FillRoundedRect(new Rect(x, y, Width, Height), radius, _trackColor.PushOpacity(Opacity));

        var maximumThumbHeight = Math.Max(1, Height - 1);
        var thumbHeight = Math.Clamp(
            (int)((long)Height * _visibleItems / _totalItems),
            Math.Min(MINIMUM_THUMB_HEIGHT, Math.Max(1, Height / 2)),
            maximumThumbHeight);
        var maximumFirstItem = Math.Max(1, _totalItems - _visibleItems);
        var progress = Math.Clamp((float)_firstItem / maximumFirstItem, 0.0f, 1.0f);
        var travel = Height - thumbHeight;
        var thumbY = y + travel * progress;
        if (travel > 0)
        {
            var bounds = new Rect(x, y, Width, Height);
            var input = Layout.Input;
            var hovered = input.Contains(bounds);
            var pressed = hovered && input.PointerPressed && !Layout.IsLowerLayerClickBlocked;
            if (input.PointerPressed)
            {
                _drag.Offset = pressed
                    ? input.Contains(new Rect(x, thumbY, Width, thumbHeight)) ? input.PointerY - thumbY : thumbHeight / 2.0f
                    : null;
            }
            else if (!input.PointerDown || !input.HasPointer)
            {
                _drag.Offset = null;
            }

            if (_drag.Offset is { } offset)
            {
                var fraction = Math.Clamp((input.PointerY - y - offset) / travel, 0, 1);
                var firstItem = (int)MathF.Round(fraction * maximumFirstItem);
                if (firstItem != _firstItem)
                {
                    _onFirstItemChanged(firstItem);
                    thumbY = y + travel * ((float)firstItem / maximumFirstItem);
                }
            }

            Layout.AddInputRegion(bounds);
            SetInteractionState(hovered, false, pressed, false);
        }
        else
        {
            _drag.Offset = null;
        }
        renderer.FillRoundedRect(
            new Rect(x, thumbY, Width, thumbHeight),
            radius,
            _thumbColor.PushOpacity(Opacity));
    }
}
