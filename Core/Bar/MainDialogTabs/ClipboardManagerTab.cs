using System.Text;
using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Features.KdeConnect;
using HyprNetShell.Core.Features.System;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Core.Bar.Common;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class ClipboardManagerTab(
    ClipboardHistoryService history,
    KdeConnectService kdeConnect,
    Action closeDialog,
    TextInputCoordinator inputs) : IMainDialogTab
{

    private const int FUZZY_SCORE_CUTOFF = 35;

    private readonly RowActions _rows = new();
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private readonly TextInputCoordinator.Input _queryInput = inputs.Create(
        "", "", "Search clipboard history...", 4096, alwaysActive: true);
    private IReadOnlyList<ClipboardHistoryEntry> _entries = [];
    private IReadOnlyList<ClipboardHistoryEntry> _filteredEntries = [];
    private string _query = "";
    private int _firstIndex;
    private int _selectedIndex;
    private int _loadedVersion = -1;
    private bool _canSend;
    private HistoryDateRange _dateRange;
    private DropdownNode? _dateDropdown;

    public string Id => "clipboard";
    public string Title => "Clipboard";
    public SvgAsset Icon => Icons.Clipboard;

    public void Activate()
    {
        inputs.Configure(_queryInput, query =>
        {
            _query = query;
            ApplyFilter();
        });
        inputs.Activate(_queryInput);
        RefreshEntries();
    }

    public void MoveSelection(SelectionDirection direction) =>
        _rows.Move(direction, ref _selectedIndex, ref _firstIndex, _filteredEntries.Count, Actions);

    public void ActivateSelection()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _filteredEntries.Count)
        {
            return;
        }

        if (_rows.TryActivate(_selectedIndex, Actions(_selectedIndex)))
        {
            return;
        }

        _ = history.CopyAsync(_filteredEntries[_selectedIndex]);
        closeDialog();
    }

    public Node Draw()
    {
        var canSend = kdeConnect.Snapshot.Devices.Any(static device => device.IsPaired && device.IsReachable);
        if (canSend != _canSend)
        {
            _canSend = canSend;
            _rows.Reset();
        }

        if (_loadedVersion != history.Version)
        {
            RefreshEntries();
        }

        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = Style.Spacer,
            Children =
            [
                MainDialogTabUi.BuildSectionHeader("Clipboard",
                    MainDialogTabUi.ResultCount(_selectedIndex, _filteredEntries.Count, "Clipboard history is empty")),
                new BoxNode(height: 46)
                {
                    HorizontalAlignment = ItemsAlignment.Stretch,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = Style.Spacer,
                    Children = [inputs.Build(_queryInput), BuildDateDropdown()],
                },
                BoundedListUi.BuildScrollableResults(
                    new BoxNode
                    {
                        Direction = Direction.Vertical,
                        HorizontalAlignment = ItemsAlignment.Stretch,
                        Style = Style.Spacer,
                        Children = [.._filteredEntries.VisibleItems(_firstIndex).Select(item => BuildRow(item.Item, item.Index))],
                    },
                    _firstIndex, _filteredEntries.Count, BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT,
                    first => _firstIndex = first, _scrollbarDrag),
            ],
        };
    }

    private RowAction[] Actions(int index)
    {
        var entry = _filteredEntries[index];
        var pin = RowAction.Pin(entry.IsPinned, () => history.TogglePinned(entry));
        var delete = new RowAction(Icons.Delete, () => history.Delete(entry));
        if (entry.Image is null && _canSend)
        {
            return [new RowAction(Icons.Smartphone, () => _ = kdeConnect.SendClipboardTextAsync(Encoding.UTF8.GetString(entry.Data))), pin, delete];
        }

        return [pin, delete];
    }

    private BoxNode BuildRow(ClipboardHistoryEntry entry, int index) =>
        _rows.Build(index, index == _selectedIndex, Actions(index), () =>
        {
            _selectedIndex = index;
            ActivateSelection();
        }, entry.Image is not null
            ? new ImageNode(entry.Image, 46, 46)
            : new ImageNode(Icons.Copy, 30, 30, ThemeManager.Current.Text),
            new BoxNode {
                Flex = 1,
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Children = [new TextNode(DisplayPreview.Bound(entry.Preview), wrapping: TextWrapping.Wrap, maxLines: 5)],
            });

    private DropdownNode BuildDateDropdown()
    {
        _dateDropdown ??= new DropdownNode(160, HistoryDateFilter.Labels, (int)_dateRange,
            Icons.ChevronDown, Icons.Check, selected =>
            {
                _dateRange = (HistoryDateRange)selected;
                ApplyFilter();
            }) {
            FontSize = ThemeManager.Current.Text,
            BackgroundColor = ThemeManager.Current.Panel,
            HoverColor = Color.Lighten(ThemeManager.Current.Panel, 0.18f),
            SelectedColor = ThemeManager.Current.Active,
            BorderWidth = ThemeManager.Current.Border.Width,
            BorderRadius = 8,
            TextColor = ThemeManager.Current.Text,
        };
        _dateDropdown.SelectedIndex = (int)_dateRange;
        return _dateDropdown;
    }

    private void RefreshEntries()
    {
        int version;
        do
        {
            version = history.Version;
            _entries = history.Snapshot();
        } while (version != history.Version);

        _loadedVersion = version;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var dateFilteredEntries = _entries.Where(entry => HistoryDateFilter.Includes(_dateRange, entry.CapturedAt));
        _filteredEntries = string.IsNullOrWhiteSpace(_query)
            ? dateFilteredEntries.ToArray()
            : dateFilteredEntries
                .Select(entry => (Entry: entry, Score: FuzzySearch.Score(_query, entry.Preview)))
                .Where(result => result.Score >= FUZZY_SCORE_CUTOFF)
                .OrderByDescending(result => result.Entry.IsPinned)
                .ThenByDescending(result => result.Score)
                .Select(result => result.Entry)
                .ToArray();
        _rows.Reset();
        _firstIndex = 0;
        _selectedIndex = 0;
    }
}
