using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using HyprNetShell.Rendering;

namespace HyprNetShell.Core.Features.OnlineAccounts;

internal sealed class OAuthCallbackListener : IAsyncDisposable
{
    private const string CALLBACK_PATH = "/auth/callback";

    private static readonly Lazy<string> PageFont = new(LoadPageFont);

    private readonly TcpListener _listener;
    private readonly string _callbackHost;
    private bool _disposed;


    internal string RedirectUri
    {
        get
        {
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            return $"http://{_callbackHost}:{endpoint.Port}{CALLBACK_PATH}";
        }
    }

    private OAuthCallbackListener(TcpListener listener, string callbackHost)
    {
        _listener = listener;
        _callbackHost = callbackHost;
    }

    internal static Task<OAuthCallbackListener> StartAsync(
        IReadOnlyList<int> fixedPorts,
        string callbackHost,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fixedPorts.Count == 0)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            return Task.FromResult(new OAuthCallbackListener(listener, callbackHost));
        }

        foreach (var port in fixedPorts)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start(1);
                return Task.FromResult(new OAuthCallbackListener(listener, callbackHost));
            }
            catch (SocketException)
            {
                // Try the provider's next supported callback port.
            }
        }

        throw new InvalidOperationException(
            $"OAuth callback ports {string.Join(" and ", fixedPorts)} are already in use.");
    }

    internal async Task<string> WaitForCodeAsync(
        string expectedState,
        Action callbackReceived,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(cancellationToken);
            if (requestLine is null)
            {
                continue;
            }

            string? line;
            do
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }
            while (!string.IsNullOrEmpty(line));

            var target = ParseTarget(requestLine);
            if (target is null || !string.Equals(target.AbsolutePath, CALLBACK_PATH, StringComparison.Ordinal))
            {
                await WriteResponseAsync(stream, HttpStatusCode.NotFound, "Sign-in callback not found.", cancellationToken);
                continue;
            }

            callbackReceived();
            var query = ParseQuery(target.Query);
            if (!query.TryGetValue("state", out var state) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expectedState),
                    Encoding.UTF8.GetBytes(state)))
            {
                await WriteResponseAsync(stream, HttpStatusCode.BadRequest, "The sign-in state did not match. You can close this page.", cancellationToken);
                throw new InvalidOperationException("The OAuth callback state did not match.");
            }

            if (query.TryGetValue("error", out var error))
            {
                await WriteResponseAsync(stream, HttpStatusCode.BadRequest, "Sign-in was cancelled. You can close this page.", cancellationToken);
                throw new InvalidOperationException($"The provider cancelled sign-in ({error}).");
            }

            if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            {
                await WriteResponseAsync(stream, HttpStatusCode.BadRequest, "No authorization code was returned. You can close this page.", cancellationToken);
                throw new InvalidOperationException("The provider did not return an authorization code.");
            }

            await WriteResponseAsync(stream, HttpStatusCode.OK, "Return to HyprNetShell to finish connecting your account.", cancellationToken);
            return code;
        }
    }

    private static Uri? ParseTarget(string requestLine)
    {
        var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && Uri.TryCreate("http://127.0.0.1" + parts[1], UriKind.Absolute, out var uri)
            ? uri
            : null;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var key = separator < 0 ? part : part[..separator];
            var value = separator < 0 ? "" : part[(separator + 1)..];
            result[DecodeQueryComponent(key)] = DecodeQueryComponent(value);
        }

        return result;
    }

    private static string DecodeQueryComponent(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        HttpStatusCode status,
        string message,
        CancellationToken cancellationToken)
    {
        var title = status == HttpStatusCode.OK ? "Sign-in received" : "Sign-in incomplete";
        var body = $$"""
            <!doctype html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <meta name="referrer" content="no-referrer">
                <title>{{title}} · HyprNetShell</title>
                <style>
                    @font-face {
                        font-family: '0xProto';
                        src: url(data:font/ttf;base64,{{PageFont.Value}}) format('truetype');
                    }
                    body {
                        margin: 0;
                        box-sizing: border-box;
                        min-height: 100vh;
                        display: grid;
                        place-items: center;
                        padding: 1.5rem;
                        background: #14171e;
                        color: #fff;
                        font: 1rem/1.6 '0xProto', monospace;
                        text-align: center;
                    }
                    main {
                        max-width: 36rem;
                        padding: clamp(1.25rem, 5vw, 3rem);
                        background: #1f232c;
                        border: 1px solid #414754;
                        border-radius: 1rem;
                        box-shadow: 0 1rem 3rem #0005;
                    }
                    h1 { margin: 0; font-size: clamp(1.4rem, 5vw, 2rem); }
                    .brand { margin-top: 0; color: #ffb86c; }
                    #close-status { margin-bottom: 0; color: #c4c9d4; }
                </style>
            </head>
            <body>
                <main>
                    <p class="brand">HyprNetShell</p>
                    <h1>{{title}}</h1>
                    <p>{{WebUtility.HtmlEncode(message)}}</p>
                    <p id="close-status">You can close this tab manually.</p>
                </main>
                <script>
                    const status = document.getElementById('close-status');
                    let seconds = 5;
                    function tick() {
                        if (seconds === 0) {
                            status.textContent = 'If this tab stays open, close it manually.';
                            window.close();
                            return;
                        }
                        status.textContent = `Closing in ${seconds} ${seconds === 1 ? 'second' : 'seconds'}…`;
                        seconds -= 1;
                        setTimeout(tick, 1000);
                    }
                    tick();
                </script>
            </body>
            </html>
            """;
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(int)status} {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(bodyBytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static string LoadPageFont()
    {
        using var stream = typeof(IRenderApi).Assembly.GetManifestResourceStream("HyprNetShell.Fonts.0xProto-Regular-NL.ttf")
            ?? throw new InvalidOperationException("The embedded sign-in page font was not found.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _listener.Stop();
        }

        return ValueTask.CompletedTask;
    }
}
