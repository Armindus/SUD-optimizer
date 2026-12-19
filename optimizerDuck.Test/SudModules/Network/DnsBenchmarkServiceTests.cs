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

    [Fact]
    public void BuildApplyAndUndoCommands_FailFastOnCmdletError()
    {
        var preset = new DnsProviderPreset("Cloudflare", "1.1.1.1", "1.0.0.1");
        var applyCmd = DnsBenchmarkService.BuildApplyCommand("Wi-Fi", preset);
        var undoDhcp = DnsBenchmarkService.BuildUndoPlan("Wi-Fi", isDhcp: true, []);
        var undoStatic = DnsBenchmarkService.BuildUndoPlan("Wi-Fi", isDhcp: false, ["9.9.9.9"]);

        Assert.Contains("-ErrorAction Stop", applyCmd, StringComparison.Ordinal);
        Assert.Contains("-ErrorAction Stop", undoDhcp.UndoCommand, StringComparison.Ordinal);
        Assert.Contains("-ErrorAction Stop", undoStatic.UndoCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void PersistUndoPlan_PreservesOriginalBaselineAcrossConsecutiveSwitches()
    {
        var tempFile = Path.Combine(
            Path.GetTempPath(),
            $"sud-dns-undo-test-{Guid.NewGuid():N}.json"
        );
        try
        {
            var original = DnsBenchmarkService.BuildUndoPlan("Wi-Fi", isDhcp: true, ["192.168.0.1"]);
            var second = DnsBenchmarkService.BuildUndoPlan("Wi-Fi", isDhcp: false, ["1.1.1.1", "8.8.8.8"]);

            var savedFirst = DnsBenchmarkService.PersistBaselineUndoPlan(tempFile, original);
            var savedSecond = DnsBenchmarkService.PersistBaselineUndoPlan(tempFile, second);
            var loaded = DnsBenchmarkService.LoadPersistedUndoPlan(tempFile, "Wi-Fi");

            Assert.True(savedFirst.WasDhcp);
            Assert.True(savedSecond.WasDhcp);
            Assert.NotNull(loaded);
            Assert.True(loaded.WasDhcp);
            Assert.Equal(["192.168.0.1"], loaded.PreviousServers);

            DnsBenchmarkService.ClearPersistedUndoPlan(tempFile, "Wi-Fi");
            Assert.Null(DnsBenchmarkService.LoadPersistedUndoPlan(tempFile, "Wi-Fi"));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void DnsBenchmarkResult_WhenFailed_DisplaysNoResponseNotZeroMs()
    {
        var failed = new DnsBenchmarkResult("Quad9", "9.9.9.9", 0, 0, Succeeded: false);
        var ok = new DnsBenchmarkResult("Cloudflare", "1.1.1.1", 24.5, 31.2, Succeeded: true);

        Assert.Equal("Sem resposta", failed.AverageDisplay);
        Assert.Equal("—", failed.MaxDisplay);
        Assert.Contains("24", ok.AverageDisplay, StringComparison.Ordinal);
        Assert.Contains("31", ok.MaxDisplay, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunBenchmarkAsync_InvalidAndIpv6Targets_PreservesOrderWithoutThrowing()
    {
        var service = new DnsBenchmarkService();
        var targets = new (string Label, string ServerIp)[]
        {
            ("Invalid", "not-an-ip"),
            ("UnreachableV6", "::1"),
        };

        var results = await service.RunBenchmarkAsync(
            targets,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(2, results.Count);
        Assert.Equal("Invalid", results[0].Label);
        Assert.False(results[0].Succeeded);
        Assert.Equal("UnreachableV6", results[1].Label);
    }
}
