using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar;

internal static class NotificationCard
{
    private readonly record struct CardAction(string Label, Action Invoke);

    internal sealed class State
    {
        public ModulesCommon.BoxState Content { get; } = new();
        public ModulesCommon.BoxState CloseButton { get; } = new();
        public Dictionary<int, ModulesCommon.BoxState> ActionButtons { get; } = [];
        public NotificationSnapshot? CopySource { get; set; }
        public NotificationCopyActions.Item[] CopyItems { get; set; } = [];
        public int ActionIndex { get; set; }
        public bool ContentInitialized { get; set; }
        public bool CloseButtonInitialized { get; set; }
    }

    private static readonly AppIconResolver IconResolver = new();

    public static Node Draw(
        NotificationSnapshot notification,
        NotificationService service,
        State state)
    {
        var svgIcon = Icons.ByName.GetValueOrDefault(notification.IconName);
        var iconPath = svgIcon is null && !string.IsNullOrWhiteSpace(notification.IconName)
            ? IconResolver.TryResolveIcon(notification.IconName) ?? IconResolver.TryResolve(notification.IconName)
            : null;

        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle() with {
                BorderRadius = 12,
                Padding = 8,
                Spacing = 12,
            },
            Children =
            [
                new BoxNode
                {
                    Direction = Direction.Horizontal,
                    HorizontalAlignment = ItemsAlignment.Stretch,
                    VerticalAlignment = ItemsAlignment.Start,
                    Style = new Style { Spacing = 12 },
                    Children =
                    [
                        BuildContent(notification, svgIcon, iconPath, service, state),
                        new BoxNode
                        {
                            Flex = 0,
                            Direction = Direction.Horizontal,
                            HorizontalAlignment = ItemsAlignment.End,
                            VerticalAlignment = ItemsAlignment.Center,
                            Style = Style.Spacer,
                            Children =
                            [
                                new TextNode(
                                    FormatReceivedAt(notification.ReceivedAt, DateTime.Now),
                                    ThemeManager.Current.Text.SmallSize,
                                    ThemeManager.Current.Text.MutedColor),
                                BuildCloseButton(notification.Id, service, state),
                            ],
                        },
                    ],
                },
                ..BuildActions(notification, service, state),
            ],
        };
    }

    private static BoxNode BuildContent(
        NotificationSnapshot notification,
        SvgAsset? svgIcon,
        string? iconPath,
        NotificationService service, State state)
    {
        if (!state.ContentInitialized)
        {
            state.Content.Background = ThemeManager.Current.Panel with { A = 0.3f };
            state.ContentInitialized = true;
        }
        state.Content.UpdateColor(ThemeManager.Current.Panel with { A = 0.3f });

        var title = DisplayPreview.Bound(notification.Title);
        TextNode[] children = string.IsNullOrWhiteSpace(notification.Body)
            ? [new TextNode(title, wrapping: TextWrapping.Wrap, maxLines: 3)]
            :
            [
                new TextNode(title, ThemeManager.Current.Text.HeaderSize, wrapping: TextWrapping.Ellipsis),
                new TextNode(DisplayPreview.Bound(notification.Body), wrapping: TextWrapping.Wrap, maxLines: 3),
            ];

        return new BoxNode {
            Flex = 1,
            Direction = Direction.Horizontal,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Start,
            OnClick = () => service.Activate(notification.Id),
            IsHovered = state.Content.Hovered,
            Style = new Style {
                BackgroundColor = state.Content.Background,
                BorderRadius = 8,
                Padding = 4,
                Spacing = 12,
            },
            Children =
            [
                ..BuildIcon(notification, svgIcon, iconPath),
                new BoxNode
                {
                    Direction = Direction.Vertical,
                    VerticalAlignment = ItemsAlignment.Start,
                    Style = new Style { Spacing = 4 },
                    Children =
                    [
                        ..children,
                        ..(!string.IsNullOrWhiteSpace(notification.AppName)
                            ? (List<TextNode>)
                            [
                                new TextNode(
                                    DisplayPreview.Bound(notification.AppName),
                                    ThemeManager.Current.Text.SmallSize,
                                    ThemeManager.Current.Text.MutedColor,
                                    wrapping: TextWrapping.Ellipsis),
                            ]
                            : []),
                    ],
                },
            ],
        };
    }

    private static string FormatReceivedAt(DateTime receivedAt, DateTime now)
    {
        receivedAt = receivedAt.ToLocalTime();
        if (now - receivedAt < TimeSpan.FromMinutes(1))
        {
            return "now";
        }

        var days = (now.Date - receivedAt.Date).Days;
        if (days == 0)
        {
            return receivedAt.ToString("HH:mm");
        }

        var months = (now.Year - receivedAt.Year) * 12 + now.Month - receivedAt.Month;
        if (now.Date < receivedAt.Date.AddMonths(months))
        {
            months--;
        }

        if (months >= 12)
        {
            var years = months / 12;
            return $"{years} {(years == 1 ? "year" : "years")} ago";
        }

        if (months >= 1)
        {
            return $"{months} {(months == 1 ? "month" : "months")} ago";
        }

        return $"{days} {(days == 1 ? "day" : "days")} ago";
    }

    private static BoxNode BuildCloseButton(
        uint id,
        NotificationService service, State state)
    {
        if (!state.CloseButtonInitialized)
        {
            state.CloseButton.Background = ThemeManager.Current.Panel;
            state.CloseButtonInitialized = true;
        }

        state.CloseButton.UpdateColor(ThemeManager.Current.Panel);
        return new BoxNode(22, 22) {
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = () => service.Dismiss(id),
            IsHovered = state.CloseButton.Hovered,
            Style = new Style {
                BackgroundColor = state.CloseButton.Background,
                BorderRadius = 6,
                Padding = 4,
            },
            Children = [new ImageNode(Icons.X, 14, 14, ThemeManager.Current.Text)],
        };
    }

    private static IEnumerable<Node> BuildActions(
        NotificationSnapshot notification,
        NotificationService service, State state)
    {
        if (!ReferenceEquals(state.CopySource, notification))
        {
            state.CopySource = notification;
            state.CopyItems = notification.ShowCopyActions ? NotificationCopyActions.Find(notification) : [];
        }

        CardAction[] actions =
        [
            ..notification.Actions.Where(action => action.Key != "default")
                .Select(action => new CardAction(action.Label, () => service.InvokeAction(notification.Id, action.Key))),
            ..state.CopyItems.Select(item => new CardAction($"Copy {item.Kind}: {item.Value}", () => service.CopyValue(item))),
        ];

        if (actions.Length == 0)
        {
            yield break;
        }

        const int VISIBLE_ACTIONS = 4;
        state.ActionIndex = Math.Clamp(state.ActionIndex, 0, actions.Length - 1);
        var first = Math.Clamp(state.ActionIndex - 1, 0, Math.Max(0, actions.Length - VISIBLE_ACTIONS));
        yield return new BoxNode {
            Direction = Direction.Horizontal,
            HorizontalAlignment = ItemsAlignment.Stretch,
            OnScroll = actions.Length > 1
                ? delta => state.ActionIndex = (state.ActionIndex + (delta > 0 ? 1 : actions.Length - 1)) % actions.Length
                : null,
            ConsumesScroll = true,
            Style = Style.Spacer,
            Children =
            [
                ..Enumerable.Range(first, Math.Min(VISIBLE_ACTIONS, actions.Length))
                    .Select(index => BuildAction(actions[index], index, state)),
            ],
        };
    }

    private static BoxNode BuildAction(CardAction action, int index, State state)
    {
        var selected = index == state.ActionIndex;
        var background = selected ? ThemeManager.Current.Active : ThemeManager.Current.Panel;
        var buttonState = state.ActionButtons.GetState(index, background).UpdateColor(background);
        return new BoxNode() {
            Flex = selected ? 1 : 0,
            HorizontalAlignment = selected ? ItemsAlignment.Stretch : ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = action.Invoke,
            IsHovered = buttonState.Hovered,
            Style = ModulesCommon.ModuleStyle(buttonState.Background) with {
                BorderRadius = 8,
                Padding = new Insets(4, 6),
                Spacing = 8,
            },
            Children =
            [
                new BoxNode(18, 18)
                {
                    Flex = 0,
                    HorizontalAlignment = ItemsAlignment.Center,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = new Style { BackgroundColor = Color.Black, BorderRadius = 4 },
                    Children = [new TextNode((index + 1).ToString(), ThemeManager.Current.Text.SmallSize)],
                },
                ..(selected ? new Node[] { new TextNode(DisplayPreview.Bound(action.Label), ThemeManager.Current.Text.SmallSize, wrapping: TextWrapping.Ellipsis) } : []),
            ],
        };
    }

    private static IEnumerable<Node> BuildIcon(
        NotificationSnapshot notification,
        SvgAsset? svgIcon,
        string? iconPath)
    {
        var width = notification.ShowImageAsPreview ? 128 : 32;
        var height = notification.ShowImageAsPreview ? 80 : 32;
        if (notification.ImageData is not null)
        {
            yield return new ImageNode(notification.ImageData, width, height);
        }
        else if (notification.StoredImage is not null)
        {
            yield return new ImageNode(notification.StoredImage, width, height);
        }
        else if (svgIcon is not null)
        {
            yield return new ImageNode(svgIcon, 32, 32, ThemeManager.Current.Text);
        }
        else if (!string.IsNullOrWhiteSpace(iconPath))
        {
            yield return new ImageNode(iconPath, 32, 32);
        }
    }
}
