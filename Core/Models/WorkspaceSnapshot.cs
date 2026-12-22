namespace HyprNetShell.Core.Models;

public sealed record WorkspaceSnapshot(
    int Id,
    string MonitorName,
    bool Active,
    IReadOnlyList<WindowSummary> Windows);

public sealed record WindowSummary(
    string Address,
    string ClassName,
    string InitialClassName,
    string Title,
    string Identifier = "",
    int Width = 0,
    int Height = 0,
    int WorkspaceId = 0,
    bool IsFullscreen = false,
    int Pid = 0);

public sealed record MonitorWorkspaceSnapshot(
    string Name,
    bool Current,
    int ActiveWorkspaceId,
    IReadOnlyList<WorkspaceSnapshot> Workspaces,
    int SpecialWorkspaceId = 0);
