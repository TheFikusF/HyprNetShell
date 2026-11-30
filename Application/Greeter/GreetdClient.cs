using System.Buffers;
using System.Net.Sockets;
using System.Text.Json;

namespace HyprNetShell.Application.Greeter;

internal sealed class GreetdClient(NetworkStream stream) : IDisposable
{
    internal record Reply(string Type, string? Detail = null, string? Message = null);

    private const int MAX_REPLY_BYTES = 64 * 1024;

    internal static GreetdClient Connect(string path)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token).AsTask().GetAwaiter().GetResult();
            return new GreetdClient(new NetworkStream(socket, ownsSocket: true));
        }
        catch (OperationCanceledException exception)
        {
            socket.Dispose();
            throw new TimeoutException("Timed out connecting to GREETD_SOCK.", exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal Task<Reply> CreateSession(string username, CancellationToken token) =>
        Request("create_session", token, writer => writer.WriteString("username", username));

    internal async Task<Reply> Answer(char[] answer, int length, CancellationToken token)
    {
        // Encode directly into a wipeable frame without temporary strings or JSON escape buffers.
        var prefix = "{\"type\":\"post_auth_message_response\",\"response\":\""u8;
        var frame = new byte[prefix.Length + 6 * length + 2];
        using var timeout = CreateTimeout(token);
        try
        {
            prefix.CopyTo(frame);
            var offset = prefix.Length;
            foreach (var character in answer.AsSpan(0, length))
            {
                frame[offset++] = (byte)'\\';
                frame[offset++] = (byte)'u';
                for (var shift = 12; shift >= 0; shift -= 4)
                {
                    frame[offset++] = "0123456789abcdef"u8[(character >> shift) & 15];
                }
            }

            frame[offset++] = (byte)'"';
            frame[offset] = (byte)'}';
            await WriteFrame(frame, timeout.Token);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(frame);
        }

        return await ReadReply("post_auth_message_response", timeout.Token);
    }

    internal Task<Reply> Acknowledge(CancellationToken token) =>
        Request("post_auth_message_response", token, writer => writer.WriteNull("response"));

    internal Task<Reply> Cancel(CancellationToken token) => Request("cancel_session", token);

    internal Task<Reply> StartSession(CancellationToken token) => Request("start_session", token, writer =>
    {
        writer.WriteStartArray("cmd");
        // Keep the authenticated session bus so PAM-started services and desktop apps share it.
        writer.WriteStringValue("start-hyprland");
        writer.WriteEndArray();
        writer.WriteStartArray("env");
        writer.WriteEndArray();
    });

    public void Dispose() => stream.Dispose();

    private async Task<Reply> Request(string type, CancellationToken token, Action<Utf8JsonWriter>? fields = null)
    {
        var payload = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            fields?.Invoke(writer);
            writer.WriteEndObject();
        }

        using var timeout = CreateTimeout(token);
        await WriteFrame(payload.WrittenMemory, timeout.Token);
        return await ReadReply(type, timeout.Token);
    }

    private static CancellationTokenSource CreateTimeout(CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }

    private async Task WriteFrame(ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        await stream.WriteAsync(BitConverter.GetBytes(payload.Length), token);
        await stream.WriteAsync(payload, token);
    }

    private async Task<Reply> ReadReply(string type, CancellationToken token)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, token);
        var length = BitConverter.ToInt32(header);
        if (length is <= 0 or > MAX_REPLY_BYTES)
        {
            throw new InvalidDataException($"Invalid greetd response length for {type}.");
        }

        var response = new byte[length];
        await stream.ReadExactlyAsync(response, token);
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        return root.GetProperty("type").GetString() switch {
            "success" => new Reply("success"),
            "error" => new Reply("error", root.GetProperty("error_type").GetString()),
            "auth_message" => new Reply("auth_message", root.GetProperty("auth_message_type").GetString(),
                root.GetProperty("auth_message").GetString()),
            _ => throw new InvalidDataException($"Unexpected greetd response type for {type}."),
        };
    }
}
