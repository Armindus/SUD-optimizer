using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.Domain.Optimizations.Models.Cleanup;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;
using optimizerDuck.SudModules.Nvidia.ViewModels;
using optimizerDuck.SudModules.Nvidia.Views;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Nvidia;

public sealed class NvidiaPageViewModelTests : IDisposable
{
    private const string Rtx4060Xml = """
        <?xml version="1.0" ?>
        <nvidia_smi_log>
            <kmd_version>621.01</kmd_version>
            <gpu id="00000000:01:00.0">
                <product_name>NVIDIA GeForce RTX 4060</product_name>
                <performance_state>P8</performance_state>
                <pci>
                    <pci_gpu_link_info>
                        <pcie_gen>
                            <max_link_gen>4</max_link_gen>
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
                    <used>850 MiB</used>
                </fb_memory_usage>
                <bar1_memory_usage>
                    <total>8192 MiB</total>
                    <used>128 MiB</used>
                </bar1_memory_usage>
                <temperature>
                    <gpu_temp>37.5 C</gpu_temp>
                </temperature>
                <gpu_power_readings>
                    <power_draw>12.40 W</power_draw>
                    <current_power_limit>115.00 W</current_power_limit>
                </gpu_power_readings>
                <clocks>
                    <graphics_clock>210 MHz</graphics_clock>
                    <mem_clock>405 MHz</mem_clock>
                </clocks>
            </gpu>
        </nvidia_smi_log>
        """;

    private readonly string _tempRoot;

    public NvidiaPageViewModelTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"sud-nvidia-vm-tests-{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }

    [Fact]
    public async Task RefreshCommand_WhenNoNvidiaGpu_SetsInformationalStateAndDisablesNvidiaActions()
    {
        var d3dDir = Path.Combine(_tempRoot, "D3DSCache");
        WriteFile(d3dDir, "shader.bin", "1234567890");
        var snackbar = new FakeSnackbarService();
        var amdSystemInfo = CreateSystemInfo(
            motherboard: "MSI MAG B550 TOMAHAWK",
            new GpuInfo { Name = "AMD Radeon RX 7800 XT", Vendor = GpuVendor.Amd }
        );
        var telemetry = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(null),
            readRegistryValue: (_, _) => 2
        );
        var fakeDrs = new FakeNvApiDrsClient { IsAvailable = false };
        var shaderTargets = new List<ShaderCacheTargetDescriptor>
        {
            new("DirectXShaderCache", "DirectX Shader Cache (D3DSCache)", "D3D cache", d3dDir),
        };

        using var vm = CreateViewModel(
            telemetry,
            fakeDrs,
            snackbar,
            systemInfo: amdSystemInfo,
            shaderTargets: shaderTargets
        );

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasNvidiaGpu);
        Assert.Equal(NvidiaAvailability.NoNvidiaGpu, vm.Availability);
        Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
        Assert.Contains("AMD Radeon RX 7800 XT", vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(vm.CanApplyGsyncPreset);
        Assert.False(vm.CanRevertGsyncPreset);
        Assert.False(vm.CanManageGameProfiles);
        Assert.True(vm.CanCleanShaderCache);
        Assert.Single(vm.ShaderCacheTargets);
        Assert.Empty(vm.GameProfiles);
    }

    [Fact]
    public async Task RefreshCommand_WhenDriverToolsUnavailable_ShowsDetectedGpuAndDisablesNvidiaActions()
    {
        var snackbar = new FakeSnackbarService();
        var nvidiaSystemInfo = CreateSystemInfo(
            motherboard: "PRIME B460M-A",
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
        );
        var telemetry = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(null),
            readRegistryValue: (_, _) => 1
        );
        var fakeDrs = new FakeNvApiDrsClient { IsAvailable = false };

        using var vm = CreateViewModel(
            telemetry,
            fakeDrs,
            snackbar,
            systemInfo: nvidiaSystemInfo,
            shaderTargets: []
        );

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasNvidiaGpu);
        Assert.Equal(NvidiaAvailability.DriverToolsUnavailable, vm.Availability);
        Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
        Assert.Contains("NVIDIA GeForce RTX 4060", vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(vm.CanApplyGsyncPreset);
        Assert.False(vm.CanManageGameProfiles);
        Assert.False(vm.CanCleanShaderCache);
    }

    [Fact]
    public async Task RefreshCommand_WhenHybridGpuAndDriverToolsUnavailable_ReportsNvidiaGpuName()
    {
        var snackbar = new FakeSnackbarService();
        var hybridSystemInfo = CreateSystemInfo(
            motherboard: "ASUS ROG STRIX G15",
            new GpuInfo { Name = "Intel Iris Xe Graphics", Vendor = GpuVendor.Intel },
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060 Laptop GPU", Vendor = GpuVendor.Nvidia }
        );
        var telemetry = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(null),
            readRegistryValue: (_, _) => 2
        );
        var fakeDrs = new FakeNvApiDrsClient { IsAvailable = false };

        using var vm = CreateViewModel(
            telemetry,
            fakeDrs,
            snackbar,
            systemInfo: hybridSystemInfo,
            shaderTargets: []
        );

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasNvidiaGpu);
        Assert.False(vm.HasNvDrsAccess);
        Assert.Equal(NvidiaAvailability.DriverToolsUnavailable, vm.Availability);
        Assert.Contains(
            "NVIDIA GeForce RTX 4060 Laptop GPU",
            vm.StatusMessage,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Intel Iris Xe Graphics", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshCommand_WhenTelemetryAvailableButNvDrsUnavailable_ShowsTelemetryAndDisablesNvDrsActions()
    {
        var snackbar = new FakeSnackbarService();
        var nvidiaSystemInfo = CreateSystemInfo(
            motherboard: "MSI MAG B550 TOMAHAWK",
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
        );
        var telemetry = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
            readRegistryValue: (_, _) => 2
        );
        var fakeDrs = new FakeNvApiDrsClient { IsAvailable = false };

        using var vm = CreateViewModel(
            telemetry,
            fakeDrs,
            snackbar,
            systemInfo: nvidiaSystemInfo,
            displayRefresh: new DisplayRefreshInfo(@"\\.\DISPLAY1", 144, IsPrimary: true),
            shaderTargets: []
        );

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HasNvidiaGpu);
        Assert.False(vm.HasNvDrsAccess);
        Assert.Equal(NvidiaAvailability.Available, vm.Availability);
        Assert.Contains("NVIDIA GeForce RTX 4060", vm.GpuHeaderLine, StringComparison.Ordinal);
        Assert.Equal(InfoBarSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("nvapi64.dll", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanApplyGsyncPreset);
        Assert.False(vm.CanRevertGsyncPreset);
        Assert.False(vm.CanManageGameProfiles);
        Assert.Empty(vm.GameProfiles);
    }

    [Fact]
    public async Task RefreshCommand_WhenCanceledDuringGameDiscovery_DoesNotLeaveTornTelemetryState()
    {
        var snackbar = new FakeSnackbarService();
        var nvidiaSystemInfo = CreateSystemInfo(
            motherboard: "MSI MAG B550 TOMAHAWK",
            new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
        );
        var telemetry = new NvidiaTelemetryService(
            runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
            readRegistryValue: (_, _) => 2
        );
        var fakeDrs = new FakeNvApiDrsClient();

        using var vm = CreateViewModel(
            telemetry,
            fakeDrs,
            snackbar,
            systemInfo: nvidiaSystemInfo,
            displayRefresh: new DisplayRefreshInfo(@"\\.\DISPLAY1", 144, IsPrimary: true),
            getGameSearchRoots: () => throw new OperationCanceledException(),
            shaderTargets: []
        );

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasNvidiaGpu);
        Assert.False(vm.HasNvDrsAccess);
        Assert.False(vm.CanApplyGsyncPreset);
        Assert.False(vm.CanManageGameProfiles);
        Assert.Equal(0, vm.RecommendedMaxFps);
        Assert.Contains("cancelado", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public Task ApplyAndRevertGsyncPresetCommand_UpdatesStatusAndShowsSnackbar() =>
        RunInStaThreadAsync(async () =>
        {
            var snackbar = new FakeSnackbarService();
            var nvidiaSystemInfo = CreateSystemInfo(
                motherboard: "MSI MAG B550 TOMAHAWK",
                new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
            );
            var telemetry = new NvidiaTelemetryService(
                runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
                readRegistryValue: (_, _) => 2
            );
            var fakeDrs = new FakeNvApiDrsClient();
            fakeDrs.SetGlobalSetting(
                NvApiDrsConstants.PreferredPstateId,
                new NvDrsDwordReadResult(
                    Found: true,
                    IsPredefined: false,
                    Value: NvApiDrsConstants.PreferredPstatePreferMax
                )
            );
            var undoPath = Path.Combine(_tempRoot, "gsync-undo.json");

            using var vm = CreateViewModel(
                telemetry,
                fakeDrs,
                snackbar,
                systemInfo: nvidiaSystemInfo,
                displayRefresh: new DisplayRefreshInfo(@"\\.\DISPLAY1", 144, IsPrimary: true),
                undoStorePath: undoPath,
                shaderTargets: []
            );

            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.True(vm.HasNvidiaGpu);
            Assert.Equal(NvidiaAvailability.Available, vm.Availability);
            Assert.Equal(140, vm.RecommendedMaxFps);
            Assert.True(vm.CanApplyGsyncPreset);
            Assert.False(vm.CanRevertGsyncPreset);
            Assert.False(vm.HasGsyncAdvisory);

            vm.SelectedShaderCachePresetIndex = 1; // Unlimited
            await vm.ApplyGsyncPresetCommand.ExecuteAsync(null);

            Assert.True(vm.HasGsyncUndoBaseline);
            Assert.True(vm.CanRevertGsyncPreset);
            Assert.Equal(
                NvApiDrsConstants.ShaderCacheUnlimited,
                fakeDrs.ReadGlobalDwordSetting(NvApiDrsConstants.ShaderDiskCacheMaxSizeId).Value
            );
            Assert.Equal(
                NvApiDrsConstants.PreferredPstateOptimalPower,
                fakeDrs.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
            );
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);

            await vm.RevertGsyncPresetCommand.ExecuteAsync(null);

            Assert.False(vm.HasGsyncUndoBaseline);
            Assert.False(vm.CanRevertGsyncPreset);
            Assert.Equal(
                NvApiDrsConstants.PreferredPstatePreferMax,
                fakeDrs.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
            );
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Info);
        });

    [Fact]
    public Task ApplyAndRevertGameProfileCommand_UpdatesGameStateAndShowsSnackbar() =>
        RunInStaThreadAsync(async () =>
        {
            var gamesRoot = Path.Combine(_tempRoot, "Games");
            WriteFile(
                Path.Combine(gamesRoot, "Riot Games", "League of Legends", "Game"),
                "League of Legends.exe",
                string.Empty
            );
            var snackbar = new FakeSnackbarService();
            var nvidiaSystemInfo = CreateSystemInfo(
                motherboard: "MSI MAG B550 TOMAHAWK",
                new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
            );
            var telemetry = new NvidiaTelemetryService(
                runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
                readRegistryValue: (_, _) => 2
            );
            var fakeDrs = new FakeNvApiDrsClient();
            fakeDrs.SetGlobalSetting(
                NvApiDrsConstants.PreferredPstateId,
                new NvDrsDwordReadResult(
                    Found: true,
                    IsPredefined: false,
                    Value: NvApiDrsConstants.PreferredPstateOptimalPower
                )
            );
            var undoPath = Path.Combine(_tempRoot, "games-undo.json");

            using var vm = CreateViewModel(
                telemetry,
                fakeDrs,
                snackbar,
                systemInfo: nvidiaSystemInfo,
                gameSearchRoots: [gamesRoot],
                undoStorePath: undoPath,
                shaderTargets: []
            );

            await vm.RefreshCommand.ExecuteAsync(null);

            var lol = Assert.Single(vm.GameProfiles);
            Assert.Equal("LeagueOfLegends", lol.GameId);
            Assert.True(vm.CanManageGameProfiles);
            Assert.Contains("Normal", vm.GlobalPowerModeDisplay, StringComparison.OrdinalIgnoreCase);

            await vm.ApplyGameMaxPerformanceCommand.ExecuteAsync(lol);

            var updatedAfterApply = Assert.Single(vm.GameProfiles);
            Assert.Equal(NvDrsPowerMode.PreferMaxPerformance, updatedAfterApply.CurrentPowerMode);
            Assert.True(updatedAfterApply.HasUndoBaseline);
            Assert.Equal(
                NvApiDrsConstants.PreferredPstateOptimalPower,
                fakeDrs.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
            );
            Assert.Equal(
                NvApiDrsConstants.PreferredPstatePreferMax,
                fakeDrs.ReadAppDwordSetting(
                    lol.ProfileName,
                    lol.ExecutableName,
                    NvApiDrsConstants.PreferredPstateId
                ).Value
            );
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);

            await vm.RevertGamePowerModeCommand.ExecuteAsync(updatedAfterApply);

            var updatedAfterRevert = Assert.Single(vm.GameProfiles);
            Assert.False(updatedAfterRevert.HasUndoBaseline);
            Assert.Equal(NvDrsPowerMode.Unknown, updatedAfterRevert.CurrentPowerMode);
            Assert.False(
                fakeDrs.ReadAppDwordSetting(
                    lol.ProfileName,
                    lol.ExecutableName,
                    NvApiDrsConstants.PreferredPstateId
                ).Found
            );
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Info);
        });

    [Fact]
    public Task ApplyGameMaxPerformanceCommand_WhenGlobalNormalizedButAppWriteFails_RefreshesGlobalPowerModeDisplay() =>
        RunInStaThreadAsync(async () =>
        {
            var gamesRoot = Path.Combine(_tempRoot, "Games");
            WriteFile(
                Path.Combine(gamesRoot, "Riot Games", "League of Legends", "Game"),
                "League of Legends.exe",
                string.Empty
            );
            var snackbar = new FakeSnackbarService();
            var nvidiaSystemInfo = CreateSystemInfo(
                motherboard: "MSI MAG B550 TOMAHAWK",
                new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
            );
            var telemetry = new NvidiaTelemetryService(
                runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
                readRegistryValue: (_, _) => 2
            );
            var fakeDrs = new FakeNvApiDrsClient();
            fakeDrs.SetGlobalSetting(
                NvApiDrsConstants.PreferredPstateId,
                new NvDrsDwordReadResult(
                    Found: true,
                    IsPredefined: false,
                    Value: NvApiDrsConstants.PreferredPstatePreferMax
                )
            );
            var undoPath = Path.Combine(_tempRoot, "partial-fail-undo.json");

            using var vm = CreateViewModel(
                telemetry,
                fakeDrs,
                snackbar,
                systemInfo: nvidiaSystemInfo,
                gameSearchRoots: [gamesRoot],
                undoStorePath: undoPath,
                shaderTargets: []
            );

            await vm.RefreshCommand.ExecuteAsync(null);
            var lol = Assert.Single(vm.GameProfiles);
            Assert.Contains(
                "Desempenho Máximo",
                vm.GlobalPowerModeDisplay,
                StringComparison.OrdinalIgnoreCase
            );

            fakeDrs.FailAppApplies = true;
            await vm.ApplyGameMaxPerformanceCommand.ExecuteAsync(lol);

            Assert.Equal(
                NvApiDrsConstants.PreferredPstateOptimalPower,
                fakeDrs.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
            );
            Assert.Contains("Normal", vm.GlobalPowerModeDisplay, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "Desempenho Máximo",
                vm.GlobalPowerModeDisplay,
                StringComparison.OrdinalIgnoreCase
            );
            var unchangedProfile = Assert.Single(vm.GameProfiles);
            Assert.False(unchangedProfile.HasUndoBaseline);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Danger);
        });

    [Fact]
    public Task AddCustomGameExecutableCommand_AddsProfileAndShowsSnackbar() =>
        RunInStaThreadAsync(async () =>
        {
            var customExe = WriteFile(
                Path.Combine(_tempRoot, "Custom"),
                "ArenaShooter.exe",
                string.Empty
            );
            var snackbar = new FakeSnackbarService();
            var nvidiaSystemInfo = CreateSystemInfo(
                motherboard: "MSI MAG B550 TOMAHAWK",
                new GpuInfo { Name = "NVIDIA GeForce RTX 4060", Vendor = GpuVendor.Nvidia }
            );
            var telemetry = new NvidiaTelemetryService(
                runNvidiaSmiXml: _ => Task.FromResult<string?>(Rtx4060Xml),
                readRegistryValue: (_, _) => 2
            );
            var fakeDrs = new FakeNvApiDrsClient();
            var undoPath = Path.Combine(_tempRoot, "custom-undo.json");

            using var vm = CreateViewModel(
                telemetry,
                fakeDrs,
                snackbar,
                systemInfo: nvidiaSystemInfo,
                gameSearchRoots: [],
                browseForExecutable: () => customExe,
                undoStorePath: undoPath,
                shaderTargets: []
            );

            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Empty(vm.GameProfiles);

            await vm.AddCustomGameExecutableCommand.ExecuteAsync(null);

            var added = Assert.Single(vm.GameProfiles);
            Assert.Equal("ArenaShooter.exe", added.ExecutableName);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);
        });

    [Fact]
    public Task CleanShaderCacheCommand_FreesTempFilesAndRefreshesTotals() =>
        RunInStaThreadAsync(async () =>
        {
            var dxDir = Path.Combine(_tempRoot, "NVIDIA", "DXCache");
            var d3dDir = Path.Combine(_tempRoot, "D3DSCache");
            var dxFile = WriteFile(dxDir, "stale1.bin", new string('a', 2048));
            var d3dFile = WriteFile(d3dDir, "stale2.bin", new string('b', 1024));
            var snackbar = new FakeSnackbarService();
            var telemetry = new NvidiaTelemetryService(
                runNvidiaSmiXml: _ => Task.FromResult<string?>(null),
                readRegistryValue: (_, _) => null
            );
            var fakeDrs = new FakeNvApiDrsClient { IsAvailable = false };
            var shaderTargets = new List<ShaderCacheTargetDescriptor>
            {
                new("NvidiaDxCache", "NVIDIA DXCache", "DX shader cache", dxDir),
                new("DirectXShaderCache", "DirectX Shader Cache (D3DSCache)", "D3D cache", d3dDir),
            };

            using var vm = CreateViewModel(
                telemetry,
                fakeDrs,
                snackbar,
                systemInfo: CreateSystemInfo(
                    motherboard: "Generic",
                    new GpuInfo { Name = "Intel UHD Graphics 770", Vendor = GpuVendor.Intel }
                ),
                shaderTargets: shaderTargets
            );

            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.True(vm.CanCleanShaderCache);
            Assert.Contains(
                CleanupItem.FormatBytes(3072),
                vm.TotalShaderCacheDisplay,
                StringComparison.OrdinalIgnoreCase
            );

            await vm.CleanShaderCacheCommand.ExecuteAsync(null);

            Assert.False(File.Exists(dxFile));
            Assert.False(File.Exists(d3dFile));
            Assert.False(vm.CanCleanShaderCache);
            Assert.Contains("0 B", vm.TotalShaderCacheDisplay, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);
        });

    [Fact]
    public void AddServiceGraph_RegistersNvidiaPageAndResolvesViewModelAndServices()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddOptimizerApplication(configuration);

        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(INvApiDrsClient)
                && d.ImplementationType == typeof(NvApiDrsNativeClient)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d => d.ServiceType == typeof(NvidiaPage) && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.NotNull(typeof(NvidiaPage).GetConstructor([typeof(NvidiaPageViewModel)]));

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        Assert.IsType<NvApiDrsNativeClient>(provider.GetRequiredService<INvApiDrsClient>());
        Assert.NotNull(provider.GetRequiredService<NvidiaTelemetryService>());
        Assert.NotNull(provider.GetRequiredService<NvidiaProfileService>());
        Assert.NotNull(provider.GetRequiredService<GsyncWizardService>());
        Assert.NotNull(provider.GetRequiredService<NvidiaShaderCacheService>());
        Assert.NotNull(provider.GetRequiredService<NvidiaPageViewModel>());
    }

    private NvidiaPageViewModel CreateViewModel(
        NvidiaTelemetryService telemetry,
        INvApiDrsClient fakeDrs,
        ISnackbarService snackbar,
        SystemInfo? systemInfo = null,
        DisplayRefreshInfo? displayRefresh = null,
        IReadOnlyList<string>? gameSearchRoots = null,
        Func<IReadOnlyList<string>>? getGameSearchRoots = null,
        Func<string?>? browseForExecutable = null,
        string? undoStorePath = null,
        IReadOnlyList<ShaderCacheTargetDescriptor>? shaderTargets = null
    )
    {
        var profileService = new NvidiaProfileService(fakeDrs);
        var gsyncService = new GsyncWizardService(fakeDrs, () => displayRefresh);
        var shaderService = new NvidiaShaderCacheService(_tempRoot);

        return new NvidiaPageViewModel(
            systemInfoService: null,
            telemetryService: telemetry,
            profileService: profileService,
            gsyncWizardService: gsyncService,
            shaderCacheService: shaderService,
            drsClient: fakeDrs,
            snackbarService: snackbar,
            logger: NullLogger<NvidiaPageViewModel>.Instance,
            getSystemInfo: () => systemInfo,
            getGameSearchRoots: getGameSearchRoots ?? (() => gameSearchRoots ?? []),
            browseForExecutable: browseForExecutable,
            undoStorePath: undoStorePath ?? Path.Combine(_tempRoot, "undo.json"),
            shaderTargets: shaderTargets ?? []
        );
    }

    private static Task RunInStaThreadAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(dispatcher)
            );
            var frame = new DispatcherFrame();

            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await action();
                    tcs.SetResult();
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            });

            Dispatcher.PushFrame(frame);
        });

        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static string WriteFile(string directory, string fileName, string content)
    {
        Directory.CreateDirectory(directory);
        var fullPath = Path.Combine(directory, fileName);
        File.WriteAllText(fullPath, content);
        return Path.GetFullPath(fullPath);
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

    private sealed class FakeSnackbarService : ISnackbarService
    {
        public List<(string Title, string Message, ControlAppearance Appearance)> Shown { get; } =
            [];

        public TimeSpan DefaultTimeOut { get; set; } = TimeSpan.FromSeconds(3);

        public SnackbarPresenter? GetSnackbarPresenter() => null;

        public void SetSnackbarPresenter(SnackbarPresenter presenter) { }

        public void Show(
            string title,
            string message,
            ControlAppearance appearance,
            IconElement? icon,
            TimeSpan timeout
        )
        {
            Shown.Add((title, message, appearance));
        }
    }

    private sealed class FakeNvApiDrsClient : INvApiDrsClient
    {
        private readonly Dictionary<uint, NvDrsDwordReadResult> _globalSettings = new();
        private readonly Dictionary<string, NvDrsDwordReadResult> _appSettings = new(
            StringComparer.OrdinalIgnoreCase
        );

        public bool IsAvailable { get; set; } = true;
        public bool FailAppApplies { get; set; }

        public void SetGlobalSetting(uint settingId, NvDrsDwordReadResult value) =>
            _globalSettings[settingId] = value;

        public NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId) =>
            _globalSettings.TryGetValue(settingId, out var result)
                ? result
                : new NvDrsDwordReadResult(false, false, 0u);

        public bool WriteGlobalDwordSettings(
            IReadOnlyDictionary<uint, uint> settings,
            out string? error
        )
        {
            foreach (var (settingId, value) in settings)
            {
                _globalSettings[settingId] = new NvDrsDwordReadResult(true, false, value);
            }

            error = null;
            return true;
        }

        public bool RestoreGlobalSettingsDefault(
            IReadOnlyCollection<uint> settingIds,
            out string? error
        )
        {
            foreach (var settingId in settingIds)
            {
                _globalSettings.Remove(settingId);
            }

            error = null;
            return true;
        }

        public NvDrsDwordReadResult ReadAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId
        )
        {
            _ = profileName;
            if (
                settingId == NvApiDrsConstants.PreferredPstateId
                && _appSettings.TryGetValue(executableName, out var result)
            )
            {
                return result;
            }

            return new NvDrsDwordReadResult(false, false, 0u);
        }

        public NvDrsAppMutationResult ApplyAppDwordSetting(
            string profileName,
            string executableName,
            string friendlyName,
            uint settingId,
            uint value
        )
        {
            _ = profileName;
            _ = friendlyName;
            var previous = ReadAppDwordSetting(profileName, executableName, settingId);
            if (FailAppApplies)
            {
                return new NvDrsAppMutationResult(
                    false,
                    false,
                    false,
                    previous,
                    "Simulated app apply failure."
                );
            }

            _appSettings[executableName] = new NvDrsDwordReadResult(true, false, value);
            return new NvDrsAppMutationResult(true, false, false, previous, null);
        }

        public bool RevertAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId,
            NvDrsDwordReadResult previousSetting,
            out string? error
        )
        {
            _ = profileName;
            _ = settingId;
            if (previousSetting.Found && !previousSetting.IsPredefined)
            {
                _appSettings[executableName] = previousSetting;
            }
            else
            {
                _appSettings.Remove(executableName);
            }

            error = null;
            return true;
        }
    }
}
