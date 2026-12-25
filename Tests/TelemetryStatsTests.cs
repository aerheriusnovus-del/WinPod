using WinPod;
using Xunit;

namespace AirFlash.Tests;

public sealed class TelemetryStatsTests
{
    [Fact]
    public void SummarizeHandlesEmptySingleAndUnsortedSeries()
    {
        Assert.Null(TelemetryStats.Summarize([]));
        Assert.Null(TelemetryStats.Summarize([double.NaN, double.PositiveInfinity]));

        var single = TelemetryStats.Summarize([12.5]);
        Assert.NotNull(single);
        Assert.Equal(1, single.Count);
        Assert.Equal(12.5, single.Latest);
        Assert.Equal(12.5, single.Min);
        Assert.Equal(12.5, single.Avg);
        Assert.Equal(12.5, single.P50);
        Assert.Equal(12.5, single.P95);
        Assert.Equal(12.5, single.Max);
        Assert.Equal(0, single.Jitter);

        var values = new double[] { 20, 10, 30, 10, 100 };
        var stats = TelemetryStats.Summarize(values);
        Assert.NotNull(stats);
        Assert.Equal(5, stats.Count);
        Assert.Equal(100, stats.Latest);
        Assert.Equal(10, stats.Min);
        Assert.Equal(34, stats.Avg, 6);
        Assert.Equal(20, stats.P50, 6);
        Assert.Equal(86, stats.P95, 6);
        Assert.Equal(100, stats.Max);
        // diffs: |10-20|=10, |30-10|=20, |10-30|=20, |100-10|=90 => mean 35
        Assert.Equal(35, stats.Jitter, 6);
    }

    [Fact]
    public void SelectHeadlineMatchesRequestedMetricMode()
    {
        var stats = new SeriesStats(10, Latest: 11, Min: 7, Avg: 14.2, P50: 12, P95: 25.5, Max: 105, Jitter: 3.4);
        Assert.Equal(25.5, TelemetryStats.SelectHeadline(stats, "p95"));
        Assert.Equal(11, TelemetryStats.SelectHeadline(stats, "latest"));
        Assert.Equal(14.2, TelemetryStats.SelectHeadline(stats, "avg"));
        Assert.Equal(3.4, TelemetryStats.SelectHeadline(stats, "jitter"));
        Assert.Equal(25.5, TelemetryStats.SelectHeadline(stats, "unknown"));
    }

    [Fact]
    public void ComputeAxisMaxClipsExtremeOutliersOnlyInSmartMode()
    {
        var local = new SeriesStats(100, 31, 30, 31, 31, 32, 33, 0.5);
        var net = new SeriesStats(100, 14, 7, 15, 12, 24, 3119, 4.2);

        var (smartBoth, peakBoth) = TelemetryStats.ComputeAxisMax(local, net, "smart", "both");
        Assert.Equal(3119, peakBoth);
        Assert.InRange(smartBoth, 45, 48); // 32 * 1.45 = 46.4

        var (linearBoth, _) = TelemetryStats.ComputeAxisMax(local, net, "linear", "both");
        Assert.Equal(3119, linearBoth);

        var (logBoth, _) = TelemetryStats.ComputeAxisMax(local, net, "log", "both");
        Assert.Equal(3119, logBoth);

        var (smartNet, _) = TelemetryStats.ComputeAxisMax(local, net, "smart", "network");
        Assert.Equal(40, smartNet); // max(40, 24 * 1.45) = 40
    }

    [Fact]
    public void MapYAndMidAxisValueBehaveMonotonicallyAndCompressLogScale()
    {
        const double height = 160;
        var (yLowSmart, cLow) = TelemetryStats.MapY(10, 50, height, "smart");
        var (yHighSmart, cHigh) = TelemetryStats.MapY(100, 50, height, "smart");
        Assert.False(cLow);
        Assert.True(cHigh);
        Assert.Equal(4, yHighSmart, 6);
        Assert.True(yLowSmart > yHighSmart);

        var (y10Log, c10Log) = TelemetryStats.MapY(10, 3000, height, "log");
        var (y100Log, _) = TelemetryStats.MapY(100, 3000, height, "log");
        var (y3000Log, c3000Log) = TelemetryStats.MapY(3000, 3000, height, "log");
        Assert.False(c10Log);
        Assert.False(c3000Log);
        Assert.True(y10Log > y100Log && y100Log > y3000Log);
        // Log scale should give 10 ms meaningful visible height (well above bottom edge).
        Assert.True(height - y10Log > 40);

        Assert.Equal(50, TelemetryStats.MidAxisValue(100, "linear"), 6);
        Assert.Equal(50, TelemetryStats.MidAxisValue(100, "smart"), 6);
        double logMid = TelemetryStats.MidAxisValue(3000, "log");
        Assert.InRange(logMid, 50, 60); // sqrt(3001) - 1 ≈ 53.78
    }
}
