using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AirToss;

internal enum UpdateStatus { UpToDate, UpdateAvailable, NetworkError }

internal sealed record SemanticVersion(int Major, int Minor, int Patch, string? Prerelease = null) : IComparable<SemanticVersion>
{
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        bool thisPre = !string.IsNullOrEmpty(Prerelease);
        bool otherPre = !string.IsNullOrEmpty(other.Prerelease);
        if (!thisPre && !otherPre) return 0;
        if (!thisPre) return 1;
        if (!otherPre) return -1;

        var leftParts = Prerelease!.Split('.');
        var rightParts = other.Prerelease!.Split('.');
        int count = Math.Min(leftParts.Length, rightParts.Length);
        for (int i = 0; i < count; i++)
        {
            c = CompareIdentifier(leftParts[i], rightParts[i]);
            if (c != 0) return c;
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static int CompareIdentifier(string left, string right)
    {
        bool leftNum = IsAsciiDigits(left);
        bool rightNum = IsAsciiDigits(right);
        if (leftNum && rightNum)
        {
            var l = left.TrimStart('0');
            var r = right.TrimStart('0');
            int lenCmp = l.Length.CompareTo(r.Length);
            return lenCmp != 0 ? lenCmp : StringComparer.Ordinal.Compare(l, r);
        }
        if (leftNum != rightNum) return leftNum ? -1 : 1;
        return StringComparer.Ordinal.Compare(left, right);
    }

    private static bool IsAsciiDigits(string value)
    {
        if (value.Length == 0) return false;
        foreach (char ch in value)
        {
            if (ch is < '0' or > '9') return false;
        }
        return true;
    }

    public override string ToString() =>
        string.IsNullOrEmpty(Prerelease) ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}

internal sealed record UpdateCheckResult(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string ReleaseUrl,
    string Message);

internal static partial class UpdateChecker
{
    public const string RepoUrl = "https://github.com/aerheriusnovus-del/AirToss";
    public const string LatestReleaseUrl = "https://github.com/aerheriusnovus-del/AirToss/releases/latest";
    public const string ApiLatestUrl = "https://api.github.com/repos/aerheriusnovus-del/AirToss/releases/latest";
    public const string VbCablePageUrl = "https://vb-audio.com/Cable/";
    public const string VbCableDirectZipUrl = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip";

    [GeneratedRegex(@"(?:^|/tag/|/)[vV]?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?/?$")]
    private static partial Regex VersionPattern();

    public static string CurrentAppVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateChecker).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (ParseSemanticVersion(info) is { } parsed)
        {
            return parsed.ToString();
        }

        if (assembly.GetName().Version is { } asmVersion && (asmVersion.Major > 0 || asmVersion.Minor > 0 || asmVersion.Build > 0))
        {
            return $"{asmVersion.Major}.{asmVersion.Minor}.{Math.Max(0, asmVersion.Build)}";
        }

        return "0.5.0";
    }

    internal static SemanticVersion? ParseSemanticVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        int queryOrFrag = trimmed.IndexOfAny(['?', '#']);
        if (queryOrFrag >= 0) trimmed = trimmed[..queryOrFrag];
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

        string? prerelease = match.Groups[4].Success && !string.IsNullOrWhiteSpace(match.Groups[4].Value)
            ? match.Groups[4].Value
            : null;
        return new SemanticVersion(major, minor, patch, prerelease);
    }

    public static Version? ParseVersion(string? raw) =>
        ParseSemanticVersion(raw) is { } sv ? new Version(sv.Major, sv.Minor, sv.Patch) : null;

    public static string FormatVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    internal static string FormatVersion(SemanticVersion version) => version.ToString();

    public static string SanitizeReleaseUrl(string? candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate) &&
            Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/aerheriusnovus-del/AirToss/releases", StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsoluteUri;
        }
        return LatestReleaseUrl;
    }

    public static UpdateCheckResult Evaluate(string currentVersion, string? latestRaw, string? releaseUrl = null)
    {
        var current = ParseSemanticVersion(currentVersion) ?? new SemanticVersion(0, 5, 0);
        string currentText = current.ToString();
        var latest = ParseSemanticVersion(latestRaw);
        string targetUrl = SanitizeReleaseUrl(releaseUrl);

        if (latest is null)
        {
            return new UpdateCheckResult(
                UpdateStatus.NetworkError,
                currentText,
                null,
                targetUrl,
                "无法识别线上版本号，请打开 GitHub 发布页查看。");
        }

        string latestText = latest.ToString();
        int cmp = latest.CompareTo(current);
        if (cmp > 0)
        {
            return new UpdateCheckResult(
                UpdateStatus.UpdateAvailable,
                currentText,
                latestText,
                targetUrl,
                $"发现新版本 v{latestText}（当前 v{currentText}）");
        }

        if (cmp < 0)
        {
            return new UpdateCheckResult(
                UpdateStatus.UpToDate,
                currentText,
                latestText,
                targetUrl,
                $"当前版本（v{currentText}）高于线上最新版（v{latestText}），无需更新");
        }

        return new UpdateCheckResult(
            UpdateStatus.UpToDate,
            currentText,
            latestText,
            targetUrl,
            $"已是最新版本（v{currentText}），无需重复下载");
    }

    public static Task<UpdateCheckResult> CheckLatestAsync(string currentVersion, CancellationToken ct = default) =>
        CheckLatestAsync(currentVersion, handler: null, timeout: null, ct);

    internal static async Task<UpdateCheckResult> CheckLatestAsync(
        string currentVersion,
        HttpMessageHandler? handler,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        string currentText = (ParseSemanticVersion(currentVersion) ?? new SemanticVersion(0, 5, 0)).ToString();
        using var ownedHandler = handler is null ? new HttpClientHandler { AllowAutoRedirect = false } : null;
        using var client = new HttpClient(handler ?? ownedHandler!, disposeHandler: false)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(6)
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AirToss", (ParseVersion(currentText) ?? new Version(0, 5, 0)).ToString()));

        try
        {
            try
            {
                using var headRequest = new HttpRequestMessage(HttpMethod.Head, LatestReleaseUrl);
                using var headResponse = await client.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if ((int)headResponse.StatusCode is >= 300 and < 400 && headResponse.Headers.Location is { } location)
                {
                    string resolvedUrl = location.IsAbsoluteUri
                        ? location.ToString()
                        : new Uri(new Uri(LatestReleaseUrl), location).ToString();
                    string safeUrl = SanitizeReleaseUrl(resolvedUrl);
                    if (safeUrl != LatestReleaseUrl && ParseSemanticVersion(safeUrl) is not null)
                    {
                        return Evaluate(currentText, safeUrl, safeUrl);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                // Fall back to GitHub REST API if HEAD redirect fails, times out, or is blocked.
            }

            using var apiRequest = new HttpRequestMessage(HttpMethod.Get, ApiLatestUrl);
            apiRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var apiResponse = await client.SendAsync(apiRequest, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);

            if (apiResponse.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    UpdateStatus.NetworkError,
                    currentText,
                    null,
                    LatestReleaseUrl,
                    "GitHub API 请求频率受限，请稍后重试或直接打开 GitHub 发布页查看");
            }
            if (apiResponse.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateStatus.NetworkError,
                    currentText,
                    null,
                    LatestReleaseUrl,
                    "当前仓库尚未发布正式版本，请稍后重试或打开发布页查看");
            }
            if (!apiResponse.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateStatus.NetworkError,
                    currentText,
                    null,
                    LatestReleaseUrl,
                    $"GitHub 返回异常状态（{(int)apiResponse.StatusCode}），请稍后重试或打开 GitHub 发布页查看");
            }

            await using var stream = await apiResponse.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            bool isDraft = doc.RootElement.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True;
            bool isPrerelease = doc.RootElement.TryGetProperty("prerelease", out var preEl) && preEl.ValueKind == JsonValueKind.True;
            if (isDraft || isPrerelease)
            {
                return new UpdateCheckResult(
                    UpdateStatus.NetworkError,
                    currentText,
                    null,
                    LatestReleaseUrl,
                    "线上暂未检测到正式稳定版本，请打开 GitHub 发布页查看");
            }

            string? tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            string? htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            return Evaluate(currentText, tag, htmlUrl ?? LatestReleaseUrl);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(
                UpdateStatus.NetworkError,
                currentText,
                null,
                LatestReleaseUrl,
                "连接 GitHub 检查更新超时，国内网络请检查代理或稍后重试");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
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
