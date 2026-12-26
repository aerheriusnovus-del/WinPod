using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AirToss;
using Xunit;

namespace AirToss.Tests;

public sealed class BrowserBridgeTests
{
    private static async Task<(int StatusCode, Dictionary<string, string> Headers, string Body)> SendRawAsync(int port, string rawRequest)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();
        stream.ReadTimeout = 3000;
        stream.WriteTimeout = 3000;

        var requestBytes = Encoding.ASCII.GetBytes(rawRequest);
        await stream.WriteAsync(requestBytes);
        await stream.FlushAsync();

        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            ms.Write(buffer, 0, read);
        }

        var response = Encoding.UTF8.GetString(ms.ToArray());
        int split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Assert.True(split > 0, $"Invalid HTTP response: {response}");

        var head = response[..split];
        var body = response[(split + 4)..];
        var lines = head.Split("\r\n");
        var statusParts = lines[0].Split(' ', 3);
        int statusCode = int.Parse(statusParts[1]);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }
        return (statusCode, headers, body);
    }

    [Fact]
    public async Task LoopbackGetStatusWithoutOriginReturns200WithNoWildcardCors()
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss", active = true, effective_delay_ms = 240 }, port: 0);
        Assert.True(bridge.Port > 0);

        var (code, headers, body) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\n\r\n");

        Assert.Equal(200, code);
        Assert.Equal("no-store", headers["Cache-Control"]);
        Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
        Assert.False(headers.ContainsKey("Access-Control-Allow-Private-Network"));
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetProperty("active").GetBoolean());
        Assert.Equal(240, doc.RootElement.GetProperty("effective_delay_ms").GetInt32());
    }

    [Theory]
    [InlineData("chrome-extension://abcdefghijklmnop", false)]
    [InlineData("extension://edge-sync-extension-1", true)]
    [InlineData("moz-extension://12345678-1234-1234-1234-1234567890ab", true)]
    public async Task AllowedExtensionOriginsEchoOriginAndGrantConditionalPrivateNetwork(string origin, bool requestPna)
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss", active = false }, port: 0);
        var pnaLine = requestPna ? "Access-Control-Request-Private-Network: true\r\n" : "";

        var (optCode, optHeaders, _) = await SendRawAsync(
            bridge.Port,
            $"OPTIONS /status HTTP/1.1\r\nHost: localhost:{bridge.Port}\r\nOrigin: {origin}\r\n{pnaLine}\r\n");

        Assert.Equal(204, optCode);
        Assert.Equal(origin, optHeaders["Access-Control-Allow-Origin"]);
        Assert.Equal("Origin", optHeaders["Vary"]);
        Assert.NotEqual("*", optHeaders["Access-Control-Allow-Origin"]);
        if (requestPna)
        {
            Assert.Equal("true", optHeaders["Access-Control-Allow-Private-Network"]);
        }
        else
        {
            Assert.False(optHeaders.ContainsKey("Access-Control-Allow-Private-Network"));
        }

        var (getCode, getHeaders, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\nOrigin: {origin}\r\n\r\n");

        Assert.Equal(200, getCode);
        Assert.Equal(origin, getHeaders["Access-Control-Allow-Origin"]);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://youtube.com")]
    [InlineData("null")]
    [InlineData("chrome-extension://validid/subpath")]
    [InlineData("chrome-extension://validid:8080")]
    public async Task DisallowedOriginsReturn403WithoutCorsHeaders(string origin)
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss" }, port: 0);

        var (code, headers, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\nOrigin: {origin}\r\n\r\n");

        Assert.Equal(403, code);
        Assert.False(headers.ContainsKey("Access-Control-Allow-Origin"));
        Assert.False(headers.ContainsKey("Access-Control-Allow-Private-Network"));
    }

    [Theory]
    [InlineData("evil.example", 403)]
    [InlineData("192.168.1.10:47891", 403)]
    [InlineData("localhost:47891", 200)]
    [InlineData("[::1]:47891", 200)]
    public async Task HostHeaderValidationBlocksDnsRebinding(string host, int expectedStatus)
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss" }, port: 0);
        var (code, _, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: {host}\r\n\r\n");

        Assert.Equal(expectedStatus, code);
    }

    [Fact]
    public async Task CrossSiteSecFetchWithoutOriginReturns403()
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss" }, port: 0);
        var (code, _, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\nSec-Fetch-Site: cross-site\r\n\r\n");

        Assert.Equal(403, code);
    }

    [Fact]
    public async Task OversizedHeadersAndTooManyHeaderLinesReturn431()
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss" }, port: 0);
        var hugeHeader = new string('a', 9000);
        var (hugeCode, _, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Pad: {hugeHeader}\r\n\r\n");
        Assert.Equal(431, hugeCode);

        var manyLines = string.Concat(Enumerable.Range(0, 70).Select(i => $"X-H{i}: v\r\n"));
        var (manyCode, _, _) = await SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1\r\n{manyLines}\r\n");
        Assert.Equal(431, manyCode);
    }

    [Fact]
    public async Task MethodNotAllowedUnknownPathAndMalformedRequestReturnExpectedCodes()
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss" }, port: 0);

        var (postCode, postHeaders, _) = await SendRawAsync(
            bridge.Port,
            $"POST /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\n\r\n");
        Assert.Equal(405, postCode);
        Assert.Equal("GET, OPTIONS", postHeaders["Allow"]);

        var (notFoundCode, _, _) = await SendRawAsync(
            bridge.Port,
            $"GET /other HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\n\r\n");
        Assert.Equal(404, notFoundCode);

        var (badCode, _, _) = await SendRawAsync(
            bridge.Port,
            "BROKEN_REQUEST\r\n\r\n");
        Assert.Equal(400, badCode);
    }

    [Fact]
    public async Task ConcurrentRequestsAndPortConflictAreHandledCleanly()
    {
        using var bridge = new BrowserBridge(() => new { app = "AirToss", active = true }, port: 0);
        string? conflictError = null;
        using var duplicate = new BrowserBridge(() => new { }, msg => conflictError = msg, port: bridge.Port);
        Assert.Equal(0, duplicate.Port);
        Assert.NotNull(conflictError);

        var tasks = Enumerable.Range(0, 32).Select(_ => SendRawAsync(
            bridge.Port,
            $"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{bridge.Port}\r\n\r\n"));
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.StatusCode is 200 or 503));
        Assert.Contains(results, r => r.StatusCode == 200);
    }
}
