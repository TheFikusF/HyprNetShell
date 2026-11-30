using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.LockScreen;

public static class AccountPickerView
{
    private const int MAX_VISIBLE_ACCOUNTS = 5;

    public static Node? Build(IReadOnlyList<string> accounts, int selectedIndex, Action<int> select)
    {
        if (accounts.Count == 0)
        {
            return null;
        }

        var count = Math.Min(MAX_VISIBLE_ACCOUNTS, accounts.Count);
        var start = Math.Clamp(selectedIndex - count / 2, 0, accounts.Count - count);
        var theme = ThemeManager.Current;
        var rows = new List<Node>(count + 1);
        for (var index = start; index < start + count; index++)
        {
            var accountIndex = index;
            var selected = index == selectedIndex;
            rows.Add(new BoxNode(280, 36) {
                HorizontalAlignment = ItemsAlignment.Center,
                VerticalAlignment = ItemsAlignment.Center,
                Style = new Style { BackgroundColor = selected ? theme.Active : theme.Panel, BorderRadius = 8 },
                OnClick = () => select(accountIndex),
                Children = [new TextNode(accounts[index], color: selected ? theme.Text : theme.Text.MutedColor, maxWidth: 260)],
            });
        }

        if (count < accounts.Count)
        {
            rows.Add(new TextNode($"{selectedIndex + 1} / {accounts.Count}", color: theme.Text.MutedColor));
        }

        return new BoxNode {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Center,
            Style = new Style { Spacing = 4 },
            Children = rows,
        };
    }
}
