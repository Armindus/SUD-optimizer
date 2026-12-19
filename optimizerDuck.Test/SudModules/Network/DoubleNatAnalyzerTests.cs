using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;

namespace optimizerDuck.Test.SudModules.Network;

public class DoubleNatAnalyzerTests
{
    [Fact]
    public void Analyze_TwoPrivateHops_ReturnsDoubleNat()
    {
        var hops = new RouteHop[]
        {
            new(1, "192.168.1.1", 1),
            new(2, "192.168.0.1", 2),
            new(3, "213.228.177.189", 10),
        };

        var report = DoubleNatAnalyzer.Analyze(hops);

        Assert.Equal(NatTopology.DoubleNat, report.Topology);
        Assert.Equal("192.168.1.1", report.PrimaryGateway);
        Assert.Equal("192.168.0.1", report.UpstreamGateway);
        Assert.Equal("DoubleNat.SwitchToAccessPoint", report.GuidanceKey);
    }

    [Fact]
    public void Analyze_SinglePrivateThenPublic_ReturnsDirectPublic()
    {
        var hops = new RouteHop[]
        {
            new(1, "192.168.0.1", 1),
            new(2, "213.228.177.189", 9),
        };

        var report = DoubleNatAnalyzer.Analyze(hops);

        Assert.Equal(NatTopology.DirectPublic, report.Topology);
        Assert.Equal("192.168.0.1", report.PrimaryGateway);
        Assert.Null(report.UpstreamGateway);
    }

    [Fact]
    public void Analyze_PrivateThenCgnat_ReturnsCarrierGradeNat()
    {
        var hops = new RouteHop[]
        {
            new(1, "192.168.0.1", 1),
            new(2, "100.64.10.1", 8),
            new(3, "213.228.177.189", 12),
        };

        var report = DoubleNatAnalyzer.Analyze(hops);

        Assert.Equal(NatTopology.CarrierGradeNat, report.Topology);
        Assert.Equal("192.168.0.1", report.PrimaryGateway);
        Assert.Equal("100.64.10.1", report.UpstreamGateway);
    }

    [Fact]
    public void Analyze_TwoPrivateThenCgnat_ReturnsDoubleNatAndCgnat()
    {
        var hops = new RouteHop[]
        {
            new(1, "192.168.1.1", 1),
            new(2, "192.168.0.1", 2),
            new(3, "100.64.20.5", 9),
        };

        var report = DoubleNatAnalyzer.Analyze(hops);

        Assert.Equal(NatTopology.DoubleNatAndCgnat, report.Topology);
        Assert.Equal("192.168.1.1", report.PrimaryGateway);
        Assert.Equal("192.168.0.1", report.UpstreamGateway);
    }

    [Fact]
    public void Analyze_EmptyOrAllNullHops_ReturnsDisconnected()
    {
        var emptyReport = DoubleNatAnalyzer.Analyze([]);
        var timeoutReport = DoubleNatAnalyzer.Analyze([new(1, null, null), new(2, null, null)]);

        Assert.Equal(NatTopology.Disconnected, emptyReport.Topology);
        Assert.Equal(NatTopology.Disconnected, timeoutReport.Topology);
        Assert.Null(timeoutReport.PrimaryGateway);
    }

    [Fact]
    public void Analyze_GatewayOnlyThenTimeouts_ReturnsDisconnectedNotDirectPublic()
    {
        var hops = new RouteHop[]
        {
            new(1, "192.168.1.1", 1),
            new(2, null, null),
            new(3, null, null),
        };

        var report = DoubleNatAnalyzer.Analyze(hops);

        Assert.Equal(NatTopology.Disconnected, report.Topology);
        Assert.Equal("192.168.1.1", report.PrimaryGateway);
        Assert.Equal("DoubleNat.WanUnreachable", report.GuidanceKey);
    }

    [Fact]
    public void IpClassifiers_DistinguishRfc1918CgnatAndPublic()
    {
        Assert.True(DoubleNatAnalyzer.IsPrivateRfc1918("10.180.214.66"));
        Assert.True(DoubleNatAnalyzer.IsPrivateRfc1918("172.16.0.1"));
        Assert.True(DoubleNatAnalyzer.IsPrivateRfc1918("172.31.255.254"));
        Assert.False(DoubleNatAnalyzer.IsPrivateRfc1918("172.32.0.1"));
        Assert.True(DoubleNatAnalyzer.IsPrivateRfc1918("192.168.1.1"));
        Assert.False(DoubleNatAnalyzer.IsPrivateRfc1918("1.1.1.1"));

        Assert.True(DoubleNatAnalyzer.IsCgnat("100.64.0.1"));
        Assert.True(DoubleNatAnalyzer.IsCgnat("100.127.255.254"));
        Assert.False(DoubleNatAnalyzer.IsCgnat("100.128.0.1"));
    }
}
