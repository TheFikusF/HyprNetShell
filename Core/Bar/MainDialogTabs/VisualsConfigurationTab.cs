using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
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
    private readonly AppConfigurationStore _configuration = AppConfigurationStore.Shared;
    private readonly Ref<float> _overviewSwitchAnimation = new(
        AppConfigurationStore.Shared.Snapshot.Visuals?.CrystalOverview != false ? 1 : 0);

    private readonly TextInputCoordinator _textInputs;
    private readonly TextInputCoordinator.Input _picturePath;
    private string? _pictureError;

    public string Id => "visuals";
    public string Title => "Visuals";
    public SvgAsset Icon => Icons.Settings;

    public VisualsConfigurationTab(TextInputCoordinator textInputs)
    {
        _textInputs = textInputs;
        _picturePath = textInputs.Create("Profile picture path", "", "/path/to/picture.png", 4096, pasteReplacesValue: true);
        textInputs.Configure(_picturePath, valueChanged: _ => _pictureError = null, submit: SavePicture);
    }

    public void Activate()
    {
        _textInputs.SetValue(_picturePath, _configuration.Snapshot.Visuals?.ProfilePicturePath ?? "");
        _pictureError = null;
    }

    public void MoveSelection(SelectionDirection direction)
    {
    }

    public void ActivateSelection() => ToggleOverview();

    public Node Draw() => new BoxNode {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Stretch,
        Style = new Style { Spacing = 12 },
        Children =
        [
            MainDialogTabUi.BuildSectionHeader("Overview appearance", "Saved automatically"),
            new BoxNode(height: 78) {
                HorizontalAlignment = ItemsAlignment.Spread,
                VerticalAlignment = ItemsAlignment.Center,
                OnClick = ToggleOverview,
                Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
                    Padding = new Insets(18, 0),
                    BorderRadius = 8,
                    BorderWidth = 0,
                },
                Children =
                [
                    new BoxNode {
                        Direction = Direction.Vertical,
                        Style = new Style { Spacing = 4 },
                        Children =
                        [
                            new TextNode("Crystal overview", 16),
                            new TextNode("Disable for the classic flat overview", color: ThemeManager.Current.Text.MutedColor),
                        ],
                    },
                    new SwitchNode(_configuration.Snapshot.Visuals?.CrystalOverview != false, _overviewSwitchAnimation) {
                        OffTrackColor = ThemeManager.Current.Text.MutedColor,
                        OnTrackColor = ThemeManager.Current.Active,
                        KnobColor = ThemeManager.Current.Text,
                    },
                ],
            },
            MainDialogTabUi.BuildSectionHeader("Power menu profile", "Enter to save · leave blank to reset"),
            _textInputs.Build(_picturePath),
            ..(_pictureError is { } error ? new Node[] { new TextNode(error, color: Color.Orange) } : []),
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

        _configuration.Update(configuration =>
        {
            configuration.Visuals ??= new VisualsConfiguration();
            configuration.Visuals.ProfilePicturePath = path;
        });
        _textInputs.SetValue(_picturePath, path);
        _pictureError = null;
        return true;
    }

    private void ToggleOverview()
    {
        _configuration.Update(configuration =>
        {
            configuration.Visuals ??= new VisualsConfiguration();
            configuration.Visuals.CrystalOverview = !configuration.Visuals.CrystalOverview;
        });
    }
}
