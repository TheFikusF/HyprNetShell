using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Features.System;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Core.Bar.Common;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class WallpapersTab(
    WallpaperModuleService wallpapers,
    Action closeDialog,
    TextInputCoordinator inputs) : IMainDialogTab, IDisposable
{
    private const int FUZZY_SCORE_CUTOFF = 35;
    private const int COLUMNS = 4;
    private const int ROWS = 4;
    private const int VISIBLE_WALLPAPER_COUNT = COLUMNS * ROWS;

    private readonly Lock _stateLock = new();
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private readonly Dictionary<int, ModulesCommon.BoxState> _buttonsState = new();
    private readonly TextInputCoordinator.Input _queryInput = inputs.Create(
        "",
        "",
        "Search wallpapers...",
        4096,
        alwaysActive: true);

    private IReadOnlyList<Wallpaper> _wallpapers = [];
    private IReadOnlyList<Wallpaper> _filteredWallpapers = [];
    private CancellationTokenSource? _loadCancellation;
    private string _query = "";
    private int _firstIndex;
    private int _selectedIndex;
    private bool _isLoading;

    public string Id => "wallpapers";
    public string Title => "Wallpapers";
    public SvgAsset Icon => Icons.Wallpaper;

    public void Activate()
    {
        inputs.Configure(_queryInput, query =>
        {
            lock (_stateLock)
            {
                _query = query;
                ApplyFilterLocked();
            }
        });
        inputs.Activate(_queryInput);

        CancellationTokenSource cancellation;
        lock (_stateLock)
        {
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            cancellation = new CancellationTokenSource();
            _loadCancellation = cancellation;
            _isLoading = true;
            _firstIndex = 0;
            _selectedIndex = 0;
        }

        _ = LoadWallpapersAsync(cancellation);
    }


    public void MoveSelection(SelectionDirection direction)
    {
        lock (_stateLock)
        {
            if (_filteredWallpapers.Count == 0)
            {
                return;
            }

            _selectedIndex = direction switch {
                SelectionDirection.Up => MoveVertical(-1),
                SelectionDirection.Down => MoveVertical(1),
                SelectionDirection.Left => MoveHorizontal(-1),
                SelectionDirection.Right => MoveHorizontal(1),
                _ => _selectedIndex,
            };
            AlignViewportToSelectionLocked();
        }
    }

    private int MoveHorizontal(int direction)
    {
        var rowStart = _selectedIndex / COLUMNS * COLUMNS;
        var rowLength = Math.Min(COLUMNS, _filteredWallpapers.Count - rowStart);
        var column = _selectedIndex - rowStart;
        return rowStart + PositiveModulo(column + direction, rowLength);
    }

    private int MoveVertical(int direction)
    {
        var column = _selectedIndex % COLUMNS;
        var row = _selectedIndex / COLUMNS;
        var rowsInColumn = (_filteredWallpapers.Count - 1 - column) / COLUMNS + 1;
        return PositiveModulo(row + direction, rowsInColumn) * COLUMNS + column;
    }

    private void AlignViewportToSelectionLocked()
    {
        var selectedRow = _selectedIndex / COLUMNS;
        var firstVisibleRow = _firstIndex / COLUMNS;
        if (selectedRow < firstVisibleRow)
        {
            firstVisibleRow = selectedRow;
        }
        else if (selectedRow >= firstVisibleRow + ROWS)
        {
            firstVisibleRow = selectedRow - ROWS + 1;
        }

        var totalRows = (_filteredWallpapers.Count + COLUMNS - 1) / COLUMNS;
        var maximumFirstRow = Math.Max(0, totalRows - ROWS);
        _firstIndex = Math.Min(firstVisibleRow, maximumFirstRow) * COLUMNS;
    }

    public void ActivateSelection()
    {
        string path;
        lock (_stateLock)
        {
            if (_selectedIndex < 0 || _selectedIndex >= _filteredWallpapers.Count)
            {
                return;
            }

            path = _filteredWallpapers[_selectedIndex].Path;
        }

        _ = wallpapers.SetWallpaperAsync(path);
        closeDialog();
    }

    public Node Draw()
    {
        Wallpaper[] visible;
        string query;
        string status;
        int firstIndex;
        int selectedIndex;
        int totalCount;
        lock (_stateLock)
        {
            visible = _filteredWallpapers
                .Skip(_firstIndex)
                .Take(VISIBLE_WALLPAPER_COUNT)
                .ToArray();
            query = _query;
            firstIndex = _firstIndex;
            selectedIndex = _selectedIndex;
            totalCount = _filteredWallpapers.Count;
            status = _isLoading
                ? "Loading wallpapers..."
                : MainDialogTabUi.ResultCount(
                    _selectedIndex,
                    _filteredWallpapers.Count,
                    query.Length == 0 ? "No wallpapers in ~/Pictures/wp" : "No matching wallpapers");
        }

        var grid = new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = new Style { Spacing = 8 },
            Children =
            [
                ..Enumerable.Range(0, ROWS).Select(row => BuildRow(visible, row, firstIndex, selectedIndex)),
            ],
        };
        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = new Style { Spacing = 8 },
            Children =
            [
                MainDialogTabUi.BuildSectionHeader(
                    "Wallpapers",
                    status),
                inputs.Build(_queryInput),
                BoundedListUi.BuildScrollableResults(
                    grid,
                    firstIndex / COLUMNS,
                    (totalCount + COLUMNS - 1) / COLUMNS,
                    ROWS,
                    first =>
                    {
                        lock (_stateLock)
                        {
                            _firstIndex = first * COLUMNS;
                            _selectedIndex = Math.Clamp(_selectedIndex, _firstIndex,
                                Math.Min(totalCount - 1, _firstIndex + VISIBLE_WALLPAPER_COUNT - 1));
                        }
                    }, _scrollbarDrag),
            ],
        };
    }

    private Node BuildRow(IReadOnlyList<Wallpaper> visible, int row, int firstIndex, int selectedIndex)
    {
        var tiles = new Node[COLUMNS];
        for (var column = 0; column < COLUMNS; column++)
        {
            var visibleIndex = row * COLUMNS + column;
            tiles[column] = visibleIndex < visible.Count
                ? BuildTile(visible[visibleIndex], firstIndex + visibleIndex, selectedIndex)
                : new BoxNode();
        }

        return new BoxNode {
            HorizontalAlignment = ItemsAlignment.Start,
            VerticalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 8 },
            Children = tiles,
        };
    }

    private Node BuildTile(Wallpaper wallpaper, int index, int selectedIndex)
    {
        var selected = index == selectedIndex;
        var state = _buttonsState.GetState(index, ThemeManager.Current.Panel).UpdateColor(selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = () =>
            {
                lock (_stateLock)
                {
                    _selectedIndex = index;
                }

                ActivateSelection();
            },
            IsHovered = state.Hovered,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                Padding = 4 + (selected ? 0 : ThemeManager.Current.Border.Width),
                Spacing = 4,
                BorderRadius = 6,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
            },
            Children =
            [
                new ImageNode(wallpaper.Path, (int)(192 * 0.98f), (int)(108 * 0.98f), loadAsync: true),
                new TextNode(wallpaper.Name, maxWidth: 188, wrapping: TextWrapping.Ellipsis),
            ],
        };
    }

    private async Task LoadWallpapersAsync(CancellationTokenSource cancellation)
    {
        IReadOnlyList<Wallpaper> loadedWallpapers;
        try
        {
            loadedWallpapers = await Task.Run(
                () => wallpapers.GetWallpaperPaths(cancellation.Token)
                    .Select(path => new Wallpaper(path, Path.GetFileName(path)))
                    .ToArray(),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_stateLock)
        {
            if (!ReferenceEquals(_loadCancellation, cancellation))
            {
                return;
            }

            _wallpapers = loadedWallpapers;
            _isLoading = false;
            ApplyFilterLocked();
        }
    }

    private void ApplyFilterLocked()
    {
        _filteredWallpapers = string.IsNullOrWhiteSpace(_query)
            ? _wallpapers
            : _wallpapers
                .Select(wallpaper => (Wallpaper: wallpaper, Score: FuzzySearch.Score(_query, wallpaper.Name)))
                .Where(result => result.Score >= FUZZY_SCORE_CUTOFF)
                .OrderByDescending(result => result.Score)
                .ThenBy(result => result.Wallpaper.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(result => result.Wallpaper)
                .ToArray();
        _firstIndex = 0;
        _selectedIndex = 0;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _loadCancellation = null;
        }
    }

    private static int PositiveModulo(int value, int divisor) => (value % divisor + divisor) % divisor;

    private sealed record Wallpaper(string Path, string Name);
}
