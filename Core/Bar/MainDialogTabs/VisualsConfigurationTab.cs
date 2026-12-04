using System.Globalization;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Configuration;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class VisualsConfigurationTab : IMainDialogTab
{
    private sealed class NumberField
    {
        private readonly TextInputCoordinator _inputs;
        private readonly TextInputCoordinator.Input _input;
        private readonly StepperButtons _buttons;
        private readonly Func<int?> _read;
        private readonly Func<int, Task<bool>> _write;

        private int? _observed;
        private string? _error;
        private Task<bool>? _pending;

        public NumberField(TextInputCoordinator inputs, string label, Func<int?> read,
            Func<int, Task<bool>> write)
        {
            _inputs = inputs;
            _read = read;
            _write = write;

            _input = inputs.Create(label, "", "Enter a value", 10, pasteReplacesValue: true);
            _buttons = new(() => Parse(_input.Value) ?? _read(), Step, 1);
            inputs.Configure(_input, valueChanged: _ => _error = null, submit: Submit);
        }

        public void Activate()
        {
            if (_pending is null)
            {
                _error = null;
                Sync(_read());
            }
        }

        public BoxNode Draw()
        {
            var value = _read();
            if (_pending is { IsCompleted: true } pending)
            {
                _pending = null;
                if (!pending.IsCompletedSuccessfully || !pending.Result)
                {
                    _error = $"Could not set {_input.Label}.";
                    Sync(value);
                }
            }

            if (_pending is null && !_inputs.IsActive(_input) && value != _observed)
            {
                Sync(value);
            }

            return new BoxNode {
                Flex = 1,
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = new Style { Spacing = 4 },
                OptionalChildren =
                [
                    _inputs.Build(_input, rightWidget: _buttons.Build(enabled: _pending is null)),
                    _pending is not null ? new TextNode("Applying…", color: ThemeManager.Current.Text.MutedColor) : null,
                    _error is { } error ? new TextNode(error, color: Color.Orange) : null,
                ],
            };
        }

        private int? Parse(string text) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value : null;

        private void Sync(int? value)
        {
            _observed = value;
            _inputs.SetValue(_input, value?.ToString(CultureInfo.InvariantCulture) ?? "");
        }

        private void Step(int value)
        {
            if (Submit(value.ToString(CultureInfo.InvariantCulture)))
            {
                _inputs.Deactivate();
            }
        }

        private bool Submit(string text)
        {
            if (_pending is not null)
            {
                return false;
            }

            if (Parse(text) is not { } value)
            {
                _error = "Enter a nonnegative whole number.";
                return false;
            }

            _error = null;
            _inputs.SetValue(_input, value.ToString(CultureInfo.InvariantCulture));
            _pending = _write(value);
            return true;
        }
    }

    private readonly AppConfigurationStore _configuration = AppConfigurationStore.Shared;
    private readonly Ref<float> _overviewSwitchAnimation = new(
        AppConfigurationStore.Shared.Snapshot.Visuals?.CrystalOverview != false ? 1 : 0);

    private readonly PathInput _picturePath;
    private readonly NumberField _radius;
    private readonly NumberField _borderWidth;
    private readonly StatusBarServices _services;
    private readonly Ref<float> _screenCornersAnimation;

    private readonly Ref<float> _fancyBatteryAnimation = new(
        AppConfigurationStore.Shared.Snapshot.Visuals?.FancyBattery != false ? 1 : 0);
    private readonly Ref<float> _fancyClockAnimation = new(
        AppConfigurationStore.Shared.Snapshot.Visuals?.FancyClock != false ? 1 : 0);
    private readonly Ref<float> _fancyMusicAnimation = new(
        AppConfigurationStore.Shared.Snapshot.Visuals?.FancyMusic != false ? 1 : 0);
    private string? _pictureError;


    public string Id => "visuals";
    public string Title => "Visuals";
    public SvgAsset Icon => Icons.PencilSparkles;

    public VisualsConfigurationTab(TextInputCoordinator textInputs, FileChooserPopup fileChooser, StatusBarServices services)
    {
        _services = services;
        _screenCornersAnimation = new Ref<float>(services.ScreenCornersEnabled ? 1 : 0);
        _radius = new(textInputs, "Corner radius (px)", () => services.CornerRadius, services.SetCornerRadiusAsync);
        _borderWidth = new(textInputs, "Border width (px)", () => services.HyprlandBorderWidth,
            services.SetHyprlandBorderWidthAsync);

        var input = textInputs.Create("Profile picture path", "", "/path/to/picture.png", 4096, pasteReplacesValue: true);
        _picturePath = new PathInput(textInputs, fileChooser, input);
        textInputs.Configure(input, valueChanged: _ => _pictureError = null, submit: SavePicture);
    }

    public void Activate()
    {
        _picturePath.SetValue(_configuration.Snapshot.Visuals?.ProfilePicturePath ?? "");
        _pictureError = null;
        _radius.Activate();
        _borderWidth.Activate();
    }

    public void MoveSelection(SelectionDirection direction)
    {
    }

    public void ActivateSelection() => ToggleOverview();

    public Node Draw() => new BoxNode {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 12 },
        OptionalChildren =
        [
            MainDialogTabUi.BuildSectionHeader("Fancy UI", "Saved automatically", BuildFancyFace()),
            BuildToggle("Crystal overview", _configuration.Snapshot.Visuals?.CrystalOverview != false,
                _overviewSwitchAnimation, ToggleOverview),
            BuildToggle("Fancy battery", _configuration.Snapshot.Visuals?.FancyBattery != false,
                _fancyBatteryAnimation, () => UpdateVisuals(visuals => visuals.FancyBattery = !visuals.FancyBattery)),
            BuildToggle("Fancy clock", _configuration.Snapshot.Visuals?.FancyClock != false,
                _fancyClockAnimation, () => UpdateVisuals(visuals => visuals.FancyClock = !visuals.FancyClock)),
            BuildToggle("Fancy music", _configuration.Snapshot.Visuals?.FancyMusic != false,
                _fancyMusicAnimation, () => UpdateVisuals(visuals => visuals.FancyMusic = !visuals.FancyMusic)),

            MainDialogTabUi.BuildSectionHeader("Corners and borders",
                "Shell and Hyprland · Enter to apply for this session"),
            new BoxNode {
                HorizontalAlignment = ItemsAlignment.Stretch,
                Style = new Style { Spacing = 12 },
                Children = [_radius.Draw(), _borderWidth.Draw()],
            },
            BuildToggle("Black screen corners", _services.ScreenCornersEnabled, _screenCornersAnimation,
                () => UpdateVisuals(visuals => visuals.ScreenCornersEnabled = !visuals.ScreenCornersEnabled)),

            MainDialogTabUi.BuildSectionHeader("Power menu profile", "Enter to save · leave blank to reset"),
            _picturePath.Build(),
            _pictureError is { } error ? new TextNode(error, color: Color.Orange) : null,
        ],
    };

    private ImageNode BuildFancyFace()
    {
        var visuals = _configuration.Snapshot.Visuals;
        var enabled = (visuals?.CrystalOverview != false ? 1 : 0)
                      + (visuals?.FancyBattery != false ? 1 : 0)
                      + (visuals?.FancyClock != false ? 1 : 0)
                      + (visuals?.FancyMusic != false ? 1 : 0);
        var (icon, color) = enabled switch {
            0 => (Icons.FaceAngry, Color.FromRgb(239, 68, 68)),
            1 => (Icons.FaceSlightlyFrowning, Color.FromRgb(249, 115, 22)),
            2 => (Icons.FaceNeutral, Color.FromRgb(250, 204, 21)),
            3 => (Icons.FaceSlightlySmiling, Color.FromRgb(163, 230, 53)),
            _ => (Icons.FaceGrinning, Color.FromRgb(74, 222, 128)),
        };
        return new ImageNode(icon, 22, 22, color);
    }

    private static BoxNode BuildToggle(string label, bool enabled, Ref<float> animation, Action toggle) => new() {
        HorizontalAlignment = ItemsAlignment.Spread,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = toggle,
        Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
            Padding = TextInputCoordinator.FIELD_PADDING,
            BorderRadius = 8,
            BorderWidth = 0,
        },
        Children =
        [
            new TextNode(label, 16),
            new SwitchNode(enabled, animation) {
                OffTrackColor = ThemeManager.Current.Text.MutedColor,
                OnTrackColor = ThemeManager.Current.Active,
                KnobColor = ThemeManager.Current.Text,
            },
        ],
    };


    private bool SavePicture(string value)
    {
        var path = value.Trim();
        if (path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        }

        if (path.Length > 0 && (!Path.IsPathFullyQualified(path) || !File.Exists(path)))
        {
            _pictureError = "Enter the path to an existing local image file.";
            return false;
        }

        UpdateVisuals(visuals => visuals.ProfilePicturePath = path);
        _picturePath.SetValue(path);
        _pictureError = null;
        return true;
    }

    private void ToggleOverview() => UpdateVisuals(visuals => visuals.CrystalOverview = !visuals.CrystalOverview);

    private void UpdateVisuals(Action<VisualsConfiguration> update)
    {
        _configuration.Update(configuration =>
        {
            configuration.Visuals ??= new VisualsConfiguration();
            update(configuration.Visuals);
        });
    }
}
