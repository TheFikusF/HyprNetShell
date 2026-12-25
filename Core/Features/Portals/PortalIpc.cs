using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyprNetShell.Core.Logging;

namespace HyprNetShell.Core.Features.Portals;

public sealed record PortalRequest
{
    public string Operation { get; init; } = "";
    public uint InhibitFlags { get; init; }
    public string AppId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Uri { get; init; } = "";
    public string CurrentFolder { get; init; } = "";
    public string CurrentName { get; init; } = "";
    public string AcceptLabel { get; init; } = "";
    public string SetOn { get; init; } = "";
    public string[] Choices { get; init; } = [];
    public string[] Files { get; init; } = [];
    public bool Multiple { get; init; }
    public bool Directory { get; init; }
    public bool Interactive { get; init; }
    public bool Preview { get; init; }
}

public readonly record struct PortalColor(double Red, double Green, double Blue)
{
    public bool IsNormalized() => Red is >= 0 and <= 1 && Green is >= 0 and <= 1 && Blue is >= 0 and <= 1;
}

public sealed record PortalResponse(uint Code, string[] Values)
{
    public PortalColor? Color { get; init; }
    public static PortalResponse Cancelled => new(1, []);
    public static PortalResponse Failed => new(2, []);
}

[JsonSerializable(typeof(PortalRequest))]
[JsonSerializable(typeof(PortalResponse))]
internal partial class PortalJson : JsonSerializerContext;

public sealed class PortalIpc : IDisposable
{
    private const int MAX_MESSAGE_BYTES = 1024 * 1024;
    private const UnixFileMode PRIVATE_DIRECTORY = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly Func<PortalRequest, CancellationToken, Task<PortalResponse>> _dispatch;
    private readonly SemaphoreSlim _slots = new(8);
    private readonly string _path;
    private readonly Task _server;

    public PortalIpc(Func<PortalRequest, CancellationToken, Task<PortalResponse>> dispatch)
    {
        _dispatch = dispatch;
        _path = GetSocketPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!, PRIVATE_DIRECTORY);
            _listener.Bind(new UnixDomainSocketEndPoint(_path));
            _listener.Listen(8);
            _server = ServeAsync(_lifetime.Token);
        }
        catch
        {
            _listener.Dispose();
            _lifetime.Dispose();
            _slots.Dispose();
            throw;
        }
    }

    public static async Task<PortalResponse> SendAsync(PortalRequest request, CancellationToken cancellationToken)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connect.CancelAfter(TimeSpan.FromSeconds(3));
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(GetSocketPath()), connect.Token);
        using var stream = new NetworkStream(socket);
        await WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(request, PortalJson.Default.PortalRequest), connect.Token);
        return JsonSerializer.Deserialize(await ReadAsync(stream, cancellationToken), PortalJson.Default.PortalResponse)
            ?? throw new InvalidDataException("Missing portal response.");
    }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        var clients = new List<Task>();
        try
        {
            while (true)
            {
                await _slots.WaitAsync(cancellationToken);
                var client = await _listener.AcceptAsync(cancellationToken);
                clients.RemoveAll(task => task.IsCompletedSuccessfully);
                clients.Add(HandleAsync(client, cancellationToken));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppLogger.Warning("Portal", "Portal IPC listener stopped", exception);
        }
        finally
        {
            await Task.WhenAll(clients);
        }
    }

    private async Task HandleAsync(Socket client, CancellationToken shutdown)
    {
        using (client)
        using (var stream = new NetworkStream(client))
        using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
        {
            try
            {
                lifetime.CancelAfter(TimeSpan.FromSeconds(3));
                var request = JsonSerializer.Deserialize(await ReadAsync(stream, lifetime.Token), PortalJson.Default.PortalRequest)
                    ?? throw new InvalidDataException("Missing portal request.");
                lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                var disconnected = WatchDisconnectAsync(stream, lifetime);
                try
                {
                    var response = await _dispatch(request, lifetime.Token);
                    lifetime.CancelAfter(TimeSpan.FromSeconds(3));
                    await WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(response, PortalJson.Default.PortalResponse), lifetime.Token);
                }
                finally
                {
                    await lifetime.CancelAsync();
                    await disconnected;
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception exception)
            {
                AppLogger.Warning("Portal", "Could not serve portal IPC request", exception);
            }
            finally
            {
                _slots.Release();
            }
        }
    }

    private static async Task WatchDisconnectAsync(NetworkStream stream, CancellationTokenSource lifetime)
    {
        try
        {
            if (await stream.ReadAsync(new byte[1], lifetime.Token) != 0)
            {
                AppLogger.Warning("Portal", "Unexpected data after the portal IPC request");
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException exception)
        {
            AppLogger.Warning("Portal", "Portal IPC connection was interrupted", exception);
        }
        finally
        {
            lifetime.Cancel();
        }
    }

    private static string GetSocketPath()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var instance = Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE");
        if (string.IsNullOrEmpty(runtime) || !Path.IsPathFullyQualified(runtime) || string.IsNullOrEmpty(instance))
        {
            throw new InvalidOperationException("Portal IPC requires XDG_RUNTIME_DIR and HYPRLAND_INSTANCE_SIGNATURE.");
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(instance));
        return Path.Combine(runtime, "hyprnetshell", $"portal-{Convert.ToHexString(hash.AsSpan(0, 8))}.sock");
    }

    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MAX_MESSAGE_BYTES)
        {
            throw new InvalidDataException("Invalid portal IPC message size.");
        }

        var payload = new byte[size];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return payload;
    }

    private static async Task WriteAsync(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        if (payload.Length > MAX_MESSAGE_BYTES)
        {
            throw new InvalidDataException("Portal IPC message is too large.");
        }

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _listener.Dispose();
        _server.GetAwaiter().GetResult();
        _slots.Dispose();
        _lifetime.Dispose();
    }
}
