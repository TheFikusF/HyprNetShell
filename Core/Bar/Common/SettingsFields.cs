using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.Bar.Common;

internal static class SettingsFields
{
    private const float DISABLED_OPACITY = 0.5f;

    public static Style FieldStyle => ModulesCommon.ModuleStyle(ThemeManager.Current.Panel) with {
        Padding = TextInputCoordinator.FIELD_PADDING,
        BorderRadius = 8,
        BorderWidth = 0,
    };

    public static SwitchNode Switch(bool on, Ref<float> animation) => new(on, animation) {
        OffTrackColor = ThemeManager.Current.Text.MutedColor,
        OnTrackColor = ThemeManager.Current.Active,
        KnobColor = ThemeManager.Current.Text,
    };

    public static BoxNode Toggle(string label, bool on, Ref<float> animation, Action toggle, bool enabled = true) => new() {
        HorizontalAlignment = ItemsAlignment.Spread,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = enabled ? toggle : null,
        Opacity = enabled ? 1 : DISABLED_OPACITY,
        Style = FieldStyle,
        Children = [new TextNode(label, 16), Switch(on, animation)],
    };

    public static BoxNode Stepper(string title, string description, string value, StepperButtons buttons,
        int minimum, int maximum, bool enabled = true) => new() {
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = ItemsAlignment.Center,
            Opacity = enabled ? 1 : DISABLED_OPACITY,
            Style = FieldStyle with { Spacing = 8 },
            Children =
            [
                new BoxNode {
                    Flex = 1,
                    Direction = Direction.Vertical,
                    Style = new Style { Spacing = 5 },
                    Children =
                    [
                        new TextNode(title, 16),
                        new TextNode(description, color: ThemeManager.Current.Text.MutedColor),
                    ],
                },
                new TextNode(value, 16) { Flex = 0 },
                buttons.Build(minimum, maximum, enabled, dimDisabledButtons: enabled),
            ],
        };
}
