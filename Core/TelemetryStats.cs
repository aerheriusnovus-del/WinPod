namespace AirToss;

public sealed record SeriesStats(
    int Count,
    double Latest,
    double Min,
    double Avg,
    double P50,
    double P95,
    double Max,
    double Jitter);

/// <summary>
/// Shared summary statistics and Y-axis mapping for the telemetry chart.
/// Pure managed math so AirToss.Tests can verify scaling and percentiles without WinUI.
/// </summary>
public static class TelemetryStats
{
    public static SeriesStats? Summarize(IReadOnlyList<double> values)
    {
        if (values == null || values.Count == 0) return null;

        var clean = new List<double>(values.Count);
        double jitterSum = 0;
        int jitterCount = 0;
        double? prev = null;
        for (int i = 0; i < values.Count; i++)
        {
            double v = values[i];
            if (!double.IsFinite(v)) continue;
            if (v < 0) v = 0;
            clean.Add(v);
            if (prev is { } p)
            {
                jitterSum += Math.Abs(v - p);
                jitterCount++;
            }
            prev = v;
        }
        if (clean.Count == 0) return null;

        double latest = clean[^1];
        double sum = 0;
        for (int i = 0; i < clean.Count; i++) sum += clean[i];
        double avg = sum / clean.Count;
        double jitter = jitterCount > 0 ? jitterSum / jitterCount : 0;

        clean.Sort();
        double min = clean[0];
        double max = clean[^1];
        double p50 = Percentile(clean, 0.50);
        double p95 = Percentile(clean, 0.95);
        return new SeriesStats(clean.Count, latest, min, avg, p50, p95, max, jitter);
    }

    static double Percentile(List<double> sorted, double q)
    {
        if (sorted.Count == 1) return sorted[0];
        double pos = Math.Clamp(q, 0, 1) * (sorted.Count - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(sorted.Count - 1, lo + 1);
        double frac = pos - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }

    public static double SelectHeadline(SeriesStats stats, string kpiMode) => kpiMode switch
    {
        "latest" => stats.Latest,
        "avg" => stats.Avg,
        "jitter" => stats.Jitter,
        _ => stats.P95
    };

    public static (double AxisMax, double ActivePeak) ComputeAxisMax(
        SeriesStats? local,
        SeriesStats? network,
        string scaleMode,
        string seriesMode)
    {
        double activeMax = 0;
        double activeP95 = 0;
        if (seriesMode != "network" && local != null)
        {
            activeMax = Math.Max(activeMax, local.Max);
            activeP95 = Math.Max(activeP95, local.P95);
        }
        if (seriesMode != "local" && network != null)
        {
            activeMax = Math.Max(activeMax, network.Max);
            activeP95 = Math.Max(activeP95, network.P95);
        }

        double rawMax = Math.Max(10.0, activeMax);
        if (scaleMode == "smart")
        {
            double p95Ceiling = Math.Max(40.0, activeP95 * 1.45);
            return (Math.Min(rawMax, Math.Max(p95Ceiling, 10.0)), activeMax);
        }
        return (rawMax, activeMax);
    }

    public static (double Y, bool Clipped) MapY(double ms, double axisMax, double chartHeight, string scaleMode)
    {
        double safeMax = Math.Max(1.0, axisMax);
        double safeMs = Math.Max(0.0, double.IsFinite(ms) ? ms : 0.0);
        double usableHeight = Math.Max(1.0, chartHeight - 4.0);
        bool clipped = scaleMode != "log" && safeMs > safeMax;
        double norm = scaleMode == "log"
            ? Math.Log10(1.0 + safeMs) / Math.Log10(1.0 + safeMax)
            : safeMs / safeMax;
        double clamped = Math.Clamp(norm, 0.0, 1.0);
        return (chartHeight - clamped * usableHeight, clipped);
    }

    public static double MidAxisValue(double axisMax, string scaleMode)
    {
        double safeMax = Math.Max(1.0, axisMax);
        return scaleMode == "log"
            ? Math.Pow(10.0, Math.Log10(1.0 + safeMax) * 0.5) - 1.0
            : safeMax * 0.5;
    }
}
