using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AirToss;

internal sealed class BrowserBridge : IDisposable
{
    public const int DefaultPort = 47891;
    const int MaxHeaderBytes = 8192;
    const int MaxHeaderLines = 64;
    const int MaxConcurrentConnections = 16;

    readonly Func<object> readStatus;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim concurrency = new(MaxConcurrentConnections, MaxConcurrentConnections);
    readonly TcpListener? listener;
    int disposed;

    public int Port { get; }

    public BrowserBridge(Func<object> readStatus, Action<string>? onError = null, int port = DefaultPort)
    {
        this.readStatus = readStatus;
        if (port == DefaultPort &&
            (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AIRTOSS_TEST_INSTANCE")) ||
             !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINPOD_TEST_INSTANCE"))))
        {
            return;
        }
        try
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(MaxConcurrentConnections);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }
        catch (SocketException e)
        {
            onError?.Invoke($"端口 {port} 已被占用：{e.Message}");
            try { listener?.Stop(); } catch (SocketException) { }
            listener = null;
        }
    }

    async Task AcceptLoopAsync()
    {
        if (listener is null) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                if (!concurrency.Wait(0))
                {
                    _ = RejectBusyAsync(client);
                    continue;
                }
                _ = HandleClientAsync(client);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (stop.IsCancellationRequested) return;
            }
        }
    }

    async Task RejectBusyAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
                using var stream = client.GetStream();
                var busy = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(busy, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var stream = client.GetStream();
                var rawHeaders = await ReadBoundedHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
                if (rawHeaders is null)
                {
                    return;
                }
                if (rawHeaders.Length == 0)
                {
                    await WriteResponseAsync(stream, "431 Request Header Fields Too Large", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    await DrainBeforeCloseAsync(client, stream, stop.Token).ConfigureAwait(false);
                    return;
                }

                var headerText = Encoding.ASCII.GetString(rawHeaders);
                var lines = headerText.Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (lines.Length - 1 > MaxHeaderLines)
                {
                    await WriteResponseAsync(stream, "431 Request Header Fields Too Large", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    return;
                }

                var requestLine = lines[0];
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3 || !parts[2].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    return;
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (line.Length == 0) continue;
                    int colon = line.IndexOf(':');
                    if (colon <= 0)
                    {
                        await WriteResponseAsync(stream, "400 Bad Request", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    var name = line[..colon].Trim();
                    var value = line[(colon + 1)..].Trim();
                    if (headers.ContainsKey(name) &&
                        (name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("Origin", StringComparison.OrdinalIgnoreCase)))
                    {
                        await WriteResponseAsync(stream, "400 Bad Request", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    headers[name] = value;
                }

                if (headers.TryGetValue("Host", out var hostHeader) && !IsAllowedHost(hostHeader))
                {
                    await WriteResponseAsync(stream, "403 Forbidden", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    return;
                }

                string responseExtraHeaders = "Connection: close\r\n";
                if (headers.TryGetValue("Origin", out var origin))
                {
                    if (!IsAllowedExtensionOrigin(origin))
                    {
                        await WriteResponseAsync(stream, "403 Forbidden", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    var pnaHeader = headers.TryGetValue("Access-Control-Request-Private-Network", out var reqPna) &&
                        reqPna.Equals("true", StringComparison.OrdinalIgnoreCase)
                        ? "Access-Control-Allow-Private-Network: true\r\n"
                        : "";
                    responseExtraHeaders =
                        $"Access-Control-Allow-Origin: {origin}\r\n" +
                        "Vary: Origin\r\n" +
                        "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
                        pnaHeader +
                        "Connection: close\r\n";
                }
                else if (headers.TryGetValue("Sec-Fetch-Site", out var fetchSite) &&
                         fetchSite.Equals("cross-site", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, "403 Forbidden", "Connection: close\r\n", timeout.Token).ConfigureAwait(false);
                    return;
                }

                var method = parts[0];
                var target = parts[1];
                var q = target.IndexOf('?');
                var path = q >= 0 ? target[..q] : target;

                if (path != "/status")
                {
                    await WriteResponseAsync(stream, "404 Not Found", responseExtraHeaders, timeout.Token).ConfigureAwait(false);
                    return;
                }

                if (method == "OPTIONS")
                {
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\n" + responseExtraHeaders + "\r\n");
                    await stream.WriteAsync(head, timeout.Token).ConfigureAwait(false);
                    return;
                }

                if (method == "GET")
                {
                    var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(readStatus());
                    var head = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {jsonBytes.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        responseExtraHeaders +
                        "\r\n");
                    await stream.WriteAsync(head, timeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync(jsonBytes, timeout.Token).ConfigureAwait(false);
                    return;
                }

                await WriteResponseAsync(stream, "405 Method Not Allowed", "Allow: GET, OPTIONS\r\n" + responseExtraHeaders, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            concurrency.Release();
        }
    }

    static async Task<byte[]?> ReadBoundedHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes + 1];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return total == 0 ? null : [];
            }
            total += read;
            int headerEnd = FindHeaderEnd(buffer.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                return buffer[..headerEnd];
            }
            if (total > MaxHeaderBytes)
            {
                return [];
            }
        }
        return [];
    }

    static int FindHeaderEnd(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    static async Task WriteResponseAsync(NetworkStream stream, string status, string extraHeaders, CancellationToken ct)
    {
        var payload = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\n{extraHeaders}\r\n");
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
    }

    static async Task DrainBeforeCloseAsync(TcpClient client, NetworkStream stream, CancellationToken stopToken)
    {
        try
        {
            client.Client.Shutdown(SocketShutdown.Send);
            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
            drainCts.CancelAfter(150);
            var discard = new byte[1024];
            int drained = 0;
            while (drained < 32768)
            {
                int n = await stream.ReadAsync(discard, drainCts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                drained += n;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    internal static bool IsAllowedHost(string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader)) return false;
        string trimmed = hostHeader.Trim();
        if (trimmed.StartsWith('['))
        {
            int close = trimmed.IndexOf(']');
            if (close < 0) return false;
            string addr = trimmed[..(close + 1)];
            if (!addr.Equals("[::1]", StringComparison.OrdinalIgnoreCase)) return false;
            if (close == trimmed.Length - 1) return true;
            return trimmed[close + 1] == ':' && int.TryParse(trimmed[(close + 2)..], out int p6) && p6 is >= 1 and <= 65535;
        }

        int colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            if (trimmed.IndexOf(':', colon + 1) >= 0) return false;
            if (!int.TryParse(trimmed[(colon + 1)..], out int port) || port is < 1 or > 65535) return false;
            trimmed = trimmed[..colon];
        }
        return trimmed.Equals("127.0.0.1", StringComparison.Ordinal) ||
               trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsAllowedExtensionOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return false;
        foreach (char ch in origin)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch)) return false;
        }
        if (origin.EndsWith('/') || origin.Contains('?') || origin.Contains('#') || origin.Contains('@'))
        {
            return false;
        }
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("extension", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("moz-extension", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo) || uri.Port >= 0 || uri.AbsolutePath != "/") return false;
        if (string.IsNullOrEmpty(uri.Host) || uri.Host.Length > 128) return false;
        foreach (char ch in uri.Host)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')) return false;
        }
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
        try { listener?.Stop(); } catch (SocketException) { }
        try { stop.Dispose(); } catch (ObjectDisposedException) { }
    }
}
