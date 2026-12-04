
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Bar.MainDialogTabs;




namespace HyprNetShell.Core.Bar;

internal sealed class CompositeWindow : IDialogWindow
{
    private readonly TabBar _tabBar = new(Direction.Horizontal, height: 46, hoverLighten: 0.12f);
    private readonly TextInputCoordinator _textInputs;
    private readonly IReadOnlyDictionary<DialogKey, Action> _actions;

    private IMainDialogTab[] _tabs = [];
    private int _activeTabIndex;
    private IMainDialogTab ActiveTab => _tabs[_activeTabIndex];

    internal CompositeWindow(TextInputCoordinator textInputs)
    {
        _textInputs = textInputs;

        _actions = new Dictionary<DialogKey, Action> {
            [DialogKey.Tab] = () => SelectTab((_activeTabIndex + 1) % _tabs.Length),
            [DialogKey.Up] = () => ActiveTab.MoveSelection(SelectionDirection.Up),
            [DialogKey.Left] = () => ActiveTab.MoveSelection(SelectionDirection.Left),
            [DialogKey.Right] = () => ActiveTab.MoveSelection(SelectionDirection.Right),
            [DialogKey.Down] = () => ActiveTab.MoveSelection(SelectionDirection.Down),
        };
    }

    internal void SetTabs(IReadOnlyList<IMainDialogTab> tabs)
    {
        ArgumentOutOfRangeException.ThrowIfZero(tabs.Count);
        if (_tabs.Length > 0)
        {
            DeactivateTab();
        }

        _tabs = [.. tabs];
        _tabBar.Reset();
        _activeTabIndex = 0;
    }

    public void OnOpened()
    {
        _activeTabIndex = 0;
        ActiveTab.Activate();
    }

    public void OnClosed() => DeactivateTab();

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

        if (input.Key == DialogKey.Backspace)
        {
            if (!_textInputs.HandleBackspace(input.ControlPressed))
            {
                ActiveTab.HandleBackspace();
            }
            return DialogInputResult.None;
        }

        if (input.Key == DialogKey.Enter)
        {
            if (!_textInputs.HandleEnter())
            {
                ActiveTab.ActivateSelection();
            }
            return DialogInputResult.None;
        }

        if (_actions.TryGetValue(input.Key, out var action))
        {
            action();
            return DialogInputResult.None;
        }

        if (!string.IsNullOrEmpty(input.Text) && !_textInputs.HandleTextInput(input.Text))
        {
            ActiveTab.HandleTextInput(input.Text);
        }

        if (ActiveTab.HandleScroll && input.ScrollDelta != 0)
        {
            ActiveTab.MoveSelection(input.ScrollDelta > 0 ? SelectionDirection.Down : SelectionDirection.Up);
        }

        return DialogInputResult.None;
    }

    public Node Draw() => new BoxNode(900) {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Start,
        Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 16 },
        Children =
        [
            _tabBar.Build(_tabs.Select(tab => new TabBar.Item(tab.Id, tab.Title, tab.Icon)), _activeTabIndex, SelectTab),
            ActiveTab.Draw(),
        ],
    };

    private void SelectTab(int index)
    {
        DeactivateTab();
        _activeTabIndex = index;
        ActiveTab.Activate();
    }

    private void DeactivateTab()
    {
        if (ActiveTab is AuthenticatorTab authenticator)
        {
            authenticator.Lock();
        }

        _textInputs.Deactivate();
    }
}
