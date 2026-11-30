using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.Bar.Common;

internal sealed class PathInput(
    TextInputCoordinator inputs,
    FileChooserPopup chooser,
    TextInputCoordinator.Input input,
    bool directory = false)
{
    private readonly ActionButton _browse = new() { Icon = Icons.Folder };

    internal void SetValue(string value) => inputs.SetValue(input, value);

    internal BoxNode Build()
    {
        _browse.Action = Browse;
        return inputs.Build(input, rightWidget: _browse.Build());
    }

    private void Browse()
    {
        var path = input.Value.Trim();
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        }

        inputs.Deactivate();
        chooser.ShowInDialog(new PortalRequest
        {
            Operation = "OpenFile",
            AppId = "HyprNetShell",
            Title = input.Label,
            Directory = directory,
            CurrentFolder = FindStartFolder(path),
        }, ApplySelection);
    }

    private void ApplySelection(PortalResponse response)
    {
        if (response.Code != 0 || response.Values is not [var value] ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            return;
        }

        inputs.SetValue(input, uri.LocalPath, notify: true);
        input.Submit?.Invoke(input.Value);
    }

    private static string FindStartFolder(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return "";
        }

        if (Directory.Exists(path))
        {
            return path;
        }

        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        return Directory.Exists(parent) ? parent! : "";
    }
}
