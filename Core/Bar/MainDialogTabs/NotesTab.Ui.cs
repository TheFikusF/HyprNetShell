using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed partial class NotesTab
{
    private Node BuildList()
    {
        var filterTags = _filterTags;
        var filterIndex = Array.FindIndex(filterTags, tag => TagComparer.Equals(tag, _filter)) + 1;
        _filterMenu ??= Menu(220, ["All tags", .. filterTags], filterIndex, index =>
        {
            _filter = index == 0 ? null : filterTags[index - 1];
            _status = "";
            ApplyFilter(reset: true);
        });
        _filterMenu.SelectedIndex = filterIndex;
        return Column(
            MainDialogTabUi.BuildSectionHeader(Title, _visibleNotes.Length == 1 ? "1 note" : $"{_visibleNotes.Length} notes",
                Row(Button("manage", "Manage tags", OpenTagManager),
                    Button("new", "New note", () => OpenEditor(null), Icons.Add, active: true))),
            new BoxNode(Style.Spacer, ItemsAlignment.Stretch, ItemsAlignment.Center) {
                inputs.Build(_search),
                _filterMenu,
                new BoxNode() {
                    Flex = 0,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = Style.Spacer,
                    OptionalChildren = [
                        VisibilitySwitch(_showPrivate ? Icons.LockOpen : Icons.Lock, _showPrivate, _privateAnimation,
                            _showPrivate ? Lock : RequestPrivate),
                        VisibilitySwitch(_showArchived ? Icons.Archive : Icons.ArchiveX, _showArchived, _archiveAnimation, () =>
                        {
                            _showArchived = !_showArchived;
                            _status = "";
                            ApplyFilter(reset: true);
                        })
                    ],
                },
            },
            _visibleNotes.Length == 0
                ? MainDialogTabUi.BuildMessage(_filter is null && _notes.Length == 0
                    ? "No notes yet. Create one to get started."
                    : "No notes match this view.")
                : BoundedListUi.BuildScrollableResults(
                    Column([.. _visibleNotes.VisibleItems(_first, VISIBLE_NOTES).Select(entry => BuildNoteRow(entry.Item, entry.Index))]),
                    _first, _visibleNotes.Length, VISIBLE_NOTES, first => _first = first, _listDrag,
                    delta => BoundedListUi.MoveViewport(ref _first, Math.Sign(delta), _visibleNotes.Length, VISIBLE_NOTES),
                    consumesScroll: true),
            Status());
    }

    private static Node VisibilitySwitch(SvgAsset icon, bool enabled, Ref<float> animation, Action toggle)
    {
        var theme = ThemeManager.Current;
        return new BoxNode {
            VerticalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 4 },
            OnClick = toggle,
            Children =
            [
                new ImageNode(icon, 20, 20, enabled ? theme.Active : theme.Text.MutedColor),
                new SwitchNode(enabled, animation) {
                    OffTrackColor = theme.Text.MutedColor,
                    OnTrackColor = theme.Active,
                    KnobColor = theme.Text,
                },
            ],
        };
    }

    private Node BuildNoteRow(Note note, int index)
    {
        var preview = DisplayPreview.Bound(note.Text).Trim();
        var details = new List<Node>();
        foreach (var tag in note.Tags.OrderByDescending(IsSpecialTag))
        {
            var chip = Chip(tag, TagColor(tag), maxWidth: 160);
            if (details.Sum(item => item.Width + Style.Spacer.Spacing) + chip.Width > 720)
            {
                details.Add(Quiet($"+{note.Tags.Length - details.Count}"));
                break;
            }

            details.Add(chip);
        }

        return _rows.Build(index, index == _selected, NoteActions(index), () =>
        {
            _selected = index;
            OpenEditor(note);
        }, Column(
            new TextNode(preview.Length == 0 ? "(Empty note)" : preview, wrapping: TextWrapping.Ellipsis),
            details.Count == 0 ? null : Row([.. details])));
    }

    private Node BuildEditor()
    {
        var focused = inputs.IsActive(_body);
        var locked = _confirmation != Confirmation.None;
        var text = DraftText;
        var shown = focused ? _body.Value + "▏" + _afterCaret : text.Length == 0 ? "Click here to start writing…" : text;
        _editorViewport ??= new ScrollableTextNode(shown, height: 448);
        _editorViewport.Text = shown;

        return Column(
            MainDialogTabUi.BuildSectionHeader(_original is null ? "New note" : "Edit note",
                IsDirty ? "Unsaved changes" : "", Button("editor-back", "Back to notes", CancelEditor, enabled: !locked)),
            new BoxNode {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                OnClick = locked ? null : () => inputs.Activate(_body),
                Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
                    BorderRadius = 8,
                    BorderWidth = focused ? ThemeManager.Current.Border.Width : 0,
                    Padding = 12,
                },
                Children = [_editorViewport],
            },
            Quiet(focused ? "Enter adds a line · ←/→ move the caret · Ctrl+V pastes" : "Click the text to continue editing."),
            TagRows(!locked),
            Quiet("Private requires authentication to view. Archived hides the note from the default list."),

            locked ? BuildConfirmation() : Spread(
                _original is null ? null : Button("delete", "Delete…", () => RequestConfirmation(Confirmation.Delete), Icons.Delete),
                Button("save", "Save note", SaveNote, Icons.Save, IsDirty && !string.IsNullOrWhiteSpace(text), active: true)),
            Status());
    }

    private Node TagRows(bool enabled)
    {
        const int EDITOR_WIDTH = 800;
        var rows = Column();
        var row = Row();
        var width = 0;
        if (_view == View.Tags)
        {
            var create = Button("new-tag", "Tag", () => EditTag(null), Icons.Add, active: _editingTag is null);
            row.Add(create);
            width = create.Width + row.Style.Spacing;
        }

        foreach (var tag in _tags)
        {
            var button = TagButton(tag, enabled);
            if (width + button.Width > EDITOR_WIDTH)
            {
                rows.Add(row);
                row = Row();
                width = 0;
            }

            row.Add(button);
            width += button.Width + row.Style.Spacing;
        }

        rows.Add(row);
        return rows;
    }

    private Node TagButton(NoteTag tag, bool enabled)
    {
        var managing = _view == View.Tags;
        var selected = managing ? TagComparer.Equals(_editingTag, tag.Name) : _draftTags.Contains(tag.Name);
        var background = selected && IsHexColor(tag.Color) ? Color.FromHex(tag.Color) : Color.FromRgb(74, 74, 74);
        var foreground = ContrastText(background);
        var style = ActionButton.ButtonStyle.Default with { Background = background };
        return ActionButton.Build(_buttons, $"tag-{tag.Name}", null, managing ? () => EditTag(tag) : () => ToggleTag(tag.Name),
            isEnabled: enabled, style: style, content:
            [
                selected ? new ImageNode(Icons.Check, style.IconSize, style.IconSize, foreground) : new SpacerNode(style.IconSize, style.IconSize),
                new TextNode(tag.Name, color: foreground, maxWidth: 250, wrapping: TextWrapping.Ellipsis),
            ]);
    }

    private static Color ContrastText(Color background)
    {
        static float Linear(float channel) => channel <= 0.04045f
            ? channel / 12.92f
            : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);

        var luminance = 0.2126f * Linear(background.R) + 0.7152f * Linear(background.G) + 0.0722f * Linear(background.B);
        var blackContrast = (luminance + 0.05f) / 0.05f;
        var whiteContrast = 1.05f / (luminance + 0.05f);
        return blackContrast >= whiteContrast ? Color.Black : Color.White;
    }

    private Node BuildConfirmation()
    {
        var delete = _confirmation == Confirmation.Delete;
        return Spread(Quiet(delete ? "Delete permanently? Enter to delete · Esc to cancel" : "Discard the unsaved changes to this note?"),
            Row(Button("keep", "Keep editing", () =>
            {
                _confirmation = Confirmation.None;
                inputs.Activate(_body);
            }), Button("confirm", delete ? "Delete note" : "Discard changes",
                delete ? DeleteNote : () => ShowList(), delete ? Icons.Delete : null, active: true)));
    }

    private Node BuildTagManager()
    {
        _colorPicker ??= new ColorInputNode(Icons.ChevronDown, ModulesCommon.PopupStyle, hex => inputs.SetValue(_tagColor, hex), inputs.Deactivate);
        var validColor = IsHexColor(_tagColor.Value);
        if (validColor)
        {
            _colorPicker.SetHex(_tagColor.Value);
        }

        var fixedName = _editingTag is not null && IsSpecialTag(_editingTag);
        var name = _tagName.Value.Trim();
        var previewLabel = name.Length > 0 ? name : "Preview";
        return Column(
            MainDialogTabUi.BuildSectionHeader("Note tags", "", Button("tags-back", "Back to notes", () => ShowList())),
            TagRows(enabled: true),
            fixedName ? Quiet($"{_editingTag} is a built-in tag. You can change its color but not its name.") : inputs.Build(_tagName),
            inputs.Build(_tagColor, rightWidget: _colorPicker),
            Spread(validColor
                    ? Chip(previewLabel, Color.FromHex(_tagColor.Value))
                    : Quiet("Use a six-digit hex color, such as #6E9FE8."),
                Button("save-tag", fixedName ? "Save color" : "Save tag", SaveTag, Icons.Save,
                    name.Length > 0 && validColor, active: true)),
            Quiet("Assign tags inside a note, or filter by tag from the Notes list."),
            Status());
    }

    private BoxNode Button(string key, string? label, Action click, SvgAsset? icon = null, bool enabled = true,
        bool active = false, IEnumerable<Node?>? content = null) => ActionButton.Build(_buttons, key, label, click, icon, enabled,
        ActionButton.ButtonStyle.Default with { Background = active ? ThemeManager.Current.Active : ThemeManager.Current.Panel }, content: content);

    private Color TagColor(string name)
    {
        var color = Array.Find(_tags, tag => TagComparer.Equals(tag.Name, name))?.Color;
        return color is not null && IsHexColor(color) ? Color.FromHex(color) : ThemeManager.Current.Text.MutedColor;
    }

    private Node? Status() => _status.Length == 0 ? null : Quiet(_status);

    private static DropdownNode Menu(int width, string[] options, int index, Action<int> select) =>
        new(width, options, index, Icons.ChevronDown, Icons.Check, select) {
            BackgroundColor = ThemeManager.Current.Panel,
            HoverColor = Color.Lighten(ThemeManager.Current.Panel, 0.18f),
            SelectedColor = ThemeManager.Current.Active,
        };

    private static Node Chip(string label, Color color, int maxWidth = 250)
    {
        var style = ActionButton.ButtonStyle.Default;
        return new BoxNode {
            VerticalAlignment = ItemsAlignment.Center,
            Style = ModulesCommon.ModuleStyle(color) with {
                BorderWidth = 0,
                BorderRadius = style.BorderRadius,
                Padding = style.Padding,
            },
            Children = [new TextNode(label, color: ContrastText(color), maxWidth: maxWidth, wrapping: TextWrapping.Ellipsis)],
        };
    }

    private static TextNode Quiet(string text) => new(text, ThemeManager.Current.Text.SmallSize, ThemeManager.Current.Text.MutedColor,
        maxWidth: 800, wrapping: TextWrapping.Wrap);

    private static BoxNode Column(params Node?[] children) => new() {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = Style.Spacer,
        OptionalChildren = children,
    };

    private static BoxNode Row(params Node?[] children) => new() {
        VerticalAlignment = ItemsAlignment.Center,
        Style = Style.Spacer,
        OptionalChildren = children,
    };

    private static BoxNode Spread(params Node?[] children) => new() {
        HorizontalAlignment = ItemsAlignment.Spread,
        VerticalAlignment = ItemsAlignment.Center,
        Style = Style.Spacer,
        OptionalChildren = children,
    };
}
