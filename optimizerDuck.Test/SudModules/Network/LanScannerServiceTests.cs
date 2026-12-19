using System.Net;
using System.Net.Http;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;

namespace optimizerDuck.Test.SudModules.Network;

public class LanScannerServiceTests
{
    [Fact]
    public void EnumerateSafeSlash24Targets_ValidPrivate24_Returns254Hosts()
    {
        var targets = LanScannerService.EnumerateSafeSlash24Targets("192.168.0.13", "255.255.255.0");

        Assert.Equal(254, targets.Count);
        Assert.Equal("192.168.0.1", targets[0]);
        Assert.Equal("192.168.0.254", targets[^1]);
    }

    [Fact]
    public void EnumerateSafeSlash24Targets_Slash16OrLoopback_CapsOrReturnsEmpty()
    {
        var loopback = LanScannerService.EnumerateSafeSlash24Targets("127.0.0.1", "255.0.0.0");
        var linkLocal = LanScannerService.EnumerateSafeSlash24Targets("169.254.1.5", "255.255.0.0");
        var slash16 = LanScannerService.EnumerateSafeSlash24Targets("10.0.5.12", "255.255.0.0");

        Assert.Empty(loopback);
        Assert.Empty(linkLocal);
        Assert.Equal(254, slash16.Count);
        Assert.Equal("10.0.5.1", slash16[0]);
        Assert.Equal("10.0.5.254", slash16[^1]);
    }

    [Fact]
    public void ParseArpTable_FiltersMulticastAndBroadcast_AndResolvesVendors()
    {
        const string arpSample = """
            Interface: 192.168.1.177 --- 0x12
              Internet Address      Physical Address      Type
              192.168.1.1           a8-29-48-bb-89-ff     dynamic
              192.168.1.141         a8-9c-ed-71-a4-27     dynamic
              192.168.1.255         ff-ff-ff-ff-ff-ff     static
              224.0.0.22            01-00-5e-00-00-16     static
              239.255.255.250       01-00-5e-7f-ff-fa     static
              255.255.255.255       ff-ff-ff-ff-ff-ff     static
            """;

        var devices = LanScannerService.ParseArpTable(
            arpSample,
            gatewayIp: "192.168.1.1",
            localIp: "192.168.1.177"
        );

        Assert.Equal(2, devices.Count);

        var router = Assert.Single(devices, d => d.IpAddress == "192.168.1.1");
        Assert.True(router.IsGateway);
        Assert.Equal("TP-Link", router.Vendor);

        var phone = Assert.Single(devices, d => d.IpAddress == "192.168.1.141");
        Assert.False(phone.IsGateway);
        Assert.Equal("Xiaomi", phone.Vendor);
    }

    [Fact]
    public async Task FingerprintRouterAsync_UnreachableOrTimeout_ReturnsGracefulUnknown()
    {
        using var handler = new ThrowingHttpHandler();
        using var httpClient = new HttpClient(handler);
        var service = new LanScannerService(httpClient);

        var fp = await service.FingerprintRouterAsync(
            "192.168.1.1",
            TestContext.Current.CancellationToken
        );

        Assert.Equal("192.168.1.1", fp.GatewayIp);
        Assert.False(fp.HttpReachable);
        Assert.Null(fp.DetectedVendor);
    }

    [Fact]
    public async Task FingerprintRouterAsync_TpLinkHtml_DetectsVendorAndModelHint()
    {
        const string tpLinkHtml =
            """<html><head><meta name="version" content="c80_1.14.0_2025-07-29"><title>Opening...</title><script src="js/libs/tpEncrypt.new.js"></script></head></html>""";

        using var handler = new StaticHttpHandler(HttpStatusCode.OK, tpLinkHtml);
        using var httpClient = new HttpClient(handler);
        var service = new LanScannerService(httpClient);

        var fp = await service.FingerprintRouterAsync(
            "192.168.1.1",
            TestContext.Current.CancellationToken
        );

        Assert.True(fp.HttpReachable);
        Assert.Equal("TP-Link", fp.DetectedVendor);
        Assert.Contains("c80_1.14.0", fp.ModelHint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnumerateSafeSlash24Targets_NarrowerSubnetMaskAndInvalidMask_HandledSafely()
    {
        var slash28 = LanScannerService.EnumerateSafeSlash24Targets("192.168.10.20", "255.255.255.240");
        var slash30 = LanScannerService.EnumerateSafeSlash24Targets("10.0.0.5", "255.255.255.252");
        var invalidMask = LanScannerService.EnumerateSafeSlash24Targets("192.168.1.10", "not-a-mask");

        Assert.Equal(14, slash28.Count);
        Assert.Equal("192.168.10.17", slash28[0]);
        Assert.Equal("192.168.10.30", slash28[^1]);

        Assert.Equal(["10.0.0.5", "10.0.0.6"], slash30);
        Assert.Empty(invalidMask);
    }

    [Fact]
    public void ParseArpTable_MultipleInterfaces_ScopesToLocalInterfaceOnly()
    {
        const string multiInterfaceArp = """
            Interface: 172.28.160.1 --- 0x18
              Internet Address      Physical Address      Type
              172.28.165.42         00-15-5d-aa-bb-cc     dynamic

            Interface: 192.168.0.13 --- 0x12
              Internet Address      Physical Address      Type
              192.168.0.1           60-3d-26-8b-9e-f6     dynamic
              192.168.0.255         ff-ff-ff-ff-ff-ff     static
            """;

        var devices = LanScannerService.ParseArpTable(
            multiInterfaceArp,
            gatewayIp: "192.168.0.1",
            localIp: "192.168.0.13"
        );

        var only = Assert.Single(devices);
        Assert.Equal("192.168.0.1", only.IpAddress);
        Assert.True(only.IsGateway);
    }

    [Fact]
    public void SelectBestPhysicalAdapter_IgnoresVirtual10GbpsSwitchWithoutGateway()
    {
        var candidates = new NetworkAdapterCandidate[]
        {
            new("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", "172.28.160.1", "255.255.240.0", null, 10_000_000_000, false),
            new("Ethernet", "Realtek PCIe GbE Family Controller", "192.168.0.10", "255.255.255.0", "192.168.0.1", 1_000_000_000, false),
        };

        var picked = LanScannerService.SelectBestPhysicalAdapter(candidates);

        Assert.NotNull(picked);
        Assert.Equal("Ethernet", picked.Name);
    }

    private sealed class ThrowingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => throw new TaskCanceledException("Simulated router timeout");
    }

    private sealed class StaticHttpHandler(HttpStatusCode statusCode, string body)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult(
                new HttpResponseMessage(statusCode) { Content = new StringContent(body) }
            );
    }
}
