using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.GUI.Layout;

public enum ItemsAlignment
{
    Start,
    Center,
    End,
    Spread,
    Stretch,
}

public enum Direction
{
    Horizontal,
    Vertical,
}

public interface IWidthBoundNode
{
    bool AcceptsWidthBound { get; }
    void SetMaxWidth(int maxWidth, bool stretch);
}

public interface IHeightBoundNode
{
    bool AcceptsHeightBound { get; }
    void SetMaxHeight(int maxHeight, bool stretch);
}

public struct Style
{
    public Insets Padding;
    public int Spacing;
    public Color? BackgroundColor;
    public Color? BorderColor;
    public BorderRadius BorderRadius;
    public Insets BorderWidth;
    public bool DashedBorder;
    public Color? ShadowColor;
    public float ShadowDistance;

    public static readonly Style Empty = new();
    public static readonly Style Spacer = new() { Spacing = 8 };
}

public abstract class Node
{
    public virtual int Width { get; }
    public virtual int Height { get; }

    /// <summary>
    /// Main-axis share in a stretch-aligned parent. Null preserves equal-share stretching;
    /// zero keeps intrinsic size, and positive values divide the remaining space proportionally.
    /// Explicitly sized nodes remain fixed.
    /// </summary>
    public float? Flex
    {
        get;
        init
        {
            if (value.HasValue && (!float.IsFinite(value.Value) || value.Value < 0))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            field = value;
        }
    }

    public float Opacity { get; set; } = 1;
    public float DrawScale { get; set; } = 1;
    public float ScaleOriginY { get; set; } = 0.5f;

    public Style Style { get; set; } = new Style();
    internal bool LastHovered
    {
        get; private set;
    }
    internal bool LastHoveredThrough
    {
        get; private set;
    }
    internal bool LastClicked
    {
        get; private set;
    }
    internal bool LastClickedThrough
    {
        get; private set;
    }
    internal bool LastHoveredInTree => LastHovered || LastHoveredThrough;
    internal bool LastClickedInTree => LastClicked || LastClickedThrough;

    public abstract void Draw(IRenderApi renderer, int x, int y);

    internal void DrawChild(IRenderApi renderer, int x, int y)
    {
        if (DrawScale == 1)
        {
            Draw(renderer, x, y);
            return;
        }

        DrawScaled(renderer, x, y);
    }

    private void DrawScaled(IRenderApi renderer, int x, int y)
    {
        renderer.DrawScaled(DrawScale, x + Width * 0.5f, y + Height * ScaleOriginY, () => Draw(renderer, x, y));
    }

    protected void UpdateInteractionState(int x, int y)
    {
        var hovered = Layout.Input.Contains(new Rect(x, y, Width, Height));
        SetInteractionState(
            hovered,
            false,
            hovered && Layout.Input.PointerPressed && !Layout.IsLowerLayerClickBlocked,
            false);
    }

    protected void SetInteractionState(bool hovered, bool hoveredThrough, bool clicked, bool clickedThrough)
    {
        LastHovered = hovered;
        LastHoveredThrough = hoveredThrough;
        LastClicked = clicked;
        LastClickedThrough = clickedThrough;
    }

    public static implicit operator Node(string str)
    {
        ArgumentNullException.ThrowIfNull(str);
        return new TextNode(str);
    }

    public static implicit operator Node(SvgAsset icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        return new ImageNode(icon);
    }
}

public class SpacerNode : Node
{
    public override int Width { get; }
    public override int Height { get; }

    public SpacerNode(int width = 0, int height = 0)
    {
        Width = width;
        Height = height;
    }

    public override void Draw(IRenderApi renderer, int x, int y)
    {
        UpdateInteractionState(x, y);
    }
}
