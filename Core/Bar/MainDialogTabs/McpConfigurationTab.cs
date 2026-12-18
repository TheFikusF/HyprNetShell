using System.Text.Json;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class McpConfigurationTab(HistoryStore history, ShellMcpServer server, ClipboardHistoryService clipboard) : IMainDialogTab
{
    private readonly Dictionary<string, ActionButton> _buttons = [];
    private readonly string? _executable = Environment.ProcessPath;
    private readonly Ref<float> _readAnimation = new(0);
    private readonly Ref<float> _writeAnimation = new(0);
    private bool _read;
    private bool _write;
    private bool _failed;

    public string Id => "mcp";
    public string Title => "MCP";
    public SvgAsset Icon => Icons.Bot;

    public void Activate()
    {
        _read = history.McpReadEnabled;
        _write = history.McpWriteEnabled;
    }

    public void MoveSelection(SelectionDirection direction) { }

    public void ActivateSelection() { }

    public Node Draw() => new BoxNode {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 12 },
        Children =
        [
            MainDialogTabUi.BuildSectionHeader("Local MCP server", server.Running ? "Listening" : "Unavailable · check logs",
                ActionButton.Build(_buttons, "config", "Copy client config", CopyConfig, Icons.Copy, _executable is not null, MainDialogTabUi.ButtonStyle)),
            CopyField("Client command (stdio)", _executable is null ? null : $"{_executable} --mcp"),
            CopyField("Unix socket", server.SocketPath),
            MainDialogTabUi.BuildSectionHeader("Notes tools", _failed ? "Could not save settings" : "Saved automatically"),
            Toggle("Read notes", "read_notes · Includes archived notes on request", _read, _readAnimation, () => Save(!_read, _write)),
            Toggle("Write notes", "write_note · Create notes or update them by ID", _write, _writeAnimation, () => Save(_read, !_write)),
            MainDialogTabUi.BuildStatus("Local apps running as you can use enabled tools. Private notes are never shared."),
            MainDialogTabUi.BuildStatus("Reconnect your client to refresh its tool list."),
        ],
    };

    private Node CopyField(string label, string? value) => Field(label, value ?? "Unavailable",
        ActionButton.Build(_buttons, label, "Copy", () => _ = clipboard.CopyTextAsync(value!), Icons.Copy, value is not null, MainDialogTabUi.ButtonStyle));

    private void CopyConfig()
    {
        if (_executable is null)
        {
            return;
        }

        var config = $$$"""
            {
              "mcpServers": {
                "hyprnetshell": { "command": "{{{JsonEncodedText.Encode(_executable)}}}", "args": ["--mcp"] }
              }
            }
            """;
        _ = clipboard.CopyTextAsync(config);
    }

    private void Save(bool read, bool write)
    {
        _failed = !history.SetMcpTools(read, write);
        if (!_failed)
        {
            _read = read;
            _write = write;
        }
    }

    private static Node Toggle(string title, string description, bool enabled, Ref<float> animation, Action toggle) =>
        Field(title, description, new SwitchNode(enabled, animation) {
            OffTrackColor = ThemeManager.Current.Text.MutedColor,
            OnTrackColor = ThemeManager.Current.Active,
            KnobColor = ThemeManager.Current.Text,
        }, toggle);

    private static Node Field(string title, string description, Node control, Action? onClick = null) => new BoxNode {
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = onClick,
        Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
            Padding = TextInputCoordinator.FIELD_PADDING,
            BorderRadius = 8,
            BorderWidth = 0,
            Spacing = 8,
        },
        Children =
        [
            new BoxNode {
                Flex = 1,
                Direction = Direction.Vertical,
                Style = new Style { Spacing = 5 },
                Children =
                [
                    new TextNode(title, 16),
                    new TextNode(description, color: ThemeManager.Current.Text.MutedColor, wrapping: TextWrapping.Wrap),
                ],
            },
            control,
        ],
    };
}
