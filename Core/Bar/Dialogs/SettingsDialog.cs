using HyprNetShell.GUI;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Renderers;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Dialogs;

internal sealed class SettingsDialog : IDialogWindow, IDisposable
{
    private sealed class Tab(IMainDialogTab content)
    {
        internal IMainDialogTab Content { get; } = content;
        internal ModulesCommon.BoxState State { get; } = new();
    }

    private readonly Tab[] _tabs;

    private readonly TextInputCoordinator _textInputs;
    private int _activeTabIndex;

    private IMainDialogTab ActiveTab => _tabs[_activeTabIndex].Content;

    internal SettingsDialog(
        StatusBarServices services,
        CompositeWindowConfiguration configuration,
        TabsService tabs,
        Action<IReadOnlyList<IMainDialogTab>> openCompositeWindow)
    {
        _textInputs = new TextInputCoordinator(services.ClipboardHistory);
        _tabs =
        [
            new Tab(new ConfigurationTab(services.Wallpapers, services.History, _textInputs, services.FileChooser)),
            new Tab(new VisualsConfigurationTab(_textInputs, services.FileChooser)),
            new Tab(new DefaultApplicationsTab(services.AppChooser)),
            ..(services.OnlineAccounts.HasConfiguredProviders
                ? new[] { new Tab(new OnlineAccountsConfigurationTab(services.OnlineAccounts)) }
                : []),
            new Tab(new CalendarSourcesConfigurationTab(services.Calendar, _textInputs)),
            new Tab(new CompositeWindowsConfigurationTab(
                configuration,
                tabs,
                openCompositeWindow,
                _textInputs)),
            new Tab(new InfoConfigurationTab(services)),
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

    public Node Draw() => new BoxNode(1120)
    {
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Start,
        Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 20 },
        Children =
        [
            BuildSidebar(),
            new BoxNode
            {
                Flex = 1,
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Children = [ActiveTab.Draw()],
            },
        ],
    };

    private BoxNode BuildSidebar() => new(width: 200)
    {
        Flex = 0,
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Start,
        Style = new Style { Spacing = 8 },
        Children = [new TextNode("Settings", 24), .._tabs.Select(BuildTab)],
    };

    private Node BuildTab(Tab tab)
    {
        var index = Array.IndexOf(_tabs, tab);
        var selected = index == _activeTabIndex;
        var normal = selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel;
        var target = tab.State.Hovered ? Color.Lighten(normal, 0.12f) : normal;
        tab.State.Background = Color.LerpSmooth(tab.State.Background, target, 18, Renderer.DeltaTime);

        return new BoxNode(height: 42)
        {
            HorizontalAlignment = ItemsAlignment.Start,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = () => SelectTab(index),
            IsHovered = tab.State.Hovered,
            Style = ModulesCommon.ModuleStyle(tab.State.Background) with {
                Padding = new Insets(12, 6),
                Spacing = 10,
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
            },
            Children = [new ImageNode(tab.Content.Icon, 18, 18, ThemeManager.Current.Text), new TextNode(tab.Content.Title, 15)],
        };
    }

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
            if (tab.Content is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
