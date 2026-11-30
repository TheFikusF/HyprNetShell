using System.Text.Json;
using HyprNetShell.Core.Features.KdeConnect.Protocol;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Features.KdeConnect.Plugins;

internal sealed class NotificationPlugin(NotificationService notifications)
{
    internal readonly record struct Incoming(string Id, string Package, string Title, string Body, string IconHash, RawImageData? Icon);

    private readonly record struct Mirror(Incoming Content, uint LocalId);

    private const int MAX_MIRRORS = 128;

    // Access is serialized by KdeConnectService's gate.
    private readonly Dictionary<(string DeviceId, string RemoteId), Mirror> _mirrors = [];

    internal Incoming? Prepare(string deviceId, JsonElement packet, KdeConnectStateStore state)
    {
        if (!KdeConnectProtocol.TryGetString(packet, "id", out var id) || id.Length is 0 or > 1024)
        {
            return null;
        }

        var key = (deviceId, id);
        if (packet.TryGetProperty("isCancel", out var cancel) && cancel.ValueKind == JsonValueKind.True)
        {
            Remove(key);
            return null;
        }

        // Android sends StatusBarNotification.key (user|package|id|tag|uid), not a package field.
        var separator = id.IndexOf('|');
        var end = separator >= 0 ? id.IndexOf('|', separator + 1) : -1;
        if (separator <= 0 || end <= separator + 1 || !int.TryParse(id.AsSpan(0, separator), out _))
        {
            return null;
        }

        var package = id[(separator + 1)..end];
        if (!KdeConnectStateStore.IsValidNotificationPackage(package) ||
            state.LearnNotificationApp(package, ReadText(packet, "appName", 128)) is not { Enabled: true } app)
        {
            return null;
        }

        var title = ReadText(packet, "title", 256);
        var body = ReadText(packet, "text", 4096);
        if (string.IsNullOrWhiteSpace(body))
        {
            body = ReadText(packet, "ticker", 4096);
        }

        title = string.IsNullOrWhiteSpace(title) ? $"{app.Name} · Phone" : $"{app.Name} · Phone: {title}";
        var hash = KdeConnectProtocol.TryGetString(packet, "payloadHash", out var value) &&
            value.Length == 32 && value.All(char.IsAsciiHexDigit) ? value.ToUpperInvariant() : "";
        var cachedIcon = hash.Length != 0 && _mirrors.TryGetValue(key, out var previous) && previous.Content.IconHash == hash
            ? previous.Content.Icon : null;
        return new Incoming(id, package, title, body, hash, cachedIcon);
    }

    internal void Publish(string deviceId, Incoming incoming)
    {
        var key = (deviceId, incoming.Id);
        if (_mirrors.TryGetValue(key, out var previous) && previous.Content == incoming)
        {
            return;
        }

        Remove(key);
        if (_mirrors.Count >= MAX_MIRRORS)
        {
            Remove(_mirrors.Keys.First());
        }

        // Do not retain phone content in the shell's on-disk notification history.
        var localId = notifications.ShowLocal(incoming.Title, incoming.Body, storeInHistory: false,
                    transientIcon: incoming.Icon, showCopyActions: true);
        _mirrors[key] = new Mirror(incoming, localId);
    }

    internal void Clear(string? deviceId = null, string? package = null)
    {
        foreach (var (key, mirror) in _mirrors.ToArray())
        {
            if ((deviceId is null || key.DeviceId == deviceId) && (package is null || mirror.Content.Package == package))
            {
                Remove(key);
            }
        }
    }

    private void Remove((string DeviceId, string RemoteId) key)
    {
        if (_mirrors.Remove(key, out var mirror))
        {
            notifications.Dismiss(mirror.LocalId);
        }
    }

    private static string ReadText(JsonElement packet, string name, int limit) =>
        KdeConnectProtocol.TryGetString(packet, name, out var value) ? value[..Math.Min(value.Length, limit)] : "";
}
