using HyprNetShell.GUI;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.Hyprland;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class ApplicationButtonState : ModulesCommon.BoxState
{
    internal Dictionary<int, ModulesCommon.BoxState> Actions { get; } = [];
}

internal static class DesktopApplicationLaunch
{
    internal static async Task<bool> TryLaunchAsync(
        IHyprctl hyprctl,
        DesktopApplication application,
        DesktopAction? action,
        string logCategory)
    {
        try
        {
            return action is null
                ? await hyprctl.LaunchDesktopEntryAsync(application.DesktopFile)
                : await hyprctl.LaunchDesktopActionAsync(application.DesktopFile, action.Id);
        }
        catch (Exception exception)
        {
            var target = action is null
                ? $"desktop entry {application.DesktopFile}"
                : $"desktop action {action.Id} from {application.DesktopFile}";
            AppLogger.Error(logCategory, $"Could not launch {target}", exception);
            return false;
        }
    }
}

internal sealed class ApplicationResultInteraction
{
    private readonly AppIconResolver _icons = new();
    private readonly Dictionary<int, ApplicationButtonState> _states = [];
    private readonly RowActionSelection _selection = new();

    internal void Reset()
    {
        _selection.Reset();
        _states.Clear();
    }

    internal void Normalize(int selectedIndex, DesktopApplication? application) =>
        _selection.Selected(selectedIndex, application?.Actions.Count ?? 0);

    internal void MoveHorizontal(int selectedIndex, DesktopApplication application, SelectionDirection direction) =>
        _selection.Move(selectedIndex, application.Actions.Count, direction);

    internal DesktopAction? SelectedAction(int selectedIndex, DesktopApplication application)
    {
        var index = _selection.Selected(selectedIndex, application.Actions.Count);
        return index >= 0 ? application.Actions[index] : null;
    }

    internal BoxNode BuildRow(
        DesktopApplication application,
        int index,
        bool selected,
        Action activateDefault,
        Action<DesktopAction> activateAction,
        SvgAsset? fallbackIcon = null)
    {
        return ApplicationLauncherTab.BuildApplicationRow(
            application,
            selected,
            selected ? _selection.Selected(index, application.Actions.Count) : -1,
            _states.GetState(index, ThemeManager.Current.Panel),
            _icons, () =>
            {
                _selection.Select(index, -1);
                activateDefault();
            },
            actionIndex =>
            {
                _selection.Select(index, actionIndex);
                activateAction(application.Actions[actionIndex]);
            }, fallbackIcon);
    }
}
