using AirToss.Core;

namespace AirToss;

internal sealed class Journal
{
    readonly Queue<Entry> events = new();
    readonly List<Entry> preview = new(3);
    readonly Queue<Sample> samples = new();
    string? connection, warning;
    PlaybackState? previous;
    long? underruns, expired;
    (string? Session, long Seq)? confirmed;
    DateTime sampled;

    public long Revision { get; private set; }

    public void Add(string kind, string summary, string details = "")
    {
        if (events.Count == 160) events.Dequeue();
        var entry = new Entry(DateTime.Now, kind, summary, details);
        events.Enqueue(entry);
        if (kind == "音量") preview.RemoveAll(e => e.Kind == kind);
        if (preview.Count == 3) preview.RemoveAt(2);
        preview.Insert(0, entry);
        Revision++;
    }

    public Entry[] Events() => events.Reverse().ToArray();
    public Entry[] Latest() => preview.ToArray();
    public Sample[] Samples() => samples.ToArray();
    public Sample? LatestSample() => samples.Count > 0 ? samples.Last() : null;

    public static string Label(PlaybackState state) => state switch
    {
        PlaybackState.Streaming => "正在播放",
        PlaybackState.Connecting => "正在连接",
        PlaybackState.Pairing => "正在配对",
        PlaybackState.Standby => "静音待机",
        PlaybackState.Error => "连接遇到问题",
        _ => "未连接"
    };

    public void Observe(SessionSnapshot state)
    {
        if (previous != state.State)
        {
            Add(state.State == PlaybackState.Error ? "异常" : "连接", Label(state.State), state.Message);
            previous = state.State;
        }
        if (connection != state.ConnectionId)
        {
            connection = state.ConnectionId;
            underruns = expired = null;
            warning = null;
            sampled = default;
        }
        var notice = state.Diagnostics?.Warnings?.LastOrDefault();
        if (warning != notice?.Detail)
        {
            Add(notice == null ? "恢复" : "提醒", notice == null ? "传输提醒已解除" : "音箱反馈出现波动", notice?.Detail ?? "");
            warning = notice?.Detail;
        }
        if (state.DeviceVolume is { Sequence: > 0, Status: "confirmed", Actual: { } actual } volume &&
            confirmed != (state.ConnectionId, volume.Sequence))
        {
            confirmed = (state.ConnectionId, volume.Sequence);
            Add("音量", $"HomePod 已确认音量为 {actual}%", "设备回读已收到。");
        }
        if (state.Metrics == null || !state.IsActive || (DateTime.Now - sampled).TotalMilliseconds < 950)
        {
            return;
        }
        sampled = DateTime.Now;
        var members = state.Diagnostics?.Transport?.Members;
        var missed = state.Metrics.Underruns;
        long? late = members?.Any(m => m.MediaRetry?.Expired != null) == true
            ? members.Sum(m => m.MediaRetry?.Expired ?? 0)
            : null;
        if (missed > underruns) Add("提醒", $"本次采集缺少 {missed - underruns} 个音频包", "Windows 没有及时交付足够的采集数据。");
        if (late > expired) Add("提醒", $"有 {late - expired} 个待补发包已过播放期限", "发送端已丢弃过期数据。可对照卡顿标记检查。");
        underruns = missed;
        expired = late;
        if (samples.Count == 300) samples.Dequeue();
        samples.Enqueue(new(sampled, state.Metrics.CaptureToSendP95, members?.Max(m => m.FeedbackRttMs), missed, late));
        Revision++;
    }
}
