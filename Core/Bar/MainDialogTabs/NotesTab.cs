using System.Globalization;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Native.Interop.Authorization;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed partial class NotesTab(HistoryStore history, TextInputCoordinator inputs, DesktopAuthorization? authorization) : IMainDialogTab, ILockable
{
    private enum View
    {
        List,
        Editor,
        Tags,
    }

    private enum Confirmation
    {
        None,
        Discard,
        Delete,
    }

    private const string PRIVATE_TAG = "Private";
    private const string ARCHIVED_TAG = "Archived";
    private const string DEFAULT_TAG_COLOR = "#6E9FE8";
    private const int VISIBLE_NOTES = 6;

    private static readonly StringComparer TagComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, ActionButton> _buttons = new();
    private readonly ScrollbarNode.DragState _listDrag = new();
    private readonly RowActions _rows = new();
    private readonly TextInputCoordinator.Input _search = inputs.Create(
        "", "", "Search notes and tags...", 512, transform: SingleLine, alwaysActive: true);
    private readonly TextInputCoordinator.Input _body = inputs.Create("", "", "", int.MaxValue);
    private readonly TextInputCoordinator.Input _tagName = inputs.Create("Tag name", "", "e.g. Work", 64, transform: SingleLine);
    private readonly TextInputCoordinator.Input _tagColor = inputs.Create("Color · #RRGGBB", DEFAULT_TAG_COLOR, "#RRGGBB", 7,
        transform: SingleLine, pasteReplacesValue: true);
    private readonly HashSet<string> _draftTags = new(TagComparer);
    private readonly Ref<float> _privateAnimation = new(0);
    private readonly Ref<float> _archiveAnimation = new(0);

    private long _loadedVersion = -1;
    private Note[] _notes = [];
    private Note[] _visibleNotes = [];
    private NoteTag[] _tags = [];
    private string[] _filterTags = [];
    private View _view;
    private Confirmation _confirmation;
    private Note? _original;
    private string _afterCaret = "";
    private string? _filter;
    private string? _editingTag;
    private bool _showArchived;
    private bool _showPrivate;
    private Task<bool>? _verification;
    private bool _privateDraftLocked;
    private int _selected;
    private int _first;
    private string _status = "";
    private DropdownNode? _filterMenu;
    private ColorInputNode? _colorPicker;
    private ScrollableTextNode? _editorViewport;

    public string Id => "notes";
    public string Title => "Notes";
    public SvgAsset Icon => Icons.Notes;
    public bool HandleScroll => false;

    private string DraftText => _body.Value + _afterCaret;
    private bool IsDirty => DraftText != (_original?.Text ?? "") || !_draftTags.SetEquals(_original?.Tags ?? []);

    public void Activate()
    {
        if (_privateDraftLocked)
        {
            RequestPrivate();
            return;
        }

        Refresh();
        if (_view == View.List)
        {
            FocusSearch();
        }
        else if (_view == View.Editor && _confirmation == Confirmation.None)
        {
            inputs.Activate(_body);
        }
    }

    public void Lock()
    {
        _verification = null;
        _showPrivate = false;
        _loadedVersion = -1;
        _notes = [];
        _visibleNotes = [];
        _rows.Reset();

        if (_view == View.Editor && (_draftTags.Contains(PRIVATE_TAG) || (_original is not null && HasTag(_original, PRIVATE_TAG))))
        {
            _confirmation = Confirmation.None;
            _privateDraftLocked = IsDirty;
            inputs.Deactivate();
            if (!_privateDraftLocked)
            {
                ShowList();
                inputs.Deactivate();
            }
        }
    }

    private void RequestPrivate()
    {
        _verification ??= authorization?.VerifySessionAsync("Show private notes in HyprNetShell?", CancellationToken.None)
            ?? Task.FromResult(false);
    }

    public bool HandleKey(DialogKey key)
    {
        if (_view != View.Editor || !inputs.IsActive(_body))
        {
            return false;
        }

        switch (key)
        {
            case DialogKey.Enter:
                inputs.HandleTextInput("\n");
                return true;
            // The coordinator types, pastes and backspaces at the end of the prefix.
            case DialogKey.Left:
                var prefix = MainDialogTabUi.RemoveLastTextElement(_body.Value);
                _afterCaret = _body.Value[prefix.Length..] + _afterCaret;
                _body.Value = prefix;
                return true;
            case DialogKey.Right:
                if (_afterCaret.Length > 0)
                {
                    var length = StringInfo.GetNextTextElementLength(_afterCaret.AsSpan());
                    _body.Value += _afterCaret[..length];
                    _afterCaret = _afterCaret[length..];
                }

                return true;
            default:
                return false;
        }
    }

    public bool HandleEscape()
    {
        if (_privateDraftLocked)
        {
            return false;
        }

        if (_view == View.List && _search.Value.Length > 0)
        {
            inputs.SetValue(_search, "", notify: true);
            return true;
        }
        if (_view == View.Tags && _colorPicker is { IsOpen: true })
        {
            _colorPicker.Close();
            return true;
        }

        if (_confirmation != Confirmation.None)
        {
            _confirmation = Confirmation.None;
            return true;
        }

        if (_view == View.Editor)
        {
            CancelEditor();
            return true;
        }

        if (_view == View.Tags)
        {
            ShowList();
            return true;
        }

        return false;
    }

    public void MoveSelection(SelectionDirection direction)
    {
        if (_view == View.List)
        {
            _rows.Move(direction, ref _selected, ref _first, _visibleNotes.Length, NoteActions, VISIBLE_NOTES);
        }
    }

    public void ActivateSelection()
    {
        if (_confirmation == Confirmation.Delete)
        {
            DeleteNote();
        }
        else if (_view == View.List && _selected < _visibleNotes.Length && !_rows.TryActivate(_selected, NoteActions(_selected)))
        {
            OpenEditor(_visibleNotes[_selected]);
        }
    }

    public Node Draw()
    {
        if (_verification is { IsCompletedSuccessfully: true } attempt)
        {
            _verification = null;
            _showPrivate = attempt.Result;
            _loadedVersion = -1;
            _status = _showPrivate ? "" : "Private notes remain locked.";
            if (_showPrivate && _privateDraftLocked)
            {
                _privateDraftLocked = false;
                inputs.Activate(_body);
            }
        }

        if (_privateDraftLocked)
        {
            return Column(Quiet("Private draft locked."), Button("resume", "Unlock draft", RequestPrivate), Status());
        }

        Refresh();
        return _view switch {
            View.Editor => BuildEditor(),
            View.Tags => BuildTagManager(),
            _ => BuildList(),
        };
    }

    private void Refresh()
    {
        var version = history.NotesVersion;
        if (_loadedVersion == version)
        {
            return;
        }

        _notes = history.ReadNotes(includePrivate: _showPrivate);
        var tags = history.ReadTags().OrderBy(tag => tag.Name, TagComparer).ToArray();
        if (!_tags.SequenceEqual(tags))
        {
            _tags = tags;
            _filterTags = [.. tags.Select(tag => tag.Name).Where(name => !IsSpecialTag(name))];
            _filterMenu = null;
            if (_filter is not null && !_filterTags.Contains(_filter, TagComparer))
            {
                _filter = null;
            }
        }

        _loadedVersion = version;
        ApplyFilter();
    }

    private void FocusSearch()
    {
        inputs.Configure(_search, _ =>
        {
            _status = "";
            ApplyFilter(reset: true);
        });
        inputs.Activate(_search);
    }

    private void ApplyFilter(bool reset = false)
    {
        var selectedId = !reset && _selected < _visibleNotes.Length ? _visibleNotes[_selected].Id : (long?)null;
        var terms = _search.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _visibleNotes = _notes.Where(note => (_showArchived || !HasTag(note, ARCHIVED_TAG)) &&
            (_filter is null || HasTag(note, _filter)) &&
            terms.All(term => note.Text.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                note.Tags.Any(tag => tag.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
        var index = Array.FindIndex(_visibleNotes, note => note.Id == selectedId);
        _selected = Math.Max(0, index);
        if (reset || index < 0)
        {
            _rows.Reset();
            _first = 0;
        }

        BoundedListUi.Normalize(ref _selected, ref _first, _visibleNotes.Length, VISIBLE_NOTES);
    }

    private RowAction[] NoteActions(int index)
    {
        var note = _visibleNotes[index];
        return
        [
            RowAction.Pin(note.IsPinned, () =>
            {
                _selected = index;
                _status = history.SetNotePinned(note.Id, !note.IsPinned) ? "" : "Could not change the note pin.";
                _rows.Reset();
                Refresh();
            }),
            new RowAction(Icons.Delete, () =>
            {
                _selected = index;
                OpenEditor(note);
                RequestConfirmation(Confirmation.Delete);
            }),
        ];
    }

    private void OpenEditor(Note? note)
    {
        _rows.Reset();
        _view = View.Editor;
        _original = note;
        _draftTags.Clear();
        _draftTags.UnionWith(note?.Tags ?? []);
        _body.Value = note?.Text ?? "";
        _afterCaret = "";
        _editorViewport = null;
        _confirmation = Confirmation.None;
        _status = "";
        inputs.Activate(_body);
    }

    private void CancelEditor()
    {
        if (IsDirty)
        {
            RequestConfirmation(Confirmation.Discard);
        }
        else
        {
            ShowList();
        }
    }

    private void RequestConfirmation(Confirmation confirmation)
    {
        inputs.Deactivate();
        _confirmation = confirmation;
        _status = "";
    }

    private void SaveNote()
    {
        var text = DraftText;
        if (_confirmation != Confirmation.None || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!OriginalIsCurrent())
        {
            _status = "This note changed elsewhere. Reopen it before saving.";
            return;
        }

        var tags = _draftTags.OrderBy(tag => tag, TagComparer).ToArray();
        if (history.SaveNote(_original?.Id, text, tags) is null)
        {
            AppLogger.Warning("Notes", "Could not save note to history storage.");
            _status = "Could not save the note. Your draft is still here.";
            return;
        }

        var archived = _draftTags.Contains(ARCHIVED_TAG) && !_showArchived;
        ShowList(archived ? "Saved to Archived. Turn on the archive switch to see it." : "Note saved.");
    }

    private void DeleteNote()
    {
        if (_original is not { } note)
        {
            return;
        }

        _confirmation = Confirmation.None;
        if (!OriginalIsCurrent())
        {
            _status = "This note changed elsewhere. Reopen it before deleting.";
            return;
        }

        if (!history.DeleteNote(note.Id))
        {
            AppLogger.Warning("Notes", "Could not delete note from history storage.");
            _status = "Could not delete the note. Try again.";
            return;
        }

        ShowList("Note deleted.");
    }

    private bool OriginalIsCurrent()
    {
        if (_original is not { } original)
        {
            return true;
        }

        Refresh();
        var current = Array.Find(_notes, note => note.Id == original.Id);
        return current is not null && current.Text == original.Text &&
            current.Tags.ToHashSet(TagComparer).SetEquals(original.Tags);
    }

    private void ShowList(string status = "")
    {
        _view = View.List;
        FocusSearch();
        _confirmation = Confirmation.None;
        _original = null;
        _body.Value = "";
        _afterCaret = "";
        _draftTags.Clear();
        _editorViewport = null;
        _filterMenu = null;
        _status = status;
        Refresh();
    }

    private void ToggleTag(string tag)
    {
        if (_confirmation != Confirmation.None)
        {
            return;
        }

        if (!_draftTags.Remove(tag))
        {
            _draftTags.Add(tag);
        }
    }

    private void OpenTagManager()
    {
        _view = View.Tags;
        EditTag(null);
    }

    private void EditTag(NoteTag? tag)
    {
        _editingTag = tag?.Name;
        _tagName.Value = tag?.Name ?? "";
        _tagColor.Value = tag?.Color ?? DEFAULT_TAG_COLOR;
        _status = "";
        _colorPicker?.Close();
        inputs.Activate(tag is not null && IsSpecialTag(tag.Name) ? _tagColor : _tagName);
    }

    private void SaveTag()
    {
        var name = _tagName.Value.Trim();
        var color = _tagColor.Value.Trim().ToUpperInvariant();
        if (name.Length == 0 || !IsHexColor(color))
        {
            _status = "Enter a tag name and a color like #6E9FE8.";
            return;
        }

        Refresh();
        if (!TagComparer.Equals(name, _editingTag) && _tags.Any(tag => TagComparer.Equals(tag.Name, name)))
        {
            _status = "That tag already exists. Select it to change its color.";
            return;
        }

        if (!history.SaveTag(name, color, _editingTag))
        {
            AppLogger.Warning("Notes", "Could not save tag to history storage.");
            _status = "Could not save the tag. Try again.";
            return;
        }

        if (_editingTag is not null && TagComparer.Equals(_filter, _editingTag))
        {
            _filter = name;
        }

        Refresh();
        inputs.Deactivate();
        _editingTag = name;
        _tagName.Value = name;
        _status = "Tag saved.";
    }

    private static bool HasTag(Note note, string name) => note.Tags.Contains(name, TagComparer);

    private static bool IsSpecialTag(string name) => TagComparer.Equals(name, PRIVATE_TAG) || TagComparer.Equals(name, ARCHIVED_TAG);

    private static bool IsHexColor(string value) => value.Length == 7 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    private static string SingleLine(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
}
