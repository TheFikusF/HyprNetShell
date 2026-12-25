using System.Diagnostics;
using System.Net;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.Core.Configuration;
using HyprNetShell.Core.Features.Hyprland;
using HyprNetShell.Core.Features.KdeConnect;
using HyprNetShell.Core.Features.OnlineAccounts;
using HyprNetShell.Core.Features.Sni;
using HyprNetShell.Core.Features.Spotify;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.Core.Models;
using HyprNetShell.Core.Overview;
using HyprNetShell.Core.Platform;
using HyprNetShell.Core.Services;
using HyprNetShell.GUI;
using HyprNetShell.Rendering;
using HyprNetShell.Native.Interop.Authorization;

namespace HyprNetShell.Core.Bar;

public sealed class StatusBarServices : IDisposable
{
    private sealed class ScheduledService(
        IBarDataService service,
        TimeSpan interval,
        TimeSpan? timeout = null)
    {
        private readonly long _intervalTicks = Math.Max(1, (long)Math.Ceiling(interval.TotalSeconds * Stopwatch.Frequency));
        private long _nextRefreshTimestamp;

        public IBarDataService Service { get; } = service;
        public TimeSpan Timeout { get; } = timeout ?? TimeSpan.FromSeconds(2);

        public bool TrySchedule(long timestamp)
        {
            if (timestamp < _nextRefreshTimestamp)
            {
                return false;
            }

            _nextRefreshTimestamp = timestamp > long.MaxValue - _intervalTicks
                ? long.MaxValue
                : timestamp + _intervalTicks;

            return true;
        }
    }


    private static readonly TimeSpan FastSampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TrayRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AudioFallbackInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CalendarRefreshInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan ChatGptUsageRefreshInterval = TimeSpan.FromMinutes(5);

    private readonly IReadOnlyCollection<ScheduledService> _scheduledServices;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<ScheduledService> _dueServicesBuffer = [];
    private Task? _refreshTask;
    private Task<bool>? _cornerRadiusUpdate;
    private Task<bool>? _borderWidthUpdate;
    private bool _connectionNotificationsInitialized;
    private bool _lastNetworkConnected;
    private string _lastNetworkConnection = "";
    private HashSet<string> _lastConnectedBluetoothDevices = new(StringComparer.OrdinalIgnoreCase);

    private BluetoothSnapshot? _lastBluetoothSnapshot;
    private int _lockScreenRequested;
    private bool _screensaverRequested;
    private long _idleInhibitedUntil;
    private long _logoutInhibitedUntil;
    private long _lastSecretCopyNoticeTimestamp = -1000;
    private bool _disposed;

    internal HistoryStore History { get; }
    internal ShellMcpServer Mcp { get; }
    internal TabsService Tabs { get; }
    internal CompositeWindowConfiguration CompositeWindowConfiguration { get; }
    internal CompositeWindowService CompositeWindows { get; }
    internal Hyprctl Hyprctl { get; }
    internal HyprlandService Hyprland { get; }
    internal UrlLauncher UrlLauncher { get; }

    internal NotificationService Notifications { get; }
    internal ScreenshotService Screenshots { get; }
    internal MusicModuleService Music { get; }
    internal SpotifyPlaybackService Spotify { get; }
    internal ClipboardHistoryService ClipboardHistory { get; }
    internal KdeConnectService KdeConnect { get; }
    internal WallpaperModuleService Wallpapers { get; }
    internal SniTrayService Tray { get; }
    internal DisplayControlsModuleService DisplayControls { get; }
    internal NetworkModuleService Network { get; }
    private PipeWireGraphService PipeWireGraph { get; }
    internal AudioModuleService Audio { get; }
    internal PrivacyModuleService Privacy { get; }
    internal BluetoothModuleService Bluetooth { get; }
    internal BatteryModuleService Battery { get; }
    internal DeviceBatteryService DeviceBatteries { get; }
    internal SystemStatsModuleService SystemStats { get; }
    internal DriveHealthService DriveHealth { get; }
    internal WeatherService Weather { get; }
    internal CalendarService Calendar { get; }
    internal ClockToolsService ClockTools { get; }

    internal DictionaryService Dictionary { get; }
    internal OnlineAccountsService OnlineAccounts { get; }
    internal ChatGptUsageService ChatGptUsage { get; }

    public DialogService Dialogs { get; }
    public FileChooserPopup FileChooser { get; }
    public AppChooserPopup AppChooser { get; }

    public string? FocusedMonitorName => Hyprland.Snapshot.MonitorWorkspaces
        .FirstOrDefault(monitor => monitor.Current)?.Name;

    public IWindowThumbnailService WindowThumbnails { get; }

    public OverviewController Overview { get; }
    public int? CornerRadius => Hyprland.CornerRadius;
    internal int? HyprlandBorderWidth => Hyprland.BorderWidth;
    internal bool ScreenCornersEnabled => AppConfigurationStore.Shared.Snapshot.Visuals?.ScreenCornersEnabled != false;
    public uint ScreensaverTimeoutMs => AppConfigurationStore.Shared.Snapshot.ScreensaverEnabled &&
        Environment.TickCount64 >= Volatile.Read(ref _idleInhibitedUntil)
        ? (uint)AppConfigurationStore.Shared.Snapshot.ScreensaverMinutes * 60000u : 0;


    public StatusBarServices(IWindowThumbnailBackend? windowThumbnailBackend = null,
        Func<byte[], CancellationToken, Task<bool>>? copySensitive = null,
        DesktopAuthorization? authorization = null)
    {

        WindowThumbnails = new WindowThumbnailService(windowThumbnailBackend);
        History = new HistoryStore();
        Hyprctl = new Hyprctl();
        Hyprland = new HyprlandService(Hyprctl);

        Dialogs = new DialogService();
        UrlLauncher = new UrlLauncher(Hyprland, Hyprctl, Dialogs.RequestClose);
        ClipboardHistory = new ClipboardHistoryService(History, copySensitive);
        FileChooser = new FileChooserPopup(Dialogs, ClipboardHistory);
        AppChooser = new AppChooserPopup(Dialogs, ClipboardHistory);
        Notifications = new NotificationService(Hyprland, Hyprctl, History, ClipboardHistory);
        History.NoteAdded += ShowNoteAddedNotification;
        Mcp = new ShellMcpServer(History, authorization);
        ClipboardHistory.Copied += ShowClipboardNotification;
        Screenshots = new ScreenshotService(Hyprctl);

        DisplayControls = new DisplayControlsModuleService();
        Wallpapers = new WallpaperModuleService();
        Network = new NetworkModuleService();
        PipeWireGraph = new PipeWireGraphService();
        Audio = new AudioModuleService(PipeWireGraph);
        Privacy = new PrivacyModuleService(Audio, PipeWireGraph);
        Bluetooth = new BluetoothModuleService();
        Battery = new BatteryModuleService(authorization: authorization);
        SystemStats = new SystemStatsModuleService();
        DriveHealth = new DriveHealthService(authorization);
        Weather = new WeatherService(UrlLauncher);
        OnlineAccounts = new OnlineAccountsService(UrlLauncher);
        Calendar = new CalendarService(OnlineAccounts);
        ClockTools = new ClockToolsService(Calendar, Notifications);
        Dictionary = new DictionaryService();
        ChatGptUsage = new ChatGptUsageService(OnlineAccounts);
        Spotify = new SpotifyPlaybackService(OnlineAccounts);
        Music = new MusicModuleService(Spotify);
        Overview = new OverviewController(Hyprland, Hyprctl, WindowThumbnails, () => Wallpapers.CurrentWallpaper, ClipboardHistory, Music);
        KdeConnect = new KdeConnectService(ClipboardHistory, Notifications);
        DeviceBatteries = new DeviceBatteryService(Battery, Bluetooth, KdeConnect, Notifications);
        Tray = new SniTrayService();

        Tabs = new TabsService(
            History,
            authorization,
            ClipboardHistory,
            KdeConnect,
            Hyprctl,
            UrlLauncher,
            Network,
            Bluetooth,
            Wallpapers,
            Weather,
            Calendar,
            Dictionary,
            Notifications,
            Dialogs.Close);
        CompositeWindowConfiguration = new CompositeWindowConfiguration(Tabs.Tabs);
        Dialogs.Register(new CompositeWindow(Tabs.Inputs));
        CompositeWindows = new CompositeWindowService(
            CompositeWindowConfiguration,
            Tabs,
            Dialogs,
            Hyprctl);

        Dialogs.Register(new ShortcutHelpDialog(Hyprctl, Dialogs.Close));
        Dialogs.Register(new SettingsDialog(
            this,
            CompositeWindowConfiguration,
            Tabs,
            tabs => Dialogs.Open<CompositeWindow>(tabs)));

        OnlineAccounts.AuthorizationCallbackReceived += HandleAuthorizationCallbackReceived;
        OnlineAccounts.EnsureInitialized();

        _scheduledServices =
        [
            new(Network, RecoveryInterval),
            new(Audio, AudioFallbackInterval),
            new(Privacy, FastSampleInterval),
            new(DisplayControls, FastSampleInterval),
            new(Bluetooth, RecoveryInterval),
            new(Battery, FastSampleInterval),
            new(SystemStats, FastSampleInterval),

            new(Tray, TrayRefreshInterval),
            new(Calendar, CalendarRefreshInterval, TimeSpan.FromSeconds(40)),
            new(ChatGptUsage, ChatGptUsageRefreshInterval, TimeSpan.FromSeconds(10)),
        ];
    }


    private void HandleAuthorizationCallbackReceived()
    {
        if (!_disposed)
        {
            Dialogs.RequestOpen<SettingsDialog>();
        }
    }


    public void RefreshInhibitors(uint flags)
    {
        // Expire the backend's lease if it exits before sending the final release.
        var expires = Environment.TickCount64 + 6000;
        Volatile.Write(ref _idleInhibitedUntil, (flags & 8) != 0 ? expires : 0);
        Volatile.Write(ref _logoutInhibitedUntil, (flags & 1) != 0 ? expires : 0);
    }

    internal bool IsLogoutInhibited() => Environment.TickCount64 < Volatile.Read(ref _logoutInhibitedUntil);

    internal void RequestScreensaver() => _screensaverRequested = true;

    public bool TakeScreensaverRequest()
    {
        var requested = _screensaverRequested;
        _screensaverRequested = false;
        return requested;
    }

    internal void RequestLockScreen() => Interlocked.Exchange(ref _lockScreenRequested, 1);

    public bool TryTakeLockScreenRequest()
    {
        if (Interlocked.Exchange(ref _lockScreenRequested, 0) == 0)
        {
            return false;
        }

        Tabs.LockAll();
        return true;
    }

    public bool TryTakeScreenshotRequest(out ScreenshotMode mode) => Screenshots.TryTakeRequest(out mode);

    public async Task<bool> SetPortalWallpaperAsync(string path, CancellationToken cancellationToken)
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!;
        var copy = Path.Combine(runtime, "hyprnetshell", $"wallpaper-{Guid.NewGuid():N}");
        var applied = false;
        try
        {
            await using (var source = File.OpenRead(path))
            await using (var destination = new FileStream(copy, new FileStreamOptions {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                await source.CopyToAsync(destination, cancellationToken);
            }

            applied = await Wallpapers.SetWallpaperAsync(copy, cancellationToken);
            return applied;
        }
        finally
        {
            if (!applied)
            {
                File.Delete(copy);
            }
        }
    }

    public void ShowShellNotification(
        string title,
        string body,
        string iconName = "",
        bool storeInHistory = false,
        EncodedImageData? image = null,
        bool showImageAsPreview = false,
        bool showCopyActions = false,
        IReadOnlyList<ShellNotificationAction>? actions = null) =>
        Notifications.ShowLocal(title, body, iconName, storeInHistory, image, showImageAsPreview,
            showCopyActions: showCopyActions, actions: actions);

    public bool CopyWithoutClipboardNotification(byte[] data, Func<bool> copy) =>
        ClipboardHistory.CopyWithoutNotification(data, copy);

    private void ShowNoteAddedNotification() =>
        Notifications.ShowLocal("Note added", "", "notebook-pen", storeInHistory: false);

    private void ShowClipboardNotification(ClipboardHistoryService.CopyNotice notice)
    {
        if (notice.IsSensitive)
        {
            // An explicit sensitive copy can also be reported by the Wayland watcher.
            var now = Environment.TickCount64;
            if (now - Interlocked.Exchange(ref _lastSecretCopyNoticeTimestamp, now) >= 1000)
            {
                Notifications.ShowLocal("A secret is copied!", "", "lock", storeInHistory: false);
            }

            return;
        }

        var body = notice.Text is null ? "" : WebUtility.HtmlEncode(DisplayPreview.Bound(notice.Text));
        Notifications.ShowLocal(notice.Image is null ? "Copied to clipboard" : "Image copied", body, "copy",
            storeInHistory: false, image: notice.Image, showImageAsPreview: notice.Image is not null);
    }

    public void RefreshState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ClockTools.Tick();
        var theme = ThemeManager.Current;
        if (HyprlandBorderWidth is { } width && theme.Border.Width != width)
        {
            ThemeManager.Current = theme with { Border = theme.Border with { Width = width } };
        }

        CheckConnectionNotifications();
        DeviceBatteries.Refresh();
        if (_refreshTask is { IsCompleted: false })
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        _dueServicesBuffer.Clear();
        foreach (var scheduled in _scheduledServices.Where(x => x.TrySchedule(now)))
        {
            _dueServicesBuffer.Add(scheduled);
        }

        if (_dueServicesBuffer.Count > 0)
        {
            _refreshTask = RefreshStateAsync(_lifetime.Token);
        }
    }



    private void CheckConnectionNotifications()
    {
        var network = Network.Snapshot;
        var bluetooth = Bluetooth.Snapshot;

        if (!_connectionNotificationsInitialized)
        {
            if (!network.WifiAvailable && !bluetooth.Available)
            {
                return;
            }

            _connectionNotificationsInitialized = true;
            _lastNetworkConnected = network.Connected;
            _lastNetworkConnection = network.Connection;
            _lastConnectedBluetoothDevices = bluetooth.Devices
                .Where(device => device.Connected)
                .Select(device => device.Address)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _lastBluetoothSnapshot = bluetooth;
            return;
        }

        if (network.Connected && (!_lastNetworkConnected ||
            !string.Equals(network.Connection, _lastNetworkConnection, StringComparison.Ordinal)))
        {
            Notifications.ShowLocal("Network connected", network.Connection, "wifi", storeInHistory: false);
        }
        else if (!network.Connected && _lastNetworkConnected)
        {
            Notifications.ShowLocal("Network disconnected", _lastNetworkConnection, "wifi-off", storeInHistory: false);
        }

        if (!ReferenceEquals(bluetooth, _lastBluetoothSnapshot))
        {
            var connectedBluetooth = bluetooth.Devices
                .Where(device => device.Connected)
                .ToDictionary(device => device.Address, device => device.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var device in connectedBluetooth.Where(device => !_lastConnectedBluetoothDevices.Contains(device.Key)))
            {
                Notifications.ShowLocal("Bluetooth connected", device.Value, "bluetooth-connected", storeInHistory: false);
            }
            foreach (var address in _lastConnectedBluetoothDevices.Where(address => !connectedBluetooth.ContainsKey(address)))
            {
                Notifications.ShowLocal("Bluetooth disconnected", address, "bluetooth-off", storeInHistory: false);
            }

            _lastConnectedBluetoothDevices = connectedBluetooth.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _lastBluetoothSnapshot = bluetooth;
        }

        _lastNetworkConnected = network.Connected;
        _lastNetworkConnection = network.Connection;

    }


    private async Task RefreshStateAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var refreshTasks = new Task[_dueServicesBuffer.Count];
            for (var index = 0; index < _dueServicesBuffer.Count; index++)
            {
                refreshTasks[index] = RefreshScheduledServiceAsync(_dueServicesBuffer[index], cancellationToken);
            }

            await Task.WhenAll(refreshTasks);
        }
        catch (Exception exception)
        {
            AppLogger.Warning("StatusBar", "Could not refresh bar services; keeping their previous state", exception);
        }
    }

    private static async Task RefreshScheduledServiceAsync(
        ScheduledService scheduled,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(scheduled.Timeout);
        try
        {
            await scheduled.Service.RefreshAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            AppLogger.Warning(
                "StatusBar",
                $"{scheduled.Service.GetType().Name} refresh timed out; keeping existing service state");
        }
    }

    public int GetScreenCornerRadius(string outputName)
    {
        var radius = CornerRadius.GetValueOrDefault();
        if (!ScreenCornersEnabled || radius <= 0)
        {
            return 0;
        }

        var snapshot = Hyprland.Snapshot;
        var monitor = snapshot.MonitorWorkspaces.FirstOrDefault(monitor => monitor.Name == outputName);
        return monitor is not null && !snapshot.Windows.Any(window => window.IsFullscreen &&
            window.WorkspaceId != 0 && (window.WorkspaceId == monitor.ActiveWorkspaceId ||
                                        window.WorkspaceId == monitor.SpecialWorkspaceId))
            ? radius : 0;
    }

    internal Task<bool> SetCornerRadiusAsync(int radius) =>
        _cornerRadiusUpdate = Hyprland.SetCornerRadiusAsync(radius, _lifetime.Token);

    internal Task<bool> SetHyprlandBorderWidthAsync(int width) =>
        _borderWidthUpdate = Hyprland.SetBorderWidthAsync(width, _lifetime.Token);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        try
        {
            if (!Task.WhenAll(_refreshTask ?? Task.CompletedTask, _cornerRadiusUpdate ?? Task.CompletedTask,
                    _borderWidthUpdate ?? Task.CompletedTask).Wait(TimeSpan.FromMilliseconds(2500)))
            {
                AppLogger.Warning("StatusBar", "Bar service refresh did not stop before shutdown");
            }
        }
        catch (Exception exception)
        {
            AppLogger.Warning("StatusBar", "Bar service refresh did not stop cleanly", exception);
        }

        OnlineAccounts.AuthorizationCallbackReceived -= HandleAuthorizationCallbackReceived;
        Overview.Dispose();
        WindowThumbnails.Dispose();
        CompositeWindows.Dispose();
        Dialogs.Dispose();
        Tabs.Dispose();
        Tray.Dispose();
        KdeConnect.Dispose();
        ClipboardHistory.Copied -= ShowClipboardNotification;
        ClipboardHistory.Dispose();
        Music.Dispose();
        Spotify.Dispose();
        ChatGptUsage.Dispose();
        ClockTools.Dispose();
        Calendar.Dispose();
        OnlineAccounts.Dispose();
        Weather.Dispose();
        DriveHealth.Dispose();
        Battery.Dispose();
        Bluetooth.Dispose();
        Privacy.Dispose();
        Audio.Dispose();
        PipeWireGraph.Dispose();
        Network.Dispose();
        Wallpapers.Dispose();
        DisplayControls.Dispose();

        Screenshots.Dispose();
        Mcp.Dispose();
        History.NoteAdded -= ShowNoteAddedNotification;
        Notifications.Dispose();
        UrlLauncher.Dispose();
        Hyprland.Dispose();
        Hyprctl.Dispose();
        History.Dispose();
        AppConfigurationStore.Shared.Flush();
        _lifetime.Dispose();
    }
}
