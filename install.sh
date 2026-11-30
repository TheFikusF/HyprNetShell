#!/bin/sh
set -eu

ROOT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
PUBLISH_DIR=${1:-"$ROOT_DIR/bin/Release/net11.0/linux-x64/publish"}
APP_DIR=/usr/local/lib/hyprnetshell
BIN_PATH=/usr/local/bin/hyprnetshell
PORTAL_DIR="$ROOT_DIR/packaging/portal"
SERVICE=org.freedesktop.impl.portal.desktop.hyprnetshell.service
PAM_POLICY=/etc/pam.d/hyprnetshell

if [ "${1:-}" = --help ] || [ "${1:-}" = -h ]; then
    printf 'Usage: sudo sh install.sh [publish-directory]\n'
    exit 0
fi

if [ "$#" -gt 1 ]; then
    printf 'Usage: sudo sh install.sh [publish-directory]\n' >&2
    exit 2
fi

if [ ! -f "$PUBLISH_DIR/HyprNetShell" ] || [ ! -x "$PUBLISH_DIR/HyprNetShell" ]; then
    printf 'No published HyprNetShell executable in %s. Run ./build.sh publish first.\n' "$PUBLISH_DIR" >&2
    exit 1
fi

if [ "$(id -u)" -ne 0 ]; then
    printf 'Run this installer with sudo; it writes to /usr/local, /usr/share, and /etc/pam.d.\n' >&2
    exit 1
fi

if [ -e "$BIN_PATH" ] || [ -L "$BIN_PATH" ]; then
    if [ ! -L "$BIN_PATH" ] || [ "$(readlink -- "$BIN_PATH")" != "$APP_DIR/HyprNetShell" ]; then
        printf 'Refusing to overwrite an existing command at %s.\n' "$BIN_PATH" >&2
        exit 1
    fi
fi

if [ -f "$PAM_POLICY" ] && [ -r "$PAM_POLICY" ]; then
    install_pam=no
elif [ -e "$PAM_POLICY" ] || [ -L "$PAM_POLICY" ]; then
    printf 'Existing PAM policy at %s is not a readable file. Fix it before installing.\n' "$PAM_POLICY" >&2
    exit 1
elif [ ! -f /etc/pam.d/system-login ] || [ ! -r /etc/pam.d/system-login ]; then
    printf 'The bundled PAM policy needs /etc/pam.d/system-login. Install a distro-appropriate policy at %s first; see Native/pam/README.md.\n' "$PAM_POLICY" >&2
    exit 1
else
    install_pam=yes
fi

install -d -m 755 -- "$APP_DIR" "$(dirname -- "$BIN_PATH")"
cp -R --remove-destination -- "$PUBLISH_DIR/." "$APP_DIR/"
ln -sfnT -- "$APP_DIR/HyprNetShell" "$BIN_PATH"
install -Dm644 -- "$PORTAL_DIR/hyprnetshell.portal" /usr/share/xdg-desktop-portal/portals/hyprnetshell.portal
install -Dm644 -- "$PORTAL_DIR/$SERVICE" "/usr/share/dbus-1/services/$SERVICE"

if [ "$install_pam" = yes ]; then
    install -o root -g root -m 644 -- "$ROOT_DIR/Native/pam/hyprnetshell" "$PAM_POLICY"
    printf 'Installed PAM policy at %s.\n' "$PAM_POLICY"
else
    printf 'Kept existing PAM policy at %s.\n' "$PAM_POLICY"
fi

printf 'Installed %s and registered the portal backend.\n' "$BIN_PATH"
printf 'To enable it for your session, follow %s.\n' "$PORTAL_DIR/README.md"
