using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using QRCoder;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class WifiTab : IMainDialogTab, IDisposable
{
    private const int VISIBLE_NETWORK_COUNT = 7;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);

    private readonly NetworkModuleService service;
    private readonly TextInputCoordinator inputs;

    private readonly Lock _stateLock = new();
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, ModulesCommon.BoxState> _rowStates = [];
    private readonly Dictionary<string, ActionButton> _buttonStates = [];
    private readonly Dictionary<string, ModulesCommon.BoxState> _iconButtonStates = [];
    private readonly Ref<float> _wifiSwitchAnimation = new();
    private readonly TextInputCoordinator.Input _passwordInput;

    private IReadOnlyList<WifiNetworkSnapshot> _networks = [];
    private Task? _scanTask;
    private Task? _operationTask;
    private Task? _shareTask;
    private DateTime _lastScanUtc = DateTime.MinValue;
    private WifiNetworkSnapshot? _passwordNetwork;
    private WifiNetworkSnapshot? _shareNetwork;
    private RawImageData? _qrImage;
    private string _password = "";
    private string? _status;
    private int _firstIndex;
    private int _selectedIndex;
    private bool? _wifiEnabledOverride;
    private bool _disposed;

    internal WifiTab(
        NetworkModuleService service,
        TextInputCoordinator inputs)
    {
        this.service = service;
        this.inputs = inputs;

        _passwordInput = inputs.Create(
            "",
            "",
            "Password",
            int.MaxValue,
            transform: TransformPasswordInput,
            alwaysActive: true,
            textSize: 16);
    }

    public string Id => "wifi";
    public string Title => "Wi-Fi";
    public SvgAsset Icon => Icons.WifiStrength[^1];

    public void Activate()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (inputs.IsActive(_passwordInput))
        {
            inputs.Deactivate();
        }

        lock (_stateLock)
        {
            _passwordNetwork = null;
            _shareNetwork = null;
            _qrImage = null;
            _password = "";
            _status = null;
            inputs.SetValue(_passwordInput, "");
        }

        ScheduleScan(force: true);
    }

    public bool HandleEscape()
    {
        bool cancelShare;
        bool cancelPassword;
        lock (_stateLock)
        {
            cancelShare = _shareNetwork is not null;
            cancelPassword = _passwordNetwork is not null;
        }

        if (cancelShare)
        {
            CancelShare();
            return true;
        }

        if (cancelPassword)
        {
            CancelPassword();
            return true;
        }

        return false;
    }

    public void MoveSelection(SelectionDirection direction)
    {
        if (direction == SelectionDirection.Up)
        {
            MoveSelection(-1);
        }
        else if (direction == SelectionDirection.Down)
        {
            MoveSelection(1);
        }
    }

    public void ActivateSelection()
    {
        WifiNetworkSnapshot? selected;
        lock (_stateLock)
        {
            if (_shareNetwork is not null)
            {
                return;
            }

            if (_passwordNetwork is not null)
            {
                selected = null;
            }
            else
            {
                selected = _selectedIndex >= 0 && _selectedIndex < _networks.Count
                    ? _networks[_selectedIndex]
                    : null;
            }
        }

        if (selected is not null)
        {
            BeginConnect(selected);
        }
        else
        {
            ConnectWithPassword();
        }
    }

    public Node Draw()
    {
        var network = service.Snapshot;
        var wifiEnabled = EffectiveWifiEnabled(network);
        if (wifiEnabled)
        {
            ScheduleScan(force: false);
        }

        IReadOnlyList<WifiNetworkSnapshot> networks;
        WifiNetworkSnapshot? passwordNetwork;
        WifiNetworkSnapshot? shareNetwork;
        RawImageData? qrImage;
        string password;
        string? status;
        int firstIndex;
        bool busy;
        lock (_stateLock)
        {
            networks = _networks;
            passwordNetwork = _passwordNetwork;
            shareNetwork = _shareNetwork;
            qrImage = _qrImage;
            password = _password;
            status = _status;
            firstIndex = _firstIndex;
            busy = _operationTask is { IsCompleted: false } || _shareTask is { IsCompleted: false };
        }

        return new BoxNode() {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Start,
            Style = new Style { Spacing = 12 },
            Children = shareNetwork is not null
                ? [BuildSharePrompt(shareNetwork, qrImage), BuildStatus(status)]
                : passwordNetwork is not null
                    ? [BuildPasswordPrompt(passwordNetwork, password, busy), BuildStatus(status)]
                    : [BuildHeader(network, wifiEnabled), .. BuildNetworks(wifiEnabled, networks, firstIndex, busy), BuildStatus(status)],
        };
    }

    private BoxNode BuildHeader(NetworkSnapshot network, bool enabled) => new BoxNode {
        HorizontalAlignment = ItemsAlignment.Spread,
        VerticalAlignment = ItemsAlignment.Center,
        Children =
        [
            new TextNode(network.Connected && network.Type.Equals("wifi", StringComparison.OrdinalIgnoreCase)
                ? $"Connected to {network.Connection}"
                : "Choose a wireless network", ThemeManager.Current.Text.HeaderSize),
            new BoxNode
            {
                OnClick = network.WifiAvailable ? () => SetWifiEnabled(!enabled) : null,
                VerticalAlignment = ItemsAlignment.Center,
                Style = Style.Spacer,
                Children =
                [
                    new TextNode(enabled ? "On" : "Off", color: ThemeManager.Current.Text.MutedColor),
                    new SwitchNode(enabled, _wifiSwitchAnimation)
                    {
                        OffTrackColor = ThemeManager.Current.Text.MutedColor,
                        OnTrackColor = ThemeManager.Current.Active,
                        KnobColor = ThemeManager.Current.Text,
                    },
                ],
            },
        ],
    };

    private IEnumerable<Node> BuildNetworks(
        bool enabled,
        IReadOnlyList<WifiNetworkSnapshot> networks,
        int firstIndex,
        bool busy)
    {
        yield return ModulesCommon.BuildDivider(ThemeManager.Current.Border, height: 12);
        if (!enabled)
        {
            yield return BuildMessage("Wi-Fi is turned off");
            yield break;
        }

        if (_scanTask is { IsCompleted: false } && networks.Count == 0)
        {
            yield return BuildMessage("Scanning for networks...");
            yield break;
        }

        if (networks.Count == 0)
        {
            yield return BuildMessage("No wireless networks found");
            yield break;
        }

        var content = new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = new Style { Spacing = 8 },
            Children = networks
                .VisibleItems(firstIndex, VISIBLE_NETWORK_COUNT)
                .Select(item => BuildNetworkRow(item.Item, item.Index, busy))
                .ToArray(),
        };
        yield return BoundedListUi.BuildScrollableResults(
            content,
            firstIndex,
            networks.Count,
            VISIBLE_NETWORK_COUNT,
            first =>
            {
                lock (_stateLock)
                {
                    _firstIndex = first;
                    _selectedIndex = Math.Clamp(_selectedIndex, first, first + VISIBLE_NETWORK_COUNT - 1);
                }
            }, _scrollbarDrag);
    }

    private BoxNode BuildNetworkRow(WifiNetworkSnapshot network, int index, bool busy)
    {
        var rowState = _rowStates.GetState(network.Ssid, ThemeManager.Current.Panel);
        var selected = index == _selectedIndex;
        var baseColor = selected ? Color.Lighten(ThemeManager.Current.Panel, 0.1f) : ThemeManager.Current.Panel;
        rowState.UpdateColor(baseColor);
        var security = IsSecured(network) ? network.Security : "Open";

        return new BoxNode() {
            HorizontalAlignment = ItemsAlignment.Spread,
            VerticalAlignment = ItemsAlignment.Center,
            IsHovered = rowState.Hovered,
            OnClick = () => _selectedIndex = index,
            Style = ModulesCommon.ModuleStyle(rowState.Background) with {
                BorderRadius = 8,
                BorderWidth = selected ? ThemeManager.Current.Border.Width : 0,
                Spacing = 8,
            },
            Children =
            [
                new BoxNode(Style.Spacer, verticalAlignment: ItemsAlignment.Center)
                {
                    new RadioButtonNode(network.Active)
                    {
                        SelectedColor = Color.Orange,
                        UnselectedColor = ThemeManager.Current.Text.MutedColor,
                        BackgroundColor = ThemeManager.Current.Panel,
                    },
                    WifiIcon(network.Signal),
                    new BoxNode
                    {
                        Direction = Direction.Vertical,
                        Style = new Style { Spacing = 2 },
                        Children =
                        [
                            new TextNode(network.Ssid, maxWidth: 310),
                            new TextNode(network.SavedConnectionName is null ? security : $"{security} · Saved", 12, ThemeManager.Current.Text.MutedColor),
                        ],
                    },
                },
                new BoxNode(Style.Spacer, verticalAlignment: ItemsAlignment.Center)
                {
                    ActionButton.Build(_buttonStates, $"connect:{network.Ssid}", network.Active ? "Connected" : "Connect",
                        () => BeginConnect(network), isEnabled: !network.Active && !busy, style: MainDialogTabUi.ButtonStyle),
                    ActionButton.Build(_buttonStates, $"forget:{network.Ssid}", "Forget",
                        () => BeginForget(network), isEnabled: network.SavedConnectionName is not null && !busy, style: MainDialogTabUi.ButtonStyle),
                    BuildIconButton(Icons.QrCode, $"share:{network.Ssid}",
                        busy || IsSecured(network) && network.SavedConnectionName is null ? null : () => BeginShare(network)),
                },
            ],
        };
    }

    private BoxNode BuildSharePrompt(WifiNetworkSnapshot network, RawImageData? qrImage) => new BoxNode {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Center,
        Style = new Style { Spacing = 14 },
        Children =
        [
            ModulesCommon.BuildTextWithIcon(Icons.QrCode, $"Share {network.Ssid}", maxTextWidth: 360),
            new TextNode("Scan to connect to this Wi-Fi network", color: ThemeManager.Current.Text.MutedColor),
            qrImage is null
                ? BuildMessage("Reading network credentials...")
                : new BoxNode
                {
                    Style = new Style { BackgroundColor = Color.White, Padding = 12, BorderRadius = 8 },
                    Children = [new ImageNode(qrImage, 320, 320)],
                },
            ActionButton.Build(_buttonStates, "share-back", "Back", CancelShare, style: MainDialogTabUi.ButtonStyle),
        ],
    };

    private BoxNode BuildPasswordPrompt(WifiNetworkSnapshot network, string password, bool busy) => new() {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 14 },
        Children =
        [
            ModulesCommon.BuildTextWithIcon(Icons.Lock, $"Connect to {network.Ssid}", maxTextWidth: 360),
            new TextNode("Enter the network password", color: ThemeManager.Current.Text.MutedColor),
            inputs.Build(_passwordInput),
            new BoxNode
            {
                HorizontalAlignment = ItemsAlignment.End,
                Style = new Style { Spacing = 8 },
                Children =
                [
                    ActionButton.Build(_buttonStates, "password-cancel", "Cancel", CancelPassword, isEnabled: !busy, style: MainDialogTabUi.ButtonStyle),
                    ActionButton.Build(_buttonStates, "password-connect", busy ? "Connecting..." : "Connect",
                        ConnectWithPassword, isEnabled: !busy && password.Length > 0, style: MainDialogTabUi.ButtonStyle),
                ],
            },
        ],
    };


    private BoxNode BuildIconButton(SvgAsset icon, string key, Action? action)
    {
        var state = _iconButtonStates.GetState(key, ThemeManager.Current.Panel).UpdateColor(ThemeManager.Current.Panel);
        return new(34, 34) {
            IsHovered = state.Hovered,
            OnClick = action,
            VerticalAlignment = ItemsAlignment.Center,
            HorizontalAlignment = ItemsAlignment.Center,
            Style = ModulesCommon.ModuleStyle(state.Background) with {
                BorderRadius = 7,
                BorderWidth = 0,
                Padding = 6,
            },
            Children = [new ImageNode(icon, 16, 16, action is null ? ThemeManager.Current.Text.MutedColor : ThemeManager.Current.Text)],
        };
    }

    private Node BuildStatus(string? status) => MainDialogTabUi.BuildStatus(status);

    private BoxNode BuildMessage(string message) => MainDialogTabUi.BuildMessage(message);

    private ImageNode WifiIcon(int? signal) => new(Icons.WifiStrength[signal switch {
        null or <= 25 => 0,
        <= 50 => 1,
        <= 75 => 2,
        _ => 3,
    }], 18, 18, ThemeManager.Current.Text);



    private void MoveSelection(int direction)
    {
        lock (_stateLock)
        {
            BoundedListUi.MoveSelection(
                ref _selectedIndex,
                ref _firstIndex,
                direction,
                _networks.Count,
                VISIBLE_NETWORK_COUNT);
        }
    }

    private void BeginConnect(WifiNetworkSnapshot network)
    {
        if (network.Active)
        {
            return;
        }

        if (network.SavedConnectionName is null && IsSecured(network))
        {
            lock (_stateLock)
            {
                _passwordNetwork = network;
                _password = "";
                _status = null;
                inputs.SetValue(_passwordInput, "");
                inputs.Configure(_passwordInput, submit: _ =>
                {
                    ConnectWithPassword();
                    return false;
                });
                inputs.Activate(_passwordInput);
            }
            return;
        }

        StartOperation(
            cancellationToken => service.ConnectWifiAsync(network.Ssid, null, cancellationToken),
            $"Connecting to {network.Ssid}...");
    }

    private void ConnectWithPassword()
    {
        WifiNetworkSnapshot? network;
        string password;
        lock (_stateLock)
        {
            if (_operationTask is { IsCompleted: false })
            {
                return;
            }

            network = _passwordNetwork;
            password = _password;
        }

        if (network is null || password.Length == 0)
        {
            return;
        }

        StartOperation(
            cancellationToken => service.ConnectWifiAsync(network.Ssid, password, cancellationToken),
            $"Connecting to {network.Ssid}...",
            clearPasswordOnSuccess: true);
    }

    private void BeginForget(WifiNetworkSnapshot network)
    {
        if (network.SavedConnectionName is not { } connectionName)
        {
            return;
        }

        StartOperation(
            cancellationToken => service.ForgetWifiAsync(connectionName, cancellationToken),
            $"Forgetting {network.Ssid}...");
    }

    private void BeginShare(WifiNetworkSnapshot network)
    {
        lock (_stateLock)
        {
            if (_shareTask is { IsCompleted: false })
            {
                return;
            }

            _shareNetwork = network;
            _qrImage = null;
            _status = null;
            if (!IsSecured(network))
            {
                _qrImage = CreateQrImage(CreateWifiPayload(network, ""));
                return;
            }

            if (network.SavedConnectionName is not { } connectionName)
            {
                _status = "This network has no saved password";
                return;
            }

            _shareTask = LoadShareAsync(network, connectionName);
        }
    }

    private async Task LoadShareAsync(WifiNetworkSnapshot network, string connectionName)
    {
        var result = await service.ReadWifiPasswordAsync(connectionName, _lifetime.Token);
        var qrImage = result.Success && result.Password is not null
            ? CreateQrImage(CreateWifiPayload(network, result.Password))
            : null;
        lock (_stateLock)
        {
            _qrImage = qrImage;
            _status = result.Success ? null : result.Error ?? "Could not read the saved password";
        }
    }

    private void CancelShare()
    {
        lock (_stateLock)
        {
            _shareNetwork = null;
            _qrImage = null;
            _status = null;
        }
    }

    private static RawImageData CreateQrImage(string payload)
    {
        const int QUIET_ZONE_MODULES = 4;
        const int PIXELS_PER_MODULE = 8;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var moduleCount = data.ModuleMatrix.Count;
        var imageSize = (moduleCount + QUIET_ZONE_MODULES * 2) * PIXELS_PER_MODULE;
        var pixels = new byte[imageSize * imageSize * 4];
        Array.Fill(pixels, byte.MaxValue);

        for (var moduleY = 0; moduleY < moduleCount; moduleY++)
        {
            for (var moduleX = 0; moduleX < moduleCount; moduleX++)
            {
                if (!data.ModuleMatrix[moduleY][moduleX])
                {
                    continue;
                }

                var startX = (moduleX + QUIET_ZONE_MODULES) * PIXELS_PER_MODULE;
                var startY = (moduleY + QUIET_ZONE_MODULES) * PIXELS_PER_MODULE;
                for (var pixelY = 0; pixelY < PIXELS_PER_MODULE; pixelY++)
                {
                    for (var pixelX = 0; pixelX < PIXELS_PER_MODULE; pixelX++)
                    {
                        var offset = ((startY + pixelY) * imageSize + startX + pixelX) * 4;
                        pixels[offset] = 0;
                        pixels[offset + 1] = 0;
                        pixels[offset + 2] = 0;
                    }
                }
            }
        }

        return new RawImageData(imageSize, imageSize, pixels);
    }

    private static string CreateWifiPayload(WifiNetworkSnapshot network, string password)
    {
        var authentication = !IsSecured(network)
            ? PayloadGenerator.WiFi.Authentication.nopass
            : network.Security.Contains("WEP", StringComparison.OrdinalIgnoreCase)
                ? PayloadGenerator.WiFi.Authentication.WEP
                : PayloadGenerator.WiFi.Authentication.WPA;
        return new PayloadGenerator.WiFi(network.Ssid, password, authentication).ToString();
    }

    private void SetWifiEnabled(bool enabled)
    {
        _wifiEnabledOverride = enabled;
        if (!enabled)
        {
            lock (_stateLock)
            {
                _networks = [];
            }
        }

        StartOperation(
            cancellationToken => service.SetWifiEnabledAsync(enabled, cancellationToken),
            $"Turning Wi-Fi {(enabled ? "on" : "off")}...");
    }

    private void StartOperation(
        Func<CancellationToken, Task<WifiOperationResult>> operation,
        string pendingStatus,
        bool clearPasswordOnSuccess = false)
    {
        lock (_stateLock)
        {
            if (_operationTask is { IsCompleted: false })
            {
                return;
            }

            _status = pendingStatus;
            _operationTask = RunOperationAsync(operation, clearPasswordOnSuccess);
        }
    }

    private async Task RunOperationAsync(
        Func<CancellationToken, Task<WifiOperationResult>> operation,
        bool clearPasswordOnSuccess)
    {
        var result = await operation(_lifetime.Token);
        lock (_stateLock)
        {
            _status = result.Success ? "Done" : result.Error ?? "The Wi-Fi operation failed";
            if (result.Success && clearPasswordOnSuccess)
            {
                _passwordNetwork = null;
                _password = "";
                inputs.SetValue(_passwordInput, "");
                if (inputs.IsActive(_passwordInput))
                {
                    inputs.Deactivate();
                }
            }
        }

        if (result.Success)
        {
            ScheduleScan(force: true);
        }
    }

    private void CancelPassword()
    {
        lock (_stateLock)
        {
            if (_operationTask is { IsCompleted: false })
            {
                return;
            }

            _passwordNetwork = null;
            _password = "";
            _status = null;
            inputs.SetValue(_passwordInput, "");
            if (inputs.IsActive(_passwordInput))
            {
                inputs.Deactivate();
            }
        }
    }

    private void ScheduleScan(bool force)
    {
        lock (_stateLock)
        {
            if (_disposed || _scanTask is { IsCompleted: false } || !force && DateTime.UtcNow - _lastScanUtc < ScanInterval)
            {
                return;
            }

            _lastScanUtc = DateTime.UtcNow;
            _scanTask = ScanAsync();
        }
    }

    private async Task ScanAsync()
    {
        var networks = await service.ScanWifiNetworksAsync(_lifetime.Token);
        if (networks.Count == 0 && !_lifetime.IsCancellationRequested)
        {
            networks = await service.ScanWifiNetworksAsync(_lifetime.Token);
        }

        lock (_stateLock)
        {
            _networks = networks;
            BoundedListUi.Normalize(
                ref _selectedIndex,
                ref _firstIndex,
                networks.Count,
                VISIBLE_NETWORK_COUNT);
        }
    }

    private bool EffectiveWifiEnabled(NetworkSnapshot network)
    {
        if (_wifiEnabledOverride is not { } enabled)
        {
            return network.WifiEnabled;
        }

        if (enabled != network.WifiEnabled)
        {
            return enabled;
        }

        _wifiEnabledOverride = null;
        return network.WifiEnabled;
    }

    private string TransformPasswordInput(string value)
    {
        lock (_stateLock)
        {
            var previousMaskLength = _password.Length;
            if (value.Length >= previousMaskLength &&
                value.AsSpan(0, previousMaskLength).IndexOfAnyExcept('•') < 0)
            {
                _password += value[previousMaskLength..];
            }
            else
            {
                while (_password.Length > value.Length)
                {
                    _password = MainDialogTabUi.RemoveLastTextElement(_password);
                }
            }

            return new string('•', _password.Length);
        }
    }

    private static bool IsSecured(WifiNetworkSnapshot network) =>
        !string.IsNullOrWhiteSpace(network.Security) && network.Security != "--";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (inputs.IsActive(_passwordInput))
        {
            inputs.Deactivate();
        }

        Task? scanTask;
        Task? operationTask;
        Task? shareTask;
        lock (_stateLock)
        {
            _disposed = true;
            scanTask = _scanTask;
            operationTask = _operationTask;
            shareTask = _shareTask;
        }

        _lifetime.Cancel();
        try
        {
            Task.WaitAll(
                [scanTask ?? Task.CompletedTask, operationTask ?? Task.CompletedTask, shareTask ?? Task.CompletedTask],
                TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _lifetime.Dispose();
    }
}
