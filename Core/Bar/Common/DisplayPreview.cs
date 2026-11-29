namespace HyprNetShell.Core.Bar.Common;

internal static class DisplayPreview
{
    private const int MAX_RENDERED_PREVIEW_LENGTH = 1024;

    internal static string Bound(string preview)
    {
        // TextNode wraps the input before applying its line limit.
        if (preview.Length <= MAX_RENDERED_PREVIEW_LENGTH)
        {
            return preview;
        }

        var end = MAX_RENDERED_PREVIEW_LENGTH - 1;
        if (char.IsSurrogatePair(preview[end - 1], preview[end]))
        {
            end--;
        }

        return string.Concat(preview.AsSpan(0, end).TrimEnd(), "…");
    }
}
