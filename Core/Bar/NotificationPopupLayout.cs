using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar;

internal static class NotificationPopupLayout
{
    private sealed class PopupColumn(
        int height,
        NotificationService service,
        (NotificationSnapshot Notification, Ref<bool> Hover)[] cards) : BoxNode(WIDTH + 6, height)
    {
        public override void Draw(IRenderApi renderer, int x, int y)
        {
            base.Draw(renderer, x, y);
            service.UpdatePopupHover(cards.FirstOrDefault(card => card.Hover.Value).Notification);
        }
    }

    private const int WIDTH = 460;
    private const int MAXIMUM_VISIBLE = 5;
    private static readonly Dictionary<uint, NotificationCard.State> CardStates = new();

    public static Node Draw(
        NotificationsSnapshot snapshot,
        NotificationService service,
        int screenHeight,
        int barHeight)
    {
        RemoveExpiredCardStates(snapshot.Items);
        var now = DateTime.UtcNow;
        var visible = snapshot.DoNotDisturb
            ? []
            : snapshot.Items
                .Where(notification => notification.PopupUntil > now)
                .Take(MAXIMUM_VISIBLE)
                .ToArray();

        var cards = visible.Select(notification => (Notification: notification, Hover: new Ref<bool>())).ToArray();
        return new BoxNode(height: screenHeight) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.End,
            VerticalAlignment = ItemsAlignment.Start,
            Children =
            [
                new PopupColumn(screenHeight, service, cards)
                {
                    Direction = Direction.Vertical,
                    HorizontalAlignment = ItemsAlignment.Stretch,
                    VerticalAlignment = ItemsAlignment.Start,
                    Style = new Style
                    {
                        Padding = new Insets(barHeight + 4, 6, 0, 0),
                        Spacing = 8,
                    },
                    Children = [..cards.Select(card => BuildToast(card.Notification, service, card.Hover))],
                }
            ],
        };
    }

    private static Node BuildToast(NotificationSnapshot notification, NotificationService service, Ref<bool> hover)
    {
        if (!CardStates.TryGetValue(notification.Id, out var state))
        {
            state = new NotificationCard.State();
            CardStates[notification.Id] = state;
        }

        return NotificationCard.Draw(notification, service, state, hover);
    }

    private static void RemoveExpiredCardStates(IReadOnlyList<NotificationSnapshot> notifications)
    {
        var activeIds = notifications.Select(notification => notification.Id).ToHashSet();
        foreach (var id in CardStates.Keys.Where(id => !activeIds.Contains(id)).ToArray())
        {
            CardStates.Remove(id);
        }
    }
}
