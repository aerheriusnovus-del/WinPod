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
    public void SingleVbCableWith16Ch_Selects16ChAsAux_WithoutHiFiCable()
    {
        var outputs = new[] { Speaker(), Cable2Ch(), Cable16Ch() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.False(endpoints.DirectMode);
        Assert.Equal("cable-2ch", endpoints.Cable);
        Assert.Equal("cable-16ch", endpoints.Aux);
        Assert.Equal("spk-1", endpoints.Speaker);

        var eqBus = StudioRouting.ResolveEqBus(outputs, endpoints, "cable-2ch", connected: true, captureOutput: "cable-2ch");
        Assert.Equal("cable-16ch", eqBus);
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
    public void HiFiCableFallback_WorksWhen16ChDisabled()
    {
        var outputs = new[] { Speaker(), Cable2Ch(), HiFiCable() };
        var endpoints = StudioRouting.SelectEndpoints(outputs, "", "");

        Assert.False(endpoints.DirectMode);
        Assert.Equal("hifi-1", endpoints.Aux);

        var bothOutputs = new[] { Speaker(), Cable2Ch(), HiFiCable(), Cable16Ch() };
        var preferredEndpoints = StudioRouting.SelectEndpoints(bothOutputs, "", "");
        Assert.Equal("cable-16ch", preferredEndpoints.Aux);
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
}
