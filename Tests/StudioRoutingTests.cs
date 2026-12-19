using WinPod.Core;
using Xunit;

namespace WinPod.Tests;

public class StudioRoutingTests
{
    static ClassifiedOutput Speaker(string id = "spk-1", string name = "扬声器 (Realtek Audio)") =>
        StudioRouting.Classify(new(id, name, "Realtek(R) Audio"));

    static ClassifiedOutput Cable2Ch(string id = "cable-2ch", string name = "CABLE Input") =>
        StudioRouting.Classify(new(id, name, "VB-Audio Virtual Cable"));

    static ClassifiedOutput Cable16Ch(string id = "cable-16ch", string name = "CABLE In 16ch") =>
        StudioRouting.Classify(new(id, name, "VB-Audio Virtual Cable"));

    static ClassifiedOutput HiFiCable(string id = "hifi-1", string name = "Hi-Fi Cable Input") =>
        StudioRouting.Classify(new(id, name, "VB-Audio Hi-Fi Cable"));

    [Fact]
    public void ZeroVirtualCables_EnablesDirectMode_AndReturnsNullEqBus()
    {
        var outputs = new[] { Speaker() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.True(endpoints.DirectMode);
        Assert.Equal("", endpoints.Cable);
        Assert.Equal("spk-1", endpoints.Speaker);
        Assert.Null(endpoints.Aux);

        var eqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "spk-1", connected: true, captureOutput: "spk-1");
        Assert.Null(eqBus);
    }

    [Fact]
    public void SingleVbCableWith16Ch_BlocksSameDriverConflictWhenStreaming_AllowsInDirectMode()
    {
        var outputs = new[] { Speaker(), Cable2Ch(), Cable16Ch() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.False(endpoints.DirectMode);
        Assert.Equal("cable-2ch", endpoints.Cable);
        Assert.Null(endpoints.Aux);
        Assert.Equal("spk-1", endpoints.Speaker);

        // Idle on local speaker: same-driver cable may relay to real speaker.
        var idleEqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "spk-1", connected: false, captureOutput: null);
        Assert.NotNull(idleEqBus);

        // Streaming via cable-2ch: neither cable-2ch nor same-driver cable-16ch may be used as EQ bus.
        var streamingEqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "cable-2ch", connected: true, captureOutput: "cable-2ch");
        Assert.Null(streamingEqBus);
    }

    [Fact]
    public void SingleVbCableWithout16Ch_UsesIdleCableForSpeakerEq_AndBlocksFeedbackWhenStreaming()
    {
        var outputs = new[] { Speaker(), Cable2Ch() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.False(endpoints.DirectMode);
        Assert.Equal("cable-2ch", endpoints.Cable);
        Assert.Null(endpoints.Aux);

        var idleEqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "spk-1", connected: false, captureOutput: null);
        Assert.Equal("cable-2ch", idleEqBus);

        var streamingEqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "spk-1", connected: true, captureOutput: "cable-2ch");
        Assert.Null(streamingEqBus);
    }

    [Fact]
    public void ExplicitDirectModeWithVbCableInstalled_UsesDirectMode_AndStillResolvesEqBus()
    {
        var outputs = new[] { Speaker(), Cable2Ch(), Cable16Ch() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, StudioRouting.DirectCableMode, "spk-1");

        Assert.True(endpoints.DirectMode);
        Assert.Equal("", endpoints.Cable);
        Assert.Equal("cable-16ch", endpoints.Aux);

        var eqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "spk-1", connected: true, captureOutput: "spk-1");
        Assert.Equal("cable-16ch", eqBus);

        var outputsWithout16Ch = new[] { Speaker(), Cable2Ch() };
        var endpointsWithout16Ch = StudioRouting.SelectEndpoints(outputsWithout16Ch, StudioRouting.DirectCableMode, "spk-1");
        Assert.True(endpointsWithout16Ch.DirectMode);
        Assert.Null(endpointsWithout16Ch.Aux);
        var fallbackCableEqBus = StudioRouting.ResolveEqBus(outputsWithout16Ch, endpointsWithout16Ch, "spk-1", connected: true, captureOutput: "spk-1");
        Assert.Equal("cable-2ch", fallbackCableEqBus);
    }

    [Fact]
    public void HiFiCableIsPreferredOverSameDriver16ChWhenCable2ChIsActive()
    {
        var outputs = new[] { Speaker(), Cable2Ch(), HiFiCable() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.False(endpoints.DirectMode);
        Assert.Equal("hifi-1", endpoints.Aux);

        var bothOutputs = new[] { Speaker(), Cable2Ch(), Cable16Ch(), HiFiCable() };
        var preferredEndpoints = StudioRouting.SelectEndpoints(bothOutputs, "", "");
        Assert.Equal("hifi-1", preferredEndpoints.Aux);
        var eqBus = StudioRouting.ResolveEqBus(bothOutputs, preferredEndpoints, "cable-2ch", connected: true, captureOutput: "cable-2ch");
        Assert.Equal("hifi-1", eqBus);
    }

    [Fact]
    public void Conflicts_DetectsSameDriverVirtualCables_AndAllowsDistinctDrivers()
    {
        Assert.True(StudioRouting.Conflicts(Cable2Ch(), Cable16Ch()));
        Assert.False(StudioRouting.Conflicts(Cable2Ch(), HiFiCable()));
        Assert.False(StudioRouting.Conflicts(Cable2Ch(), Speaker()));
    }

    [Theory]
    [InlineData("VB-Audio Virtual Cable", true)]
    [InlineData("VB-Audio Hi-Fi Cable", true)]
    [InlineData("VB-Audio Cable A", true)]
    [InlineData("VB-Audio Cable B", true)]
    [InlineData("Realtek(R) Audio", false)]
    [InlineData("NVIDIA High Definition Audio", false)]
    [InlineData(null, false)]
    public void VirtualCableDriverDetection_CoversStandardHiFiAndLetteredCables(string? driverName, bool expected)
    {
        Assert.Equal(expected, StudioRouting.IsVirtualCableDriver(driverName));
    }

    [Fact]
    public void DistinctLetteredVirtualCables_CanRouteCaptureAndEqSimultaneously()
    {
        var cableA = StudioRouting.Classify(new("cable-a", "CABLE-A Input", "VB-Audio Cable A"));
        var cableB = StudioRouting.Classify(new("cable-b", "CABLE-B Input", "VB-Audio Cable B"));
        var emptyDriver = StudioRouting.Classify(new("spk-2", "HDMI Output", ""));
        Assert.False(emptyDriver.IsCable);
        Assert.False(StudioRouting.Conflicts(cableA, cableB));

        var outputs = new[] { Speaker(), cableA, cableB };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "cable-a", "spk-1");
        Assert.Equal("cable-a", endpoints.Cable);
        Assert.Equal("cable-b", endpoints.Aux);

        var eqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "cable-a", connected: true, captureOutput: "cable-a");
        Assert.Equal("cable-b", eqBus);
    }
}
