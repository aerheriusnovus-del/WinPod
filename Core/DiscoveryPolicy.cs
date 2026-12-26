namespace AirToss.Core;

public static class DiscoveryPolicy
{
    public static readonly TimeSpan RecordTtl = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan ResolveCooldown = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan RenewBeforeExpiry = TimeSpan.FromSeconds(35);
    public static readonly TimeSpan MissingRetryBackoff = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan PendingTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    public static bool ShouldResolveOnBrowse(
        bool hasPending,
        bool hasValidRecord,
        DateTime? lastResolvedUtc,
        DateTime nowUtc)
    {
        if (hasPending) return false;
        if (hasValidRecord && lastResolvedUtc is { } last && (nowUtc - last) < ResolveCooldown)
        {
            return false;
        }
        return true;
    }

    public static bool ShouldResolveOnRefresh(
        bool hasPending,
        DateTime? expiresUtc,
        DateTime? lastAttemptUtc,
        DateTime nowUtc)
    {
        if (hasPending) return false;
        if (expiresUtc is null)
        {
            return lastAttemptUtc is null || (nowUtc - lastAttemptUtc.Value) >= MissingRetryBackoff;
        }
        return (expiresUtc.Value - nowUtc) <= RenewBeforeExpiry;
    }

    public static bool IsPendingExpired(DateTime startedUtc, DateTime nowUtc) =>
        (nowUtc - startedUtc) >= PendingTimeout;
}
