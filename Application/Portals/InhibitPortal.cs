using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Logging;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace HyprNetShell.Application.Portals;

internal static partial class PortalApplication
{
    private sealed class InhibitPortal(DBusConnection connection) : IAsyncDisposable
    {
        private sealed class Handle(InhibitPortal portal, string path, string owner, uint flags, bool monitor)
            : IPathMethodHandler
        {
            public string Path => path;
            public bool HandlesChildPaths => false;
            public string Owner => owner;
            public uint Flags => flags;
            public bool Monitor => monitor;
            public bool? LastActive { get; set; }
            public SafeFileHandle? SleepLock { get; set; }

            public ValueTask HandleMethodAsync(MethodContext context) => portal.DispatchHandle(context, this);
        }

        private const uint LOGOUT = 1;
        private const uint SUSPEND = 4;
        private const uint IDLE = 8;

        private readonly Dictionary<string, Handle> _handles = [];
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly CancellationTokenSource _stop = new();
        private Task? _renewal;
        private bool _leased;

        public async Task<IDisposable> WatchOwnerAsync() => await connection.AddMatchAsync(
            new MatchRule {
                Type = MessageType.Signal,
                Sender = "org.freedesktop.DBus",
                Interface = "org.freedesktop.DBus",
                Member = "NameOwnerChanged",
                Arg0 = FRONTEND_NAME,
            },
            static (message, _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadString();
                return reader.ReadString();
            },
            async notification =>
            {
                if (notification.HasValue && notification.Value.Length > 0)
                {
                    await ReleaseAsync(notification.Value);
                }
            }, false, ObserverFlags.None, null);

        public async Task HandleAsync(MethodContext context)
        {
            var message = context.Request;
            var owner = message.SenderAsString!;
            var reader = message.GetBodyReader();
            var path = reader.ReadObjectPath().ToString();
            var monitor = message.MemberAsString == "CreateMonitor";
            if (monitor)
            {
                path = reader.ReadObjectPath().ToString();
            }

            await _gate.WaitAsync(_stop.Token);
            try
            {
                if (message.MemberAsString == "QueryEndResponse")
                {
                    if (!_handles.TryGetValue(path, out var session) || !session.Monitor || session.Owner != owner)
                    {
                        context.ReplyError(ERROR_PREFIX + "InvalidArgs", "Unknown monitor session.");
                        return;
                    }

                    ReplyEmpty(context);
                    return;
                }

                var (app, flags, reason) = monitor ? ("", 0u, "") : ReadInhibit(message);
                if (!monitor && (flags == 0 || (flags & ~(LOGOUT | SUSPEND | IDLE)) != 0))
                {
                    context.ReplyError(ERROR_PREFIX + "NotSupported", "Only logout, suspend and idle are supported.");
                    return;
                }

                if (_handles.ContainsKey(path) || path == DESKTOP_PATH)
                {
                    context.ReplyError(ERROR_PREFIX + "InvalidArgs", "Duplicate handle.");
                    return;
                }

                var handle = new Handle(this, path, owner, flags, monitor);
                connection.AddMethodHandler(handle);
                _handles.Add(path, handle);
                try
                {
                    if ((flags & SUSPEND) != 0)
                    {
                        handle.SleepLock = await AcquireSleepLockAsync(app, reason);
                    }

                    var active = await SyncAsync();
                    if (owner != await GetFrontendOwnerAsync(connection))
                    {
                        throw new InvalidOperationException("The portal frontend changed while acquiring an inhibitor.");
                    }

                    _renewal ??= RenewAsync();
                    if (monitor)
                    {
                        using var writer = context.CreateReplyWriter("u");
                        writer.WriteUInt32(0);
                        context.Reply(writer.CreateMessage());
                        Notify(handle, active);
                    }
                    else
                    {
                        ReplyEmpty(context);
                    }
                }
                catch
                {
                    Remove(handle);
                    await TrySyncAsync();
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            if (_renewal is not null)
            {
                await _renewal;
            }

            await ReleaseAsync(null);
            _stop.Dispose();
            _gate.Dispose();
        }

        private static (string App, uint Flags, string Reason) ReadInhibit(Message message)
        {
            var reader = message.GetBodyReader();
            reader.ReadObjectPath();
            var app = reader.ReadString();
            reader.ReadString();
            var flags = reader.ReadUInt32();
            var options = reader.ReadDictionaryOfStringToVariantValue();
            var reason = options.TryGetValue("reason", out var value) && value.Type == VariantValueType.String
                ? value.GetString() : "Application requested suspend inhibition";
            return (app, flags, reason);
        }

        private static Task<SafeFileHandle> AcquireSleepLockAsync(string app, string reason)
        {
            var bus = DBusConnection.System;
            using var writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.login1", "/org/freedesktop/login1",
                "org.freedesktop.login1.Manager", "Inhibit", "ssss");
            writer.WriteString("sleep");
            writer.WriteString(string.IsNullOrEmpty(app) ? "HyprNetShell portal" : app);
            writer.WriteString(reason);
            writer.WriteString("block");
            return bus.CallMethodAsync(writer.CreateMessage(),
                static (message, _) => message.GetBodyReader().ReadHandle<SafeFileHandle>());
        }

        private ValueTask DispatchHandle(MethodContext context, Handle handle) =>
            Dispatch(context, connection, async call =>
            {
                var message = call.Request;
                if (message.SenderAsString != handle.Owner)
                {
                    call.ReplyError(ERROR_PREFIX + "AccessDenied", "This handle belongs to another frontend.");
                }
                else if (message.InterfaceAsString == INTROSPECTABLE && message.MemberAsString == "Introspect")
                {
                    ReplyXml(call, handle.Monitor ? PortalIntrospection.SESSION : PortalIntrospection.REQUEST);
                }
                else if (handle.Monitor && message.InterfaceAsString == PROPERTIES)
                {
                    ReplyProperties(call, session: true);
                }
                else if (message.InterfaceAsString == (handle.Monitor ? SESSION : REQUEST) &&
                    message.MemberAsString == "Close" && HasSignature(call, ""))
                {
                    await _gate.WaitAsync(_stop.Token);
                    try
                    {
                        if (_handles.GetValueOrDefault(handle.Path) == handle)
                        {
                            Remove(handle);
                            await TrySyncAsync();
                        }

                        ReplyEmpty(call);
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
                else
                {
                    call.ReplyError(ERROR_PREFIX + "UnknownMethod", "Unknown inhibitor method.");
                }
            });

        private static void ReplyEmpty(MethodContext context)
        {
            using var writer = context.CreateReplyWriter("");
            context.Reply(writer.CreateMessage());
        }

        private void Remove(Handle handle)
        {
            handle.SleepLock?.Dispose();
            _handles.Remove(handle.Path);
            connection.RemoveMethodHandler(handle.Path);
        }

        private async Task ReleaseAsync(string? owner)
        {
            await _gate.WaitAsync();
            try
            {
                foreach (var handle in _handles.Values.Where(h => owner is null || h.Owner == owner).ToArray())
                {
                    Remove(handle);
                }

                await TrySyncAsync();
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task RenewAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token))
                {
                    await _gate.WaitAsync(_stop.Token);
                    try
                    {
                        await TrySyncAsync();
                    }
                    finally
                    {
                        _gate.Release();
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }

        private async Task TrySyncAsync()
        {
            try
            {
                await SyncAsync();
            }
            catch (Exception exception)
            {
                AppLogger.Warning("Portal", "Could not synchronize shell inhibitors", exception);
            }
        }

        private async Task<bool> SyncAsync()
        {
            var flags = _handles.Values.Aggregate(0u, (mask, handle) => mask | handle.Flags) & (LOGOUT | IDLE);
            if (!_leased && flags == 0 && !_handles.Values.Any(handle => handle.Monitor))
            {
                return false;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var response = await PortalIpc.SendAsync(new PortalRequest { Operation = "Inhibit", InhibitFlags = flags }, timeout.Token);
            if (response.Code != 0 || response.Values.Length != 1)
            {
                throw new InvalidDataException("Shell rejected the inhibitor update.");
            }

            _leased = flags != 0;
            var active = response.Values[0] == "active";
            foreach (var handle in _handles.Values)
            {
                if (handle.Monitor && handle.LastActive.HasValue && handle.LastActive != active)
                {
                    Notify(handle, active);
                }
            }

            return active;
        }

        private void Notify(Handle handle, bool active)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteSignalHeader(handle.Owner, DESKTOP_PATH, INHIBIT, "StateChanged", "oa{sv}");
            writer.WriteObjectPath(handle.Path);
            writer.WriteDictionary(new Dictionary<string, VariantValue> {
                ["screensaver-active"] = VariantValue.Bool(active),
                ["session-state"] = VariantValue.UInt32(1),
            });
            if (connection.TrySendMessage(writer.CreateMessage()))
            {
                handle.LastActive = active;
            }
            else
            {
                AppLogger.Warning("Portal", "Could not send monitor state to the portal frontend");
            }
        }
    }
}
