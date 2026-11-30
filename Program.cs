using HyprNetShell.Application;
using HyprNetShell.Application.DesktopEntry;
using HyprNetShell.Application.LockScreen;
using HyprNetShell.Application.Greeter;
using HyprNetShell.Application.Portals;

return args switch {
    ["--launch-desktop-entry", var desktopFile] => DesktopEntryLauncher.Launch(desktopFile),
    ["--launch-desktop-action", var desktopFile, var actionId] => DesktopEntryLauncher.LaunchAction(desktopFile, actionId),
    ["--launch-uri", var uri] => DesktopEntryLauncher.LaunchUri(uri, privateWindow: false),
    ["--launch-private-uri", var uri] => DesktopEntryLauncher.LaunchUri(uri, privateWindow: true),
    ["--greeter"] => GreeterApplication.Run(),
    ["--portal"] => PortalApplication.Run(),
    ["--lock"] => LockScreenApplication.Run(),
    ["--lock", var backgroundToken] => LockScreenApplication.Run(backgroundToken),
    _ => ShellApplication.Run(),
};
