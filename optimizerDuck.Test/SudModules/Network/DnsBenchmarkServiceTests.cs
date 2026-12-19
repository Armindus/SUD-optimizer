using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;

namespace optimizerDuck.Test.SudModules.Network;

public class DnsBenchmarkServiceTests
{
    [Fact]
    public void BuildUndoPlan_WhenDhcp_UsesResetServerAddresses()
    {
        var plan = DnsBenchmarkService.BuildUndoPlan("Wi-Fi", isDhcp: true, ["192.168.0.1"]);

        Assert.True(plan.WasDhcp);
        Assert.Equal("Wi-Fi", plan.InterfaceAlias);
        Assert.Contains("-ResetServerAddresses", plan.UndoCommand, StringComparison.Ordinal);
        Assert.Contains("Wi-Fi", plan.UndoCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildUndoPlan_WhenStatic_RestoresExactPreviousServers()
    {
        var plan = DnsBenchmarkService.BuildUndoPlan(
            "Wi-Fi",
            isDhcp: false,
            ["9.9.9.9", "149.112.112.112"]
        );

        Assert.False(plan.WasDhcp);
        Assert.Equal(["9.9.9.9", "149.112.112.112"], plan.PreviousServers);
        Assert.Contains("9.9.9.9", plan.UndoCommand, StringComparison.Ordinal);
        Assert.Contains("149.112.112.112", plan.UndoCommand, StringComparison.Ordinal);
        Assert.DoesNotContain("-ResetServerAddresses", plan.UndoCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildApplyCommand_NeverContainsReleaseOrRenew()
    {
        var preset = new DnsProviderPreset("Cloudflare + Google", "1.1.1.1", "8.8.8.8");
        var cmd = DnsBenchmarkService.BuildApplyCommand("Wi-Fi", preset);

        Assert.Contains("Set-DnsClientServerAddress", cmd, StringComparison.Ordinal);
        Assert.Contains("1.1.1.1", cmd, StringComparison.Ordinal);
        Assert.Contains("8.8.8.8", cmd, StringComparison.Ordinal);
        Assert.Contains("flushdns", cmd, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/release", cmd, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/renew", cmd, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildDnsQueryPacket_ProducesValidStandardQueryForDomain()
    {
        var packet = DnsBenchmarkService.BuildDnsQueryPacket("google.com", transactionId: 0x1234);

        Assert.True(packet.Length >= 28);
        Assert.Equal(0x12, packet[0]);
        Assert.Equal(0x34, packet[1]);
        // Standard query with RD (Recursion Desired) flag = 0x0100
        Assert.Equal(0x01, packet[2]);
        Assert.Equal(0x00, packet[3]);
        // QDCOUNT = 1
        Assert.Equal(0x00, packet[4]);
        Assert.Equal(0x01, packet[5]);
    }
}
