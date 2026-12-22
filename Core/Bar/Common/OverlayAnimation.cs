using HyprNetShell.GUI.Layout;

namespace HyprNetShell.Core.Bar.Common;

internal static class OverlayAnimation
{
    public static Node Scale(Node content, float opacity, float originY)
    {
        content.DrawScale = opacity >= 0.99f ? 1 : 0.94f + 0.06f * opacity;
        content.ScaleOriginY = originY;
        return content;
    }
}
