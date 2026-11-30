using System.Buffers.Binary;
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

        private sealed record Entry(string Path, bool Directory);
        private sealed record Listing(string Folder, Entry[] Entries, string Error = "");
        private sealed record Selection(string[] Values, string Error = "", string? Overwrite = null);

        private const int ENTRY_ICON_SIZE = 32;

        private readonly HashSet<string> _selectedPaths = new(StringComparer.Ordinal);
        private readonly ScrollbarNode.DragState _scrollbar = new();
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
        private Task<Listing>? _loading;
        private Task<Selection>? _checking;
        private Entry[] _allEntries = [];
        private Entry[] _entries = [];
        private string _folder = "";
        private string _error = "";
        private string? _overwrite;
        private int _firstRow;
        private int _cursor;
        private int _selectionAnchor = -1;
        private bool _showHidden;

        public Window(PortalRequest request, ClipboardHistoryService clipboard, CancellationToken cancellationToken) : base(request)
        {
            this.cancellationToken = cancellationToken;
            _mode = ParseMode(_request.Operation);
            _files = [.. _request.Files];
            _inputs = new TextInputCoordinator(clipboard);
            _searchInput = _inputs.Create("", "", "Search this folder…", 4096, _ => FilterEntries(), alwaysActive: true);
            _locationInput = _inputs.Create("", "", "Folder path", 4096, pasteReplacesValue: true);
            _nameInput = _inputs.Create("File name", _request.CurrentName, "Enter a file name", 4096, pasteReplacesValue: true);
        }

        private bool IsDirectory => _mode == Mode.SaveFiles || (_mode == Mode.OpenFile && _request.Directory);
        private bool IsMultiple => _mode == Mode.OpenFile && _request.Multiple;
        private int RowCount => _entries.Length;
        private bool IsBusy => _loading is not null || _checking is not null;
        private bool CanAccept => !IsBusy && (_mode switch {
            Mode.OpenFile => _selectedPaths.Count > 0 || (IsDirectory && _folder.Length > 0),
            Mode.SaveFile => _folder.Length > 0 && _nameInput.Value.Length > 0,
            Mode.SaveFiles => _folder.Length > 0 && _files.Length > 0,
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
                if (IsMultiple && input.ShiftPressed && _selectionAnchor < 0)
                {
                    _selectionAnchor = _cursor;
                }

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
                _selectionAnchor = _cursor;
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

                if (input.ShiftPressed && _selectionAnchor >= 0)
                {
                    var first = Math.Min(_selectionAnchor, _cursor);
                    var last = Math.Max(_selectionAnchor, _cursor);
                    for (var index = first; index <= last; index++)
                    {
                        if (CanSelectEntry(_entries[index]))
                        {
                            _selectedPaths.Add(_entries[index].Path);
                        }
                    }
                }
                else
                {
                    Select(_entries[_cursor]);
                    _selectionAnchor = _cursor;
                }

                return;
            }

            if (_inputs.IsActive(_locationInput))
            {
                GoToLocation();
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

            BuildBrowser(children);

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
            children.Add(new BoxNode(height: 46)
            {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Style = new Style { Spacing = 8 },
                Children =
                [
                    NavigationButton("up", Icons.FolderUp, GoUp, !IsBusy && _folder.Length > 1),
                    NavigationButton("home", Icons.House,
                        () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), !IsBusy),
                    _inputs.Build(_locationInput),
                    NavigationButton("go", Icons.ArrowRight, GoToLocation, !IsBusy),
                ],
            });
            children.Add(new BoxNode(height: 46)
            {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Style = new Style { Spacing = 8 },
                Children = [_inputs.Build(_searchInput), BuildHiddenSwitch()],
            });

            if (IsBusy || _entries.Length == 0)
            {
                children.Add(MainDialogTabUi.BuildMessage(IsBusy ? "Working…" : "No matching entries"));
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

        private BoxNode NavigationButton(string key, SvgAsset icon, Action action, bool enabled) =>
            ActionButton.Build(_navigationButtons, key, null, action, icon, enabled);

        private BoxNode BuildHiddenSwitch()
        {
            var enabled = !IsBusy && _folder.Length > 0;
            return new BoxNode(height: 46)
            {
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
            Navigate(_folder);
        }

        private void ClearSelection()
        {
            _selectedPaths.Clear();
            _selectionAnchor = -1;
        }

        private static BoxNode BuildWindow(ICollection<Node> children) => new(900) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle() with { Padding = 24, Spacing = 8 },
            Children = children,
        };

        private Node BuildEntry(Entry entry, int index)
        {
            var focused = index == _cursor;
            var state = _rowStates[index % VISIBLE_ROWS].UpdateColor(focused ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
            return new BoxNode(height: 48) {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                OnClick = () => ActivateEntry(entry, index),
                IsHoveredThrough = state.Hovered,
                Style = ModulesCommon.ModuleStyle(state.Background) with {
                    BorderRadius = 8,
                    BorderWidth = focused ? ThemeManager.Current.Border.Width : 0,
                    Padding = new Insets(16, 8),
                    Spacing = 14,
                },
                Children =
                [
                    BuildEntryIcon(entry),
                    new TextNode(SafeText(Path.GetFileName(entry.Path)), maxLines: 1),
                    ..(_selectedPaths.Contains(entry.Path)
                        ? new Node[] { new ImageNode(Icons.Check, 20, 20, ThemeManager.Current.Text) }
                        : []),
                    ..(entry.Directory && IsDirectory && IsMultiple
                        ? new[] { Button("browse", "Browse", () => Navigate(entry.Path), row: index) }
                        : []),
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
            return new BoxNode(ENTRY_ICON_SIZE, ENTRY_ICON_SIZE)
            {
                Flex = 0,
                HorizontalAlignment = ItemsAlignment.Center,
                VerticalAlignment = ItemsAlignment.Center,
                Children = [new ImageNode(image, Math.Max(1, (int)MathF.Round(width * scale)),
                    Math.Max(1, (int)MathF.Round(height * scale)))],
            };
        }

        private static SvgAsset FileTypeIcon(string? contentType) => contentType switch
        {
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
            _selectionAnchor = index;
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
            if (!IsBusy && Path.GetDirectoryName(_folder) is { } parent)
            {
                Navigate(parent);
            }
        }

        private void FilterEntries()
        {
            var query = _searchInput.Value.Trim();
            _entries = query.Length == 0 ? _allEntries : _allEntries.Where(entry =>
                Path.GetFileName(entry.Path).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            _cursor = _firstRow = 0;
            _selectionAnchor = -1;
            _scrollbar.Reset();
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
            if (_loading is { IsCompleted: true } loading)
            {
                _loading = null;
                if (loading.IsCompletedSuccessfully && !IsCompleted)
                {
                    var result = loading.Result;
                    _error = result.Error;
                    if (result.Error.Length == 0)
                    {
                        if (!string.Equals(_folder, result.Folder, StringComparison.Ordinal))
                        {
                            _inputs.SetValue(_searchInput, "");
                        }

                        _folder = result.Folder;
                        _inputs.SetValue(_locationInput, result.Folder);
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
                        entries.Add(new Entry(entry.FullName, directory));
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
