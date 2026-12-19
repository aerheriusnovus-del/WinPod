using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinPod;

internal enum UpdateStatus { UpToDate, UpdateAvailable, NetworkError }

internal sealed record UpdateCheckResult(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string ReleaseUrl,
    string Message);

internal static partial class UpdateChecker
{
    public const string RepoUrl = "https://github.com/aerheriusnovus-del/WinPod";
    public const string LatestReleaseUrl = "https://github.com/aerheriusnovus-del/WinPod/releases/latest";
    public const string ApiLatestUrl = "https://api.github.com/repos/aerheriusnovus-del/WinPod/releases/latest";
    public const string VbCablePageUrl = "https://vb-audio.com/Cable/";
    public const string VbCableDirectZipUrl = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip";

    [GeneratedRegex(@"(?:^|/tag/|/)[vV]?(\d+)\.(\d+)\.(\d+)(?:[-+][0-9A-Za-z.-]+)?/?$")]
    private static partial Regex VersionPattern();

    public static string CurrentAppVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateChecker).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (ParseVersion(info) is { } parsed)
        {
            return FormatVersion(parsed);
        }

        if (assembly.GetName().Version is { } asmVersion && (asmVersion.Major > 0 || asmVersion.Minor > 0 || asmVersion.Build > 0))
        {
            return $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}";
        }

        return "0.2.1";
    }

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        int plus = trimmed.IndexOf('+');
        if (plus >= 0) trimmed = trimmed[..plus];

        var match = VersionPattern().Match(trimmed);
        if (!match.Success) return null;

        if (!int.TryParse(match.Groups[1].Value, out int major) ||
            !int.TryParse(match.Groups[2].Value, out int minor) ||
            !int.TryParse(match.Groups[3].Value, out int patch))
        {
            return null;
        }

        return new Version(major, minor, patch);
    }

    public static string FormatVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    public static UpdateCheckResult Evaluate(string currentVersion, string? latestRaw, string? releaseUrl = null)
    {
        var current = ParseVersion(currentVersion) ?? new Version(0, 2, 1);
        string currentText = FormatVersion(current);
        var latest = ParseVersion(latestRaw);
        string targetUrl = string.IsNullOrWhiteSpace(releaseUrl) ? LatestReleaseUrl : releaseUrl;

        if (latest is null)
        {
            return new UpdateCheckResult(
                UpdateStatus.NetworkError,
                currentText,
                null,
                targetUrl,
                "无法识别线上版本号，请打开 GitHub 发布页查看。");
        }

        string latestText = FormatVersion(latest);
        if (latest > current)
        {
            return new UpdateCheckResult(
                UpdateStatus.UpdateAvailable,
                currentText,
                latestText,
                targetUrl,
                $"发现新版本 v{latestText}（当前 v{currentText}）");
        }

        return new UpdateCheckResult(
            UpdateStatus.UpToDate,
            currentText,
            latestText,
            targetUrl,
            $"已是最新版本（v{currentText}），无需重复下载");
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(string currentVersion, CancellationToken ct = default)
    {
        string currentText = FormatVersion(ParseVersion(currentVersion) ?? new Version(0, 2, 1));
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinPod", currentText));

        try
        {
            using var headRequest = new HttpRequestMessage(HttpMethod.Head, LatestReleaseUrl);
            using var headResponse = await client.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, ct);
            if (headResponse.Headers.Location is { } location)
            {
                string resolvedUrl = location.IsAbsoluteUri
                    ? location.ToString()
                    : new Uri(new Uri(LatestReleaseUrl), location).ToString();
                if (ParseVersion(resolvedUrl) is not null)
                {
                    return Evaluate(currentText, resolvedUrl, resolvedUrl);
                }
            }

            using var apiRequest = new HttpRequestMessage(HttpMethod.Get, ApiLatestUrl);
            apiRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var apiResponse = await client.SendAsync(apiRequest, HttpCompletionOption.ResponseContentRead, ct);
            apiResponse.EnsureSuccessStatusCode();

            await using var stream = await apiResponse.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            string? tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            string? htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            return Evaluate(currentText, tag, htmlUrl ?? LatestReleaseUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new UpdateCheckResult(
                UpdateStatus.NetworkError,
                currentText,
                null,
                LatestReleaseUrl,
                "无法连接 GitHub 检查更新，国内网络请检查代理或稍后重试");
        }
    }
}
