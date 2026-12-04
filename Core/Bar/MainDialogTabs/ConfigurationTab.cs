using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Features.System;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class ConfigurationTab(
    WallpaperModuleService wallpapers,
    HistoryStore history,
    TextInputCoordinator inputs,
    FileChooserPopup fileChooser) : IMainDialogTab
{
    private readonly Ref<float> _slideshowSwitchAnimation = new(wallpapers.SlideshowEnabled ? 1.0f : 0.0f);
    private readonly StepperButtons _durationButtons = new(() => wallpapers.DurationMinutes, wallpapers.SetDurationMinutes, 1);
    private readonly StepperButtons _notificationButtons = new(() => history.NotificationLimit, history.SetNotificationLimit, HistoryStore.LIMIT_STEP);
    private readonly StepperButtons _clipboardButtons = new(() => history.ClipboardLimit, history.SetClipboardLimit, HistoryStore.LIMIT_STEP);
    private readonly PathInput _wallpaperDirectoryInput = new(inputs, fileChooser, inputs.Create(
        "Wallpaper directory",
        wallpapers.WallpaperDirectory,
        "Directory containing wallpaper images",
        4096,
        wallpapers.SetWallpaperDirectory), directory: true);

    public string Id => "general";
    public string Title => "General";
    public SvgAsset Icon => Icons.Settings;

    public void Activate()
    {
        _wallpaperDirectoryInput.SetValue(wallpapers.WallpaperDirectory);
    }

    public void MoveSelection(SelectionDirection direction) { }

    public void ActivateSelection() { }

    public Node Draw() => new BoxNode {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 12 },
        Children =
        [
            MainDialogTabUi.BuildSectionHeader("Wallpaper settings", "Saved automatically"),
            BuildSlideshowToggle(),
            BuildDurationControl(),
            _wallpaperDirectoryInput.Build(),
            MainDialogTabUi.BuildSectionHeader("History settings", "Saved automatically"),
            BuildHistoryControl("Notification history", "Maximum saved notifications",
                history.NotificationLimit, _notificationButtons),
            BuildHistoryControl("Clipboard history", "Maximum saved clipboard entries",
                history.ClipboardLimit, _clipboardButtons),
        ],
    };

    private static Style FieldStyle() => ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
        Padding = TextInputCoordinator.FIELD_PADDING,
        BorderRadius = 8,
        BorderWidth = 0,
    };

    private BoxNode BuildSlideshowToggle()
    {
        var enabled = wallpapers.SlideshowEnabled;
        return new BoxNode {
            HorizontalAlignment = ItemsAlignment.Spread,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = () => wallpapers.SetSlideshowEnabled(!enabled),
            Style = FieldStyle(),
            Children =
            [
                new TextNode("Wallpaper slideshow", 16),
                new SwitchNode(enabled, _slideshowSwitchAnimation) {
                    OffTrackColor = ThemeManager.Current.Text.MutedColor,
                    OnTrackColor = ThemeManager.Current.Active,
                    KnobColor = ThemeManager.Current.Text,
                },
            ],
        };
    }

    private BoxNode BuildDurationControl()
    {
        var duration = wallpapers.DurationMinutes;
        return BuildStepperField("Slideshow duration", "Time between wallpaper changes", $"{duration} min",
            _durationButtons.Build(WallpaperModuleService.MINIMUM_DURATION_MINUTES, WallpaperModuleService.MAXIMUM_DURATION_MINUTES));
    }

    private static BoxNode BuildHistoryControl(string title, string description, int value, StepperButtons buttons) =>
        BuildStepperField(title, description, value.ToString(), buttons.Build(HistoryStore.MINIMUM_LIMIT, HistoryStore.MAXIMUM_LIMIT));

    private static BoxNode BuildStepperField(string title, string description, string value, BoxNode buttons) => new() {
        HorizontalAlignment = ItemsAlignment.Stretch,
        VerticalAlignment = ItemsAlignment.Center,
        Style = FieldStyle() with { Spacing = 8 },
        Children =
        [
            new BoxNode {
                Flex = 1,
                Direction = Direction.Vertical,
                Style = new Style { Spacing = 5 },
                Children =
                [
                    new TextNode(title, 16),
                    new TextNode(description, color: ThemeManager.Current.Text.MutedColor),
                ],
            },
            new TextNode(value, 16) { Flex = 0 },
            buttons,
        ],
    };
}
