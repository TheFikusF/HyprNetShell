using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Modules.CenterWidgets;

internal sealed class NotificationsWidget(NotificationService service)
{
    private const int VISIBLE_NOTIFICATION_COUNT = 5;

    private readonly Ref<float> _doNotDisturbSwitchAnimation = new(service.Snapshot.DoNotDisturb ? 1.0f : 0.0f);
    private readonly Dictionary<uint, NotificationCard.State> _cardStates = new();
    private readonly ModulesCommon.BoxState _clearButtonState = new();
    private readonly ModulesCommon.BoxState _titleState = new();
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private bool _clearButtonInitialized;
    private HistoryDateRange _dateRange;
    private DropdownNode? _dateDropdown;
    private int _firstNotificationIndex;

    public void ResetViewport() => _firstNotificationIndex = 0;

    public void MoveViewport(int delta) => _firstNotificationIndex = Math.Max(0, _firstNotificationIndex + delta);

    public Node Draw(NotificationsSnapshot snapshot, string query = "", bool constrainWidth = true, Action? openNotifications = null)
    {
        RemoveExpiredCardStates(snapshot.Items);
        var filteredItems = snapshot.Items
            .Where(notification => notification.StoreInHistory)
            .Where(notification => HistoryDateFilter.Includes(_dateRange, notification.ReceivedAt))
            .Where(notification => string.IsNullOrWhiteSpace(query)
                || notification.AppName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || notification.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || notification.Body.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        BoundedListUi.NormalizeViewport(
            ref _firstNotificationIndex,
            filteredItems.Length,
            VISIBLE_NOTIFICATION_COUNT);

        return new BoxNode(constrainWidth ? CenterModule.WIDTH + (28 + 12) * 2 : null) {
            Direction = Direction.Vertical,
            VerticalAlignment = ItemsAlignment.Center,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = Style.Spacer,
            Children =
            [
                new BoxNode(new Style { Spacing = 16 }, ItemsAlignment.Stretch, ItemsAlignment.Center)
                {
                    ModulesCommon.CentralWidgetHeader(
                        snapshot.DoNotDisturb ? Icons.BellOff : Icons.Bell,
                        "Notifications",
                        openNotifications,
                        _titleState),

                    new BoxNode(new Style { Spacing = 16 }, verticalAlignment: ItemsAlignment.Center)
                    {
                        Flex = 0,
                        Children = [
                            new BoxNode(2, 18) { Style = new Style { BackgroundColor = ThemeManager.Current.Border } },
                            BuildDateDropdown(),
                            new BoxNode(2, 18) { Style = new Style { BackgroundColor = ThemeManager.Current.Border } },
                            BuildDoNotDisturbToggle(snapshot.DoNotDisturb),
                            new BoxNode(2, 18) { Style = new Style { BackgroundColor = ThemeManager.Current.Border } },
                            new BoxNode(Style.Spacer, verticalAlignment: ItemsAlignment.Center)
                            {
                                new TextNode($"{filteredItems.Length}", 22),
                                BuildClearButton(snapshot.Count),
                            }
                        ]
                    }
                },
                ..BuildRows(filteredItems),
            ],
        };
    }

    private BoxNode BuildDoNotDisturbToggle(bool enabled) => new(height: 48) {
        HorizontalAlignment = ItemsAlignment.Spread,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = service.ToggleDoNotDisturb,
        Style = new Style { Spacing = 8 },
        Children =
        [
            new ImageNode(enabled ? Icons.BellOff : Icons.Bell, 18, 18, ThemeManager.Current.Text),
            new SwitchNode(enabled, _doNotDisturbSwitchAnimation)
            {
                OffTrackColor = ThemeManager.Current.Text.MutedColor,
                OnTrackColor = ThemeManager.Current.Active,
                KnobColor = ThemeManager.Current.Text,
            },
        ],
    };

    private IEnumerable<Node> BuildRows(IReadOnlyList<NotificationSnapshot> notifications)
    {
        if (notifications.Count == 0)
        {
            yield return new BoxNode(height: 64) {
                HorizontalAlignment = ItemsAlignment.Center,
                VerticalAlignment = ItemsAlignment.Center,
                Children = [new TextNode("No notifications", ThemeManager.Current.Text.HeaderSize, ThemeManager.Current.Text.MutedColor)]
            };
            yield break;
        }

        var content = new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = Style.Spacer,
            Children = notifications
                .VisibleItems(_firstNotificationIndex, VISIBLE_NOTIFICATION_COUNT)
                .Select(item => BuildNotificationCard(item.Item))
                .ToArray(),
        };

        yield return BoundedListUi.BuildScrollableResults(
            content,
            _firstNotificationIndex,
            notifications.Count,
            VISIBLE_NOTIFICATION_COUNT, first => _firstNotificationIndex = first, _scrollbarDrag,
            delta => ScrollNotifications(delta, notifications.Count));
    }

    private Node BuildNotificationCard(NotificationSnapshot notification)
    {
        if (!_cardStates.TryGetValue(notification.Id, out var state))
        {
            state = new NotificationCard.State();
            _cardStates[notification.Id] = state;
        }

        return NotificationCard.Draw(notification, service, state);
    }

    private void ScrollNotifications(float delta, int notificationCount) =>
        BoundedListUi.MoveViewport(
            ref _firstNotificationIndex,
            delta > 0.0f ? 1 : -1,
            notificationCount,
            VISIBLE_NOTIFICATION_COUNT);

    private DropdownNode BuildDateDropdown()
    {
        _dateDropdown ??= new DropdownNode(
            140,
            HistoryDateFilter.Labels,
            (int)_dateRange,
            Icons.ChevronDown,
            Icons.Check,
            selected =>
            {
                _dateRange = (HistoryDateRange)selected;
                _firstNotificationIndex = 0;
            }) {
            FontSize = ThemeManager.Current.Text,
            BackgroundColor = ThemeManager.Current.Panel,
            HoverColor = Color.Lighten(ThemeManager.Current.Panel, 0.18f),
            SelectedColor = ThemeManager.Current.Active,

            BorderWidth = ThemeManager.Current.Border.Width,
            BorderRadius = 8,
            TextColor = ThemeManager.Current.Text,
        };
        _dateDropdown.SelectedIndex = (int)_dateRange;
        return _dateDropdown;
    }

    private void RemoveExpiredCardStates(IReadOnlyList<NotificationSnapshot> notifications)
    {
        var activeIds = notifications.Select(notification => notification.Id).ToHashSet();
        foreach (var id in _cardStates.Keys.Where(id => !activeIds.Contains(id)).ToArray())
        {
            _cardStates.Remove(id);
        }
    }

    private BoxNode BuildClearButton(int count)
    {
        if (!_clearButtonInitialized)
        {
            _clearButtonState.Background = ThemeManager.Current.Panel;
            _clearButtonInitialized = true;
        }
        _clearButtonState.UpdateColor(ThemeManager.Current.Panel);

        return new BoxNode {
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = count > 0 ? service.Clear : null,
            IsHovered = count > 0 ? _clearButtonState.Hovered : null,
            Opacity = count > 0 ? 1 : 0.45f,
            Style = new Style {
                BackgroundColor = _clearButtonState.Background,
                BorderRadius = 8,
                Padding = new Insets(8, 6),
                Spacing = 6,
            },
            Children =
            [
                new ImageNode(Icons.Trash, 18, 18, ThemeManager.Current.Text),
                new TextNode("Clear"),
            ],
        };
    }
}
