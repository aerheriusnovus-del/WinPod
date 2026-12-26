using System.Text.Json;

namespace AirToss.Core;

// Runtime receiver state. Never persisted or used as a PCM gain.
public sealed record DeviceVolumeState(
    int? Actual = null,
    int? Target = null,
    long Sequence = 0,
    bool Available = false,
    string Status = "unknown",
    int? LastNonZero = null,
    bool ReadAfterWrite = false)
{
    public int? Display => Target ?? Actual;

    public DeviceVolumeState Begin(int value, long sequence) => this with
    {
        Target = value,
        Sequence = sequence,
        Status = "pending",
        ReadAfterWrite = false
    };

    public DeviceVolumeState Receive(JsonElement item)
    {
        if (item.Integer("sequence") != Sequence) return this;
        var number = item.Number("volume");
        int? actual = number is >= 0 and <= 100 && double.IsFinite(number.Value) && number == Math.Truncate(number.Value)
            ? (int)number.Value
            : null;
        var available = item.Boolean("available") == true && actual is not null;
        var status = item.Text("status");
        if (status is not ("pending" or "confirmed" or "unconfirmed" or "unsynced")) return this;
        // A late pending event cannot resurrect a target already timed out locally.
        if (Target is null && status == "pending") status = "unconfirmed";
        return this with
        {
            Actual = actual ?? Actual,
            Available = available,
            Status = status,
            Target = status == "pending" ? Target : null,
            LastNonZero = actual is > 0 ? actual : LastNonZero,
            ReadAfterWrite = ReadAfterWrite || actual is not null
        };
    }

    public DeviceVolumeState Timeout() => this with
    {
        Target = null,
        Available = Available && ReadAfterWrite,
        Status = "unconfirmed"
    };
}

public sealed record MemberTransportMetrics(
    string Host,
    long? PacketsSent,
    long? SendErrors,
    long? SyncErrors,
    long? RetransmitRequests,
    long? RetransmitsSent,
    long? RetransmitMissing,
    long? RetransmitExpired,
    long? RetransmitQueueDrops,
    long? RetransmitSendErrors,
    double? FeedbackRttMs,
    long? FeedbackFailures,
    bool? FeedbackDelayed,
    long? EventMessages,
    double? ReceiverLatencyMs,
    bool? ReceiverLatencyEstimated,
    MediaRetryMetrics? MediaRetry = null)
{
    public static MemberTransportMetrics Parse(JsonElement member)
    {
        var media = member.TryGetProperty("media", out var m) && m.ValueKind == JsonValueKind.Object
            ? m
            : JsonSerializer.SerializeToElement(new { });
        var health = member.TryGetProperty("health", out var h) && h.ValueKind == JsonValueKind.Object
            ? h
            : JsonSerializer.SerializeToElement(new { });
        return new(
            member.Text("host", "—"),
            media.Integer("packets_sent"),
            media.Integer("media_send_errors"),
            media.Integer("sync_send_errors"),
            media.Integer("retransmit_requests"),
            media.Integer("retransmits_sent"),
            media.Integer("retransmit_missing"),
            media.Integer("retransmit_expired"),
            media.Integer("retransmit_queue_drops"),
            media.Integer("retransmit_send_errors"),
            health.Number("feedback_rtt_ms"),
            health.Integer("feedback_failures"),
            health.Boolean("feedback_delayed"),
            health.Integer("event_messages"),
            media.Number("receiver_latency_ms"),
            media.Boolean("receiver_latency_estimated"),
            media.TryGetProperty("media_retry", out var retry) && retry.ValueKind == JsonValueKind.Object
                ? new(
                    retry.Integer("queued"),
                    retry.Integer("recovered"),
                    retry.Integer("expired"),
                    retry.Integer("overflow"),
                    retry.Integer("errors"),
                    retry.Integer("failed"),
                    media.Integer("media_retry_pending"))
                : null);
    }
}

public sealed record MediaRetryMetrics(
    long? Queued,
    long? Recovered,
    long? Expired,
    long? Overflow,
    long? Errors,
    long? Failed,
    long? Pending);

public sealed record TransportMetrics(
    double? SessionUptimeMs,
    long? SenderLateRecoveries,
    long? SkippedPackets,
    double? MaxSendLatenessUs,
    IReadOnlyList<MemberTransportMetrics> Members)
{
    public static TransportMetrics Parse(JsonElement item) => new(
        item.Number("session_uptime_ms"),
        item.Integer("sender_late_recoveries"),
        item.Integer("skipped_packets"),
        item.Number("max_send_lateness_us"),
        item.TryGetProperty("members", out var members) && members.ValueKind == JsonValueKind.Array
            ? members.EnumerateArray().Select(MemberTransportMetrics.Parse).ToArray()
            : []);
}

public sealed record EngineNotice(
    string Code,
    string Host,
    string Channel,
    string Message,
    bool? Retryable = null)
{
    private static readonly (string Needle, string Hint, string? Tag)[] DiagnosticPatterns =
    [
        ("0x8889000A", "音频设备正被其他程序以独占模式占用，请关闭播放器的 WASAPI 独占输出，或在 Windows「声音 → 播放 → 设备属性 → 高级」中取消勾选「允许应用程序独占控制该设备」", "0x8889000A"),
        ("0x88890004", "采集音频设备已断开、被禁用或参数已变更，请检查输出设备后重试", "0x88890004"),
        ("0x88890008", "当前音频设备的采样率或声道格式不受支持，请在 Windows 声音属性中切回 44100 Hz 或 48000 Hz 立体声", "0x88890008"),
        ("0x8889000F", "无法打开所选音频输出端，请确认设备已启用且驱动正常", "0x8889000F"),
        ("0x88890010", "Windows 音频服务（Windows Audio）未运行，请在系统服务中重启后重试", "0x88890010"),
        ("0x88890016", "系统音频资源已重置，请稍后重试连接", "0x88890016"),
        ("0x88890017", "系统音频引擎负载过高导致采集被中断，请关闭高负载音频程序后重连", "0x88890017"),
        ("0x88890019", "系统拒绝了音频独占访问，请检查音频设备属性设置", "0x88890019"),
        ("0x80070490", "未找到可用的 Windows 音频播放设备，请检查虚拟声卡或扬声器是否已启用", "0x80070490"),
        ("0x80070005", "音频采集权限被系统拒绝，请检查 Windows 隐私或安全软件设置", "0x80070005"),
        ("capture endpoint unavailable", "找不到指定的采集音频设备，请检查虚拟声卡是否已启用或重新选择输出设备", null),
        ("unsupported capture format", "当前采集设备的声道数、采样率或位深不受支持，请改用 44100 Hz 或 48000 Hz 立体声", null),
        ("unsupported capture sample type", "当前采集设备的声道数、采样率或位深不受支持，请改用 44100 Hz 或 48000 Hz 立体声", null),
        ("loopback initialization timed out", "音频回环初始化超时，请重试或在系统服务中重启 Windows Audio 服务", null),
    ];

    public static EngineNotice Parse(JsonElement item) => new(
        item.Text("code", "engine_error"),
        item.Text("host"),
        item.Text("channel"),
        item.Text("message", L.Get("Audio engine error.")),
        item.Boolean("retryable"));

    /// <summary>Maps common Windows Core Audio HRESULTs and loopback errors to actionable Chinese diagnostics.</summary>
    public static (string Hint, string? Tag)? Describe(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        foreach (var (needle, hint, tag) in DiagnosticPatterns)
        {
            if (message.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return (hint, tag);
            }
        }
        return null;
    }

    public string Detail
    {
        get
        {
            var code = Code;
            string headline;
            if (Describe(Message) is { } match)
            {
                headline = match.Tag is { Length: > 0 } tag
                    ? $"{match.Hint}（{tag}）"
                    : $"{match.Hint}（{Message}）";
                if (code == "engine_error") code = "";
            }
            else
            {
                headline = Message;
            }
            return string.Join(" · ", new[] { headline, Host, Channel, code }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }
}

public sealed record PlaybackDiagnostics(
    long ReconnectCount = 0,
    EngineNotice? LastFault = null,
    StreamMetrics? CaptureBeforeFault = null,
    TransportMetrics? TransportBeforeFault = null,
    TransportMetrics? Transport = null,
    IReadOnlyList<EngineNotice>? Warnings = null);

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public static class PopupPlacement
{
    public static PixelRect Place(PixelRect work, double dpiScale, double widthDip, double heightDip)
    {
        var margin = Math.Max(1, (int)Math.Round(12 * dpiScale));
        var width = Math.Min((int)Math.Round(widthDip * dpiScale), Math.Max(1, work.Width - 2 * margin));
        var height = Math.Min((int)Math.Round(heightDip * dpiScale), Math.Max(1, (int)(work.Height * 0.7)));
        return new(work.Right - margin - width, work.Bottom - margin - height, work.Right - margin, work.Bottom - margin);
    }
}
