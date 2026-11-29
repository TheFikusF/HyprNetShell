using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class CompositeWindowsConfigurationTab(
    CompositeWindowConfiguration configuration,
    TabsService tabs,
    Action<IReadOnlyList<IMainDialogTab>> openWindow,
    TextInputCoordinator inputs) : IMainDialogTab
{
    private readonly Dictionary<string, ModulesCommon.BoxState> _buttonStates = [];
    private readonly Dictionary<string, ActionButton> _buttons = [];
    private readonly ScrollbarNode.DragState _tabScrollbarDrag = new();
    private readonly TextInputCoordinator.Input _nameInput = inputs.Create(
        "Name",
        "",
        "Window name",
        48);

    private readonly TextInputCoordinator.Input _hotkeyInput = inputs.Create(
        "Hotkey",
        "",
        "Example: SUPER + SPACE",
        80,
        transform: value => value.ToUpperInvariant());

    private int _selectedIndex;
    private int _firstTabRow;
    private bool _isNew;
    private string _id = "";
    private List<string> _tabs = [];
    private string _message = "";

    public string Id => "composite-windows";
    public string Title => "Composite windows";
    public SvgAsset Icon => Icons.CompositeWindow;
    public bool HandleScroll => false;

    public void Activate()
    {
        if (!_isNew && configuration.Windows.Count > 0)
        {
            Select(Math.Clamp(_selectedIndex, 0, configuration.Windows.Count - 1));
        }
        else if (configuration.Windows.Count == 0 && !_isNew)
        {
            StartNew();
        }
    }

    public void MoveSelection(SelectionDirection direction)
    {
        if (inputs.HasActiveInput || configuration.Windows.Count == 0)
        {
            return;
        }

        if (direction == SelectionDirection.Up)
        {
            Select(Math.Max(0, _selectedIndex - 1));
        }
        else if (direction == SelectionDirection.Down)
        {
            Select(Math.Min(configuration.Windows.Count - 1, _selectedIndex + 1));
        }
    }

    public void ActivateSelection()
    {
    }

    public Node Draw() => new BoxNode {
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 12 },
        Children =
        [
            BuildWindowList(),
            new BoxNode
            {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = new Style { Spacing = 12 },
                Children =
                [
                    MainDialogTabUi.BuildSectionHeader(
                        _isNew ? "New composite window" : "Edit composite window",
                        "Choose its tabs and an optional Hyprland hotkey"),
                    inputs.Build(_nameInput),
                    inputs.Build(_hotkeyInput),
                    new TextNode("Tabs"),
                    BuildTabGrid(),
                    new TextNode(_message.Length == 0 ? "Changes are applied after Save." : _message, color: _message.StartsWith("Saved", StringComparison.Ordinal) ? ThemeManager.Current.Active : ThemeManager.Current.Text.MutedColor),
                    BuildActions(),
                ],
            },
        ],
    };

    private BoxNode BuildWindowList()
    {
        return new BoxNode(245) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = Style.Spacer,
            Children = [.. configuration.Windows.Select(BuildWindowRow),
                ActionButton.Build(_buttons, "new", "New window", StartNew, Icons.Add)],
        };
    }

    private BoxNode BuildWindowRow(CompositeWindowDefinition window, int index)
    {
        var selected = !_isNew && index == _selectedIndex;
        var state = _buttonStates.GetState("window-" + window.Id, ThemeManager.Current.Panel).UpdateColor(selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
        return new BoxNode {
            Direction = Direction.Vertical,
            IsHovered = state.Hovered,
            OnClick = () => Select(index),
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                Padding = 12,
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
                Spacing = 3,
            },
            Children =
            [
                new TextNode(window.Name),
                new TextNode(
                    window.Hotkey.Length == 0 ? "No hotkey" : window.Hotkey,
                    12,
                    selected ? ThemeManager.Current.Text : ThemeManager.Current.Text.MutedColor),
            ],
        };
    }

    private Node BuildTabGrid()
    {
        const int VISIBLE_ROWS = BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT;
        var orderedTabs = OrderedTabs().ToArray();
        var rowCount = (orderedTabs.Length + 1) / 2;
        if (rowCount == 0)
        {
            return new BoxNode();
        }

        BoundedListUi.NormalizeViewport(ref _firstTabRow, rowCount, VISIBLE_ROWS);
        var content = new BoxNode(Style.Spacer, ItemsAlignment.Stretch, ItemsAlignment.Start) {
            Children =
            [
                ..orderedTabs
                    .Chunk(rowCount)
                    .Select(column => new BoxNode
                    {
                        Direction = Direction.Vertical,
                        HorizontalAlignment = ItemsAlignment.Stretch,
                        Style = Style.Spacer,
                        Children = [..column.Skip(_firstTabRow).Take(VISIBLE_ROWS).Select(BuildTabToggle)],
                    }),
            ],
        };
        return BoundedListUi.BuildScrollableResults(
            content, _firstTabRow, rowCount, VISIBLE_ROWS,
            firstRow => _firstTabRow = firstRow, _tabScrollbarDrag,
            delta => BoundedListUi.MoveViewport(ref _firstTabRow, Math.Sign(delta), rowCount, VISIBLE_ROWS),
            consumesScroll: true);
    }

    private IEnumerable<IMainDialogTab> OrderedTabs()
    {
        var byId = tabs.Tabs.ToDictionary(tab => tab.Id, StringComparer.Ordinal);
        foreach (var id in _tabs)
        {
            if (byId.Remove(id, out var tab))
            {
                yield return tab;
            }
        }

        foreach (var tab in tabs.Tabs.Where(tab => byId.ContainsKey(tab.Id)))
        {
            yield return tab;
        }
    }

    private Node BuildTabToggle(IMainDialogTab tab)
    {
        var selectedIndex = _tabs.IndexOf(tab.Id);
        var selected = selectedIndex >= 0;
        return new BoxNode {
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Style = Style.Spacer,
            Children =
            [
                ActionButton.Build(_buttons, "tab-" + tab.Id,
                    selected ? $"{selectedIndex + 1}. {tab.Title}" : tab.Title,
                    () => ToggleTab(tab.Id), tab.Icon,
                    style: ActionButton.ButtonStyle.Default with
                    {
                        Background = selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel,
                    }, flex: 1),
                ..BuildMoveButtons(tab.Id, selectedIndex),
            ],
        };
    }

    private IEnumerable<Node> BuildMoveButtons(string tabId, int selectedIndex)
    {
        if (selectedIndex < 0)
        {
            yield break;
        }

        yield return BuildMoveButton(tabId, -1, selectedIndex > 0, Icons.ChevronUp);
        yield return BuildMoveButton(tabId, 1, selectedIndex < _tabs.Count - 1, Icons.ChevronDown);
    }

    private BoxNode BuildMoveButton(string tabId, int offset, bool enabled, SvgAsset icon)
    {
        var state = _buttonStates
            .GetState($"move-{tabId}-{offset}", ThemeManager.Current.Panel)
            .UpdateColor(ThemeManager.Current.Panel);
        if (!enabled)
        {
            state.Hovered.Value = false;
        }

        return new BoxNode(32, 32) {
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = enabled ? state.Hovered : null,
            OnClick = enabled ? () => MoveTab(tabId, offset) : null,
            Opacity = enabled ? 1.0f : 0.35f,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                Padding = 8,
                BorderRadius = 8,
                BorderWidth = 0,
            },
            Children = [new ImageNode(icon, 16, 16, ThemeManager.Current.Text)],
        };
    }

    private void ToggleTab(string tabId)
    {
        var index = _tabs.IndexOf(tabId);
        if (index >= 0)
        {
            _tabs.RemoveAt(index);
        }
        else
        {
            _tabs.Add(tabId);
        }
    }

    private void MoveTab(string tabId, int offset)
    {
        var index = _tabs.IndexOf(tabId);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _tabs.Count)
        {
            return;
        }

        (_tabs[index], _tabs[target]) = (_tabs[target], _tabs[index]);
    }

    private BoxNode BuildActions() => new() {
        HorizontalAlignment = ItemsAlignment.End,
        Style = Style.Spacer,
        Children =
        [
            ..(!_isNew
                ? new[]
                {
                    ActionButton.Build(_buttons, "launch", "Launch", () => openWindow(tabs.Resolve(_tabs)), Icons.Play),
                    ActionButton.Build(_buttons, "delete", "Delete", Delete, Icons.Delete),
                }
                : []),
            ActionButton.Build(_buttons, "save", "Save", Save, Icons.Save,
                            style: ActionButton.ButtonStyle.Default with { Background = ThemeManager.Current.Active }),
        ],
    };


    private void StartNew()
    {
        _isNew = true;
        _id = Guid.NewGuid().ToString("N");
        inputs.SetValue(_nameInput, $"Composite {configuration.Windows.Count + 1}");
        inputs.SetValue(_hotkeyInput, "");
        _tabs = tabs.Tabs.Count > 0 ? [tabs.Tabs[0].Id] : [];
        inputs.Activate(_nameInput);
        _message = "";
    }

    private void Select(int index)
    {
        if (configuration.Windows.Count == 0)
        {
            StartNew();
            return;
        }

        _selectedIndex = Math.Clamp(index, 0, configuration.Windows.Count - 1);
        var window = configuration.Windows[_selectedIndex];
        _isNew = false;
        _id = window.Id;
        inputs.SetValue(_nameInput, window.Name);
        inputs.SetValue(_hotkeyInput, window.Hotkey);
        _tabs = [.. window.TabIds];
        inputs.Deactivate();
        _message = "";
    }

    private void Save()
    {
        if (!configuration.TryUpsert(
                new CompositeWindowDefinition(_id, _nameInput.Value, _hotkeyInput.Value, [.. _tabs]),
                out var error))
        {
            _message = error;
            return;
        }

        _selectedIndex = configuration.Windows.ToList().FindIndex(window => window.Id == _id);
        _isNew = false;
        inputs.Deactivate();
        _message = "Saved. Hotkey bindings were refreshed.";
    }

    private void Delete()
    {
        configuration.Delete(_id);
        if (configuration.Windows.Count == 0)
        {
            StartNew();
        }
        else
        {
            Select(Math.Min(_selectedIndex, configuration.Windows.Count - 1));
        }
    }
}
