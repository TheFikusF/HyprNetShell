using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Common;

internal sealed class RowActionSelection
{
    private readonly Dictionary<int, int> _indices = [];
    private bool _inActions;

    public void Reset()
    {
        _indices.Clear();
        _inActions = false;
    }

    public void Select(int row, int action)
    {
        _inActions = action >= 0;
        _indices[row] = Math.Max(0, action);
    }

    public int Selected(int row, int count)
    {
        if (count == 0)
        {
            Select(row, -1);
        }

        var index = _indices.GetValueOrDefault(row);
        if (index >= count && count > 0)
        {
            _indices[row] = index = 0;
        }

        return _inActions ? index : -1;
    }

    public void Move(int row, int count, SelectionDirection direction)
    {
        // The body occupies slot zero. Up/down keeps the column and restores each row's last action.
        var slot = Selected(row, count) + 1;
        if (direction is SelectionDirection.Left or SelectionDirection.Right)
        {
            var step = direction == SelectionDirection.Right ? 1 : -1;
            Select(row, (slot + step + count + 1) % (count + 1) - 1);
        }
    }
}

internal readonly record struct RowAction(SvgAsset Icon, Action Invoke, bool Enabled = true, SvgAsset? RestingIcon = null)
{
    public static RowAction Pin(bool pinned, Action toggle) => new(pinned ? Icons.PinOff : Icons.Pin, toggle, RestingIcon: pinned ? Icons.Pin : null);
}

internal sealed class RowActions
{
    private sealed class RowState : ModulesCommon.BoxState
    {
        public List<AnimatedIconButton> Buttons { get; } = [];
    }

    private readonly RowActionSelection _selection = new();
    private readonly Dictionary<int, RowState> _states = [];

    public void Reset() => _selection.Reset();

    public void Move(SelectionDirection direction, ref int selected, ref int first, int count, Func<int, RowAction[]> actions,
        int visible = BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT)
    {
        if (direction is SelectionDirection.Up or SelectionDirection.Down)
        {
            BoundedListUi.MoveSelection(ref selected, ref first, direction == SelectionDirection.Up ? -1 : 1, count, visible);
        }

        if (selected < count)
        {
            _selection.Move(selected, actions(selected).Length, direction);
        }
    }

    public bool TryActivate(int row, RowAction[] actions)
    {
        var index = _selection.Selected(row, actions.Length);
        if (index < 0)
        {
            return false;
        }

        if (actions[index].Enabled)
        {
            actions[index].Invoke();
        }

        return true;
    }

    public BoxNode Build(int index, bool selected, RowAction[] actions, Action? activateBody, params Node?[] content)
    {
        var theme = ThemeManager.Current;
        var state = _states.GetState(index, theme.Panel);
        var focused = selected ? _selection.Selected(index, actions.Length) : -1;
        var bodySelected = selected && focused < 0;
        var reveal = selected || state.Hovered.Value;
        state.UpdateColor(bodySelected ? theme.Active : theme.Panel);
        var buttons = new BoxNode(height: 32) { Flex = 0, VerticalAlignment = ItemsAlignment.Center };
        for (var i = 0; i < actions.Length; i++)
        {
            if (state.Buttons.Count <= i)
            {
                state.Buttons.Add(new AnimatedIconButton());
            }

            var action = actions[i];
            var icon = !reveal && action.RestingIcon is { } resting ? resting : action.Icon;
            buttons.Add(state.Buttons[i].Build(icon, reveal || action.RestingIcon is not null, action.Invoke, action.Enabled, focused == i));
        }

        return new BoxNode {
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = state.Hovered,
            OnClick = activateBody is null ? null : () =>
            {
                if (!state.Buttons.Take(actions.Length).Any(button => button.Hovered.Value))
                {
                    _selection.Select(index, -1);
                    activateBody();
                }
            },
            Style = ModulesCommon.ModuleStyle(focused >= 0 ? theme.Panel : state.Background) with {
                BorderRadius = 8,
                BorderWidth = bodySelected ? theme.Border.Width : 0,
                Padding = new Insets(16, 8),
                Spacing = 8,
            },
            OptionalChildren = [.. content, buttons],
        };
    }
}
