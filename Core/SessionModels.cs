using System.Text.Json;

namespace WinPod.Core;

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
    public static EngineNotice Parse(JsonElement item) => new(
        item.Text("code", "engine_error"),
        item.Text("host"),
        item.Text("channel"),
        item.Text("message", L.Get("Audio engine error.")),
        item.Boolean("retryable"));

    public string Detail => string.Join(" · ", new[] { Message, Host, Channel, Code }.Where(s => !string.IsNullOrWhiteSpace(s)));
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
