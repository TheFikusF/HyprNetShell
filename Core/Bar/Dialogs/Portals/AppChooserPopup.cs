using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

public sealed class AppChooserPopup
{
    private sealed class Window : PortalPopupWindow
    {
        private sealed record Choice(string Id, DesktopApplication Application);

        private readonly bool _ownsCatalog;
        private readonly TextInputCoordinator _inputs;
        private readonly TextInputCoordinator.Input _query;
        private readonly ApplicationResultInteraction _applicationResults = new();
        private readonly ScrollbarNode.DragState _scrollbar = new();
        private DesktopApplicationCatalog? _catalog;
        private IReadOnlyList<DesktopApplication>? _snapshot;
        private Choice[] _choices = [];
        private Choice[] _results = [];
        private int _firstIndex;
        private int _selectedIndex;

        internal Window(PortalRequest request, DesktopApplicationCatalog? catalog, ClipboardHistoryService clipboard) : base(request)
        {
            _ownsCatalog = catalog is null;
            _catalog = catalog;
            _inputs = new TextInputCoordinator(clipboard);
            _query = _inputs.Create("", "", "Type to search applications…", 4096, _ => Filter(), alwaysActive: true);
        }

        public override void OnOpened()
        {
            _catalog ??= new DesktopApplicationCatalog();
            _inputs.Activate(_query);
        }

        public override void OnClosed()
        {
            base.OnClosed();
            if (_ownsCatalog)
            {
                _catalog?.Dispose();
                _catalog = null;
            }
        }

        public override DialogInputResult HandleInput(DialogInput input)
        {
            if (IsCompleted || input.Key == DialogKey.Escape)
            {
                _inputs.Deactivate();
                return DialogInputResult.Close;
            }

            if (input.Key is DialogKey.Up or DialogKey.Down || input.ScrollDelta != 0)
            {
                var direction = input.Key == DialogKey.Up || input.Key != DialogKey.Down && input.ScrollDelta < 0 ? -1 : 1;
                BoundedListUi.MoveSelection(ref _selectedIndex, ref _firstIndex, direction, _results.Length);
            }
            else if (input.Key == DialogKey.Enter)
            {
                ActivateSelection();
            }
            else if (input.Key == DialogKey.Backspace)
            {
                _inputs.HandleBackspace(input.ControlPressed);
            }
            else if (input.ControlPressed)
            {
                _inputs.HandleKey(input.Key);
            }
            else
            {
                _inputs.HandleTextInput(input.Text);
            }

            return DialogInputResult.None;
        }

        public override Node Draw()
        {
            if (IsCompleted)
            {
                return new SpacerNode();
            }

            UpdateChoices();
            return new BoxNode(900)
            {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 8 },
                Children =
                [
                    MainDialogTabUi.BuildSectionHeader(
                        string.IsNullOrWhiteSpace(_request.Title) ? "Choose an application" : SafeText(_request.Title),
                        MainDialogTabUi.ResultCount(_selectedIndex, _results.Length, "No matching applications")),
                    ..HeaderContext(),
                    _inputs.Build(_query),
                    BoundedListUi.BuildScrollableResults(new BoxNode
                    {
                        Direction = Direction.Vertical,
                        HorizontalAlignment = ItemsAlignment.Stretch,
                        Style = Style.Spacer,
                        Children = _results.VisibleItems(_firstIndex).Select(item => BuildRow(item.Item, item.Index)).ToArray(),
                    }, _firstIndex, _results.Length, BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT,
                        first => _firstIndex = first, _scrollbar),
                    new BoxNode(Style.Spacer, ItemsAlignment.End, ItemsAlignment.Center)
                    {
                        Children = [Actions("Open", ActivateSelection, _results.Length > 0)],
                    },
                ],
            };
        }

        private IEnumerable<Node> HeaderContext()
        {
            yield return MainDialogTabUi.BuildStatus($"Requested by: {SafeText(_request.AppId.Length == 0 ? "Unknown application" : _request.AppId)}");
            if (_request.Uri.Length > 0)
            {
                yield return MainDialogTabUi.BuildStatus(SafeText(_request.Uri));
            }
        }

        private Node BuildRow(Choice choice, int index) => _applicationResults.BuildRow(
            choice.Application, index, index == _selectedIndex, () =>
            {
                _selectedIndex = index;
                ActivateSelection();
            }, _ => { });

        private void ActivateSelection()
        {
            if (!IsCompleted && _selectedIndex >= 0 && _selectedIndex < _results.Length)
            {
                _inputs.Deactivate();
                Complete(new PortalResponse(0, [_results[_selectedIndex].Id]));
            }
        }

        private void UpdateChoices()
        {
            var snapshot = _catalog?.Snapshot ?? [];
            if (ReferenceEquals(_snapshot, snapshot))
            {
                return;
            }

            _snapshot = snapshot;
            var byId = snapshot.ToLookup(app => app.DesktopId, StringComparer.Ordinal);
            _choices = _request.Choices.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)
                .Select(id =>
                {
                    var desktopId = id.EndsWith(".desktop", StringComparison.Ordinal) ? id[..^8] : id;
                    var app = byId[desktopId].FirstOrDefault();
                    return new Choice(id, app is null
                        ? new DesktopApplication(desktopId, SafeText(desktopId), null, null, "", [])
                        : app with { Actions = [] });
                }).ToArray();
            Filter();
        }

        private void Filter()
        {
            var query = _query.Value.Trim();
            _results = query.Length == 0 ? _choices : _choices
                .Where(choice => choice.Application.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    choice.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            _selectedIndex = _firstIndex = 0;
            _applicationResults.Reset();
        }
    }

    private readonly DialogService _dialogs;
    private readonly ClipboardHistoryService _clipboard;

    internal AppChooserPopup(DialogService dialogs, ClipboardHistoryService clipboard)
    {
        _dialogs = dialogs;
        _clipboard = clipboard;
    }

    internal void ShowInDialog(PortalRequest request, Action<PortalResponse> completed)
    {
        var window = new Window(request, null, _clipboard);
        _dialogs.OpenChild(window, () => completed(window.Response));
    }

    public async Task<PortalResponse> ShowAsync(PortalRequest request, CancellationToken cancellationToken)
    {
        if (!request.Choices.Any(id => !string.IsNullOrWhiteSpace(id)))
        {
            AppLogger.Warning(nameof(AppChooserPopup), "Cannot show application chooser: no choices were supplied.");
            return PortalResponse.Failed;
        }

        using var catalog = new DesktopApplicationCatalog();
        return await new Window(request, catalog, _clipboard).PresentAsync(_dialogs, cancellationToken);
    }
}
