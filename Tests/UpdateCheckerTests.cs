using WinPod;
using Xunit;

namespace WinPod.Tests;

public sealed class UpdateCheckerTests
{
    [Theory]
    [InlineData("0.2.1", 0, 2, 1)]
    [InlineData("v0.2.0", 0, 2, 0)]
    [InlineData("v1.0.0-beta.2", 1, 0, 0)]
    [InlineData("0.2.1+abc1234", 0, 2, 1)]
    [InlineData("https://github.com/aerheriusnovus-del/WinPod/releases/tag/v0.2.1", 0, 2, 1)]
    [InlineData("https://github.com/aerheriusnovus-del/WinPod/releases/tag/v1.3.0/", 1, 3, 0)]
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
    [InlineData("https://github.com/aerheriusnovus-del/WinPod/releases")]
    public void ParseVersion_ReturnsNullForInvalidInputs(string? raw)
    {
        Assert.Null(UpdateChecker.ParseVersion(raw));
    }

    [Fact]
    public void Evaluate_DetectsUpdateAvailable()
    {
        var result = UpdateChecker.Evaluate(
            "0.2.0",
            "v0.2.1",
            "https://github.com/aerheriusnovus-del/WinPod/releases/tag/v0.2.1");

        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.2.0", result.CurrentVersion);
        Assert.Equal("0.2.1", result.LatestVersion);
        Assert.Equal("https://github.com/aerheriusnovus-del/WinPod/releases/tag/v0.2.1", result.ReleaseUrl);
    }

    [Fact]
    public void Evaluate_ReportsUpToDateWhenSameVersion()
    {
        var result = UpdateChecker.Evaluate("0.2.1", "v0.2.1");

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("0.2.1", result.CurrentVersion);
        Assert.Equal("0.2.1", result.LatestVersion);
        Assert.Contains("无需重复下载", result.Message);
    }

    [Fact]
    public void Evaluate_ReportsUpToDateWhenLocalIsAhead()
    {
        var result = UpdateChecker.Evaluate("0.2.1", "v0.2.0");

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.Equal("0.2.1", result.CurrentVersion);
        Assert.Equal("0.2.0", result.LatestVersion);
    }

    [Fact]
    public void Evaluate_ReportsNetworkErrorWhenLatestCannotBeParsed()
    {
        var result = UpdateChecker.Evaluate("0.2.1", "not-a-version");

        Assert.Equal(UpdateStatus.NetworkError, result.Status);
        Assert.Null(result.LatestVersion);
        Assert.Equal(UpdateChecker.LatestReleaseUrl, result.ReleaseUrl);
    }
}
