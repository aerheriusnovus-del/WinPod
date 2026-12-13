using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WinPod;

internal sealed class BrowserBridge : IDisposable
{
    public const int DefaultPort = 47891;
    readonly Func<object> readStatus;
    readonly CancellationTokenSource stop = new();
    readonly TcpListener? listener;

    public int Port { get; }

    public BrowserBridge(Func<object> readStatus, Action<string>? onError = null, int port = DefaultPort)
    {
        this.readStatus = readStatus;
        if (port == DefaultPort && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINPOD_TEST_INSTANCE")))
        {
            return;
        }
        try
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(16);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }
        catch (SocketException e)
        {
            onError?.Invoke($"端口 {port} 已被占用：{e.Message}");
            listener?.Stop();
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
                _ = HandleClientAsync(client);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (stop.IsCancellationRequested) return;
            }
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
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine)) return;

                string? headerLine;
                int lines = 0;
                while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)))
                {
                    if (++lines > 64) return;
                }

                var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                var method = parts.Length >= 1 ? parts[0] : "";
                var target = parts.Length >= 2 ? parts[1] : "";
                var q = target.IndexOf('?');
                var path = q >= 0 ? target[..q] : target;

                const string corsHeaders =
                    "Access-Control-Allow-Origin: *\r\n" +
                    "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
                    "Access-Control-Allow-Headers: *\r\n" +
                    "Access-Control-Allow-Private-Network: true\r\n" +
                    "Connection: close\r\n";

                if (method == "OPTIONS" && path == "/status")
                {
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\n" + corsHeaders + "\r\n");
                    await stream.WriteAsync(head, timeout.Token).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && path == "/status")
                {
                    var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(readStatus());
                    var head = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {jsonBytes.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        corsHeaders +
                        "\r\n");
                    await stream.WriteAsync(head, timeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync(jsonBytes, timeout.Token).ConfigureAwait(false);
                    return;
                }

                var notFound = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n" + corsHeaders + "\r\n");
                await stream.WriteAsync(notFound, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { listener?.Stop(); } catch (SocketException) { }
    }
}
