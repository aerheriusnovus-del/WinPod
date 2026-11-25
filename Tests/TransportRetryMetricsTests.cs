using System.Text.Json;
using WinPod.Core;
using Xunit;
namespace AirFlash.Tests;

public sealed class TransportRetryMetricsTests
{
    [Fact]
    public void OfficialEngineWithoutRetryMetricsRemainsCompatible()
    {
        using var doc = JsonDocument.Parse("""{"host":"127.0.0.1","media":{"packets_sent":10}}""");
        var metrics = MemberTransportMetrics.Parse(doc.RootElement);
        Assert.Equal(10L, metrics.PacketsSent);
        Assert.Null(metrics.MediaRetry);
    }

    [Fact]
    public void CustomEngineRetryCountersArePreserved()
    {
        using var doc = JsonDocument.Parse("""{"host":"127.0.0.1","media":{"media_retry":{"queued":8,"recovered":3,"expired":1,"overflow":1,"errors":9,"failed":1},"media_retry_pending":2}}""");
        var retry = MemberTransportMetrics.Parse(doc.RootElement).MediaRetry;
        Assert.Equal(new MediaRetryMetrics(8, 3, 1, 1, 9, 1, 2), retry);
    }
}
