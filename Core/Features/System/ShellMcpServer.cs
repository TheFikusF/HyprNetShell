using System.Net.Sockets;
using HyprNetShell.Core.Logging;
using HyprNetShell.Native.Interop;
using HyprNetShell.Native.Interop.Authorization;

namespace HyprNetShell.Core.Features.System;

public sealed class ShellMcpServer : IDisposable
{
    private const int MAX_CLIENTS = 8;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly FileStream? _owner;
    private readonly DesktopAuthorization? _authorization;
    private readonly Task _server = Task.CompletedTask;

    internal string? SocketPath { get; }
    internal bool Running => !_server.IsCompleted;

    internal ShellMcpServer(HistoryStore history, DesktopAuthorization? authorization)
    {
        _authorization = authorization;
        try
        {
            SocketPath = GetSocketPath();
            Directory.CreateDirectory(Path.GetDirectoryName(SocketPath)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // Only the owner may remove a stale socket after an unclean shutdown.
            _owner = File.Open(SocketPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            File.Delete(SocketPath);
            _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            _listener.Listen(MAX_CLIENTS);
            _server = ServeAsync(history, _shutdown.Token);
        }
        catch (Exception exception)
        {
            _listener.Dispose();
            _owner?.Dispose();
            AppLogger.Warning("MCP", "Could not start the local MCP listener", exception);
        }
    }

    public static async Task<int> RunBridgeAsync()
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(GetSocketPath()), timeout.Token);
            using var stream = new NetworkStream(socket);
            var output = stream.CopyToAsync(Console.OpenStandardOutput());
            var input = Task.Run(() => Console.OpenStandardInput().CopyToAsync(stream));
            if (await Task.WhenAny(input, output) == input)
            {
                await input;
                socket.Shutdown(SocketShutdown.Send);
            }

            await output;
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"HyprNetShell MCP: {exception.Message}. Check that the shell is running in this session.");
            return 1;
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _server.GetAwaiter().GetResult();
        _listener.Dispose();
        _owner?.Dispose();
        _shutdown.Dispose();
    }

    private static string GetSocketPath()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        // Stdio clients may launch the bridge with a minimal environment.
        if (string.IsNullOrEmpty(runtime))
        {
            runtime = FormattableString.Invariant($"/run/user/{UnixNativeMethods.GetEffectiveUserId()}");
        }
        else if (!Path.IsPathFullyQualified(runtime))
        {
            throw new InvalidOperationException("MCP requires an absolute XDG_RUNTIME_DIR");
        }

        return Path.Combine(runtime, "hyprnetshell", "mcp.sock");
    }

    private async Task ServeAsync(HistoryStore history, CancellationToken token)
    {
        var clients = new List<Task>();
        try
        {
            while (true)
            {
                if (clients.Count == MAX_CLIENTS)
                {
                    await Task.WhenAny(clients);
                }

                clients.RemoveAll(client => client.IsCompleted);
                var socket = await _listener.AcceptAsync(token);
                clients.Add(HandleAsync(socket, history, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppLogger.Warning("MCP", "Local MCP listener stopped", exception);
        }
        finally
        {
            await Task.WhenAll(clients);
        }
    }

    private async Task HandleAsync(Socket socket, HistoryStore history, CancellationToken token)
    {
        using var stream = new NetworkStream(socket, ownsSocket: true);
        try
        {
            await NotesMcpSession.RunAsync(stream, history, _authorization, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            AppLogger.Warning("MCP", $"Local MCP session failed: {exception.GetType().Name} (0x{exception.HResult:X})");
        }
    }
}
