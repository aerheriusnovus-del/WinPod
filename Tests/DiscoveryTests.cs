using AirToss.Core;
using Xunit;
namespace AirToss.Tests;

public sealed class DiscoveryTests
{
    private static ServiceRecord Member(string name, string address, string id, bool leader, string kind = "_airplay._tcp.local") => new(name, kind, address, 7000, new Dictionary<string, string> { ["deviceid"] = id, ["tsid"] = "stable", ["gid"] = "unstable", ["gpn"] = "家庭影院", ["igl"] = leader ? "1" : "0", ["cn"] = "0,1,2,3" });
    [Fact]
    public void AggregatesBothServicesAndPreservesCodecList()
    {
        var receivers = ReceiverAggregator.Build([Member("left._airplay._tcp.local", "10.0.0.1", "aa:bb", true), Member("right._airplay._tcp.local", "10.0.0.2", "cc:dd", false), Member("aabb@Cinema._raop._tcp.local", "10.0.0.1", "aabb", true, "_raop._tcp.local")]);
        var pair = Assert.Single(receivers); Assert.Equal("stereo:stable", pair.Id); Assert.Equal("家庭影院", pair.Name); Assert.Equal(2, pair.Members.Length); Assert.True(pair.Complete); Assert.Equal(new byte[] { 0, 1, 2, 3 }, pair.Members[0].Codecs);
    }
    [Fact]
    public void ChangingGroupLeaderKeepsStableIdentity()
    {
        var pair = Assert.Single(ReceiverAggregator.Build([Member("a", "10.0.0.1", "aa", false), Member("b", "10.0.0.2", "bb", true)]));
        Assert.Equal("stereo:stable", pair.Id); Assert.Equal("10.0.0.2", pair.Address);
        var incomplete = Assert.Single(ReceiverAggregator.Build([Member("a", "10.0.0.1", "aa", false)])); Assert.False(incomplete.Complete);
    }
    [Fact]
    public void UsesRaopModelWhenAirplayRecordOmitsIt()
    {
        var airplay = new ServiceRecord("Living Room", "_airplay._tcp.local", "10.0.0.2", 7000,
            new Dictionary<string,string>{{"deviceid","aa:bb"}});
        var raop = airplay with {Instance="AABB@Living Room",ServiceType="_raop._tcp.local",
            Txt=new Dictionary<string,string>{{"am","AudioAccessory5,1"}}};
        Assert.Equal("AudioAccessory5,1", Assert.Single(ReceiverAggregator.Build([airplay,raop])).Model);
    }
    [Fact]
    public void RaopInstanceIdentifierDoesNotBecomeDisplayName()
    {
        var service = new ServiceRecord("AABBCC@Cinema._raop._tcp.local", "_raop._tcp.local", "10.0.0.1", 7000, new Dictionary<string, string> { ["cn"] = "0,1,2,3" });
        var receiver = Assert.Single(ReceiverAggregator.Build([service])); Assert.Equal("Cinema", receiver.Name); Assert.Equal("AABBCC", receiver.DeviceId);
    }
    [Theory]
    [InlineData("0x80404", false)]
    [InlineData("0x1a0404", true)]
    [InlineData("20000", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ParsesBusyStatusFlagFromTxt(string? flags, bool expectedBusy)
    {
        var txt = new Dictionary<string, string> { ["deviceid"] = "aa:bb" };
        if (flags is not null) txt["flags"] = flags;
        var receiver = Assert.Single(ReceiverAggregator.Build([new("Pod._airplay._tcp.local", "_airplay._tcp.local", "10.0.0.5", 7000, txt)]));
        Assert.Equal(expectedBusy, receiver.IsBusy);
    }
    [Fact]
    public void StereoPairReportsBusyIfEitherMemberIsBusy()
    {
        var left = new ServiceRecord("left._airplay._tcp.local", "_airplay._tcp.local", "10.0.0.1", 7000,
            new Dictionary<string, string> { ["deviceid"] = "aa:bb", ["tsid"] = "pair1", ["gpn"] = "卧室", ["igl"] = "1", ["flags"] = "0x80404" });
        var right = new ServiceRecord("right._airplay._tcp.local", "_airplay._tcp.local", "10.0.0.2", 7000,
            new Dictionary<string, string> { ["deviceid"] = "cc:dd", ["tsid"] = "pair1", ["gpn"] = "卧室", ["igl"] = "0", ["flags"] = "0x1a0404" });
        var pair = Assert.Single(ReceiverAggregator.Build([left, right]));
        Assert.True(pair.IsBusy);
    }
}
