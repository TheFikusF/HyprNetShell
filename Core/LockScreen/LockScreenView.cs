using HyprNetShell.GUI;
using HyprNetShell.Core.Bar;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.LockScreen;

public enum LockScreenStatus
{
    Ready,
    Authenticating,
    Denied,
    Error,
}

public sealed class LockScreenView
{
    public Node Build(
        int width,
        int height,
        int passwordLength,
        LockScreenStatus status,
        RawImageData? background,
        string? account = null,
        string? prompt = null,
        string? visibleInput = null,
        string fieldPlaceholder = "Password",
        bool showField = true,
        Node? accountPicker = null)
    {

        var statusText = prompt ?? (status switch {
            LockScreenStatus.Authenticating => "Checking…",
            LockScreenStatus.Denied => "Authentication failed",
            LockScreenStatus.Error => "Authentication unavailable",
            _ => "Enter your password to unlock",
        });

        var statusColor = status is LockScreenStatus.Denied or LockScreenStatus.Error
            ? ThemeManager.Current.Critical
            : ThemeManager.Current.Text.MutedColor;

        var now = DateTime.Now;

        var panel = new BoxNode(440) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 32 },
            Children = [
                new BoxNode(Style.Spacer, ItemsAlignment.Center, ItemsAlignment.Center)
                {
                    Direction = Direction.Vertical,
                    Children = [
                        new TextNode(now.ToString("HH:mm"), 64)
                        {
                            ShadowDistance = 2,
                            ShadowColor = Color.Black,
                        },
                        new TextNode(now.ToString("dddd dd, MMM"), 18)
                        {
                            ShadowDistance = 2,
                            ShadowColor = Color.Black,
                        }
                    ]
                },
                new BoxNode(440)
                {
                    Direction = Direction.Vertical,
                    HorizontalAlignment = ItemsAlignment.Center,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = ModulesCommon.PopupStyle() with
                    {

                        BorderRadius = 16,
                        Padding = new Insets(34),
                        Spacing = 18,
                        ShadowDistance = 14,
                        ShadowColor = Color.Black with { A = 0.5f }
                    },
                    Children =
                    [
                        new TextNode(account ?? Environment.UserName, ThemeManager.Current.Text.HeaderSize, ThemeManager.Current.Text.MutedColor),
                        .. (accountPicker is null ? Array.Empty<Node>() : [accountPicker]),
                        .. (showField ? [PasswordFieldView.Build(passwordLength,
                            status is LockScreenStatus.Denied or LockScreenStatus.Error, visibleInput, fieldPlaceholder)] : Array.Empty<Node>()),
                        new TextNode(statusText, color: statusColor, maxWidth: 360, wrapping: TextWrapping.Wrap),
                    ],
                }
            ]
        };

        return new LockScreenRootNode(width, height, background, panel, ThemeManager.Current.Panel with {
            A = 1
        });
    }

    private sealed class LockScreenRootNode(
        int width,
        int height,
        RawImageData? background,
        Node content,
        Color fallback) : Node
    {
        public override int Width { get; } = width;
        public override int Height { get; } = height;

        public override void Draw(IRenderApi renderer, int x, int y)
        {
            var bounds = new Rect(x, y, Width, Height);
            renderer.FillRect(bounds, fallback);
            if (background is not null)
            {
                var scale = Math.Max(Width / (float)background.Width, Height / (float)background.Height);
                var imageWidth = background.Width * scale;
                var imageHeight = background.Height * scale;
                var cover = new Rect(x + (Width - imageWidth) / 2, y + (Height - imageHeight) / 2, imageWidth, imageHeight);
                renderer.DrawImage(background, cover, Color.White);
            }

            renderer.FillRect(bounds, Color.Black with {
                A = 0.28f
            });
            content.Draw(
                renderer,
                x + Math.Max(0, (Width - content.Width) / 2),
                y + Math.Max(0, (Height - content.Height) / 2));
            SetInteractionState(false, false, false, false);
        }
    }
}
