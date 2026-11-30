using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Models;

public sealed record NotificationsSnapshot(
    int Count,
    IReadOnlyList<NotificationSnapshot> Items,
    bool DoNotDisturb)
{
    public static NotificationsSnapshot Empty { get; } = new(0, [], false);
}

public sealed record NotificationSnapshot(
    uint Id,
    string Title,
    string Body,
    string AppName,
    string DesktopEntry,
    string IconName,
    RawImageData? ImageData,
    EncodedImageData? StoredImage,
    IReadOnlyList<NotificationActionSnapshot> Actions,
    bool Resident,
    bool StoreInHistory,
    bool ShowImageAsPreview,
    DateTime ReceivedAt,
    DateTime PopupUntil)
{
    internal bool ShowCopyActions { get; init; }
}

public sealed record NotificationActionSnapshot(string Key, string Label);
