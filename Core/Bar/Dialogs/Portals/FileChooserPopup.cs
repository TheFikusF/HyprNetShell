using System.Buffers.Binary;
using System.Xml;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.Rendering;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

public sealed class FileChooserPopup
{
    private sealed class Window : PortalPopupWindow
    {
        private enum Mode
        {
            Unknown,
            OpenFile,
            SaveFile,
            SaveFiles,
        }

        private enum SortOrder
        {
            Default,
            NameAscending,
            NameDescending,
            Newest,
            Oldest,
        }

        private sealed record Entry(string Path, bool Directory, DateTime? Modified = null, long? Size = null);
        private sealed record Listing(string Folder, Entry[] Entries, string Error = "", bool Recent = false);
        private sealed record Selection(string[] Values, string Error = "", string? Overwrite = null);

        private const int POPUP_WIDTH = 1040;
        private const int ENTRY_ICON_SIZE = 32;
        private const int VISIBLE_BOOKMARKS = 8;

        private static readonly string[] SizeUnits = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        private static readonly string[] SortOptions = ["Sort: Default", "Name: A–Z", "Name: Z–A", "Newest first", "Oldest first"];

        private readonly HashSet<string> _selectedPaths = new(StringComparer.Ordinal);
        private readonly ScrollbarNode.DragState _scrollbar = new();
        private readonly ScrollbarNode.DragState _placesScrollbar = new();
        private readonly Mode _mode;
        private readonly string[] _files;
        private readonly CancellationToken cancellationToken;
        private readonly TextInputCoordinator _inputs;
        private readonly TextInputCoordinator.Input _searchInput;
        private readonly TextInputCoordinator.Input _locationInput;
        private readonly FileChooserThumbnails _thumbnails = new();
        private readonly Dictionary<string, ActionButton> _navigationButtons = new(StringComparer.Ordinal);
        private readonly Ref<float> _hiddenAnimation = new();
        private readonly TextInputCoordinator.Input _nameInput;
        private readonly ModulesCommon.BoxState[] _rowStates = Enumerable.Range(0, VISIBLE_ROWS)
            .Select(_ => new ModulesCommon.BoxState()).ToArray();
        private Task<FileChooserPlaces.Place[]>? _loadingPlaces;
        private FileChooserPlaces.Place[] _places = [];
        private FileChooserPlaces.Place[] _bookmarks = [];
        private int _firstBookmark;
        private bool _showingRecents;
        private DropdownNode? _sortDropdown;
        private Theme? _sortTheme;
        private SortOrder _sortOrder;
        private Task<Listing>? _loading;
        private Task<Selection>? _checking;
        private Entry[] _allEntries = [];
        private Entry[] _entries = [];
        private string _folder = "";
        private string _error = "";
        private string? _overwrite;
        private int _firstRow;
        private int _cursor;

        private bool _showHidden;

        public Window(PortalRequest request, ClipboardHistoryService clipboard, CancellationToken cancellationToken) : base(request)
        {
            this.cancellationToken = cancellationToken;
            _mode = ParseMode(_request.Operation);
            _files = [.. _request.Files];
            _inputs = new TextInputCoordinator(clipboard);
            _searchInput = _inputs.Create("", "", "Search entries…", 4096, _ => FilterEntries(), alwaysActive: true);
            _locationInput = _inputs.Create("", "", "Folder path", 4096, pasteReplacesValue: true);
            _nameInput = _inputs.Create("File name", _request.CurrentName, "Enter a file name", 4096, pasteReplacesValue: true);
        }

        private bool IsDirectory => _mode == Mode.SaveFiles || (_mode == Mode.OpenFile && _request.Directory);
        private bool RecentFoldersOnly => _mode != Mode.OpenFile || IsDirectory;
        private bool IsMultiple => _mode == Mode.OpenFile && _request.Multiple;
        private int RowCount => _entries.Length;
        private bool IsBusy => _loading is not null || _checking is not null;
        private bool CanAccept => !IsBusy && (_mode switch {
            Mode.OpenFile => _selectedPaths.Count > 0 || (IsDirectory && !_showingRecents && _folder.Length > 0),
            Mode.SaveFile => !_showingRecents && _folder.Length > 0 && _nameInput.Value.Length > 0,
            Mode.SaveFiles => !_showingRecents && _folder.Length > 0 && _files.Length > 0,
            _ => false,
        });

        public override void OnOpened()
        {
            if (_mode == Mode.Unknown || (_mode == Mode.SaveFiles && (_files.Length == 0 || !_files.All(IsFileName))))
            {
                AppLogger.Warning(nameof(FileChooserPopup), "Cannot show file chooser: unsupported operation or missing/invalid filenames.");
                Complete(PortalResponse.Failed);
                return;
            }

            _loadingPlaces = Task.Run(() => FileChooserPlaces.ReadPlaces(cancellationToken), cancellationToken);
            Navigate(string.IsNullOrEmpty(_request.CurrentFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : _request.CurrentFolder);
        }

        public override void OnClosed()
        {
            base.OnClosed();
            _thumbnails.Dispose();
        }

        public override DialogInputResult HandleInput(DialogInput input)
        {
            if (IsCompleted || input.Key == DialogKey.Escape)
            {
                if (_overwrite is not null && !IsCompleted)
                {
                    _overwrite = null;
                    return DialogInputResult.None;
                }

                if (!IsCompleted && _inputs.HandleEscape())
                {
                    _inputs.Activate(_searchInput);
                    return DialogInputResult.None;
                }

                return DialogInputResult.Close;
            }

            if (_overwrite is not null)
            {
                return DialogInputResult.None;
            }

            if (input.ShortcutNumber is { } number)
            {
                var index = number - 1;
                if (index < _places.Length)
                {
                    Navigate(_places[index].Path);
                }
                else if (index - _places.Length < _bookmarks.Length)
                {
                    Navigate(_bookmarks[index - _places.Length].Path);
                }

                return DialogInputResult.None;
            }

            if (input.Key == DialogKey.Tab)
            {
                if (_inputs.IsActive(_searchInput))
                {
                    _inputs.Activate(_locationInput);
                }
                else if (_inputs.IsActive(_locationInput) && _mode == Mode.SaveFile)
                {
                    _inputs.Activate(_nameInput);
                }
                else
                {
                    _inputs.Activate(_searchInput);
                }

                return DialogInputResult.None;
            }

            if (input.Key == DialogKey.Enter)
            {
                HandleEnter(input);
            }
            else if (input.Key is DialogKey.Up or DialogKey.Down || input.ScrollDelta != 0)
            {

                var direction = input.Key == DialogKey.Up || input.Key != DialogKey.Down && input.ScrollDelta < 0 ? -1 : 1;
                BoundedListUi.MoveSelection(ref _cursor, ref _firstRow, direction, RowCount, VISIBLE_ROWS);
            }
            else if (input.Key == DialogKey.Left)
            {
                GoUp();
            }
            else if (input.Key == DialogKey.Right && !IsBusy && _cursor < RowCount && _entries[_cursor].Directory)
            {
                Navigate(_entries[_cursor].Path);
            }
            else if (input.ControlPressed && input.Key == DialogKey.PhysicalA && IsMultiple && !IsBusy && _inputs.IsActive(_searchInput))
            {
                _selectedPaths.UnionWith(_entries.Where(CanSelectEntry).Select(entry => entry.Path));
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

        private void HandleEnter(DialogInput input)
        {
            if (IsBusy)
            {
                return;
            }

            if (IsMultiple && (input.ControlPressed || input.ShiftPressed))
            {
                if (_cursor >= RowCount || !CanSelectEntry(_entries[_cursor]))
                {
                    return;
                }

                Select(_entries[_cursor]);
                return;
            }

            if (_inputs.IsActive(_locationInput))
            {
                GoToLocation();
                return;
            }

            if (_showingRecents && (_mode is Mode.SaveFile or Mode.SaveFiles) && _cursor < RowCount)
            {
                Navigate(_entries[_cursor].Path);
                return;
            }

            if (_inputs.IsActive(_nameInput) || _mode == Mode.SaveFiles || (IsMultiple && _selectedPaths.Count > 0))
            {
                Accept();
                return;
            }

            if (_cursor < RowCount && CanSelectEntry(_entries[_cursor]))
            {
                Select(_entries[_cursor]);
                Accept();
            }
            else if (RowCount == 0 && IsDirectory)
            {
                Accept();
            }
        }

        private bool CanSelectEntry(Entry entry) => entry.Directory == IsDirectory;

        public override Node Draw()
        {
            ApplyResults();
            if (IsCompleted)
            {
                return new SpacerNode();
            }

            var children = new List<Node>
            {
                MainDialogTabUi.BuildSectionHeader(
                    string.IsNullOrWhiteSpace(_request.Title) ? DefaultTitle() : SafeText(_request.Title),
                    MainDialogTabUi.ResultCount(_cursor, RowCount, IsBusy ? "Working…" : "No entries")),
                MainDialogTabUi.BuildStatus($"Requested by: {SafeText(_request.AppId.Length == 0 ? "Unknown application" : _request.AppId)}"),
            };
            if (_overwrite is { } overwrite)
            {
                children.Add(Label($"Replace the existing file '{Path.GetFileName(overwrite)}'?"));
                children.Add(Row(Button("back", "Back", () => _overwrite = null),
                    Button("replace", "Replace", () => CompletePaths([overwrite]))));
                return BuildWindow(children);
            }

            var browser = new List<Node>();
            BuildBrowser(browser);
            children.Add(new BoxNode {
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = new Style { Spacing = 12 },
                Children =
                [
                    BuildPlaces(),
                    new BoxNode
                    {
                        Flex = 1,
                        Direction = Direction.Vertical,
                        HorizontalAlignment = ItemsAlignment.Stretch,
                        Style = Style.Spacer,
                        Children = browser,
                    },
                ],
            });

            if (_error.Length > 0)
            {
                children.Add(MainDialogTabUi.BuildMessage(SafeText(_error)));
            }

            children.Add(new BoxNode(Style.Spacer, ItemsAlignment.End, ItemsAlignment.Center)
            {
                Actions(DefaultAccept(), Accept, CanAccept)
            });
            return BuildWindow(children);
        }

        private void BuildBrowser(List<Node> children)
        {
            children.Add(new BoxNode(height: 46) {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Style = Style.Spacer,
                Children =
                [
                    NavigationButton("up", Icons.FolderUp, GoUp, !IsBusy && (_showingRecents || _folder.Length > 1)),
                    _inputs.Build(_locationInput),
                    NavigationButton("go", Icons.ArrowRight, GoToLocation, !IsBusy),
                    BuildSortDropdown(),
                ],
            });
            children.Add(new BoxNode(height: 46) {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Style = Style.Spacer,
                Children = [_inputs.Build(_searchInput), BuildHiddenSwitch()],
            });

            if (IsBusy || _entries.Length == 0)
            {
                children.Add(MainDialogTabUi.BuildMessage(IsBusy
                    ? "Working…"
                    : _showingRecents && _allEntries.Length == 0
                        ? (RecentFoldersOnly
                            ? "No recent local folders"
                            : "No recent local files")
                        : "No matching entries"));
            }
            else
            {
                children.Add(BoundedListUi.BuildScrollableResults(new BoxNode {
                    Direction = Direction.Vertical,
                    HorizontalAlignment = ItemsAlignment.Stretch,
                    Style = Style.Spacer,
                    Children = _entries.VisibleItems(_firstRow, VISIBLE_ROWS)
                        .Select(item => BuildEntry(item.Item, item.Index)).ToArray(),
                }, _firstRow, RowCount, VISIBLE_ROWS, first => _firstRow = first, _scrollbar));
            }

            if (_mode == Mode.SaveFile)
            {
                children.Add(_inputs.Build(_nameInput));
            }
            else if (_mode == Mode.SaveFiles)
            {
                children.Add(Label($"Choose the destination folder for {_files.Length} file(s)."));
            }
            else if (IsMultiple)
            {
                children.Add(Row(Label($"{_selectedPaths.Count} selected"),
                    Button("clear", "Clear selection", ClearSelection, !IsBusy && _selectedPaths.Count > 0)));
            }
        }

        private DropdownNode BuildSortDropdown()
        {
            var theme = ThemeManager.Current;
            if (_sortDropdown is null || !ReferenceEquals(_sortTheme, theme))
            {
                _sortTheme = theme;
                _sortDropdown = new DropdownNode(152, SortOptions, (int)_sortOrder, Icons.ChevronDown, Icons.Check, index =>
                {
                    _sortOrder = (SortOrder)index;
                    FilterEntries();
                });
            }

            return _sortDropdown;
        }

        private BoxNode BuildPlaces()
        {
            var buttons = new List<Node>
            {
                new TextNode("Places"),
                PlaceButton("recent", "Recents", Icons.FolderClock, BrowseRecents, _showingRecents),
            };

            var firstFolder = 0;
            if (_places.Length > 0 && _places[0].Type == FileChooserPlaces.Kind.Home)
            {
                buttons.Add(BuildPlace(_places[0], 1));
                firstFolder = 1;
            }

            if (_places.Length > firstFolder)
            {
                buttons.Add(ModulesCommon.BuildDivider(ThemeManager.Current.Border.Color, height: 1));
                for (var index = firstFolder; index < _places.Length; index++)
                {
                    buttons.Add(BuildPlace(_places[index], index + 1));
                }
            }

            if (_bookmarks.Length > 0)
            {
                buttons.Add(ModulesCommon.BuildDivider(ThemeManager.Current.Border.Color, height: 1));
                buttons.Add(BoundedListUi.BuildList(_bookmarks, (place, index) => BuildPlace(place, _places.Length + index + 1),
                    _firstBookmark, VISIBLE_BOOKMARKS, first => _firstBookmark = first, _placesScrollbar));
            }
            return new BoxNode(190) {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = Style.Spacer,
                Children = buttons,
            };
        }

        private BoxNode BuildPlace(FileChooserPlaces.Place place, int number) => PlaceButton("place:" + place.Path,
            SafeText(place.Label), PlaceIcon(place.Type), () => Navigate(place.Path), !_showingRecents && place.Path == _folder,
            number <= 10 ? number % 10 : null);

        private static SvgAsset PlaceIcon(FileChooserPlaces.Kind kind) => kind switch {
            FileChooserPlaces.Kind.Home => Icons.House,
            FileChooserPlaces.Kind.Bookmark => Icons.FolderBookmark,
            FileChooserPlaces.Kind.Desktop => Icons.Monitor,
            FileChooserPlaces.Kind.Documents => Icons.FileText,
            FileChooserPlaces.Kind.Downloads => Icons.FolderDown,
            FileChooserPlaces.Kind.Music => Icons.Headphones,
            FileChooserPlaces.Kind.Pictures => Icons.Images,
            FileChooserPlaces.Kind.Videos => Icons.Film,
            _ => Icons.Folder,
        };

        private BoxNode PlaceButton(string key, string label, SvgAsset icon, Action action, bool active, int? number = null)
        {
            var theme = ThemeManager.Current;
            return ActionButton.Build(_navigationButtons, key, null, action, isEnabled: !IsBusy,
                style: ActionButton.ButtonStyle.Default with {
                    Background = active ? theme.Active : theme.Panel,
                    HorizontalAlignment = ItemsAlignment.Start,
                },
                content:
                [
                    number is { } shortcut ? ModulesCommon.BuildBadge(shortcut.ToString(), theme.Border.Color, active ? theme.Active : theme.Panel) : null,
                    new ImageNode(icon, 16, 16, theme.Text),
                    new TextNode(label, wrapping: TextWrapping.Ellipsis, maxLines: 1),
                ]);
        }


        private BoxNode NavigationButton(string key, SvgAsset icon, Action action, bool enabled) =>
            ActionButton.Build(_navigationButtons, key, null, action, icon, enabled);

        private BoxNode BuildHiddenSwitch()
        {
            var enabled = !IsBusy && _folder.Length > 0;
            return new BoxNode(height: 46) {
                Flex = 0,
                VerticalAlignment = ItemsAlignment.Center,
                Style = Style.Spacer,
                Opacity = enabled ? 1 : 0.5f,
                OnClick = enabled ? ToggleHidden : null,
                Children =
                [
                    new TextNode("Hidden files"),
                    new SwitchNode(_showHidden, _hiddenAnimation)
                    {
                        OffTrackColor = ThemeManager.Current.Text.MutedColor,
                        OnTrackColor = ThemeManager.Current.Active,
                        KnobColor = ThemeManager.Current.Text,
                    },
                ],
            };
        }

        private void ToggleHidden()
        {
            _showHidden = !_showHidden;
            if (_showingRecents)
            {
                BrowseRecents();
            }
            else
            {
                Navigate(_folder);
            }
        }

        private void ClearSelection()
        {
            _selectedPaths.Clear();
        }

        private static BoxNode BuildWindow(ICollection<Node> children) => new(POPUP_WIDTH) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 8 },
            Children = children,
        };

        private Node BuildEntry(Entry entry, int index)
        {
            var focused = index == _cursor;
            var selected = focused || _selectedPaths.Contains(entry.Path);
            var state = _rowStates[index % VISIBLE_ROWS].UpdateColor(focused ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
            var theme = ThemeManager.Current;
            var border = theme.Border.Width;
            return new BoxNode(height: _showingRecents ? 60 : 48) {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                OnClick = () => ActivateEntry(entry, index),
                IsHoveredThrough = state.Hovered,
                LayoutBorderWidth = new Insets(border),
                Style = ModulesCommon.ModuleStyle(state.Background) with {
                    BorderRadius = 8,
                    BorderWidth = focused ? border : 0,
                    Padding = new Insets(16, 0),
                    Spacing = 0,
                },
                OptionalChildren =
                [
                    BuildEntryContext(entry, index),
                    entry.Directory ? null : BuildEntryMetadata(FormatSize(entry.Size), selected),
                    BuildEntryMetadata(entry.Modified?.ToLocalTime().ToString("g") ?? "—", selected, flex: 3),
                ],
            };
        }

        private BoxNode BuildEntryContext(Entry entry, int index) => new() {
            Flex = entry.Directory ? 9 : 7,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 14 },
            OptionalChildren =
            [
                BuildEntryIcon(entry),
                BuildEntryLabel(entry),
                _selectedPaths.Contains(entry.Path) ? new ImageNode(Icons.Check, 20, 20, ThemeManager.Current.Text) : null,
                entry.Directory && IsDirectory && IsMultiple
                    ? Button("browse", "Browse", () => Navigate(entry.Path), row: index)
                    : null,
            ],
        };

        private static BoxNode BuildEntryMetadata(string value, bool selected, int flex = 2) => new() {
            Flex = flex,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Style = new Style { Padding = new Insets(0, 0, 0, 12) },
            Children = [new TextNode(value, color: selected
                ? ThemeManager.Current.Text.Color
                : ThemeManager.Current.Text.MutedColor,
                wrapping: TextWrapping.Ellipsis, maxLines: 1)],
        };

        private static string FormatSize(long? size)
        {
            if (size is not { } bytes)
            {
                return "—";
            }

            var amount = (double)bytes;
            var unit = 0;
            while (amount >= 1024 && unit < SizeUnits.Length - 1)
            {
                amount /= 1024;
                unit++;
            }

            return $"{amount:0.#} {SizeUnits[unit]}";
        }

        private Node BuildEntryLabel(Entry entry)
        {
            var title = new TextNode(SafeText(Path.GetFileName(entry.Path)), wrapping: TextWrapping.Ellipsis, maxLines: 1);
            if (!_showingRecents)
            {
                return title;
            }

            return new BoxNode(new Style { Spacing = 2 }) {
                Direction = Direction.Vertical,
                Flex = 1,
                Children =
                [
                    title,
                    new TextNode(SafeText(Path.GetDirectoryName(entry.Path) ?? ""), ThemeManager.Current.Text.SmallSize,
                        ThemeManager.Current.Text.MutedColor, maxLines: 1),
                ],
            };
        }

        private Node BuildEntryIcon(Entry entry)
        {
            if (entry.Directory)
            {
                return new ImageNode(Icons.Folder, ENTRY_ICON_SIZE, ENTRY_ICON_SIZE, ThemeManager.Current.Text);
            }

            var preview = _thumbnails.Get(entry.Path);
            var thumbnail = preview.Image is { } image ? BuildThumbnail(image) : null;
            return (Node?)thumbnail ?? new ImageNode(FileTypeIcon(preview.ContentType),
                ENTRY_ICON_SIZE, ENTRY_ICON_SIZE, ThemeManager.Current.Text);
        }

        private static BoxNode? BuildThumbnail(EncodedImageData image)
        {
            // Both preview encoders emit PNG, whose IHDR stores the dimensions before the pixel data.
            var header = image.Bytes.Span;
            if (header.Length < 24 || !header[12..16].SequenceEqual("IHDR"u8))
            {
                return null;
            }

            var width = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
            var height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            var scale = (float)ENTRY_ICON_SIZE / Math.Max(width, height);
            return new BoxNode(ENTRY_ICON_SIZE, ENTRY_ICON_SIZE) {
                Flex = 0,
                HorizontalAlignment = ItemsAlignment.Center,
                VerticalAlignment = ItemsAlignment.Center,
                Children = [new ImageNode(image, Math.Max(1, (int)MathF.Round(width * scale)),
                    Math.Max(1, (int)MathF.Round(height * scale)))],
            };
        }

        private static SvgAsset FileTypeIcon(string? contentType) => contentType switch {
            "text/csv" or "text/tab-separated-values" or "application/vnd.ms-excel" or
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" or
                "application/vnd.oasis.opendocument.spreadsheet" => Icons.FileSpreadsheet,
            "text/x-python" or "text/x-c" or "text/x-c++" or "text/x-shellscript" or "text/javascript" or
                "application/javascript" or "application/json" or "application/xml" => Icons.FileCode,
            "application/pdf" or "application/msword" or "application/vnd.oasis.opendocument.text" or
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => Icons.FileText,
            "application/zip" or "application/gzip" or "application/x-tar" or "application/x-7z-compressed" or
                "application/vnd.rar" or "application/x-xz" or "application/x-bzip" => Icons.FileArchive,
            "application/x-executable" or "application/x-pie-executable" or "application/x-desktop" => Icons.Application,
            string type when type.StartsWith("image/", StringComparison.Ordinal) => Icons.FileImage,
            string type when type.StartsWith("video/", StringComparison.Ordinal) => Icons.Film,
            string type when type.StartsWith("audio/", StringComparison.Ordinal) => Icons.Headphones,
            string type when type.StartsWith("text/", StringComparison.Ordinal) => Icons.FileText,
            _ => Icons.File,
        };

        private void ActivateEntry(Entry entry, int index)
        {
            _cursor = index;
            if (entry.Directory && !(IsDirectory && IsMultiple))
            {
                Navigate(entry.Path);
                return;
            }

            Select(entry);
            if (_mode == Mode.OpenFile && !IsMultiple)
            {
                Accept();
            }
        }

        private void GoToLocation() => Navigate(_locationInput.Value);

        private void GoUp()
        {
            if (!IsBusy && _showingRecents)
            {
                Navigate(_folder.Length > 0 ? _folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            }
            else if (!IsBusy && Path.GetDirectoryName(_folder) is { } parent)
            {
                Navigate(parent);
            }
        }

        private void FilterEntries()
        {
            var query = _searchInput.Value.Trim();
            var entries = query.Length == 0 ? _allEntries.AsEnumerable() : _allEntries.Where(entry =>
                Path.GetFileName(entry.Path).Contains(query, StringComparison.OrdinalIgnoreCase));
            _entries = [.. SortEntries(entries)];
            _cursor = _firstRow = 0;
            _scrollbar.Reset();
        }

        private IEnumerable<Entry> SortEntries(IEnumerable<Entry> entries)
        {
            if (_sortOrder == SortOrder.Default || _showingRecents && _sortOrder == SortOrder.Newest)
            {
                return entries;
            }

            if (_showingRecents && _sortOrder == SortOrder.Oldest)
            {
                return entries.Reverse();
            }

            var foldersFirst = entries.OrderByDescending(entry => entry.Directory);
            return _sortOrder switch {
                SortOrder.NameAscending => foldersFirst.ThenBy(entry => Path.GetFileName(entry.Path), StringComparer.OrdinalIgnoreCase),
                SortOrder.NameDescending => foldersFirst.ThenByDescending(entry => Path.GetFileName(entry.Path), StringComparer.OrdinalIgnoreCase),
                SortOrder.Newest => foldersFirst.ThenByDescending(entry => entry.Modified),
                SortOrder.Oldest => foldersFirst.ThenBy(entry => entry.Modified),
                _ => entries,
            };
        }

        private void Navigate(string location)
        {
            if (IsBusy || IsCompleted)
            {
                return;
            }

            _inputs.Activate(_searchInput);
            _error = "";
            var baseFolder = _folder.Length > 0 ? _folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var showHidden = _showHidden;
            _loading = Task.Run(() => ReadFolder(location, baseFolder, showHidden, IsDirectory, cancellationToken), cancellationToken);
        }

        private void BrowseRecents()
        {
            if (IsBusy || IsCompleted)
            {
                return;
            }

            _inputs.Activate(_searchInput);
            _error = "";
            var showHidden = _showHidden;
            var folder = _folder;
            var foldersOnly = RecentFoldersOnly;
            _loading = Task.Run(() =>
            {
                try
                {
                    var paths = FileChooserPlaces.ReadRecents(foldersOnly, showHidden, cancellationToken);
                    var entries = new List<Entry>(paths.Length);
                    foreach (var path in paths)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        FileSystemInfo info = foldersOnly ? new DirectoryInfo(path) : new FileInfo(path);
                        entries.Add(ReadEntry(info, foldersOnly));
                    }

                    return new Listing(folder, [.. entries], Recent: true);
                }
                catch (Exception exception) when (IsPathError(exception) || exception is XmlException)
                {
                    AppLogger.Warning(nameof(FileChooserPopup), "Could not read the desktop recent history", exception);
                    return new Listing(folder, [], "Could not read recent entries.");
                }
            }, cancellationToken);
        }

        private void Select(Entry entry)
        {
            _inputs.Activate(_searchInput);
            if (_mode == Mode.SaveFile)
            {
                _inputs.SetValue(_nameInput, Path.GetFileName(entry.Path));
                _inputs.Activate(_nameInput);
            }
            else if (IsMultiple && !_selectedPaths.Add(entry.Path))
            {
                _selectedPaths.Remove(entry.Path);
            }
            else if (!IsMultiple)
            {
                _selectedPaths.Clear();
                _selectedPaths.Add(entry.Path);
            }
        }

        private void Accept()
        {
            if (!CanAccept || IsCompleted)
            {
                return;
            }

            _error = "";
            var folder = _folder;
            var name = _nameInput.Value;
            var paths = _selectedPaths.Order(StringComparer.Ordinal).ToArray();
            _checking = Task.Run(() => CheckSelection(folder, name, paths), cancellationToken);
        }

        private void ApplyResults()
        {
            if (_loadingPlaces is { IsCompleted: true } loadingPlaces)
            {
                _loadingPlaces = null;
                if (loadingPlaces.IsCompletedSuccessfully)
                {
                    _places = loadingPlaces.Result.Where(place => place.Type != FileChooserPlaces.Kind.Bookmark).ToArray();
                    _bookmarks = loadingPlaces.Result.Where(place => place.Type == FileChooserPlaces.Kind.Bookmark).ToArray();
                }
                else if (loadingPlaces.Exception is { } exception)
                {
                    AppLogger.Warning(nameof(FileChooserPopup), "Could not load quick-access folders", exception);
                }
            }

            if (_loading is { IsCompleted: true } loading)
            {
                _loading = null;
                if (loading.IsCompletedSuccessfully && !IsCompleted)
                {
                    var result = loading.Result;
                    _error = result.Error;
                    if (result.Error.Length == 0)
                    {
                        if (_showingRecents != result.Recent || !string.Equals(_folder, result.Folder, StringComparison.Ordinal))
                        {
                            _inputs.SetValue(_searchInput, "");
                        }

                        _showingRecents = result.Recent;
                        _folder = result.Folder;
                        _inputs.SetValue(_locationInput, result.Recent ? "" : result.Folder);
                        _allEntries = result.Entries;
                        FilterEntries();
                        if (!IsMultiple)
                        {
                            _selectedPaths.Clear();
                        }
                    }
                }
            }

            if (_checking is { IsCompletedSuccessfully: true } checking && !IsCompleted)
            {
                _checking = null;
                var result = checking.Result;
                _error = result.Error;
                _overwrite = result.Overwrite;
                if (_error.Length == 0 && _overwrite is null)
                {
                    CompletePaths(result.Values);
                }
            }
        }

        private Selection CheckSelection(string folder, string name, string[] paths)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_mode == Mode.OpenFile)
                {
                    if (IsDirectory && paths.Length == 0)
                    {
                        paths = [folder];
                    }

                    return paths.All(path => IsDirectory == IsExistingDirectory(path))
                        ? new Selection(paths) : new Selection([], "The selected entry has changed. Choose it again.");
                }

                if (!IsExistingDirectory(folder))
                {
                    return new Selection([], "Choose an existing destination folder.");
                }

                if (_mode == Mode.SaveFile)
                {
                    if (!IsFileName(name))
                    {
                        return new Selection([], "Enter a filename, not a path.");
                    }

                    var path = Path.Combine(folder, name);
                    var attributes = ReadAttributes(path);
                    if (attributes is null)
                    {
                        return new Selection([path]);
                    }

                    return attributes.Value.HasFlag(FileAttributes.Directory)
                        ? new Selection([], "A folder already has that name.") : new Selection([], Overwrite: path);
                }

                var reserved = new HashSet<string>(StringComparer.Ordinal);
                var destinations = new string[_files.Length];
                for (var index = 0; index < _files.Length; index++)
                {
                    var file = _files[index];
                    var path = Path.Combine(folder, file);
                    for (var suffix = 1; reserved.Contains(path) || ReadAttributes(path) is not null; suffix++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)} ({suffix}){Path.GetExtension(file)}");
                    }

                    reserved.Add(path);
                    destinations[index] = path;
                }

                return new Selection(destinations);
            }
            catch (Exception exception) when (IsPathError(exception))
            {
                AppLogger.Warning(nameof(FileChooserPopup), "Could not validate the portal file selection", exception);
                return new Selection([], "Could not access the selected files or folder.");
            }
        }

        private void CompletePaths(string[] paths) =>
            Complete(new PortalResponse(0, paths.Select(path => new UriBuilder(Uri.UriSchemeFile, "") { Path = path.Replace("%", "%25", StringComparison.Ordinal) }.Uri.AbsoluteUri).ToArray()));

        private static Listing ReadFolder(string location, string baseFolder, bool showHidden, bool directoriesOnly,
            CancellationToken cancellationToken)
        {
            try
            {
                if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    if (uri.Host.Length > 0 && !uri.IsLoopback)
                    {
                        return new Listing("", [], "Only local folders are supported.");
                    }

                    location = uri.LocalPath;
                }

                var folder = Path.GetFullPath(location, Path.IsPathRooted(baseFolder) ? baseFolder : "/");
                var entries = new List<Entry>();
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var directory = (entry.Attributes & FileAttributes.Directory) != 0;
                    if ((showHidden || !entry.Name.StartsWith('.')) && (!directoriesOnly || directory))
                    {
                        entries.Add(ReadEntry(entry, directory));
                    }
                }

                return new Listing(folder, entries.OrderByDescending(entry => entry.Directory)
                    .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Path, StringComparer.Ordinal).ToArray());
            }
            catch (Exception exception) when (IsPathError(exception))
            {
                AppLogger.Warning(nameof(FileChooserPopup), "Could not read the portal folder", exception);
                return new Listing("", [], "Could not open that folder. Check its location and permissions.");
            }
        }

        private static Entry ReadEntry(FileSystemInfo info, bool directory)
        {
            try
            {
                var modified = info.LastWriteTimeUtc;
                var size = !directory && info is FileInfo file ? (long?)file.Length : null;
                return new Entry(info.FullName, directory, modified, size);
            }
            catch (Exception exception) when (IsPathError(exception))
            {
                AppLogger.Warning(nameof(FileChooserPopup), "Could not read file chooser entry metadata", exception);
                return new Entry(info.FullName, directory);
            }
        }

        private static FileAttributes? ReadAttributes(string path)
        {
            try
            {
                return File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        private static bool IsExistingDirectory(string path) => (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        private static bool IsFileName(string name) => name.Length > 0 && name is not ("." or "..") &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        private static bool IsPathError(Exception exception) => exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        private string DefaultTitle() => _mode switch {
            Mode.OpenFile when IsDirectory => "Choose a folder",
            Mode.OpenFile => "Open file",
            Mode.SaveFile => "Save file",
            Mode.SaveFiles => "Save files",
            _ => "Choose a file",
        };

        private string DefaultAccept() => _mode switch {
            Mode.SaveFile or Mode.SaveFiles => "Save",
            Mode.OpenFile when !IsDirectory => "Open",

            _ => "Select",
        };

        private static Mode ParseMode(string operation) => operation.ToLowerInvariant() switch {
            "openfile" or "open-file" => Mode.OpenFile,
            "savefile" or "save-file" => Mode.SaveFile,
            "savefiles" or "save-files" => Mode.SaveFiles,
            _ => Mode.Unknown,
        };
    }

    private readonly DialogService _dialogs;
    private readonly ClipboardHistoryService _clipboard;

    internal FileChooserPopup(DialogService dialogs, ClipboardHistoryService clipboard)
    {
        _dialogs = dialogs;
        _clipboard = clipboard;
    }

    internal void ShowInDialog(PortalRequest request, Action<PortalResponse> completed)
    {
        var window = new Window(request, _clipboard, CancellationToken.None);
        _dialogs.OpenChild(window, () => completed(window.Response));
    }

    public Task<PortalResponse> ShowAsync(PortalRequest request, CancellationToken cancellationToken) =>
        new Window(request, _clipboard, cancellationToken).PresentAsync(_dialogs, cancellationToken);
}
