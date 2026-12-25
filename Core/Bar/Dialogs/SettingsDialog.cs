
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Dialogs;

internal sealed class SettingsDialog : IDialogWindow, IDisposable
{
    private readonly TabBar _tabBar = new(Direction.Vertical, width: 200, spacing: 8,
        buttonPadding: new Insets(12, 6), buttonHeight: 42, buttonSpacing: 10, hoverLighten: 0.12f, selectedHoverLighten: 0.12f);
    private readonly IMainDialogTab[] _tabs;

    private readonly TextInputCoordinator _textInputs;
    private int _activeTabIndex;

    private IMainDialogTab ActiveTab => _tabs[_activeTabIndex];

    internal SettingsDialog(
        StatusBarServices services,
        CompositeWindowConfiguration configuration,
        TabsService tabs,
        Action<IReadOnlyList<IMainDialogTab>> openCompositeWindow)
    {
        _textInputs = new TextInputCoordinator(services.ClipboardHistory);
        _tabs =
        [
            new ConfigurationTab(services.Wallpapers, services.History, _textInputs, services.FileChooser),
            new VisualsConfigurationTab(_textInputs, services.FileChooser, services),
            new ScreensaverTab(),
            new DefaultApplicationsTab(services.AppChooser),
            ..(services.OnlineAccounts.HasConfiguredProviders
                ? new[] { new OnlineAccountsConfigurationTab(services.OnlineAccounts) }
                : []),
            new CalendarSourcesConfigurationTab(services.Calendar, _textInputs),
            new CompositeWindowsConfigurationTab(configuration, tabs, openCompositeWindow, _textInputs),
            new McpConfigurationTab(services.History, services.Mcp, services.ClipboardHistory),
            new InfoConfigurationTab(services),
        ];
    }

    public void OnOpened()
    {
        ActiveTab.Activate();
    }

    public void OnClosed()
    {
        _textInputs.Deactivate();
    }

    public DialogInputResult HandleInput(DialogInput input)
    {
        if (_textInputs.HandleKey(input.Key) || ActiveTab.HandleKey(input.Key))
        {
            return DialogInputResult.None;
        }

        if (input.Key == DialogKey.Escape)
        {
            return _textInputs.HandleEscape() || ActiveTab.HandleEscape()
                ? DialogInputResult.None
                : DialogInputResult.Close;
        }

        switch (input.Key)
        {
            case DialogKey.Backspace:
                if (!_textInputs.HandleBackspace(input.ControlPressed))
                {
                    ActiveTab.HandleBackspace();
                }
                break;
            case DialogKey.Enter:
                if (!_textInputs.HandleEnter())
                {
                    ActiveTab.ActivateSelection();
                }
                break;
            case DialogKey.Tab:
                SelectTab((_activeTabIndex + (input.ShiftPressed ? _tabs.Length - 1 : 1)) % _tabs.Length);
                break;
            case DialogKey.Up:
                ActiveTab.MoveSelection(SelectionDirection.Up);
                break;
            case DialogKey.Left:
                ActiveTab.MoveSelection(SelectionDirection.Left);
                break;
            case DialogKey.Right:
                ActiveTab.MoveSelection(SelectionDirection.Right);
                break;
            case DialogKey.Down:
                ActiveTab.MoveSelection(SelectionDirection.Down);
                break;
            default:
                if (!string.IsNullOrEmpty(input.Text) && !_textInputs.HandleTextInput(input.Text))
                {
                    ActiveTab.HandleTextInput(input.Text);
                }
                break;
        }

        if (ActiveTab.HandleScroll && input.ScrollDelta != 0)
        {
            ActiveTab.MoveSelection(input.ScrollDelta > 0 ? SelectionDirection.Down : SelectionDirection.Up);
        }

        return DialogInputResult.None;
    }

    public Node Draw() => new BoxNode(1120) {
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Start,
        Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 20 },
        Children =
        [
            _tabBar.Build(_tabs.Select(tab => new TabBar.Item(tab.Id, tab.Title, tab.Icon)), _activeTabIndex, SelectTab,
                header: new TextNode("Settings", 24)),
            new BoxNode
            {
                Flex = 1,
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Children = [ActiveTab.Draw()],
            },
        ],
    };


    private void SelectTab(int index)
    {
        _textInputs.Deactivate();
        _activeTabIndex = index;
        ActiveTab.Activate();
    }

    public void Dispose()
    {
        foreach (var tab in _tabs)
        {
            if (tab is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
