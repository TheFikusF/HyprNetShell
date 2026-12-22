using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Assets;

public static partial class Icons
{
    [SvgAsset(
        "assets/icons/lucide/wifi-zero.svg",
        "assets/icons/lucide/wifi-low.svg",
        "assets/icons/lucide/wifi-high.svg",
        "assets/icons/lucide/wifi.svg")]
    public static partial SvgAsset[] WifiStrength { get; }

    [SvgAsset("assets/icons/lucide/wifi-off.svg")]
    public static partial SvgAsset WifiOff { get; }

    [SvgAsset("assets/icons/lucide/file-output.svg")]
    public static partial SvgAsset Export { get; }

    [SvgAsset("assets/icons/lucide/qr-code.svg")]
    public static partial SvgAsset QrCode { get; }

    [SvgAsset("assets/icons/lucide/ethernet-port.svg")]
    public static partial SvgAsset Ethernet { get; }

    [SvgAsset("assets/icons/lucide/globe.svg")]
    public static partial SvgAsset Globe { get; }

    [SvgAsset("assets/icons/lucide/bluetooth.svg")]
    public static partial SvgAsset Bluetooth { get; }

    [SvgAsset("assets/icons/lucide/bluetooth-connected.svg")]
    public static partial SvgAsset BluetoothConnected { get; }

    [SvgAsset("assets/icons/lucide/bluetooth-off.svg")]
    public static partial SvgAsset BluetoothOff { get; }

    [SvgAsset("assets/icons/lucide/bluetooth-searching.svg")]
    public static partial SvgAsset BluetoothSearching { get; }

    [SvgAsset(
        "assets/icons/lucide/volume.svg",
        "assets/icons/lucide/volume-1.svg",
        "assets/icons/lucide/volume-2.svg")]
    public static partial SvgAsset[] VolumeLevels { get; }

    [SvgAsset("assets/icons/lucide/volume-x.svg")]
    public static partial SvgAsset VolumeMuted { get; }

    [SvgAsset("assets/icons/lucide/volume-off.svg")]
    public static partial SvgAsset VolumeOff { get; }

    [SvgAsset("assets/icons/lucide/mic.svg")]
    public static partial SvgAsset Microphone { get; }

    [SvgAsset("assets/icons/lucide/mic-off.svg")]
    public static partial SvgAsset MicrophoneOff { get; }

    [SvgAsset(
        "assets/icons/lucide/eighth-notes.svg",
        "assets/icons/lucide/eighth-note.svg")]
    public static partial SvgAsset[] MusicNotes { get; }

    [SvgAsset("assets/icons/lucide/shuffle.svg")]
    public static partial SvgAsset Shuffle { get; }

    [SvgAsset("assets/icons/lucide/repeat.svg")]
    public static partial SvgAsset Repeat { get; }

    [SvgAsset("assets/icons/lucide/repeat-1.svg")]
    public static partial SvgAsset RepeatOne { get; }

    [SvgAsset("assets/icons/lucide/headphones.svg")]
    public static partial SvgAsset Headphones { get; }

    [SvgAsset("assets/icons/lucide/speaker.svg")]
    public static partial SvgAsset Speaker { get; }

    [SvgAsset("assets/icons/lucide/headset.svg")]
    public static partial SvgAsset Headset { get; }

    [SvgAsset("assets/icons/lucide/mouse.svg")]
    public static partial SvgAsset Mouse { get; }

    [SvgAsset("assets/icons/lucide/gamepad-2.svg")]
    public static partial SvgAsset Gamepad { get; }

    [SvgAsset("assets/icons/lucide/smartphone.svg")]
    public static partial SvgAsset Smartphone { get; }

    [SvgAsset("assets/icons/lucide/tablet.svg")]
    public static partial SvgAsset Tablet { get; }

    [SvgAsset("assets/icons/lucide/laptop.svg")]
    public static partial SvgAsset Laptop { get; }

    [SvgAsset("assets/icons/lucide/monitor.svg")]
    public static partial SvgAsset Monitor { get; }

    [SvgAsset("assets/icons/lucide/watch.svg")]
    public static partial SvgAsset Watch { get; }

    [SvgAsset("assets/icons/lucide/camera.svg")]
    public static partial SvgAsset Camera { get; }

    [SvgAsset("assets/icons/lucide/screen-share.svg")]
    public static partial SvgAsset ScreenShare { get; }

    [SvgAsset("assets/icons/lucide/printer.svg")]
    public static partial SvgAsset Printer { get; }

    [SvgAsset("assets/icons/lucide/app-window.svg")]
    public static partial SvgAsset Application { get; }

    [SvgAsset("assets/icons/lucide/calculator.svg")]
    public static partial SvgAsset Calculator { get; }

    [SvgAsset("assets/icons/lucide/search.svg")]
    public static partial SvgAsset Search { get; }

    [SvgAsset("assets/icons/lucide/book-open-text.svg")]
    public static partial SvgAsset Dictionary { get; }

    [SvgAsset("assets/icons/lucide/clipboard.svg")]
    public static partial SvgAsset Clipboard { get; }

    [SvgAsset("assets/icons/lucide/notebook-pen.svg")]
    public static partial SvgAsset Notes { get; }

    [SvgAsset("assets/icons/lucide/archive.svg")]
    public static partial SvgAsset Archive { get; }

    [SvgAsset("assets/icons/lucide/archive-x.svg")]
    public static partial SvgAsset ArchiveX { get; }

    [SvgAsset("assets/icons/lucide/pin.svg")]
    public static partial SvgAsset Pin { get; }

    [SvgAsset("assets/icons/lucide/pin-off.svg")]
    public static partial SvgAsset PinOff { get; }

    [SvgAsset("assets/icons/lucide/wallpaper.svg")]
    public static partial SvgAsset Wallpaper { get; }

    [SvgAsset("assets/icons/lucide/settings.svg")]
    public static partial SvgAsset Settings { get; }

    [SvgAsset("assets/icons/lucide/users.svg")]
    public static partial SvgAsset Accounts { get; }

    [SvgAsset("assets/icons/lucide/bot.svg")]
    public static partial SvgAsset Bot { get; }

    [SvgAsset("assets/icons/lucide/panels-top-left.svg")]
    public static partial SvgAsset CompositeWindow { get; }

    [SvgAsset("assets/icons/lucide/plus.svg")]
    public static partial SvgAsset Add { get; }

    [SvgAsset("assets/icons/lucide/minus.svg")]
    public static partial SvgAsset Minus { get; }

    [SvgAsset("assets/icons/lucide/save.svg")]
    public static partial SvgAsset Save { get; }

    public static SvgAsset Delete => Trash;

    [SvgAsset("assets/icons/lucide/power.svg")]
    public static partial SvgAsset Power { get; }

    [SvgAsset("assets/icons/lucide/power-off.svg")]
    public static partial SvgAsset PowerOff { get; }

    [SvgAsset("assets/icons/lucide/rotate-ccw.svg")]
    public static partial SvgAsset Reboot { get; }

    [SvgAsset("assets/icons/lucide/lock.svg")]
    public static partial SvgAsset Lock { get; }

    [SvgAsset("assets/icons/lucide/lock-open.svg")]
    public static partial SvgAsset LockOpen { get; }

    [SvgAsset("assets/icons/lucide/log-out.svg")]
    public static partial SvgAsset LogOut { get; }

    [SvgAsset("assets/icons/lucide/copy.svg")]
    public static partial SvgAsset Copy { get; }

    [SvgAsset("assets/icons/lucide/check.svg")]
    public static partial SvgAsset Check { get; }

    [SvgAsset(
        "assets/icons/lucide/battery.svg",
        "assets/icons/lucide/battery-low.svg",
        "assets/icons/lucide/battery-medium.svg",
        "assets/icons/lucide/battery-full.svg")]
    public static partial SvgAsset[] BatteryLevels { get; }

    [SvgAsset("assets/icons/lucide/battery-exclamation-point.svg")]
    public static partial SvgAsset BatteryWarning { get; }

    [SvgAsset("assets/icons/lucide/battery-charging.svg")]
    public static partial SvgAsset BatteryCharging { get; }

    [SvgAsset("assets/icons/lucide/zap.svg")]
    public static partial SvgAsset Lightning { get; }

    [SvgAsset("assets/icons/lucide/cpu.svg")]
    public static partial SvgAsset CPU { get; }

    [SvgAsset("assets/icons/lucide/memory-stick.svg")]
    public static partial SvgAsset RAM { get; }

    [SvgAsset("assets/icons/lucide/thermometer.svg")]
    public static partial SvgAsset Temperature { get; }

    [SvgAsset("assets/icons/lucide/sun.svg", "assets/icons/lucide/sun-medium.svg", "assets/icons/lucide/sun-dim.svg")]
    public static partial SvgAsset[] Brightness { get; }

    [SvgAsset("assets/icons/lucide/keyboard.svg")]
    public static partial SvgAsset Keyboard { get; }

    [SvgAsset("assets/icons/lucide/play.svg")]
    public static partial SvgAsset Play { get; }

    [SvgAsset("assets/icons/lucide/pause.svg")]
    public static partial SvgAsset Pause { get; }

    [SvgAsset("assets/icons/lucide/skip-forward.svg")]
    public static partial SvgAsset SkipForward { get; }

    [SvgAsset("assets/icons/lucide/skip-back.svg")]
    public static partial SvgAsset SkipBack { get; }

    [SvgAsset("assets/icons/lucide/calendar-days.svg")]
    public static partial SvgAsset Calendar { get; }

    [SvgAsset("assets/icons/lucide/chevron-left.svg")]
    public static partial SvgAsset ChevronLeft { get; }

    [SvgAsset("assets/icons/lucide/chevron-right.svg")]
    public static partial SvgAsset ChevronRight { get; }

    [SvgAsset("assets/icons/lucide/chevron-down.svg")]
    public static partial SvgAsset ChevronDown { get; }

    [SvgAsset("assets/icons/lucide/chevron-up.svg")]
    public static partial SvgAsset ChevronUp { get; }

    [SvgAsset("assets/icons/lucide/alarm-clock.svg")]
    public static partial SvgAsset AlarmClock { get; }

    [SvgAsset("assets/icons/lucide/timer.svg")]
    public static partial SvgAsset Timer { get; }

    [SvgAsset("assets/icons/lucide/timer-reset.svg")]
    public static partial SvgAsset Stopwatch { get; }

    [SvgAsset("assets/icons/lucide/clock.svg")]
    public static partial SvgAsset Clock { get; }

    [SvgAsset("assets/icons/lucide/cloud-sun.svg")]
    public static partial SvgAsset CloudSun { get; }

    [SvgAsset("assets/icons/lucide/bell.svg")]
    public static partial SvgAsset Bell { get; }

    [SvgAsset("assets/icons/lucide/bell-off.svg")]
    public static partial SvgAsset BellOff { get; }

    [SvgAsset("assets/icons/lucide/grip-vertical.svg")]
    public static partial SvgAsset GripVertical { get; }

    [SvgAsset("assets/icons/lucide/x.svg")]
    public static partial SvgAsset X { get; }

    [SvgAsset("assets/icons/lucide/trash.svg")]
    public static partial SvgAsset Trash { get; }

    [SvgAsset("assets/icons/lucide/info.svg")]
    public static partial SvgAsset Info { get; }

    [SvgAsset("assets/icons/lucide/leaf.svg")]
    public static partial SvgAsset Leaf { get; }

    [SvgAsset("assets/icons/lucide/scale.svg")]
    public static partial SvgAsset Scale { get; }

    [SvgAsset("assets/icons/lucide/flame.svg")]
    public static partial SvgAsset Flame { get; }

    [SvgAsset("assets/icons/lucide/arrow-up.svg")]
    public static partial SvgAsset ArrowUp { get; }

    [SvgAsset("assets/icons/lucide/arrow-down.svg")]
    public static partial SvgAsset ArrowDown { get; }

    [SvgAsset("assets/icons/lucide/hard-drive.svg")]
    public static partial SvgAsset HardDrive { get; }

    [SvgAsset("assets/icons/lucide/gpu.svg")]
    public static partial SvgAsset GPU { get; }

    [SvgAsset("assets/icons/lucide/square-activity.svg")]
    public static partial SvgAsset SquareActivity { get; }

    [SvgAsset("assets/icons/lucide/folder.svg")]
    public static partial SvgAsset Folder { get; }

    [SvgAsset("assets/icons/lucide/folder-bookmark.svg")]
    public static partial SvgAsset FolderBookmark { get; }

    [SvgAsset("assets/icons/lucide/folder-clock.svg")]
    public static partial SvgAsset FolderClock { get; }

    [SvgAsset("assets/icons/lucide/folder-down.svg")]
    public static partial SvgAsset FolderDown { get; }

    [SvgAsset("assets/icons/lucide/images.svg")]
    public static partial SvgAsset Images { get; }

    [SvgAsset("assets/icons/lucide/file.svg")]
    public static partial SvgAsset File { get; }

    [SvgAsset("assets/icons/lucide/folder-up.svg")]
    public static partial SvgAsset FolderUp { get; }

    [SvgAsset("assets/icons/lucide/house.svg")]
    public static partial SvgAsset House { get; }

    [SvgAsset("assets/icons/lucide/arrow-right.svg")]
    public static partial SvgAsset ArrowRight { get; }

    [SvgAsset("assets/icons/lucide/file-text.svg")]
    public static partial SvgAsset FileText { get; }

    [SvgAsset("assets/icons/lucide/file-code.svg")]
    public static partial SvgAsset FileCode { get; }

    [SvgAsset("assets/icons/lucide/file-archive.svg")]
    public static partial SvgAsset FileArchive { get; }

    [SvgAsset("assets/icons/lucide/file-image.svg")]
    public static partial SvgAsset FileImage { get; }

    [SvgAsset("assets/icons/lucide/file-spreadsheet.svg")]
    public static partial SvgAsset FileSpreadsheet { get; }

    [SvgAsset("assets/icons/lucide/film.svg")]
    public static partial SvgAsset Film { get; }

    [SvgAsset("assets/icons/lucide/pencil-sparkles.svg")]
    public static partial SvgAsset PencilSparkles { get; }

    [SvgAsset("assets/icons/lucide/face-angry.svg")]
    public static partial SvgAsset FaceAngry { get; }

    [SvgAsset("assets/icons/lucide/face-slightly-frowning.svg")]
    public static partial SvgAsset FaceSlightlyFrowning { get; }

    [SvgAsset("assets/icons/lucide/face-neutral.svg")]
    public static partial SvgAsset FaceNeutral { get; }

    [SvgAsset("assets/icons/lucide/face-slightly-smiling.svg")]
    public static partial SvgAsset FaceSlightlySmiling { get; }

    [SvgAsset("assets/icons/lucide/face-grinning.svg")]
    public static partial SvgAsset FaceGrinning { get; }
}
