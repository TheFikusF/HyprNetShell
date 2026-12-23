![HyprNetShell status bar](media/preview.png)

# HyprNetShell

An experimental Linux status bar and desktop shell for **Hyprland**, written in C# and C. It uses a small native Wayland layer-shell library, a custom layout/input system, and direct Vulkan 1.3 rendering—no GTK, Qt, Avalonia, SDL, or GLFW.

Features include workspaces, system and media controls, notifications, a system tray, an application launcher, clipboard history, wallpapers, screenshots, and a lock screen.

This is a work in progress, not a polished drop-in desktop. Hyprland is the intended environment; other layer-shell compositors may support the bar, but Hyprland-specific features will not work there.

## Install a published build

```sh
./build.sh publish
sudo sh install.sh
```

The installer puts the `hyprnetshell` command in `/usr/local/bin` and installs the portal registrations and lock-screen PAM policy. See [portal setup](packaging/portal/README.md) for session configuration and [PAM policy](Native/pam/README.md) for compatible distributions.

## System authentication

HyprNetShell registers a polkit agent for its login session and displays requests in its normal dialog UI. Stop and remove `hyprpolkitagent` (or any other polkit agent) from your Hyprland autostart before testing the built-in agent; polkit normally registers only one agent per session. NetworkManager still decides whether an operation needs authorization.

On `BAT0`, the charge-limit slider tries a normal sysfs write first. If permission is denied, it can use util-linux `/usr/bin/su` to perform that one write. This requires a usable root password and a `su` PAM stack with one standard hidden password prompt. HyprNetShell does not run as root and does not install a privileged helper. The root password can be reused for up to 60 seconds while the battery popup remains open; closing that popup or starting the built-in lock screen clears it. Startup does not ask for the password. The lock screen keeps its existing PAM policy.

Selecting **Drives** in **System Info** runs one SMART check using `smartctl` (from `smartmontools`). If device access is denied, the same authentication popup asks for the root password and runs a fixed read-only query through `/usr/bin/su`. The password is not cached for SMART, and the widget does not poll or prompt in the background. Select **Disks**, then **Drives** again to refresh. Linux read/write counters are available even if SMART cannot be read.

## greetd login screen

Set HyprNetShell as greetd’s **default** session in `/etc/greetd/config.toml` (keep your existing `[terminal]` settings):

```toml
[default_session]
command = "/usr/local/bin/hyprnetshell --greeter"
user = "greeter"
```

Use the actual installed executable path and your distribution’s unprivileged greeter account. The account needs a working greetd-managed seat/VT and access to the graphics device through the system’s seat backend. `Hyprland` with Lua configuration support, `dbus-run-session`, and `start-hyprland` must be installed and available on the appropriate session `PATH`.

`--greeter` launches a dedicated compositor via `start-hyprland -- --config` with an isolated configuration, then uses the lock-screen UI to show greetd’s prompts over `GREETD_SOCK`. Choose an account with ↑/↓ or the mouse, then press Enter. Enter also submits PAM responses and acknowledges notices; Escape cancels an authentication attempt. On success the greeter stops its compositor and exits, and greetd starts `dbus-run-session start-hyprland` as the authenticated user with their usual Hyprland configuration. Greeter authentication uses greetd’s PAM stack, not the PAM policy for `--lock`.

The picker lists accounts returned by `getent passwd` in the system’s `UID_MIN`–`UID_MAX` range from `/etc/login.defs` (defaults: 1000–60000). It excludes root, nobody, the greeter account, and accounts with non-login shells such as `nologin` or `false`. It preselects the last account that successfully signed in **through this greeter**, stored in `$XDG_STATE_HOME/hyprnetshell/greeter-last-account` (defaults to `~/.local/state` under the greeter’s own home). Give the greeter account a writable state directory if its home is not writable.

By default the greeter blurs Hyprland’s bundled `/usr/share/hypr/wall0.png`. To use another wallpaper, set `HYPRNETSHELL_GREETER_WALLPAPER` to an absolute image path readable by the greeter account, for example `command = "env HYPRNETSHELL_GREETER_WALLPAPER=/etc/greetd/wallpaper.jpg /usr/local/bin/hyprnetshell --greeter"`. The image fills each display without stretching. If the wallpaper cannot be loaded, the greeter falls back to a solid background.

## Build and run

You need:

- Linux x86-64 and a running Hyprland session;
- .NET 11 SDK, Clang, `pkg-config`, Meson, and Ninja;
- development files for Wayland client, Vulkan 1.3, xkbcommon, PAM, and the polkit agent library, plus `wayland-scanner`, `glslangValidator`, and `spirv-dis` (SPIRV-Tools);
- GLib/GIO runtime libraries. WirePlumber 0.5 development files are optional for the native audio integration.

Wayland protocol XML files are vendored; no separate `wlr-protocols` package is needed.

Native builds also require Python 3.12+, `ar`, CMake and a C++ compiler. The first build downloads ZXing-C++ 2.3.0 and ncnn 20260113 from `codeload.github.com`, verifies their SHA-256 checksums and caches static archives in `Native/build/`. Run `python3 scripts/build-static-libraries.py --zxing-only` or use `--ncnn-only` to prepare either separately.

From the repository root:

```bash
./build.sh run       # Build native + managed code, then launch
./build.sh build     # Build only
./build.sh publish   # Build native + static libraries, then publish NativeAOT
```

Run inside your Wayland session with a Vulkan 1.3 driver supporting dynamic rendering and premultiplied BGRA8 Wayland swapchains. `./build.sh help` lists all commands; `native` and `managed` can build each side separately. A managed-only build still needs the native library built first.

The project native libraries use Clang with Meson's `debugoptimized` configuration (optimization enabled, debug symbols retained). Their Meson build tree lives in `Native/build/clang/`; `build.sh` copies the resulting shared/static libraries to `Native/build/` for managed builds and NativeAOT linking. This keeps existing GCC build metadata and cached publishing dependencies intact while switching compilers. The native build deliberately selects Clang regardless of `CC`.

### Screenshot tools

Press **Shift+PrtScr** and click to copy a pixel as `#RRGGBB`. Drag to copy QR content or, if no QR is found, recognized text. The notification also lets you copy the selection’s average RGB color, even when recognition finds nothing. Hovering a popup resets its timeout. Applications using the screenshot portal’s `PickColor` receive normalized RGB directly without changing the clipboard.

OCR runs locally on the CPU using ncnn. The executable embeds the PP-OCRv6-Tiny detector, recognizer and dictionary from `assets/ocr/ppocr-v6-tiny/`. To regenerate the FP32 models, install the Python dependencies listed in `scripts/download-ppocr-v6-tiny.py` and run it with `--verify` to compare ncnn against the intermediate ONNX exports. Normal builds and inference do not require ONNX Runtime. Build and publish outputs include notices under `licenses/ppocr-v6-tiny/`, `licenses/ncnn/` and `licenses/zxing-cpp/`.

### NativeAOT static libraries

NativeAOT publishes statically link our Wayland and audio libraries, SQLite, SkiaSharp, HarfBuzzSharp, ZXing-C++ and ncnn into the executable. Managed builds use `libhypr_qr.so` and `libhypr_ocr.so`, with ZXing-C++ and ncnn linked into their respective bridges.

Publishing additionally requires Python 3.12 or newer, Clang/Clang++, `ar`, Fontconfig development files, and WirePlumber 0.5 development files (mandatory for AOT). `scripts/build-static-libraries.py` downloads version-pinned SQLite, SkiaSharp, and HarfBuzz sources and Skia's pinned image/font dependencies into the ignored `Native/build/` directory. If GN is not installed, it downloads a GN binary there. The first publish needs network access and can take several minutes; later builds reuse those downloads and incremental native outputs. To prepare the archives separately or limit compilation parallelism:

```bash
./build.sh static --jobs 2
```

A generated-fixture QR regression test is available after the native build:

```bash
python3 -m venv /tmp/hyprnetshell-qr-test
/tmp/hyprnetshell-qr-test/bin/pip install qrcode==8.2
/tmp/hyprnetshell-qr-test/bin/python scripts/test-qr.py
```

The generator is test-only, not a runtime/build dependency. Tests cover ASCII/UTF-8, mirrored and multiple codes, blank images, and invalid ABI arguments.

The source versions match SkiaSharp 4.151.1, HarfBuzzSharp 14.2.0, and SQLitePCLRaw 2.1.12 (SQLite 3.53.3). HarfBuzz builds without optional system integrations and verifies every managed native import against the archive. Use `./build.sh static --harfbuzz-only` to build just that archive. Update the script's source pins/checksums together with those package versions.

Runtime integrations use tools such as `hyprctl`, `socat`, `wpctl`, `nmcli`, `bluetoothctl`, and `wl-copy`/`wl-paste`. Install the tools for the features you want. Wallpapers and color temperature use built-in native control, not external daemons. Media controls use MPRIS over the session D-Bus.

**Gentoo:** see [`packaging/gentoo/`](packaging/gentoo/README.md) for the binary ebuild, overlay setup, runtime dependencies, and lock-screen PAM policy.

## Notes and MCP

Add **Notes** to a custom window in Settings if it isn't already present. Create tags and choose their colors in **Manage tags**. Use the lock and archive switches beside the tag dropdown to include private and archived notes. Both start off. Turning on the lock switch prompts for the session password. Leaving the tab locks private notes again. Notes, tags and tool permissions live in `$XDG_DATA_HOME/hyprnetshell/history.db` (default `~/.local/share/hyprnetshell/history.db`) alongside clipboard and notification history. Private notes remain unencrypted on disk.

Enable tools individually in **Settings → MCP**. Both default to off. The shell serves MCP over `$XDG_RUNTIME_DIR/hyprnetshell/mcp.sock`. If the runtime variable is missing, the bridge uses `/run/user/<uid>`. For a custom runtime directory, pass `XDG_RUNTIME_DIR` to the client process. Any process running as your user can use enabled tools. Use the executable shown in Settings with `--mcp` while the shell is running.

```json
{
  "mcpServers": {
    "hyprnetshell": { "command": "/absolute/path/to/HyprNetShell", "args": ["--mcp"] }
  }
}
```

Read access enables `list_tags` and `read_notes`. The latter accepts `tag`, `includeArchived` and `includePrivate` (both flags default to false). Each private read, including a filter for Private, requires approval with the session password in the shell. Only approve requests you expect. Never send passwords to MCP.

Write access enables `write_note` and `add_note_tags`. Use `add_note_tags` with `{"id":42,"tags":["Work"]}` to append existing tags without replacing text or tags. `write_note` takes `text`, optional existing `tags`, and an optional `id` to replace a note. Omitting tags preserves them on updates. MCP cannot change private notes or assign Private. Reconnect clients that cache tool lists. The stdio bridge needs access to the running shell's Unix socket in the same desktop session.

## Logs

Logs are sent directly to the systemd journal with the identifier `hyprnetshell`, including when launched directly from Hyprland.
Journald and console logging are enabled by default; file logging is disabled.

Configure `AppLogger.ConsoleLoggingEnabled`, `AppLogger.JournalLoggingEnabled`, and `AppLogger.FileLoggingEnabled` before calling `AppLogger.Initialize()`; enabled outputs are registered during initialization. Opting into file logging creates the rotating log at `$XDG_STATE_HOME/hyprnetshell/hyprnetshell.log` (default: `~/.local/state/hyprnetshell/hyprnetshell.log`). If journald is absent, other enabled outputs continue; journal connection or send failures are reported through them.

## Optional online accounts

**Settings → Accounts** supports Google, Spotify, and ChatGPT sign-in. Credentials are stored through a Freedesktop Secret Service provider such as GNOME Keyring, KDE Wallet, or KeePassXC—not plaintext files.

Client IDs can be entered in Settings or supplied through `HYPRNETSHELL_GOOGLE_CLIENT_ID`, `HYPRNETSHELL_SPOTIFY_CLIENT_ID`, and `HYPRNETSHELL_OPENAI_CLIENT_ID`. Embedded build values take priority over environment variables, then saved settings.

- **Google:** create a **Desktop app** OAuth client. Also supply `HYPRNETSHELL_GOOGLE_CLIENT_SECRET` from its credential JSON; this value is not saved in settings.
- **Spotify:** use Authorization Code with PKCE and register `http://127.0.0.1:5543/auth/callback` exactly. No client secret is needed.
- **ChatGPT:** uses OpenAI's first-party Codex OAuth flow, not a stable third-party API; upstream changes may break it. No client secret is needed.

`build.sh` embeds supplied OAuth values from the environment or the local, gitignored `credentials.sh` during managed builds and publishing. Do not put private credentials in builds you share.

## Code layout

`Application/` handles startup and shell orchestration; `Core/` contains features and bar modules; `GUI/` provides layout and controls; `Rendering/` batches Vulkan draws and embeds SPIR-V shaders; `Native/` handles Vulkan, Wayland and interop; `Generators/` generates typed Vulkan bindings and embeds SVG assets.

See [`AGENTS.md`](AGENTS.md) for architecture, development conventions, and validation commands.

## Updating Lucide icons

Run `python3 scripts/update-lucide.py` to vendor the latest stable Lucide release, or pass a tag such as `1.84.0` to reproduce a specific version. The script updates core SVGs in `assets/icons/lucide/`, Lab SVGs in `assets/icons/lucide/lab/`, and the bundled license notices. If upstream renames an icon used by the application, update its path in `Core/Assets/` before rerunning the script.

## License

HyprNetShell's original code is licensed under the [MIT License](LICENSE).

Embedded license notices are available in **Settings → Info → Licenses**.

Third-party dependencies and bundled assets retain their upstream licenses. This includes [Lucide icons](assets/icons/lucide/LICENSE), fonts under `assets/fonts/`, and Wayland protocol definitions under `Native/protocols/` (which include their license notices). The MIT License does not replace those licenses or their attribution requirements.
