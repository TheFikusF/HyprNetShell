namespace HyprNetShell.Core.Models;

public sealed record TrayItemSnapshot(
    string Id,
    string Title,
    string IconPath,
    IReadOnlyList<TrayMenuRow> MenuRows,
    string BusName,
    string ObjectPath,
    string MenuPath);
