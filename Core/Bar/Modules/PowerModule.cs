using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Configuration;
using HyprNetShell.Core.Features.Hyprland;
using HyprNetShell.Core.Platform;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Modules;

internal sealed class PowerModule(
    DialogService dialogs,
    TrayModule tray,
    IHyprctl hyprctl,
    Action requestLockScreen,
    Action requestScreensaver,
    Func<bool> isLogoutInhibited,
    Func<int> getEdgeWidgetHeight,
    Func<float> getCornerRadius,
    PopupCoordinator popupCoordinator) : IDrawableModule
{
    private const int AVATAR_SIZE = 48;

    private static readonly Color UserColor = Color.FromRgb(215, 153, 33);
    private static readonly Color AtColor = Color.FromRgb(168, 168, 168);
    private static readonly Color HostColor = Color.FromRgb(215, 135, 223);

    private readonly Ref<bool> _settingsHovered = new();
    private readonly Ref<bool> _helpHovered = new();
    private readonly Ref<bool> _lockHovered = new();
    private readonly Ref<bool> _screensaverHovered = new();
    private readonly Ref<bool> _logoutHovered = new();
    private readonly Ref<bool> _powerOffHovered = new();
    private readonly Ref<bool> _rebootHovered = new();

    private readonly NodeWithPopup _node = new(popupCoordinator, "power_module") {
        HorizontalAlignment = ItemsAlignment.End,
    };

    public Node Draw() => new BoxNode {
        Direction = Direction.Horizontal,
        VerticalAlignment = ItemsAlignment.Center,
        Children = [tray.Draw(), BuildPower()],
    };

    private Node BuildPower() => _node.Draw([
            new BoxNode(height: getEdgeWidgetHeight())
            {
                VerticalAlignment = ItemsAlignment.Center,
                Style =
                    ModulesCommon.ModuleStyle(ModulesCommon.ToBackground(Color.FromRgb(210, 55, 55))) with
                    {
                        BorderRadius = getCornerRadius(),
                        Padding = 8
                    },
                Children = [new ImageNode(Icons.Power, 18, 18, ThemeManager.Current.Text)],
            },
        ],
        BuildPopup);

    private Node BuildPopup() => new BoxNode(260) {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = ModulesCommon.PopupStyle(),
        Children =
        [
            BuildProfileHeader(),

            ModulesCommon.BuildDivider(ThemeManager.Current.Border, height: 12),
            BuildAction("Settings", Icons.Settings, Color.FromRgb(95, 120, 190), _settingsHovered, OpenSettings),
            BuildAction("Keyboard shortcuts", Icons.Keyboard, Color.FromRgb(75, 145, 145), _helpHovered, OpenHelp),

            ModulesCommon.BuildDivider(ThemeManager.Current.Border, height: 12),
            BuildAction("Start screensaver", Icons.Monitor, Color.FromRgb(92, 161, 130), _screensaverHovered, StartScreensaver),
            BuildAction("Lock screen", Icons.Lock, Color.FromRgb(70, 125, 210), _lockHovered, LockScreen),
            BuildAction(isLogoutInhibited() ? "Logout inhibited" : "Log out", Icons.LogOut,
                Color.FromRgb(185, 95, 195), _logoutHovered, Logout),
            BuildAction("Power off", Icons.PowerOff, Color.FromRgb(210, 55, 55), _powerOffHovered, () => RunSystemctl("poweroff")),
            BuildAction("Reboot", Icons.Reboot, Color.FromRgb(230, 145, 45), _rebootHovered, () => RunSystemctl("reboot")),
        ],
    };

    private static BoxNode BuildProfileHeader()
    {
        var picture = AppConfigurationStore.Shared.Snapshot.Visuals?.ProfilePicturePath;
        var avatar = string.IsNullOrWhiteSpace(picture)
            ? new ImageNode(Icons.Accounts, 24, 24, ThemeManager.Current.Text)
            : new ImageNode(picture, AVATAR_SIZE, AVATAR_SIZE, loadAsync: true) { CornerRadius = AVATAR_SIZE / 2f };

        return new BoxNode {
            VerticalAlignment = ItemsAlignment.Center,
            Style = Style.Spacer,
            Children =
            [
                new BoxNode(AVATAR_SIZE, AVATAR_SIZE)
                {
                    HorizontalAlignment = ItemsAlignment.Center,
                    VerticalAlignment = ItemsAlignment.Center,
                    Style = new Style { BackgroundColor = ThemeManager.Current.Panel, BorderRadius = AVATAR_SIZE / 2 },
                    Children = [avatar],
                },
                new BoxNode
                {
                    VerticalAlignment = ItemsAlignment.Center,
                    Children =
                    [
                        new TextNode(Environment.UserName, 16, color: UserColor),
                        new TextNode("@", 16, color: AtColor),
                        new TextNode(Environment.MachineName, 16, color: HostColor),
                    ],
                },
            ],
        };
    }

    private BoxNode BuildAction(string label, SvgAsset icon, Color accent, Ref<bool> hovered, Action onClick)
    {
        var background = ModulesCommon.ToBackground(accent);
        if (hovered)
        {
            background = Color.Lighten(background, 0.12f);
        }

        return new BoxNode {
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = hovered,
            OnClick = onClick,
            Style = ModulesCommon.ModuleStyle(background) with {
                BorderWidth = 0,
                BorderRadius = 8,
                Spacing = 10,
            },
            Children = [new ImageNode(icon, 20, 20, ThemeManager.Current.Text), label]
        };
    }

    private void OpenSettings()
    {
        _node.ClosePopup();
        dialogs.Open<SettingsDialog>();
    }

    private void OpenHelp()
    {
        _node.ClosePopup();
        dialogs.Open<ShortcutHelpDialog>();
    }

    private void StartScreensaver()
    {
        _node.ClosePopup();
        requestScreensaver();
    }

    private void LockScreen()
    {
        _node.ClosePopup();
        requestLockScreen();
    }

    private void Logout()
    {
        if (isLogoutInhibited())
        {
            return;
        }

        _node.ClosePopup();
        _ = hyprctl.ExitSessionAsync();
    }

    private static void RunSystemctl(string command)
    {
        _ = CommandRunner.TryRunAsync(
            "systemctl",
            [command],
            TimeSpan.FromSeconds(3),
            CancellationToken.None);
    }
}
