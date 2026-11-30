using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.Hyprland;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Dialogs;

internal sealed class ShortcutHelpDialog(IHyprctl hyprctl, Action close) : IDialogWindow
{
    private const int COLUMN_WIDTH = 420;
    private const int VISIBLE_ROWS = 4;
    private const int ROW_GAP = 10;
    private const int DIALOG_WIDTH = COLUMN_WIDTH * 2 + ROW_GAP + 64;

    private readonly ActionButton _close = new() { Text = "Close", Action = close };
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private int _firstRow;

    public void OnOpened()
    {
        _firstRow = 0;
        _scrollbarDrag.Reset();
    }

    public void OnClosed() { }

    public DialogInputResult HandleInput(DialogInput input) =>
        input.Key == DialogKey.Escape ? DialogInputResult.Close : DialogInputResult.None;

    public Node Draw()
    {
        var rows = hyprctl.GetShortcuts()
            .OrderBy(shortcut => shortcut.Description, StringComparer.OrdinalIgnoreCase)
            .ThenBy(shortcut => shortcut.Keys, StringComparer.OrdinalIgnoreCase)
            .Chunk(2).ToArray();
        var maxFirstRow = Math.Max(0, rows.Length - VISIBLE_ROWS);
        _firstRow = Math.Clamp(_firstRow, 0, maxFirstRow);

        return new BoxNode(DIALOG_WIDTH) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle() with { Padding = 20, Spacing = 12 },
            Children =
            [
                new BoxNode
                {
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = Style.Spacer,
                    Children =
                    [
                        new ImageNode(Icons.Keyboard, 22, 22, ThemeManager.Current.Text),
                        new TextNode("Keyboard shortcuts", ThemeManager.Current.Text.HeaderSize),
                    ],
                },
                new TextNode("Shortcuts registered by HyprNetShell", color: ThemeManager.Current.Text.MutedColor),
                rows.Length == 0
                    ? new TextNode("No shell shortcuts are currently registered.")
                    : BoundedListUi.BuildScrollableResults(
                        new BoxNode
                        {
                            Direction = Direction.Vertical,
                            Style = Style.Spacer with { Spacing = ROW_GAP },
                            Children = [.. rows.Skip(_firstRow).Take(VISIBLE_ROWS).Select(BuildRow)],
                        },
                        _firstRow,
                        rows.Length,
                        VISIBLE_ROWS,
                        first => _firstRow = first,
                        _scrollbarDrag,
                        delta => _firstRow = Math.Clamp(_firstRow + Math.Sign(delta), 0, maxFirstRow)),
                new BoxNode
                {
                    HorizontalAlignment = ItemsAlignment.End,
                    Style = Style.Spacer,
                    Children = [_close.Build()],
                },
            ],
        };
    }

    private static Node BuildRow(HyprlandShortcut[] row) => new BoxNode {
        Style = new Style { Spacing = 32 },
        Children = [.. row.Select(BuildShortcut)],
    };

    private static Node BuildShortcut(HyprlandShortcut shortcut)
    {
        var keys = shortcut.Keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (shortcut.Release && keys is [var modifier, var key] &&
            modifier.Equals("SUPER", StringComparison.OrdinalIgnoreCase) &&
            key.Equals("SUPER_L", StringComparison.OrdinalIgnoreCase))
        {
            keys = ["SUPER"];
        }

        var keycaps = new List<Node>();
        foreach (var keyName in keys)
        {
            if (keycaps.Count > 0)
            {
                keycaps.Add("+");
            }

            keycaps.Add(BuildKeycap(keyName.ToUpperInvariant()));
        }

        var description = shortcut.Release ? $"{shortcut.Description} (on release)" : shortcut.Description;
        return new BoxNode(COLUMN_WIDTH) {
            Direction = Direction.Horizontal,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Style = Style.Spacer with { Padding = new Insets(0, 12) },
            Children =
            [
                new BoxNode
                {
                    Flex = 1,
                    HorizontalAlignment = ItemsAlignment.Start,
                    Children = [description]
                },
                new BoxNode
                {
                    Flex = 0,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = Style.Spacer with { Spacing = 6 },
                    Children = keycaps,
                },
            ],
        };
    }

    private static BoxNode BuildKeycap(string label) => new() {
        Style = new Style {
            BackgroundColor = Color.Lighten(ThemeManager.Current.Panel, 0.12f),
            BorderWidth = 1,
            BorderRadius = 5,
            Padding = new Insets(8, 4),
            ShadowColor = Color.Black with { A = 0.4f },
            ShadowDistance = 4f,
        },
        Children = [new TextNode(label, 12)],
    };
}
