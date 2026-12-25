using System.Runtime.InteropServices;
using System.Text;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Logging;
using Tmds.DBus.Protocol;

namespace HyprNetShell.Application.Portals;

internal static partial class PortalApplication
{
    private sealed class Backend(DBusConnection connection, InhibitPortal inhibitors) : IPathMethodHandler
    {
        public string Path => DESKTOP_PATH;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context) =>
            Dispatch(context, connection, HandleTrustedAsync);

        private async Task HandleTrustedAsync(MethodContext context)
        {
            var message = context.Request;
            var member = message.MemberAsString;
            var portal = message.InterfaceAsString;
            if (portal == INTROSPECTABLE && member == "Introspect" && HasSignature(context, ""))
            {
                ReplyXml(context, PortalIntrospection.DESKTOP);
                return;
            }

            if (portal == PROPERTIES)
            {
                ReplyProperties(context);
                return;
            }

            var signature = (portal, member) switch {
                (SCREENSHOT, "Screenshot" or "PickColor") => "ossa{sv}",
                (FILE_CHOOSER, "OpenFile" or "SaveFile" or "SaveFiles") => "osssa{sv}",
                (APP_CHOOSER, "ChooseApplication") => "ossasa{sv}",
                (APP_CHOOSER, "UpdateChoices") => "oas",
                (WALLPAPER, "SetWallpaperURI") => "osssa{sv}",
                (INHIBIT, "Inhibit") => "ossua{sv}",
                (INHIBIT, "CreateMonitor") => "ooss",
                (INHIBIT, "QueryEndResponse") => "o",
                _ => null,
            };
            if (signature is null)
            {
                context.ReplyError(ERROR_PREFIX + "UnknownMethod", "Unknown portal method.");
                return;
            }

            if (!HasSignature(context, signature))
            {
                context.ReplyError(ERROR_PREFIX + "InvalidArgs", $"Expected signature '{signature}'.");
                return;
            }

            if (portal == INHIBIT)
            {
                await inhibitors.HandleAsync(context);
                return;
            }

            if (member == "UpdateChoices")
            {
                context.ReplyError(ERROR_PREFIX + "NotSupported", $"{member} is not supported by this backend.");
                return;
            }

            var (handle, request) = ReadRequest(message, member!);
            using var pending = new PendingRequest(connection, handle, message.SenderAsString!, context.RequestAborted);
            connection.AddMethodHandler(pending);
            PortalResponse response;
            try
            {
                response = await PortalIpc.SendAsync(request, pending.Token);
            }
            catch (OperationCanceledException) when (pending.Token.IsCancellationRequested)
            {
                response = PortalResponse.Cancelled;
            }
            catch (Exception exception)
            {
                AppLogger.Error("Portal", $"IPC failed for {request.Operation}", exception);
                response = PortalResponse.Failed;
            }
            finally
            {
                connection.RemoveMethodHandler(handle);
            }

            ReplyResult(context, request, pending.Complete() ? PortalResponse.Cancelled : response);
        }
    }

    private sealed class PendingRequest(DBusConnection connection, string path, string owner, CancellationToken aborted)
        : IPathMethodHandler, IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        private bool _completed;

        public string Path => path;
        public bool HandlesChildPaths => false;
        public CancellationToken Token => _cancellation.Token;

        public ValueTask HandleMethodAsync(MethodContext context) =>
            Dispatch(context, connection, HandleTrustedAsync);

        public bool Complete()
        {
            lock (_gate)
            {
                _completed = true;
                return _cancellation.IsCancellationRequested;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _completed = true;
                _cancellation.Dispose();
            }
        }

        private Task HandleTrustedAsync(MethodContext context)
        {
            var message = context.Request;
            if (message.SenderAsString != owner)
            {
                context.ReplyError(ERROR_PREFIX + "AccessDenied", "This request belongs to a different portal frontend.");
            }
            else if (message.InterfaceAsString == INTROSPECTABLE && message.MemberAsString == "Introspect" && HasSignature(context, ""))
            {
                ReplyXml(context, PortalIntrospection.REQUEST);
            }
            else if (message.InterfaceAsString == REQUEST && message.MemberAsString == "Close")
            {
                if (!HasSignature(context, ""))
                {
                    context.ReplyError(ERROR_PREFIX + "InvalidArgs", "Close takes no arguments.");
                    return Task.CompletedTask;
                }

                lock (_gate)
                {
                    if (!_completed)
                    {
                        _cancellation.Cancel();
                    }
                }

                using var writer = context.CreateReplyWriter("");
                context.Reply(writer.CreateMessage());
            }
            else
            {
                context.ReplyError(ERROR_PREFIX + "UnknownMethod", "Unknown Request method.");
            }

            return Task.CompletedTask;
        }
    }

    internal const string BACKEND_NAME = "org.freedesktop.impl.portal.desktop.hyprnetshell";
    private const string FRONTEND_NAME = "org.freedesktop.portal.Desktop";
    private const string DESKTOP_PATH = "/org/freedesktop/portal/desktop";
    private const string SCREENSHOT = "org.freedesktop.impl.portal.Screenshot";
    private const string FILE_CHOOSER = "org.freedesktop.impl.portal.FileChooser";
    private const string APP_CHOOSER = "org.freedesktop.impl.portal.AppChooser";
    private const string WALLPAPER = "org.freedesktop.impl.portal.Wallpaper";
    private const string INHIBIT = "org.freedesktop.impl.portal.Inhibit";
    private const string SESSION = "org.freedesktop.impl.portal.Session";
    private const string REQUEST = "org.freedesktop.impl.portal.Request";
    private const string PROPERTIES = "org.freedesktop.DBus.Properties";
    private const string INTROSPECTABLE = "org.freedesktop.DBus.Introspectable";
    private const string ERROR_PREFIX = "org.freedesktop.DBus.Error.";
    private const uint SCREENSHOT_VERSION = 2;

    internal static int Run()
    {
        AppLogger.Initialize();
        try
        {
            return RunAsync().GetAwaiter().GetResult();
        }
        finally
        {
            AppLogger.Shutdown();
        }
    }

    private static async Task<int> RunAsync()
    {
        using var stopping = new CancellationTokenSource();
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        try
        {
            var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")
                ?? throw new InvalidOperationException("DBUS_SESSION_BUS_ADDRESS is not set.");
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync().AsTask().WaitAsync(stopping.Token);
            await using var inhibitors = new InhibitPortal(connection);
            using var subscription = await inhibitors.WatchOwnerAsync();
            connection.AddMethodHandler(new Backend(connection, inhibitors));
            await connection.RequestNameAsync(BACKEND_NAME, RequestNameOptions.None).WaitAsync(stopping.Token);
            var reason = await connection.DisconnectedAsync().WaitAsync(stopping.Token);
            if (reason is not null)
            {
                AppLogger.Error("Portal", "Session bus disconnected", reason);
                return 1;
            }

            return 0;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception exception)
        {
            AppLogger.Error("Portal", "Could not run the portal backend", exception);
            return 1;
        }

        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            stopping.Cancel();
        }
    }

    private static ValueTask Dispatch(MethodContext context, DBusConnection connection, Func<MethodContext, Task> handle)
    {
        // The receive loop must stay free for GetNameOwner replies and Request.Close calls.
        context.DisposesAsynchronously = true;
        _ = DispatchAsync(context, connection, handle);
        return ValueTask.CompletedTask;
    }

    private static async Task DispatchAsync(MethodContext context, DBusConnection connection, Func<MethodContext, Task> handle)
    {
        using (context)
        {
            try
            {
                var sender = context.Request.SenderAsString;
                if (sender is null || !sender.StartsWith(':') || sender != await GetFrontendOwnerAsync(connection))
                {
                    context.ReplyError(ERROR_PREFIX + "AccessDenied", "Only the owner of org.freedesktop.portal.Desktop may call this backend.");
                    return;
                }

                await handle(context);
            }
            catch (DBusErrorReplyException exception) when (exception.ErrorName == ERROR_PREFIX + "NameHasNoOwner")
            {
                context.ReplyError(ERROR_PREFIX + "AccessDenied", "The portal frontend has no owner.");
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                AppLogger.Error("Portal", "Could not handle portal D-Bus call", exception);
                if (!context.ReplySent && !context.RequestAborted.IsCancellationRequested)
                {
                    context.ReplyError(ERROR_PREFIX + "Failed", "Could not process the portal call.");
                }
            }
        }
    }

    private static Task<string> GetFrontendOwnerAsync(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus",
            "org.freedesktop.DBus", "GetNameOwner", "s");
        writer.WriteString(FRONTEND_NAME);
        return connection.CallMethodAsync(writer.CreateMessage(), static (message, _) => message.GetBodyReader().ReadString());
    }

    private static (string Handle, PortalRequest Request) ReadRequest(Message message, string operation)
    {
        var reader = message.GetBodyReader();
        string handle = reader.ReadObjectPath().ToString();
        var appId = reader.ReadString();
        _ = reader.ReadString(); // The shell owns the dialog surface, not the caller's parent window.
        var title = operation is "OpenFile" or "SaveFile" or "SaveFiles" ? reader.ReadString() : "";
        var uri = operation == "SetWallpaperURI" ? reader.ReadString() : "";
        var choices = operation == "ChooseApplication" ? reader.ReadArrayOfString() : [];
        var options = reader.ReadDictionaryOfStringToVariantValue();
        var folder = ReadPath(Option("current_folder"));
        var name = ReadString("current_name");
        if (operation == "SaveFile" && ReadPath(Option("current_file")) is { Length: > 0 } currentFile)
        {
            folder = folder.Length == 0 ? System.IO.Path.GetDirectoryName(currentFile) ?? "" : folder;
            name = name.Length == 0 ? System.IO.Path.GetFileName(currentFile) : name;
        }

        return (handle, new PortalRequest {
            Operation = operation,
            AppId = appId,
            Title = title,
            Uri = operation == "ChooseApplication" ? ReadString("uri") : uri,
            CurrentFolder = folder,
            CurrentName = operation == "ChooseApplication" ? ReadString("filename") : name,
            AcceptLabel = ReadString("accept_label"),
            SetOn = ReadString("set-on"),
            Choices = choices,
            Files = ReadFiles(Option("files")),
            Multiple = ReadBool("multiple"),
            Directory = ReadBool("directory"),
            Interactive = ReadBool("interactive"),
            Preview = ReadBool("show-preview"),
        });

        VariantValue Option(string key) => options.TryGetValue(key, out var value)
            ? value.Type == VariantValueType.Variant ? value.GetVariantValue() : value
            : default;

        string ReadString(string key) => Option(key) is { Type: VariantValueType.String } value ? value.GetString() : "";
        bool ReadBool(string key) => Option(key) is { Type: VariantValueType.Bool } value && value.GetBool();
    }

    private static string ReadPath(VariantValue value)
    {
        if (value.Type != VariantValueType.Array || value.ItemType != VariantValueType.Byte)
        {
            return "";
        }

        var bytes = value.GetArray<byte>();
        var terminator = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes.AsSpan(0, terminator < 0 ? bytes.Length : terminator));
    }

    private static string[] ReadFiles(VariantValue value) =>
        value.Type == VariantValueType.Array && value.ItemType == VariantValueType.Array
            ? value.GetArray<VariantValue>().Select(ReadPath).Where(static path => path.Length != 0).ToArray()
            : [];

    private static void ReplyResult(MethodContext context, PortalRequest request, PortalResponse response)
    {
        var code = response.Code;
        var results = new Dictionary<string, VariantValue>();
        if (code == 0 && request.Operation != "SetWallpaperURI")
        {
            if (request.Operation == "PickColor")
            {
                if (response.Color is { } color && color.IsNormalized())
                {
                    results.Add("color", VariantValue.Struct(
                        VariantValue.Double(color.Red), VariantValue.Double(color.Green), VariantValue.Double(color.Blue)));
                }
                else
                {
                    AppLogger.Warning("Portal", "IPC returned no valid RGB color for PickColor");
                    code = PortalResponse.Failed.Code;
                }
            }
            else if (response.Values.Length == 0 || string.IsNullOrEmpty(response.Values[0]))
            {
                AppLogger.Warning("Portal", $"IPC returned no result for {request.Operation}");
                code = PortalResponse.Failed.Code;
            }
            else if (request.Operation == "Screenshot")
            {
                results.Add("uri", VariantValue.String(response.Values[0]));
            }
            else if (request.Operation == "ChooseApplication")
            {
                results.Add("choice", VariantValue.String(response.Values[0]));
            }
            else
            {
                results.Add("uris", VariantValue.Array(response.Values));
            }
        }

        var wallpaper = request.Operation == "SetWallpaperURI";
        using var writer = context.CreateReplyWriter(wallpaper ? "u" : "ua{sv}");
        writer.WriteUInt32(code);
        if (!wallpaper)
        {
            writer.WriteDictionary(results);
        }

        context.Reply(writer.CreateMessage());
    }

    private static void ReplyProperties(MethodContext context, bool session = false)
    {
        var member = context.Request.MemberAsString;
        var signature = member switch {
            "Get" => "ss",
            "GetAll" => "s",
            "Set" => "ssv",
            _ => null,
        };
        if (signature is null)
        {
            context.ReplyError(ERROR_PREFIX + "UnknownMethod", "Unknown Properties method.");
            return;
        }

        if (!HasSignature(context, signature))
        {
            context.ReplyError(ERROR_PREFIX + "InvalidArgs", $"Expected signature '{signature}'.");
            return;
        }

        var reader = context.Request.GetBodyReader();
        var portal = reader.ReadString();
        if (session ? portal != SESSION : portal is not (SCREENSHOT or FILE_CHOOSER or APP_CHOOSER or WALLPAPER or INHIBIT))
        {
            context.ReplyError(ERROR_PREFIX + "UnknownInterface", "Unknown portal interface.");
            return;
        }

        var version = session ? 1u : SCREENSHOT_VERSION;
        if (member == "GetAll")
        {
            var properties = new Dictionary<string, VariantValue>();
            if (session || portal == SCREENSHOT)
            {
                properties.Add("version", VariantValue.UInt32(version));
            }

            using var writer = context.CreateReplyWriter("a{sv}");
            writer.WriteDictionary(properties);
            context.Reply(writer.CreateMessage());
        }
        else if ((!session && portal != SCREENSHOT) || reader.ReadString() != "version")
        {
            context.ReplyError(ERROR_PREFIX + "UnknownProperty", "Unknown portal property.");
        }
        else if (member == "Set")
        {
            context.ReplyError(ERROR_PREFIX + "PropertyReadOnly", "The version property is read-only.");
        }
        else
        {
            using var writer = context.CreateReplyWriter("v");
            writer.WriteVariant(VariantValue.UInt32(version));
            context.Reply(writer.CreateMessage());
        }
    }

    private static bool HasSignature(MethodContext context, string signature) =>
        (context.Request.SignatureAsString ?? "") == signature;

    private static void ReplyXml(MethodContext context, string xml)
    {
        using var writer = context.CreateReplyWriter("s");
        writer.WriteString(xml);
        context.Reply(writer.CreateMessage());
    }
}
