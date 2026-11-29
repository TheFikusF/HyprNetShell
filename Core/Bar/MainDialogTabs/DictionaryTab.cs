using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;

using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class DictionaryTab(
    DictionaryService dictionary,
    ClipboardHistoryService clipboard,
    TextInputCoordinator inputs) : IMainDialogTab, IDisposable
{
    private sealed class ResultState : ModulesCommon.BoxState
    {
        public ModulesCommon.BoxState Copy { get; } = new();
    }

    private const int VISIBLE_RESULT_COUNT = 5;
    private const int MAXIMUM_QUERY_LENGTH = 160;
    private const int SEARCH_SELECTION_INDEX = -1;

    private readonly Lock _stateLock = new();
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private readonly Dictionary<int, ResultState> _resultStates = [];
    private readonly ModulesCommon.BoxState _searchState = new();
    private readonly TextInputCoordinator.Input _queryInput = inputs.Create(
        "",
        "",
        "Type an English word or phrase...",
        MAXIMUM_QUERY_LENGTH,
        alwaysActive: true);

    private DictionaryLookupResult _result = DictionaryLookupResult.Empty;
    private CancellationTokenSource? _lookupCancellation;
    private string _query = "";
    private int _selectedIndex = SEARCH_SELECTION_INDEX;
    private int _firstIndex;
    private bool _isLookingUp;
    private bool _disposed;


    public string Id => "dictionary";
    public string Title => "Dictionary";
    public SvgAsset Icon => Icons.Dictionary;

    public void Activate()
    {
        inputs.Configure(_queryInput, UpdateQuery);
        inputs.Activate(_queryInput);
        lock (_stateLock)
        {
            _selectedIndex = SEARCH_SELECTION_INDEX;
            _firstIndex = 0;
        }
    }


    public void MoveSelection(SelectionDirection direction)
    {
        if (direction is not (SelectionDirection.Up or SelectionDirection.Down))
        {
            return;
        }

        lock (_stateLock)
        {
            var itemCount = _result.Items.Count;
            if (itemCount == 0)
            {
                _selectedIndex = SEARCH_SELECTION_INDEX;
                return;
            }

            if (direction == SelectionDirection.Up)
            {
                _selectedIndex = _selectedIndex switch {
                    SEARCH_SELECTION_INDEX => itemCount - 1,
                    0 => SEARCH_SELECTION_INDEX,
                    _ => _selectedIndex - 1,
                };
            }
            else
            {
                _selectedIndex = _selectedIndex switch {
                    SEARCH_SELECTION_INDEX => 0,
                    _ when _selectedIndex == itemCount - 1 => SEARCH_SELECTION_INDEX,
                    _ => _selectedIndex + 1,
                };
            }

            if (_selectedIndex >= 0)
            {
                BoundedListUi.Normalize(
                    ref _selectedIndex,
                    ref _firstIndex,
                    itemCount,
                    VISIBLE_RESULT_COUNT);
            }
        }
    }

    public void ActivateSelection()
    {
        CancellationTokenSource? cancellation = null;
        string? query = null;
        string? textToCopy = null;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_selectedIndex >= 0 && _selectedIndex < _result.Items.Count)
            {
                textToCopy = GetTextToCopy(_result.Items[_selectedIndex]);
            }
            else if (!_isLookingUp && !string.IsNullOrWhiteSpace(_query))
            {
                _lookupCancellation?.Cancel();
                _lookupCancellation?.Dispose();
                cancellation = new CancellationTokenSource();
                _lookupCancellation = cancellation;
                _isLookingUp = true;
                query = _query;
            }
        }

        if (textToCopy is not null)
        {
            _ = clipboard.CopyTextAsync(textToCopy);
        }
        else if (cancellation is not null)
        {
            _ = LookupAsync(query!, cancellation);
        }
    }

    public Node Draw()
    {
        string query;
        DictionaryLookupResult result;
        int selectedIndex;
        int firstIndex;
        bool isLookingUp;
        lock (_stateLock)
        {
            query = _query;
            result = _result;
            selectedIndex = _selectedIndex;
            firstIndex = _firstIndex;
            isLookingUp = _isLookingUp;
        }

        var status = BuildStatus(result, isLookingUp);
        var content = new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = Style.Spacer,
            Children = result.Items.Count == 0
                ? [new TextNode(EmptyMessage(query, result, isLookingUp), 18, ThemeManager.Current.Text.MutedColor)]
                : result.Items
                    .VisibleItems(firstIndex, VISIBLE_RESULT_COUNT)
                    .Select(item => BuildResult(item.Item, item.Index, selectedIndex))
                    .ToArray(),
        };

        var children = new List<Node>
        {
            MainDialogTabUi.BuildSectionHeader("Dictionary", status),
            new BoxNode(height: 46)
            {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Style = Style.Spacer,
                Children =
                [
                    inputs.Build(_queryInput),
                    BuildSearchButton(selectedIndex == SEARCH_SELECTION_INDEX, isLookingUp),
                ],
            },
            BoundedListUi.BuildScrollableResults(
                content,
                firstIndex,
                result.Items.Count,
                VISIBLE_RESULT_COUNT,
                first =>
                {
                    lock (_stateLock)
                    {
                        _firstIndex = Math.Min(first, Math.Max(0, _result.Items.Count - VISIBLE_RESULT_COUNT));
                        if (_selectedIndex >= 0)
                        {
                            _selectedIndex = Math.Clamp(_selectedIndex, _firstIndex, _firstIndex + VISIBLE_RESULT_COUNT - 1);
                        }
                    }
                }, _scrollbarDrag),
        };
        if (result.Errors.Count > 0)
        {
            children.Add(new TextNode(string.Join(" · ", result.Errors), color: ThemeManager.Current.Warning));
        }

        return new BoxNode(Style.Spacer) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Children = children,
        };
    }

    private async Task LookupAsync(string query, CancellationTokenSource cancellation)
    {
        try
        {
            var result = await dictionary.LookupAsync(query, cancellation.Token);
            lock (_stateLock)
            {
                if (_lookupCancellation != cancellation)
                {
                    return;
                }

                _result = result;
                _selectedIndex = result.Items.Count == 0 ? SEARCH_SELECTION_INDEX : 0;
                _firstIndex = 0;
                _resultStates.Clear();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Dictionary", "Dictionary lookup failed", exception);
            lock (_stateLock)
            {
                if (_lookupCancellation == cancellation)
                {
                    _result = new DictionaryLookupResult(query, [], ["Lookup failed"]);
                }
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (_lookupCancellation == cancellation)
                {
                    _lookupCancellation = null;
                    _isLookingUp = false;
                }
            }

            cancellation.Dispose();
        }
    }

    private BoxNode BuildResult(DictionaryResultItem item, int index, int selectedIndex)
    {
        var selected = index == selectedIndex;
        var state = _resultStates.GetState(index, ThemeManager.Current.Panel).UpdateColor(selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
        var details = item.Example is { Length: > 0 }
            ? $"Example: {item.Example}"
            : item.Attribution ?? "";

        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = () =>
            {
                if (!state.Copy.Hovered.Value)
                {
                    Select(index);
                }
            },
            IsHovered = state.Hovered,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
                Padding = new Insets(8, 8, 8, 16),
                Spacing = 4,
            },
            Children =
            [
                new BoxNode(Style.Spacer, ItemsAlignment.Spread, ItemsAlignment.Center)
                {
                    new TextNode(item.Heading, ThemeManager.Current.Text.HeaderSize, maxWidth: 600, wrapping: TextWrapping.Wrap),
                    new BoxNode(Style.Spacer, verticalAlignment: ItemsAlignment.Center)
                    {
                        new TextNode(item.Source, color: ThemeManager.Current.Text.MutedColor),
                        BuildCopyButton(item, state.Copy),
                    },
                },
                new TextNode(item.Definition, maxWidth: 820, wrapping: TextWrapping.Wrap),
                new TextNode(details, color: ThemeManager.Current.Text.MutedColor, maxWidth: 820, wrapping: TextWrapping.Wrap),
            ],
        };
    }

    private BoxNode BuildSearchButton(bool selected, bool isLookingUp)
    {
        _searchState.UpdateColor(selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
        return new BoxNode(46, 46) {
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = _searchState.Hovered,
            OnClick = isLookingUp ? null : SelectSearchAndActivate,
            Style = ModulesCommon.ModuleStyle(_searchState.Background) with {
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
                Padding = 0,
            },
            Children = [new ImageNode(Icons.Search, 18, 18, isLookingUp ? ThemeManager.Current.Text.MutedColor : ThemeManager.Current.Text)],
        };
    }

    private BoxNode BuildCopyButton(DictionaryResultItem item, ModulesCommon.BoxState state)
    {
        var details = item.Example is { Length: > 0 }
            ? $"\nExample: {item.Example}"
            : "";
        state.UpdateColor(ThemeManager.Current.Panel);
        return new BoxNode(32, 32) {
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = state.Hovered,
            OnClick = () => _ = clipboard.CopyTextAsync(GetTextToCopy(item)),
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                BorderRadius = 8,
                BorderWidth = 0,
                Padding = 0,
                ShadowColor = null,
            },
            Children = [new ImageNode(Icons.Copy, 16, 16, ThemeManager.Current.Text)],
        };
    }

    private static string GetTextToCopy(DictionaryResultItem item)
    {
        var details = item.Example is { Length: > 0 }
            ? $"\nExample: {item.Example}"
            : "";

        return $"{item.Heading}\nDefinition: {item.Definition}{details}\nSource: {item.Source}";
    }

    private void SelectSearchAndActivate()
    {
        lock (_stateLock)
        {
            _selectedIndex = SEARCH_SELECTION_INDEX;
        }

        ActivateSelection();
    }

    private void Select(int index)
    {
        lock (_stateLock)
        {
            _selectedIndex = index;
            BoundedListUi.Normalize(
                ref _selectedIndex,
                ref _firstIndex,
                _result.Items.Count,
                VISIBLE_RESULT_COUNT);
        }
    }

    private void UpdateQuery(string query)
    {
        lock (_stateLock)
        {
            _query = query;
            InvalidateLookup();
        }
    }

    private void InvalidateLookup()
    {
        _lookupCancellation?.Cancel();
        _lookupCancellation = null;
        _isLookingUp = false;
        _result = DictionaryLookupResult.Empty;
        _selectedIndex = SEARCH_SELECTION_INDEX;
        _firstIndex = 0;
        _resultStates.Clear();
    }

    private static string BuildStatus(DictionaryLookupResult result, bool isLookingUp)
    {
        if (isLookingUp)
        {
            return "Looking up all providers…";
        }

        if (result.Query.Length == 0)
        {
            return "Dictionary · Urban Dictionary · translation";
        }

        return result.Items.Count == 0
            ? "No results"
            : $"{result.Items.Count} results · ↑/↓ to browse";
    }

    private static string EmptyMessage(
        string query,
        DictionaryLookupResult result,
        bool isLookingUp) =>
        isLookingUp
            ? "Requesting definitions, slang, and translation…"
            : query.Length == 0
                ? "Enter searches all providers. Translation language is configurable with HYPRNETSHELL_TRANSLATION_LANGUAGE."
                : result.Query.Length == 0
                    ? "Press Enter to search."
                    : "No provider returned a result.";



    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _lookupCancellation?.Cancel();
            _lookupCancellation = null;
            _isLookingUp = false;
        }
    }
}
