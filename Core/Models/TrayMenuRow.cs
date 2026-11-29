namespace HyprNetShell.Core.Models;

public sealed record TrayMenuRow(
    string Label,
    TrayMenuRowKind Kind,
    bool Enabled,
    int? ActionId = null);

public enum TrayMenuRowKind
{
    Action,
    Separator,
    Header,
}
