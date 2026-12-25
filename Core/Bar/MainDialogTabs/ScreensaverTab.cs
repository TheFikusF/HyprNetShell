using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Configuration;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class ScreensaverTab : IMainDialogTab
{
    private readonly Ref<float> _animation = new(Store.Snapshot.ScreensaverEnabled ? 1 : 0);
    private readonly StepperButtons _delay = new(() => Minutes,
        value => Store.Update(config => config.ScreensaverMinutes = value), 1);

    private static AppConfigurationStore Store => AppConfigurationStore.Shared;
    private static int Minutes => Store.Snapshot.ScreensaverMinutes;
    public string Id => "screensaver";
    public string Title => "Screensaver";
    public SvgAsset Icon => Icons.Monitor;

    public void Activate() { }

    public void MoveSelection(SelectionDirection direction) { }

    public void ActivateSelection() { }

    public Node Draw()
    {
        var enabled = Store.Snapshot.ScreensaverEnabled;
        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = new Style { Spacing = 12 },
            Children =
            [
                MainDialogTabUi.BuildSectionHeader("Pipes", "Saved automatically"),
                SettingsFields.Toggle("Start automatically", enabled, _animation,
                    () => Store.Update(config => config.ScreensaverEnabled = !enabled)),
                SettingsFields.Stepper("Idle time", "Start after this much inactivity",
                    $"{Minutes} min", _delay, 1, AppConfiguration.MAX_SCREENSAVER_MINUTES, enabled),
                "Start Pipes anytime from the power menu. Move the pointer or press a key to return.",
                "The screensaver leaves your session unlocked.",
            ],
        };
    }
}
