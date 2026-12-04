using HyprNetShell.GUI;
using HyprNetShell.GUI.Helpers;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Rendering.Renderers;

namespace HyprNetShell.Core.Bar.Common;

internal sealed class TabBar(
    Direction direction,
    int? width = null,
    int? height = null,
    int? spacing = null,
    Insets? buttonPadding = null,
    int? buttonHeight = null,
    int buttonSpacing = 8,
    float hoverLighten = 0.18f,
    float selectedHoverLighten = 0.18f)
{
    public sealed record Item(string Id, string Title, SvgAsset? Icon = null, string? Subtitle = null, float? SubtitleSize = null);

    private sealed class ButtonState
    {
        public Ref<bool> Hovered { get; } = new();
        public float Selection { get; set; }
        public float Hover { get; set; }
    }

    private const float SELECTION_DURATION = 0.22f;
    private const float HOVER_SPEED = 18f;

    private readonly Dictionary<string, ButtonState> _states = [];

    public BoxNode Build(IEnumerable<Item> items, int selectedIndex, Action<int> select,
        Node? header = null, Node? footer = null)
    {
        var children = new List<Node>();
        if (header is not null)
        {
            children.Add(header);
        }

        var index = 0;
        foreach (var item in items)
        {
            var itemIndex = index++;
            children.Add(BuildButton(item, itemIndex == selectedIndex, () => select(itemIndex)));
        }

        if (footer is not null)
        {
            children.Add(footer);
        }

        return new BoxNode(width, height) {
            Direction = direction,
            HorizontalAlignment = ItemsAlignment.Stretch,
            VerticalAlignment = direction == Direction.Horizontal ? ItemsAlignment.Stretch : ItemsAlignment.Start,
            Style = spacing is { } gap ? new Style { Spacing = gap } : Style.Spacer,
            Children = children,
        };
    }

    public void Reset() => _states.Clear();

    public void Remove(string id) => _states.Remove(id);

    private BoxNode BuildButton(Item item, bool selected, Action onClick)
    {
        var theme = ThemeManager.Current;
        if (!_states.TryGetValue(item.Id, out var state))
        {
            _states[item.Id] = state = new ButtonState();
        }
        else
        {
            var step = Renderer.DeltaTime / SELECTION_DURATION;
            state.Selection = Math.Clamp(state.Selection + (selected ? step : -step), 0f, 1f);
            state.Hover = PrimitivesMath.LerpSmooth(state.Hover, state.Hovered ? 1f : 0f, HOVER_SPEED, Renderer.DeltaTime);
        }

        var progress = state.Selection;
        var eased = progress * progress * (3f - 2f * progress);
        var inactive = Color.Lighten(theme.Panel, state.Hover * hoverLighten);
        var active = Color.Lighten(theme.Active, state.Hover * selectedHoverLighten);
        var background = Color.Lerp(inactive, active, eased);

        var hasSubtitle = item.Subtitle is not null;
        var padding = buttonPadding ?? (hasSubtitle ? new Insets(12) : new Insets(8, 6));
        var children = new List<Node>();
        if (item.Icon is { } icon)
        {
            children.Add(new ImageNode(icon, 18, 18, theme.Text));
        }

        children.Add(new TextNode(item.Title, item.Icon is null ? theme.Text.Size : 15));
        if (item.Subtitle is { } subtitle)
        {
            children.Add(new TextNode(subtitle, item.SubtitleSize ?? theme.Text.SmallSize,
                Color.Lerp(theme.Text.MutedColor, theme.Text, eased)));
        }

        return new BoxNode(height: buttonHeight) {
            Direction = hasSubtitle ? Direction.Vertical : Direction.Horizontal,
            HorizontalAlignment = direction == Direction.Horizontal ? ItemsAlignment.Center : ItemsAlignment.Start,
            VerticalAlignment = hasSubtitle ? ItemsAlignment.Start : ItemsAlignment.Center,
            IsHovered = state.Hovered,
            OnClick = onClick,
            LayoutBorderWidth = new Insets(theme.Border.Width),
            Style = ModulesCommon.ModuleStyle(background) with {
                Padding = padding,
                BorderRadius = 8,
                BorderWidth = theme.Border.Width * eased,
                Spacing = hasSubtitle ? 3 : buttonSpacing,
            },
            Children = children,
        };
    }
}
