using System.Net;
using System.Net.Http;
using System.Text;
using AirToss;
using Xunit;

namespace AirToss.Tests;

public sealed class UpdateCheckerTests
{
    [Theory]
    [InlineData("0.3.0", 0, 3, 0)]
    [InlineData("v0.2.0", 0, 2, 0)]
    [InlineData("v1.0.0-beta.2", 1, 0, 0)]
    [InlineData("0.3.0+abc1234", 0, 3, 0)]
    [InlineData("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.0", 0, 3, 0)]
    [InlineData("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v1.3.0/", 1, 3, 0)]
    [InlineData("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v1.3.0/?utm_source=test#top", 1, 3, 0)]
    public void ParseVersion_ParsesValidTagsAndReleaseUrls(string raw, int major, int minor, int patch)
    {
        var parsed = UpdateChecker.ParseVersion(raw);
        Assert.NotNull(parsed);
        Assert.Equal(new Version(major, minor, patch), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("0.3.0-")]
    [InlineData("0.3.0-beta..1")]
    [InlineData("999999999999999999.0.0")]
    [InlineData("https://github.com/aerheriusnovus-del/AirToss/releases")]
    public void ParseVersion_ReturnsNullForInvalidInputs(string? raw)
    {
        Assert.Null(UpdateChecker.ParseVersion(raw));
    }

    [Fact]
    public void SemanticVersion_OrdersPrereleaseAndStablePerSemVer2()
    {
        var ordered = new[]
        {
            "0.3.0-alpha.1",
            "0.3.0-alpha.beta",
            "0.3.0-beta.1",
            "0.3.0-beta.2",
            "0.3.0-beta.10",
            "0.3.0-rc.1",
            "0.3.0+build.42",
            "0.3.1-alpha.1"
        }.Select(UpdateChecker.ParseSemanticVersion).ToArray();

        Assert.All(ordered, v => Assert.NotNull(v));
        for (int i = 0; i < ordered.Length - 1; i++)
        {
            Assert.True(ordered[i]!.CompareTo(ordered[i + 1]!) < 0,
                $"Expected {ordered[i]} < {ordered[i + 1]}");
        }
    }

    [Fact]
    public void Evaluate_TreatsStableAsNewerThanSamePatchPrerelease()
    {
        var upgrade = UpdateChecker.Evaluate("0.3.0-beta.1", "v0.3.0");
        Assert.Equal(UpdateStatus.UpdateAvailable, upgrade.Status);
        Assert.Equal("0.3.0-beta.1", upgrade.CurrentVersion);
        Assert.Equal("0.3.0", upgrade.LatestVersion);

        var downgrade = UpdateChecker.Evaluate("0.3.0", "v0.3.0-rc.1");
        Assert.Equal(UpdateStatus.UpToDate, downgrade.Status);
    }

    [Fact]
    public void Evaluate_DetectsUpdateAvailable()
    {
        var result = UpdateChecker.Evaluate(
            "0.2.0",
            "v0.3.0",
            "https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.0");

        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.2.0", result.CurrentVersion);
        Assert.Equal("0.3.0", result.LatestVersion);
        Assert.Equal("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.0", result.ReleaseUrl);
    }

    [Fact]
    public void Evaluate_ReportsUpToDateWhenSameVersion()
    {
        var result = UpdateChecker.Evaluate("0.3.0", "v0.3.0");

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("0.3.0", result.CurrentVersion);
        Assert.Equal("0.3.0", result.LatestVersion);
        Assert.Contains("无需重复下载", result.Message);
    }

    [Fact]
    public void Evaluate_ReportsUpToDateWhenLocalIsAhead()
    {
        var result = UpdateChecker.Evaluate("0.3.0", "v0.2.0");

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("0.3.0", result.CurrentVersion);
        Assert.Equal("0.2.0", result.LatestVersion);
        Assert.Contains("高于线上最新版", result.Message);
    }

    [Fact]
    public void Evaluate_ReportsNetworkErrorWhenLatestCannotBeParsed()
    {
        var result = UpdateChecker.Evaluate("0.3.0", "not-a-version");

        Assert.Equal(UpdateStatus.NetworkError, result.Status);
        Assert.Null(result.LatestVersion);
        Assert.Equal(UpdateChecker.LatestReleaseUrl, result.ReleaseUrl);
    }

    [Theory]
    [InlineData("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.1", "https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.1")]
    [InlineData("https://evil.example/aerheriusnovus-del/AirToss/releases/tag/v9.9.9", UpdateChecker.LatestReleaseUrl)]
    [InlineData("http://github.com/aerheriusnovus-del/AirToss/releases/tag/v9.9.9", UpdateChecker.LatestReleaseUrl)]
    [InlineData("javascript:alert(1)", UpdateChecker.LatestReleaseUrl)]
    public void SanitizeReleaseUrl_AllowsOnlyTrustedGitHubReleaseUrls(string candidate, string expected)
    {
        Assert.Equal(expected, UpdateChecker.SanitizeReleaseUrl(candidate));
    }

    [Fact]
    public async Task CheckLatestAsync_UsesValidHeadRedirect()
    {
        using var handler = new StubHandler(req =>
        {
            Assert.Equal(HttpMethod.Head, req.Method);
            var res = new HttpResponseMessage(HttpStatusCode.Redirect);
            res.Headers.Location = new Uri("/aerheriusnovus-del/AirToss/releases/tag/v0.3.1", UriKind.Relative);
            return res;
        });

        var result = await UpdateChecker.CheckLatestAsync("0.3.0", handler);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.3.1", result.LatestVersion);
        Assert.Equal("https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.1", result.ReleaseUrl);
    }

    [Fact]
    public async Task CheckLatestAsync_IgnoresUntrustedHeadRedirectAndFallsBackToApi()
    {
        using var handler = new StubHandler(req =>
        {
            if (req.Method == HttpMethod.Head)
            {
                var res = new HttpResponseMessage(HttpStatusCode.Found);
                res.Headers.Location = new Uri("https://evil.example/releases/tag/v9.9.9");
                return res;
            }
            return JsonResponse(HttpStatusCode.OK, """{"tag_name":"v0.3.0","html_url":"https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.0","draft":false,"prerelease":false}""");
        });

        var result = await UpdateChecker.CheckLatestAsync("0.3.0", handler);
        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("0.3.0", result.LatestVersion);
    }

    [Fact]
    public async Task CheckLatestAsync_FallsBackToApiWhenHeadThrows()
    {
        using var handler = new StubHandler(req =>
        {
            if (req.Method == HttpMethod.Head) throw new HttpRequestException("proxy blocked HEAD");
            return JsonResponse(HttpStatusCode.OK, """{"tag_name":"v0.4.0","html_url":"https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.4.0","draft":false,"prerelease":false}""");
        });

        var result = await UpdateChecker.CheckLatestAsync("0.3.0", handler);
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.4.0", result.LatestVersion);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "频率受限")]
    [InlineData(HttpStatusCode.TooManyRequests, "频率受限")]
    [InlineData(HttpStatusCode.NotFound, "尚未发布")]
    public async Task CheckLatestAsync_ReportsRateLimitAndNotFoundClearly(HttpStatusCode status, string expectedText)
    {
        using var handler = new StubHandler(req =>
            req.Method == HttpMethod.Head
                ? new HttpResponseMessage(status)
                : new HttpResponseMessage(status));

        var result = await UpdateChecker.CheckLatestAsync("0.3.0", handler);
        Assert.Equal(UpdateStatus.NetworkError, result.Status);
        Assert.Contains(expectedText, result.Message);
    }

    [Fact]
    public async Task CheckLatestAsync_IgnoresPrereleaseAndDraftApiResponses()
    {
        using var preHandler = new StubHandler(req =>
            req.Method == HttpMethod.Head
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : JsonResponse(HttpStatusCode.OK, """{"tag_name":"v0.9.0-rc.1","prerelease":true,"draft":false}"""));
        var preResult = await UpdateChecker.CheckLatestAsync("0.3.0", preHandler);
        Assert.Equal(UpdateStatus.NetworkError, preResult.Status);

        using var draftHandler = new StubHandler(req =>
            req.Method == HttpMethod.Head
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : JsonResponse(HttpStatusCode.OK, """{"tag_name":"v0.9.0","prerelease":false,"draft":true}"""));
        var draftResult = await UpdateChecker.CheckLatestAsync("0.3.0", draftHandler);
        Assert.Equal(UpdateStatus.NetworkError, draftResult.Status);
    }

    [Fact]
    public async Task CheckLatestAsync_HandlesTimeoutMalformedJsonAndCallerCancellation()
    {
        using var timeoutHandler = new StubHandler(_ => throw new TaskCanceledException("timed out"));
        var timedOut = await UpdateChecker.CheckLatestAsync("0.3.0", timeoutHandler);
        Assert.Equal(UpdateStatus.NetworkError, timedOut.Status);
        Assert.Contains("超时", timedOut.Message);

        using var badJsonHandler = new StubHandler(req =>
            req.Method == HttpMethod.Head
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : JsonResponse(HttpStatusCode.OK, "{not json"));
        var badJson = await UpdateChecker.CheckLatestAsync("0.3.0", badJsonHandler);
        Assert.Equal(UpdateStatus.NetworkError, badJson.Status);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var cancelHandler = new StubHandler(_ => throw new TaskCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            UpdateChecker.CheckLatestAsync("0.3.0", cancelHandler, ct: cts.Token));
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
