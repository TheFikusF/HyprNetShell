# HyprNetShell xdg-desktop-portal backend

From the repository root, publish as your normal user, then install system-wide:

```sh
./build.sh publish
sudo sh install.sh
```

If you already have a publish directory, skip the build and optionally pass its path to `sudo sh install.sh /path/to/publish`. The installer copies the publish output to `/usr/local/lib/hyprnetshell/`, links `/usr/local/bin/hyprnetshell`, and installs the portal descriptor and D-Bus service under `/usr/share`. It also installs the lock-screen PAM policy at `/etc/pam.d/hyprnetshell` if there is no existing policy and the distribution provides `/etc/pam.d/system-login`. If neither file exists, the installer stops before making changes; see [PAM policy](../../Native/pam/README.md). It does not modify user or greetd configuration.

Install your distribution's `xdg-desktop-portal` frontend and run the normal HyprNetShell shell in your Hyprland session. The session bus starts `hyprnetshell --portal` on demand; do not start a second bar for it.

Merge these entries into the `[preferred]` section of `~/.config/xdg-desktop-portal/hyprland-portals.conf`. Keep your existing default and ScreenCast preferences:

```ini
[preferred]
org.freedesktop.impl.portal.Screenshot=hyprnetshell
org.freedesktop.impl.portal.Wallpaper=hyprnetshell
org.freedesktop.impl.portal.AppChooser=hyprnetshell
org.freedesktop.impl.portal.FileChooser=hyprnetshell
org.freedesktop.impl.portal.Inhibit=hyprnetshell
```

Ensure the D-Bus activation environment contains the same Hyprland instance signature as the running shell. From within Hyprland, run `dbus-update-activation-environment --systemd HYPRLAND_INSTANCE_SIGNATURE XDG_CURRENT_DESKTOP`, then restart `xdg-desktop-portal` or log out and back in.

Inhibit runs without a popup. Idle requests pause the automatic Pipes timer while manual start remains available. Logout requests disable the shell's logout action. Suspend requests hold a logind sleep inhibitor. User switching is unsupported. Monitors report screensaver and shell lock state while the session is running. The backend does not coordinate session shutdown or emit query-end notifications.

The other four portals display separate popups. Screenshots require confirmation and capture either the selected area (interactive) or one output (non-interactive). Screenshots do not alter the clipboard. Wallpaper changes apply to the desktop background for the running session, not the lock screen. File filters, custom chooser controls, parent-window attachment, live app-choice updates, and color picking are not supported.

The file chooser opens with search focused. Use Left to go to the parent folder, Right to open the highlighted folder, and Enter to accept the highlighted eligible entry or the current selection. When multiple selection is allowed, Ctrl+Enter and Shift+Enter toggle the highlighted entry, and Ctrl+A selects all eligible search results in the current folder. Press Ctrl+1 through Ctrl+9 to open the corresponding numbered folder in Places, or Ctrl+0 for the tenth folder.

Thumbnails are generated from file contents, not extensions. Image previews are limited to 32 MiB and 16 megapixels. Static video previews require `ffmpeg` and are limited to 1 GiB. Files that are too large or cannot be previewed use a type icon instead.
