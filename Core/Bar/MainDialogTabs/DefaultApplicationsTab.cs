using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class DefaultApplicationsTab(AppChooserPopup chooser) : IMainDialogTab
{
    private sealed record Category(string Title, string Formats, SvgAsset Icon, string[] Types);

    private static readonly Category[] Categories =
    [
        new("Web browser", "HTTP and HTTPS links", Icons.Globe, ["x-scheme-handler/http", "x-scheme-handler/https"]),
        new("Image viewer", "PNG, JPEG, WebP", Icons.FileImage, ["image/png", "image/jpeg", "image/webp"]),
        new("Video player", "MP4, WebM, Matroska", Icons.Film, ["video/mp4", "video/webm", "video/x-matroska"]),
        new("Audio player", "MP3, FLAC, WAV", Icons.Headphones, ["audio/mpeg", "audio/flac", "audio/x-wav"]),
        new("PDF viewer", "PDF documents", Icons.FileText, ["application/pdf"]),
        new("Text editor", "Plain text files", Icons.FileCode, ["text/plain"]),
        new("File manager", "Folders", Icons.Folder, ["inode/directory"]),
        new("Email client", "Mail links", Icons.Application, ["x-scheme-handler/mailto"]),
    ];

    private readonly Dictionary<int, ModulesCommon.BoxState> _rowStates = [];
    private DefaultApplicationsService.Association[]? _associations;
    private Task<DefaultApplicationsService.Association[]>? _refresh;
    private Task<bool>? _save;
    private string? _status;
    private int _selected;

    public string Id => "default-apps";
    public string Title => "Default apps";
    public SvgAsset Icon => Icons.Application;
    public bool HandleScroll => true;

    public void Activate()
    {
        if (_save is null)
        {
            Refresh();
        }
    }

    public void MoveSelection(SelectionDirection direction)
    {
        if (direction is SelectionDirection.Up or SelectionDirection.Down)
        {
            _selected = (_selected + (direction == SelectionDirection.Up ? Categories.Length - 1 : 1)) % Categories.Length;
        }
    }

    public void ActivateSelection()
    {
        if (_refresh is not null || _save is not null || _associations is null ||
            _associations[_selected].CandidateIds is not { Length: > 0 } candidates)
        {
            return;
        }

        var category = Categories[_selected];
        chooser.ShowInDialog(new PortalRequest
        {
            Operation = "ChooseApplication",
            AppId = "HyprNetShell",
            Title = $"Default {category.Title.ToLowerInvariant()}",
            AcceptLabel = "Set default",
            Choices = candidates,
        }, response =>
        {
            if (response is { Code: 0, Values: [var desktopId] })
            {
                _status = null;
                _save = Task.Run(() => SetDefault(category, desktopId));
            }
        });
    }

    public Node Draw()
    {
        ApplyResults();
        var busy = _save is not null ? "Saving…" : _refresh is not null ? "Loading…" : "System associations";
        var status = _status ?? (_associations?[_selected].CandidateIds.Length == 0
            ? "No installed app is registered for all the listed types in this category."
            : null);
        return new BoxNode(new Style { Spacing = 8 })
        {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Children =
            [
                MainDialogTabUi.BuildSectionHeader(Title, busy),
                ..Categories.Select(BuildRow),
                MainDialogTabUi.BuildStatus(status),
            ],
        };
    }

    private Node BuildRow(Category category, int index)
    {
        var current = _associations?[index];
        var selected = index == _selected;
        var editable = current?.CandidateIds.Length > 0 && _refresh is null && _save is null;
        var state = _rowStates.GetState(index, ThemeManager.Current.Panel)
            .UpdateColor(selected
                ? ThemeManager.Current.Active
                : ThemeManager.Current.Panel);

        var defaultName = current switch
        {
            null => "—",
            { Mixed: true } => "Different apps by type",
            { CurrentName: { } name } => DisplayPreview.Bound(name),
            _ => "No default set",
        };
        return new BoxNode(height: 52)
        {
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = state.Hovered,
            OnClick = () =>
            {
                _selected = index;
                ActivateSelection();
            },
            Style = ModulesCommon.ModuleStyle(state.Background) with
            {
                Padding = new Insets(14, 6),
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
                Spacing = 12,
            },
            Children =
            [
                new ImageNode(category.Icon, 22, 22, ThemeManager.Current.Text),
                new BoxNode
                {
                    Flex = 1,
                    Direction = Direction.Vertical,
                    Style = new Style { Spacing = 2 },
                    Children = [
                        new TextNode(category.Title, 16),
                        new TextNode(category.Formats, color: selected
                            ? ThemeManager.Current.Text.Color
                            : ThemeManager.Current.Text.MutedColor)
                    ],
                },
                new TextNode(defaultName, maxWidth: 240, maxLines: 1) { Flex = 0 },
                new ImageNode(Icons.ChevronRight, 16, 16, editable
                    ? ThemeManager.Current.Text
                    : ThemeManager.Current.Text.MutedColor),
            ],
        };
    }

    private void Refresh() => _refresh ??= Task.Run(ReadAssociations);

    private void ApplyResults()
    {
        if (_save is { IsCompletedSuccessfully: true } save)
        {
            _save = null;
            _status = save.Result ? "Default updated." : "Could not set every association. Check the current defaults below.";
            Refresh();
        }

        if (_refresh is { IsCompletedSuccessfully: true } refresh)
        {
            _refresh = null;
            var associations = refresh.Result;
            if (associations.Length == Categories.Length)
            {
                _associations = associations;
            }
            else
            {
                _status = "Could not read the system’s default apps.";
            }
        }
    }

    private static DefaultApplicationsService.Association[] ReadAssociations()
    {
        try
        {
            return Categories.Select(category => DefaultApplicationsService.Read(category.Types)).ToArray();
        }
        catch (Exception exception)
        {
            AppLogger.Warning("DefaultApps", "Could not read default application associations", exception);
            return [];
        }
    }

    private static bool SetDefault(Category category, string desktopId)
    {
        try
        {
            return DefaultApplicationsService.Set(category.Types, desktopId);
        }
        catch (Exception exception)
        {
            AppLogger.Warning("DefaultApps", $"Could not set the default {category.Title}", exception);
            return false;
        }
    }
}
