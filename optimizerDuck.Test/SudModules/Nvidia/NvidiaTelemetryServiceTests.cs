using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;

namespace optimizerDuck.Test.SudModules.Nvidia;

public class NvidiaTelemetryServiceTests
{
    [Fact]
    public void ParseNvidiaSmiXml_ModernDriverWithDecimalTempAndNaPower_ExtractsAllMetricsAndActiveReBar()
    {
        const string xml = """
            <?xml version="1.0" ?>
            <!DOCTYPE nvidia_smi_log SYSTEM "nvsmi_device_v13.dtd">
            <nvidia_smi_log>
                <driver_version>621.00</driver_version>
                <kmd_version>621.01</kmd_version>
                <gpu id="00000000:01:00.0">
                    <product_name>NVIDIA GeForce RTX 4060</product_name>
                    <performance_state>P8</performance_state>
                    <pci>
                        <pci_gpu_link_info>
                            <pcie_gen>
                                <max_link_gen>3</max_link_gen>
                                <current_link_gen>1</current_link_gen>
                            </pcie_gen>
                            <link_widths>
                                <max_link_width>8x</max_link_width>
                                <current_link_width>8x</current_link_width>
                            </link_widths>
                        </pci_gpu_link_info>
                    </pci>
                    <fb_memory_usage>
                        <total>8188 MiB</total>
                        <used>997 MiB</used>
                    </fb_memory_usage>
                    <bar1_memory_usage>
                        <total>8192 MiB</total>
                        <used>8163 MiB</used>
                    </bar1_memory_usage>
                    <temperature>
                        <gpu_temp>37.45 C</gpu_temp>
                    </temperature>
                    <gpu_power_readings>
                        <power_draw>N/A</power_draw>
                        <average_power_draw>N/A</average_power_draw>
                        <instant_power_draw>[N/A]</instant_power_draw>
                        <current_power_limit>115.00 W</current_power_limit>
                        <default_power_limit>115.00 W</default_power_limit>
                    </gpu_power_readings>
                    <clocks>
                        <graphics_clock>210 MHz</graphics_clock>
                        <mem_clock>405 MHz</mem_clock>
                    </clocks>
                </gpu>
            </nvidia_smi_log>
            """;

        var gpus = NvidiaTelemetryService.ParseNvidiaSmiXml(xml);

        var gpu = Assert.Single(gpus);
        Assert.Equal("NVIDIA GeForce RTX 4060", gpu.Name);
        Assert.Equal("621.01", gpu.DriverVersion);
        Assert.Equal("P8", gpu.PState);
        Assert.Equal(37.45, gpu.TemperatureC);
        Assert.Equal(210, gpu.GraphicsClockMhz);
        Assert.Equal(405, gpu.MemoryClockMhz);
        Assert.Equal(8188, gpu.VramTotalMiB);
        Assert.Equal(997, gpu.VramUsedMiB);
        Assert.Equal(8192, gpu.Bar1TotalMiB);
        Assert.Equal(8163, gpu.Bar1UsedMiB);
        Assert.Equal(1, gpu.PcieCurrentGen);
        Assert.Equal(3, gpu.PcieMaxGen);
        Assert.Equal(8, gpu.PcieCurrentWidth);
        Assert.Equal(8, gpu.PcieMaxWidth);
        Assert.Null(gpu.PowerDrawWatts);
        Assert.Equal(115.0, gpu.PowerLimitWatts);
        Assert.Equal(ResizableBarStatus.Active, gpu.ResizableBar);
    }

    [Fact]
    public void ParseNvidiaSmiXml_LegacyPowerReadingsAnd256MiBBar1_DetectsInactiveReBar()
    {
        const string xml = """
            <?xml version="1.0" ?>
            <nvidia_smi_log>
                <driver_version>551.86</driver_version>
                <gpu id="00000000:01:00.0">
                    <product_name>NVIDIA GeForce RTX 3060</product_name>
                    <performance_state>P8</performance_state>
                    <fb_memory_usage>
                        <total>8192 MiB</total>
                        <used>640 MiB</used>
                    </fb_memory_usage>
                    <bar1_memory_usage>
                        <total>256 MiB</total>
                        <used>64 MiB</used>
                    </bar1_memory_usage>
                    <power_readings>
                        <power_draw>18.50 W</power_draw>
                        <power_limit>170.00 W</power_limit>
                    </power_readings>
                </gpu>
            </nvidia_smi_log>
            """;

        var gpus = NvidiaTelemetryService.ParseNvidiaSmiXml(xml);

        var gpu = Assert.Single(gpus);
        Assert.Equal(18.5, gpu.PowerDrawWatts);
        Assert.Equal(170.0, gpu.PowerLimitWatts);
        Assert.Equal(ResizableBarStatus.Inactive, gpu.ResizableBar);
    }

    [Fact]
    public void BuildMotherboardHint_AsusB460WithInactiveReBar_MentionsSrIovConflict()
    {
        var hint = NvidiaTelemetryService.BuildMotherboardHint(
            "PRIME B460M-A",
            ResizableBarStatus.Inactive,
            "P8",
            36.0
        );

        Assert.NotNull(hint);
        Assert.Contains("SR-IOV", hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Above 4G", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildMotherboardHint_IdleStuckInP0AndWarm_WarnsAboutGlobalPowerMode()
    {
        var hint = NvidiaTelemetryService.BuildMotherboardHint(
            "MSI MAG B550 TOMAHAWK",
            ResizableBarStatus.Active,
            "P0",
            56.0
        );

        Assert.NotNull(hint);
        Assert.Contains("P0", hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Normal", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadHagsEnabled_MapsRegistryValues_2True_1False_NullUnknown()
    {
        Assert.True(NvidiaTelemetryService.ReadHagsEnabled((_, _) => 2));
        Assert.False(NvidiaTelemetryService.ReadHagsEnabled((_, _) => 1));
        Assert.Null(NvidiaTelemetryService.ReadHagsEnabled((_, _) => null));
    }

    [Fact]
    public async Task CaptureSnapshotAsync_WhenOnlyAmdGpuInSystemInfo_ReturnsNoNvidiaGpuWithoutRunningSmi()
    {
        var smiInvoked = false;
        var systemInfo = CreateSystemInfo(
            motherboard: "MSI MAG B550 TOMAHAWK",
            new GpuInfo { Name = "AMD Radeon RX 7800 XT", Vendor = GpuVendor.Amd }
        );
        var service = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ =>
            {
                smiInvoked = true;
                return Task.FromResult<string?>(null);
            },
            readRegistryValue: (_, _) => 2
        );

        var snapshot = await service.CaptureSnapshotAsync(
            systemInfo,
            TestContext.Current.CancellationToken
        );

        Assert.False(smiInvoked);
        Assert.Equal(NvidiaAvailability.NoNvidiaGpu, snapshot.Availability);
        Assert.Empty(snapshot.Gpus);
    }

    [Fact]
    public async Task CaptureSnapshotAsync_WhenNvidiaGpuPresentAndSmiUnavailable_ReturnsDriverToolsUnavailable()
    {
        var systemInfo = CreateSystemInfo(
            motherboard: "PRIME B460M-A",
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
        );
        var service = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(null),
            readRegistryValue: (_, _) => 2
        );

        var snapshot = await service.CaptureSnapshotAsync(
            systemInfo,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(NvidiaAvailability.DriverToolsUnavailable, snapshot.Availability);
        Assert.Empty(snapshot.Gpus);
        Assert.True(snapshot.HagsEnabled);
        Assert.Equal("PRIME B460M-A", snapshot.MotherboardName);
    }

    [Fact]
    public async Task CaptureSnapshotAsync_WhenNvidiaGpuAndValidXml_ReturnsAvailableSnapshotWithHint()
    {
        const string xml = """
            <?xml version="1.0" ?>
            <nvidia_smi_log>
                <kmd_version>621.01</kmd_version>
                <gpu id="00000000:01:00.0">
                    <product_name>NVIDIA GeForce RTX 4060</product_name>
                    <performance_state>P8</performance_state>
                    <fb_memory_usage>
                        <total>8188 MiB</total>
                        <used>997 MiB</used>
                    </fb_memory_usage>
                    <bar1_memory_usage>
                        <total>256 MiB</total>
                        <used>64 MiB</used>
                    </bar1_memory_usage>
                </gpu>
            </nvidia_smi_log>
            """;

        var systemInfo = CreateSystemInfo(
            motherboard: "PRIME B460M-A",
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
        );
        var service = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(xml),
            readRegistryValue: (_, _) => 1
        );

        var snapshot = await service.CaptureSnapshotAsync(
            systemInfo,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(NvidiaAvailability.Available, snapshot.Availability);
        var gpu = Assert.Single(snapshot.Gpus);
        Assert.Equal(ResizableBarStatus.Inactive, gpu.ResizableBar);
        Assert.False(snapshot.HagsEnabled);
        Assert.NotNull(snapshot.MotherboardHint);
        Assert.Contains("SR-IOV", snapshot.MotherboardHint, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<not-valid-xml")]
    public void ParseNvidiaSmiXml_NullWhitespaceOrInvalidXml_ReturnsEmpty(string? xml)
    {
        var gpus = NvidiaTelemetryService.ParseNvidiaSmiXml(xml!);

        Assert.Empty(gpus);
    }

    private static SystemInfo CreateSystemInfo(string? motherboard, params GpuInfo[] gpus) =>
        new()
        {
            IsUnknown = false,
            Windows = WindowsInfo.Unknown,
            Cpu = CpuInfo.Unknown,
            Memory = MemoryInfo.Unknown,
            Gpus = gpus,
            PrimaryGpu = gpus.FirstOrDefault(),
            Firmware = new FirmwareInfo { Motherboard = motherboard },
            Security = SecurityInfo.Unknown,
            Power = PowerInfo.Unknown,
            Storage = StorageInfo.Unknown,
            Runtime = RuntimeInfo.Unknown,
        };
}
