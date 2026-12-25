using HyprNetShell.Core.Assets;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.Bar.Common;

internal sealed class StepperButtons(Func<int?> getValue, Action<int> setValue, int step)
{
    private readonly ActionButton _decrease = new() { Icon = Icons.Minus };
    private readonly ActionButton _increase = new() { Icon = Icons.Add };

    public BoxNode Build(int minimum = 0, int maximum = int.MaxValue, bool enabled = true, bool dimDisabledButtons = true)
    {
        var value = getValue();
        var style = ActionButton.ButtonStyle.Default;
        _decrease.Style = _increase.Style = dimDisabledButtons ? style : style with { DisabledOpacity = 1 };
        _decrease.Action = () => Adjust(-(long)step, minimum, maximum);
        _increase.Action = () => Adjust(step, minimum, maximum);
        _decrease.IsEnabled = enabled && value > minimum;
        _increase.IsEnabled = enabled && value < maximum;
        return new BoxNode {
            Flex = 0,
            Direction = Direction.Horizontal,
            VerticalAlignment = ItemsAlignment.Center,
            Style = Style.Spacer,
            Children = [_decrease.Build(), _increase.Build()],
        };
    }

    private void Adjust(long delta, int minimum, int maximum)
    {
        if (getValue() is { } value)
        {
            var next = (int)Math.Clamp(value + delta, minimum, maximum);
            if (next != value)
            {
                setValue(next);
            }
        }
    }
}
