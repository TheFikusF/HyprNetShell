using System.Numerics;
using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.Hyprland;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Rendering.Renderers;

namespace HyprNetShell.Core.Bar.Modules;

internal sealed class WorkspacesModule : IDrawableModule
{
    private sealed class PopupContent(WorkspacesModule owner) : BoxNode
    {
        public override void Draw(IRenderApi renderer, int x, int y)
        {
            var dragging = owner._dragged is not null;
            owner._slot = null;
            base.Draw(renderer, x, y);
            if (!Layout.Input.PointerDown)
            {
                owner._dragged = null;
            }
            else if (dragging && owner._dragged is { } window)
            {
                owner.DrawFloatingRow(window, Opacity);
            }
        }
    }

    private sealed class WorkspaceState : ModulesCommon.BoxState
    {
        private float _slotHeight;
        private int _windowCount;

        public int AnimateSlot(int windowCount, bool targeted)
        {
            // Transfer the reserved space to the real row when Hyprland reports the move.
            var extent = ROW_HEIGHT + ROW_SPACING;
            _slotHeight = Math.Clamp(_slotHeight + (_windowCount - windowCount) * extent, 0, extent);
            _windowCount = windowCount;
            _slotHeight = PrimitivesMath.LerpSmooth(_slotHeight, targeted ? extent : 0, 24, Renderer.DeltaTime);
            return (int)MathF.Round(_slotHeight);
        }
    }

    private sealed class RowSlot(WorkspacesModule owner, ModulesCommon.BoxState state, int? animatedHeight = null)
        : BoxNode(height: animatedHeight ?? ROW_HEIGHT)
    {
        public override void Draw(IRenderApi renderer, int x, int y)
        {
            if (state.Hovered.Value)
            {
                var top = animatedHeight.HasValue ? y + ROW_SPACING : y;
                owner._slot = new Rect(x, top, Width, ROW_HEIGHT);
            }
        }
    }

    private sealed class DropTarget(Action onDrop) : BoxNode
    {
        public override void Draw(IRenderApi renderer, int x, int y)
        {
            base.Draw(renderer, x, y);
            if (!Layout.Input.PointerDown && IsHovered?.Value == true)
            {
                onDrop();
            }
        }
    }

    private const int ROW_HEIGHT = 26;
    private const int ROW_SPACING = 4;
    private const int COLUMN_WIDTH = 540;
    private const float POINTER_WEIGHT = 0.22f;

    private readonly Dictionary<int, WorkspaceState> _popupWorkspaceStates = [];
    private readonly Dictionary<string, ModulesCommon.BoxState> _newWorkspaceStates = [];
    private readonly Dictionary<(string Address, SvgAsset Icon), ModulesCommon.BoxState> _buttonStates = [];

    private readonly NodeWithPopup _node;
    private readonly HyprlandService _hyprland;
    private readonly IHyprctl _hyprctl;
    private readonly Func<string> _getOutputName;
    private readonly Func<int> _getEdgeWidgetHeight;
    private readonly Func<float> _getCornerRadius;

    private WindowSummary? _dragged;
    private Rect? _slot;
    private Vector2 _rowPosition;
    private IReadOnlyDictionary<int, WindowUsageSampler.Sample> _usage = new Dictionary<int, WindowUsageSampler.Sample>();

    public WorkspacesModule(
        HyprlandService hyprland,
        IHyprctl hyprctl,
        Func<string> getOutputName,
        Func<bool> blockPopup,
        Func<int> getEdgeWidgetHeight,
        Func<float> getCornerRadius,
        PopupCoordinator popupCoordinator)
    {
        _hyprland = hyprland;
        _hyprctl = hyprctl;
        _getOutputName = getOutputName;
        _getEdgeWidgetHeight = getEdgeWidgetHeight;
        _getCornerRadius = getCornerRadius;
        _node = new(popupCoordinator, "workspaces_module", ignorePopupQueue: true) {
            TopOffset = 36,
            GetShouldShowPopup = hovered => (hovered || _dragged is not null) && !blockPopup(),
        };
    }

    public Node Draw()
    {
        var snapshot = _hyprland.Snapshot;
        var monitor = ResolveMonitor(snapshot);
        if (_dragged is not null && (!Layout.Input.HasPointer || !_node.ShouldShowPopup ||
            !snapshot.Workspaces.Any(workspace => workspace.Id == _dragged.WorkspaceId &&
                workspace.Windows.Any(window => window.Address == _dragged.Address))))
        {
            _dragged = null;
        }

        if (_node.ShouldShowPopup == false)
        {
            ResetPopupHoverState();
        }

        var activeWorkspaceId = monitor?.ActiveWorkspaceId > 0
            ? monitor.ActiveWorkspaceId
            : 0;

        var activeWorkspace = monitor?.Workspaces.FirstOrDefault(workspace => workspace.Id == activeWorkspaceId);
        var representativeWindow = activeWorkspace?.Windows.FirstOrDefault();
        var useFocusedWindow = monitor?.Current == true;
        var title = useFocusedWindow ? snapshot.FocusedTitle : representativeWindow?.Title;
        var className = useFocusedWindow ? snapshot.FocusedClassName : representativeWindow?.ClassName;
        title = string.IsNullOrWhiteSpace(title) ? "Desktop" : title;
        className = string.IsNullOrWhiteSpace(className) ? "APP" : className;

        return _node.Draw([
            new BoxNode(height: _getEdgeWidgetHeight())
            {
                VerticalAlignment = ItemsAlignment.Center,
                OnScroll = delta => ScrollWorkspace(monitor, activeWorkspaceId, delta),
                Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with { BorderRadius = _getCornerRadius() },
                Children = [new TextNode(activeWorkspaceId > 0 ? activeWorkspaceId.ToString() : "?", 24)]
            },
            new BoxNode
            {
                Direction = Direction.Horizontal,
                VerticalAlignment = ItemsAlignment.Center,
                OnScroll = delta => ScrollWorkspace(monitor, activeWorkspaceId, delta),
                Style = new Style
                {
                    BackgroundColor = Color.FromRgb(0, 0, 0, 0.9f),
                    Spacing = 8,
                    BorderRadius = new BorderRadius(0, ThemeManager.Current.Border.Radius, ThemeManager.Current.Border.Radius, 0),
                    Padding = new Insets(8, 12, 8, 8),
                    ShadowColor = Color.Black with { A = 0.45f },
                    ShadowDistance = 4.0f
                },
                Children =
                {
                    ModulesCommon.BuildAppBadge(className, ThemeManager.Current.IconSize, ThemeManager.Current.Text.MutedColor),
                    new TextNode(title, maxWidth: 260, wrapping: TextWrapping.Ellipsis),
                },
            }
        ], () => BuildWorkspacePopup(snapshot));
    }

    private MonitorWorkspaceSnapshot? ResolveMonitor(HyprlandSnapshot snapshot) =>
        snapshot.MonitorWorkspaces.FirstOrDefault(monitor =>
            string.Equals(monitor.Name, _getOutputName(), StringComparison.Ordinal));

    private void ScrollWorkspace(
        MonitorWorkspaceSnapshot? monitor,
        int activeWorkspaceId,
        float scrollDelta)
    {
        var workspaces = monitor
            ?.Workspaces
            .Select(workspace => workspace.Id)
            .Distinct()
            .Order()
            .ToArray() ?? [];

        if (workspaces.Length < 2)
        {
            return;
        }

        var currentIndex = Array.IndexOf(workspaces, activeWorkspaceId);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var direction = scrollDelta > 0.0f ? 1 : -1;
        var targetIndex = (currentIndex + direction + workspaces.Length) % workspaces.Length;
        _ = _hyprctl.FocusWorkspaceAsync(workspaces[targetIndex]);
    }

    private BoxNode BuildWorkspacePopup(HyprlandSnapshot snapshot)
    {
        _usage = _hyprland.Usage.Refresh(snapshot.Windows);
        var outputName = _getOutputName();
        var monitors = snapshot.MonitorWorkspaces
            .OrderBy(monitor => string.Equals(monitor.Name, outputName, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(monitor => monitor.Name, StringComparer.Ordinal)
            .ToArray();

        return new PopupContent(this) {
            Direction = Direction.Horizontal,
            VerticalAlignment = ItemsAlignment.Start,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle() with { Spacing = 8 },
            Children = monitors.Length == 0
                ? [BuildMonitorColumn(outputName, [])]
                : [.. monitors.Select(monitor => BuildMonitorColumn(monitor.Name, monitor.Workspaces))],
        };
    }

    private BoxNode BuildMonitorColumn(string monitorName, IReadOnlyList<WorkspaceSnapshot> workspaces) => new(COLUMN_WIDTH) {
        Direction = Direction.Vertical,
        VerticalAlignment = ItemsAlignment.Start,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = Style.Spacer,
        Children =
        [
            ModulesCommon.BuildTextWithIcon(Icons.Monitor, $"Monitor {monitorName}"),
            ..workspaces.Select(WorkspaceModule),
            BuildNewWorkspaceButton(monitorName),
        ],
    };

    private BoxNode BuildNewWorkspaceButton(string monitorName)
    {
        var state = _newWorkspaceStates.GetState(monitorName, ThemeManager.Current.Panel)
            .UpdateColor(ThemeManager.Current.Panel);
        var dragging = _dragged is not null;
        return new DropTarget(() => Drop(null, monitorName)) {
            HorizontalAlignment = dragging ? ItemsAlignment.Stretch : ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = dragging ? null : () => _ = _hyprctl.OpenWorkspaceOnMonitorAsync(NextWorkspaceId(), monitorName),
            IsHovered = state.Hovered,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                BorderRadius = 8,
                BorderWidth = dragging ? 2 : 0,
                DashedBorder = dragging,
                BorderColor = ThemeManager.Current.Text.MutedColor,
                Padding = dragging ? 4 : 6,
                Spacing = 8,
            },
            Children = dragging
                ? [state.Hovered.Value ? new RowSlot(this, state) : new BoxNode(height: ROW_HEIGHT) {
                    HorizontalAlignment = ItemsAlignment.Center,
                    VerticalAlignment = ItemsAlignment.Center,
                    Children = ["Drop to create workspace"],
                }]
                : [new BoxNode(height: ROW_HEIGHT) {
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = Style.Spacer,
                    Children = ["+", new ImageNode(Icons.Monitor, color: ThemeManager.Current.Text), "Workspace"],
                }],
        };
    }

    private int NextWorkspaceId()
    {
        var used = _hyprland.Snapshot.Workspaces.Select(workspace => workspace.Id).ToHashSet();
        var id = 1;
        while (used.Contains(id))
        {
            id++;
        }

        return id;
    }

    private void Drop(int? workspaceId, string? monitor)
    {
        if (_dragged is { } window && window.WorkspaceId != workspaceId)
        {
            _ = _hyprctl.MoveWindowAsync(window.Address, workspaceId ?? NextWorkspaceId(), monitor);
        }

        _dragged = null;
    }

    private BoxNode WorkspaceModule(WorkspaceSnapshot workspace)
    {
        var state = _popupWorkspaceStates.GetState(workspace.Id, ThemeManager.Current.Panel)
            .UpdateColor(workspace.Active ? ThemeManager.Current.Active : ThemeManager.Current.Panel);
        var box = new DropTarget(() => Drop(workspace.Id, null)) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            IsHovered = state.Hovered,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                Spacing = 0,
                BorderRadius = 8,
                BorderWidth = workspace.Active ? ThemeManager.Current.Border.Width : 0,
            },
            Children =
            [
                new BoxNode {
                    OnClick = () => _ = _hyprctl.FocusWorkspaceAsync(workspace.Id),
                    Children = [new TextNode($"Workspace {workspace.Id}")],
                },
            ],
        };

        foreach (var window in workspace.Windows)
        {
            box.Children.Add(new SpacerNode(height: ROW_SPACING));
            box.Children.Add(window.Address == _dragged?.Address
                ? new RowSlot(this, state)
                : WindowRow(window, workspace.Active));
        }

        var targeted = _dragged is { } dragged && dragged.WorkspaceId != workspace.Id && state.Hovered.Value;
        var height = state.AnimateSlot(workspace.Windows.Count, targeted);
        if (targeted)
        {
            box.Children.Add(new RowSlot(this, state, height));
        }
        else if (height > 0)
        {
            box.Children.Add(new SpacerNode(height: height));
        }

        return box;
    }

    private static Vector2 PointerOrigin() =>
        new(Layout.Input.PointerX - ROW_HEIGHT / 2f, Layout.Input.PointerY - ROW_HEIGHT / 2f);

    private void BeginDrag(WindowSummary window)
    {
        _dragged = window;
        _rowPosition = PointerOrigin();
    }

    private void DrawFloatingRow(WindowSummary window, float opacity)
    {
        var pointer = PointerOrigin();
        var target = _slot is { } slot
            ? Vector2.Lerp(new Vector2(slot.X, slot.Y), pointer, POINTER_WEIGHT)
            : pointer;
        var amount = PrimitivesMath.LerpSmooth(0, 1, 24, Renderer.DeltaTime);
        _rowPosition = Vector2.Lerp(_rowPosition, target, amount);

        var row = WindowRow(window, true);
        row.SetMaxWidth((int)(_slot?.Width ?? COLUMN_WIDTH - 12), true);
        row.Opacity = opacity * 0.9f;
        row.Style = row.Style with {
            BackgroundColor = ThemeManager.Current.Panel,
            BorderRadius = 6,
            ShadowColor = Color.Black with { A = 0.5f },
            ShadowDistance = 5,
        };
        Layout.DrawDecoration(row, (int)MathF.Round(_rowPosition.X), (int)MathF.Round(_rowPosition.Y));
    }

    private BoxNode RowButton(string address, SvgAsset icon, Color idleColor, Color hoverColor, Action? onClick)
    {
        var state = _buttonStates.GetState((address, icon), idleColor);
        if (onClick is null)
        {
            state.Hovered.Value = false;
        }

        var target = state.Hovered.Value ? hoverColor : idleColor;
        state.Background = Color.LerpSmooth(state.Background, target, 18, Renderer.DeltaTime);
        return new BoxNode(ROW_HEIGHT, ROW_HEIGHT) {
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = onClick is null ? null : state.Hovered,
            OnClick = onClick,
            Children = [new ImageNode(icon, 16, 16, state.Background)],
        };
    }

    private BoxNode WindowRow(WindowSummary window, bool workspaceActive)
    {
        var available = _usage.TryGetValue(window.Pid, out var sample);
        var cpu = sample.Cpu is { } percent ? $"{percent:F0}%" : "—";
        var ram = available ? $"{sample.MemoryMiB} MiB" : "—";
        var enabled = _dragged is null && !string.IsNullOrEmpty(window.Address);
        var muted = workspaceActive ? ThemeManager.Current.Text : ThemeManager.Current.Text.MutedColor;
        return new BoxNode(height: ROW_HEIGHT) {
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 4 },
            Children =
            [
                RowButton(window.Address, Icons.GripVertical, muted,
                    workspaceActive ? ThemeManager.Current.Text.MutedColor : ThemeManager.Current.Text,
                    enabled ? () => BeginDrag(window) : null),
                new BoxNode(height: ROW_HEIGHT) {
                    HorizontalAlignment = ItemsAlignment.Stretch,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = new Style { Spacing = 6 },
                    OnClick = _dragged is null ? () => _ = _hyprctl.FocusWorkspaceAsync(window.WorkspaceId) : null,
                    Children =
                    [
                        ModulesCommon.BuildAppBadge(window.ClassName, ThemeManager.Current.IconSize, muted),
                        new TextNode(window.Title, wrapping: TextWrapping.Ellipsis),
                    ],
                },
                new BoxNode(Style.Spacer, verticalAlignment: ItemsAlignment.Center) {
                    Flex = 0,
                    Children = [
                        new ImageNode(Icons.CPU, color: muted),
                        new TextNode($"{cpu}", ThemeManager.Current.Text, muted),
                        new ImageNode(Icons.RAM, color: muted),
                        new TextNode($"{ram}", ThemeManager.Current.Text, muted),
                        RowButton(window.Address, Icons.X, ThemeManager.Current.Text, Color.Red,
                            enabled ? () => _ = _hyprctl.CloseWindowAsync(window.Address) : null),
                    ]
                }
            ],
        };
    }

    private void ResetPopupHoverState()
    {
        _buttonStates.Clear();
        foreach (var state in _popupWorkspaceStates.Values.Concat(_newWorkspaceStates.Values))
        {
            state.Hovered.Value = false;
        }
    }
}
