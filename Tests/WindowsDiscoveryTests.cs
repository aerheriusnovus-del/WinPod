using AirToss.Core;
using Xunit;

namespace AirToss.Tests;

public class WindowsDiscoveryTests
{
    static readonly DateTime T0 = new(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ShouldResolveOnBrowse_ResolvesFirstDiscoveryAndRespectsCooldown()
    {
        Assert.True(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: false, hasValidRecord: false, lastResolvedUtc: null, nowUtc: T0));
        Assert.False(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: true, hasValidRecord: false, lastResolvedUtc: null, nowUtc: T0));

        // Repeated PTR within cooldown window must not trigger a Browse->Resolve storm.
        Assert.False(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: false, hasValidRecord: true, lastResolvedUtc: T0, nowUtc: T0.AddSeconds(1)));
        Assert.False(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: false, hasValidRecord: true, lastResolvedUtc: T0, nowUtc: T0.AddSeconds(44)));

        // After cooldown expires, re-resolve is allowed.
        Assert.True(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: false, hasValidRecord: true, lastResolvedUtc: T0, nowUtc: T0.AddSeconds(45)));

        // After TTL=0 removal (no valid record), re-resolve immediately.
        Assert.True(DiscoveryPolicy.ShouldResolveOnBrowse(hasPending: false, hasValidRecord: false, lastResolvedUtc: T0, nowUtc: T0.AddSeconds(2)));
    }

    [Fact]
    public void ShouldResolveOnRefresh_OnlyRenewsExpiringOrBackedOffMissingRecords()
    {
        var expires = T0 + DiscoveryPolicy.RecordTtl;

        // Fresh record (90s remaining) does not need refresh.
        Assert.False(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: false, expiresUtc: expires, lastAttemptUtc: T0, nowUtc: T0.AddSeconds(30)));

        // Expiring record (35s remaining) triggers proactive renewal.
        Assert.True(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: false, expiresUtc: expires, lastAttemptUtc: T0, nowUtc: expires - DiscoveryPolicy.RenewBeforeExpiry));

        // Already pending never starts a duplicate resolve.
        Assert.False(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: true, expiresUtc: null, lastAttemptUtc: null, nowUtc: T0));
        Assert.False(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: true, expiresUtc: T0.AddSeconds(5), lastAttemptUtc: T0.AddSeconds(-60), nowUtc: T0));

        // Missing record resolves initially, then backs off for 15s.
        Assert.True(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: false, expiresUtc: null, lastAttemptUtc: null, nowUtc: T0));
        Assert.False(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: false, expiresUtc: null, lastAttemptUtc: T0, nowUtc: T0.AddSeconds(14)));
        Assert.True(DiscoveryPolicy.ShouldResolveOnRefresh(hasPending: false, expiresUtc: null, lastAttemptUtc: T0, nowUtc: T0.AddSeconds(15)));
    }

    [Fact]
    public void IsPendingExpired_RespectsPendingTimeout()
    {
        Assert.False(DiscoveryPolicy.IsPendingExpired(T0, T0.AddSeconds(9.9)));
        Assert.True(DiscoveryPolicy.IsPendingExpired(T0, T0.AddSeconds(10)));
        Assert.True(DiscoveryPolicy.IsPendingExpired(T0, T0.AddSeconds(25)));
    }
}
