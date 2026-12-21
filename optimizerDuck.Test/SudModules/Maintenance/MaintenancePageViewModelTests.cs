using System.IO;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using optimizerDuck.Domain.Execution;
using optimizerDuck.Domain.Optimizations.Models.Power;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;
using optimizerDuck.SudModules.Maintenance.ViewModels;
using optimizerDuck.SudModules.Maintenance.Views;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Maintenance;

public sealed class MaintenancePageViewModelTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _powerUndoPath;
    private readonly string _wuUndoPath;
    private readonly string _wuPolicySubKey;

    public MaintenancePageViewModelTests()
    {
        var token = Guid.NewGuid().ToString("N");
        _tempRoot = Path.Combine(Path.GetTempPath(), $"sud-maintenance-vm-tests-{token}");
        Directory.CreateDirectory(_tempRoot);
        _powerUndoPath = Path.Combine(_tempRoot, "sud-powerplan-undo.json");
        _wuUndoPath = Path.Combine(_tempRoot, "sud-wu-policy-undo.json");
        _wuPolicySubKey = $@"Software\TestOptimizerDuck_MaintVm_{token}";
    }

    public void Dispose()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(
                RegistryHive.CurrentUser,
                RegistryView.Registry64
            );
            baseKey.DeleteSubKeyTree(_wuPolicySubKey, throwOnMissingSubKey: false);
        }
        catch
        {
            // Best-effort registry cleanup.
        }

        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort temp directory cleanup.
        }
    }

    [Fact]
    public async Task InitializeOnceAsync_PopulatesPowerPlanWuPolicyRepairToolsAndWingetCatalog()
    {
        var powerEnv = new FakePowerEnvironment(isLaptop: true);
        var repairService = CreateRepairHarness().CreateService();
        var wuService = CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro (Professional)");
        var wingetHarness = new FakeWingetHarness();
        var snackbar = new FakeSnackbarService();

        using var vm = CreateViewModel(
            powerEnv.CreateService(),
            repairService,
            wuService,
            wingetHarness.CreateService(),
            snackbar
        );

        await vm.OnNavigatedToAsync();

        Assert.Equal("Balanced", vm.ActivePowerPlanName);
        Assert.Equal("Portátil (AC Máx / DC Poupança)", vm.PowerPlanModeBadge);
        Assert.Contains("PCIe ASPM", vm.PowerPlanSettingsSummary, StringComparison.Ordinal);
        Assert.Contains("USB", vm.PowerPlanSettingsSummary, StringComparison.Ordinal);
        Assert.False(vm.IsSudPowerPlanActive);
        Assert.False(vm.HasPowerPlanUndo);

        Assert.Equal("Windows Pro (Professional)", vm.WindowsEditionDisplay);
        Assert.True(vm.IsWuEditionSupported);
        Assert.Equal("Inativo", vm.WuPolicyStateDisplay);
        Assert.False(vm.HasWuPolicyUndo);
        Assert.True(vm.CanApplyWuPolicy);

        Assert.Equal(4, vm.RepairTools.Count);

        Assert.True(vm.IsWingetAvailable);
        Assert.Equal("v1.9.25200", vm.WingetVersionDisplay);
        Assert.True(vm.CanRunWinget);
        Assert.Equal("Todos", vm.SelectedCatalogCategory);
        Assert.Equal(19, vm.FilteredCatalogApps.Count);
        Assert.Equal(
            ["Todos", "Essenciais", "Browsers", "Gaming & Hardware", "Runtimes"],
            vm.CatalogCategories
        );
    }

    [Fact]
    public Task ApplyAndRevertSudPowerPlanCommands_UpdateStatusAndShowSnackbar() =>
        RunInStaThreadAsync(async () =>
        {
            var powerEnv = new FakePowerEnvironment(isLaptop: false);
            var snackbar = new FakeSnackbarService();

            using var vm = CreateViewModel(
                powerEnv.CreateService(),
                CreateRepairHarness().CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro (Professional)"),
                new FakeWingetHarness().CreateService(),
                snackbar
            );

            await vm.OnNavigatedToAsync();
            Assert.False(vm.IsSudPowerPlanActive);
            Assert.False(vm.HasPowerPlanUndo);
            Assert.False(vm.RevertSudPowerPlanCommand.CanExecute(null));

            await vm.ApplySudPowerPlanCommand.ExecuteAsync(null);

            Assert.True(vm.IsSudPowerPlanActive);
            Assert.True(vm.HasPowerPlanUndo);
            Assert.Equal(SudPowerPlanService.SchemeDisplayName, vm.ActivePowerPlanName);
            Assert.Equal("Desktop (AC + DC Máx)", vm.PowerPlanModeBadge);
            Assert.True(vm.RevertSudPowerPlanCommand.CanExecute(null));
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);

            await vm.RevertSudPowerPlanCommand.ExecuteAsync(null);

            Assert.False(vm.IsSudPowerPlanActive);
            Assert.False(vm.HasPowerPlanUndo);
            Assert.Equal("Balanced", vm.ActivePowerPlanName);
            Assert.False(vm.RevertSudPowerPlanCommand.CanExecute(null));
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Info);
        });

    [Fact]
    public Task ApplyWuSecurityOnlyCommand_OnWindowsHome_IsBlockedAndDoesNotMutate() =>
        RunInStaThreadAsync(async () =>
        {
            var snackbar = new FakeSnackbarService();
            var wuService = CreateWuPolicyService(WindowsEdition.Home, "Windows Home (Core)");

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                CreateRepairHarness().CreateService(),
                wuService,
                new FakeWingetHarness().CreateService(),
                snackbar
            );

            await vm.OnNavigatedToAsync();

            Assert.False(vm.IsWuEditionSupported);
            Assert.False(vm.CanApplyWuPolicy);
            Assert.False(vm.ApplyWuSecurityOnlyCommand.CanExecute(null));
            Assert.Contains("Home", vm.WuEditionMessage, StringComparison.OrdinalIgnoreCase);

            // Even direct invocation via ExecuteAsync must refuse without mutating Registry or undo store.
            await vm.ApplyWuSecurityOnlyCommand.ExecuteAsync(null);

            Assert.False(File.Exists(_wuUndoPath));
            using (
                var baseKey = RegistryKey.OpenBaseKey(
                    RegistryHive.CurrentUser,
                    RegistryView.Registry64
                )
            )
            {
                Assert.Null(baseKey.OpenSubKey(_wuPolicySubKey, writable: false));
            }

            Assert.Equal("Inativo", vm.WuPolicyStateDisplay);
            Assert.False(vm.HasWuPolicyUndo);
            Assert.Equal(InfoBarSeverity.Warning, vm.StatusSeverity);
        });

    [Fact]
    public Task RunRepairToolCommand_MutatingToolDeclinedInConfirmation_DoesNotExecute() =>
        RunInStaThreadAsync(async () =>
        {
            var repairHarness = CreateRepairHarness();
            var confirmCalls = new List<(string Title, string Message, string ConfirmLabel)>();
            var snackbar = new FakeSnackbarService();

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                repairHarness.CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
                new FakeWingetHarness().CreateService(),
                snackbar,
                confirmActionAsync: (title, message, confirmLabel, _) =>
                {
                    confirmCalls.Add((title, message, confirmLabel));
                    return Task.FromResult(false);
                }
            );

            await vm.OnNavigatedToAsync();
            var mutatingTool = Assert.Single(
                vm.RepairTools,
                t => t.Operation == WindowsRepairOperation.RestoreSystemImageAndSfc
            );
            Assert.False(mutatingTool.IsReadOnly);

            await vm.RunRepairToolCommand.ExecuteAsync(mutatingTool);

            var confirm = Assert.Single(confirmCalls);
            Assert.Equal(mutatingTool.Title, confirm.Title);
            Assert.Equal(mutatingTool.WarningSummary, confirm.Message);
            Assert.Equal("Executar", confirm.ConfirmLabel);
            Assert.Empty(repairHarness.ExecutedCommands);
            Assert.False(vm.HasLiveLog);
            Assert.Empty(snackbar.Shown);
        });

    [Fact]
    public Task RunRepairToolCommand_ReadOnlyTool_ExecutesWithoutConfirmationAndStreamsLogs() =>
        RunInStaThreadAsync(async () =>
        {
            var confirmCalled = false;
            var repairHarness = CreateRepairHarness();
            repairHarness.CommandHandler = (fileName, args, progress, _) =>
            {
                progress?.Report($"STEP:{fileName}:{string.Join(' ', args)}");
                return Task.FromResult(0);
            };
            var snackbar = new FakeSnackbarService();

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                repairHarness.CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
                new FakeWingetHarness().CreateService(),
                snackbar,
                confirmActionAsync: (_, _, _, _) =>
                {
                    confirmCalled = true;
                    return Task.FromResult(true);
                }
            );

            await vm.OnNavigatedToAsync();
            var readOnlyTool = Assert.Single(
                vm.RepairTools,
                t => t.Operation == WindowsRepairOperation.CheckHealthReadOnly
            );
            Assert.True(readOnlyTool.IsReadOnly);

            await vm.RunRepairToolCommand.ExecuteAsync(readOnlyTool);

            Assert.False(confirmCalled);
            Assert.Equal(2, repairHarness.ExecutedCommands.Count);
            Assert.True(vm.HasLiveLog);
            Assert.Contains("STEP:dism.exe:", vm.LiveLogText, StringComparison.Ordinal);
            Assert.Contains("/CheckHealth", vm.LiveLogText, StringComparison.Ordinal);
            Assert.Contains("/ScanHealth", vm.LiveLogText, StringComparison.Ordinal);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);
        });

    [Fact]
    public async Task SelectedCatalogCategory_FiltersCuratedWingetApps()
    {
        var wingetService = new FakeWingetHarness().CreateService();
        using var vm = CreateViewModel(
            new FakePowerEnvironment(isLaptop: false).CreateService(),
            CreateRepairHarness().CreateService(),
            CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
            wingetService,
            new FakeSnackbarService()
        );

        await vm.OnNavigatedToAsync();
        Assert.Equal(19, vm.FilteredCatalogApps.Count);

        vm.SelectedCatalogCategory = "Browsers";
        Assert.NotEmpty(vm.FilteredCatalogApps);
        Assert.All(vm.FilteredCatalogApps, app => Assert.Equal("Browsers", app.Category));
        Assert.Equal(
            wingetService.Catalog.Count(a => a.Category == "Browsers"),
            vm.FilteredCatalogApps.Count
        );

        vm.SelectedCatalogCategory = "Runtimes";
        Assert.NotEmpty(vm.FilteredCatalogApps);
        Assert.All(vm.FilteredCatalogApps, app => Assert.Equal("Runtimes", app.Category));

        vm.SelectedCatalogCategory = "Todos";
        Assert.Equal(19, vm.FilteredCatalogApps.Count);
    }

    [Fact]
    public Task ScanAndUpgradeWingetCommands_PopulateAndUpdateAvailableUpgrades() =>
        RunInStaThreadAsync(async () =>
        {
            const string upgradeOutput = """
                Name        Id             Version   Available  Source
                ------------------------------------------------------
                7-Zip       7zip.7zip      24.08     24.09      winget
                VLC player  VideoLAN.VLC   3.0.20    3.0.21     winget
                """;

            var wingetHarness = new FakeWingetHarness
            {
                UpgradeListStdOut = upgradeOutput,
                PackageHandler = (args, progress, _) =>
                {
                    progress?.Report($"Winget running: {string.Join(' ', args)}");
                    return Task.FromResult((true, 0, "Successfully installed", string.Empty, (string?)null));
                },
            };
            var snackbar = new FakeSnackbarService();

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                CreateRepairHarness().CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
                wingetHarness.CreateService(),
                snackbar
            );

            await vm.OnNavigatedToAsync();
            Assert.False(vm.HasAvailableUpgrades);

            await vm.ScanWingetUpgradesCommand.ExecuteAsync(null);

            Assert.True(vm.HasAvailableUpgrades);
            Assert.Equal(2, vm.AvailableUpgrades.Count);
            Assert.Contains("2", vm.UpgradesSummary, StringComparison.Ordinal);

            var firstUpgrade = vm.AvailableUpgrades[0];
            Assert.Equal("7zip.7zip", firstUpgrade.PackageId);

            await vm.UpgradeWingetAppCommand.ExecuteAsync(firstUpgrade);

            var remaining = Assert.Single(vm.AvailableUpgrades);
            Assert.Equal("VideoLAN.VLC", remaining.PackageId);
            Assert.True(vm.HasAvailableUpgrades);
            Assert.Contains("1", vm.UpgradesSummary, StringComparison.Ordinal);
            Assert.True(vm.HasLiveLog);
            Assert.Contains("7zip.7zip", vm.LiveLogText, StringComparison.Ordinal);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);
        });

    [Fact]
    public void AddServiceGraph_RegistersMaintenancePageAndResolvesAllPhase4Singletons()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddOptimizerApplication(configuration);

        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(SudPowerPlanService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(WindowsRepairService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(WindowsUpdatePolicyService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(WingetCatalogService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(MaintenancePageViewModel)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(MaintenancePage) && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.NotNull(
            typeof(MaintenancePage).GetConstructor([typeof(MaintenancePageViewModel)])
        );

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        Assert.NotNull(provider.GetRequiredService<SudPowerPlanService>());
        Assert.NotNull(provider.GetRequiredService<WindowsRepairService>());
        Assert.NotNull(provider.GetRequiredService<WindowsUpdatePolicyService>());
        Assert.NotNull(provider.GetRequiredService<WingetCatalogService>());
        Assert.NotNull(provider.GetRequiredService<MaintenancePageViewModel>());
    }

    [Fact]
    public Task RunRepairToolCommand_DisposeMidFlight_CancelsCleanlyWithoutObjectDisposedException() =>
        RunInStaThreadAsync(async () =>
        {
            var confirmStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var releaseConfirm = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var repairHarness = CreateRepairHarness();
            var snackbar = new FakeSnackbarService();

            var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                repairHarness.CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
                new FakeWingetHarness().CreateService(),
                snackbar,
                confirmActionAsync: async (_, _, _, _) =>
                {
                    confirmStarted.TrySetResult();
                    await releaseConfirm.Task;
                    return true;
                }
            );

            await vm.OnNavigatedToAsync();
            var mutatingTool = Assert.Single(
                vm.RepairTools,
                t => t.Operation == WindowsRepairOperation.RestoreSystemImageAndSfc
            );

            var runTask = vm.RunRepairToolCommand.ExecuteAsync(mutatingTool);
            await confirmStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken
            );

            vm.Dispose();
            releaseConfirm.TrySetResult();

            var exception = await Record.ExceptionAsync(() =>
                runTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)
            );

            Assert.Null(exception);
            Assert.False(vm.IsBusy);
            Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
            Assert.Contains("cancelad", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("disposed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "ObjectDisposed",
                vm.StatusMessage,
                StringComparison.OrdinalIgnoreCase
            );
            Assert.Empty(repairHarness.ExecutedCommands);
        });

    [Fact]
    public Task LiveLog_CapsAt400LinesAndClearLogResetsLiveLogText() =>
        RunInStaThreadAsync(async () =>
        {
            var repairHarness = CreateRepairHarness();
            repairHarness.CommandHandler = (_, args, progress, _) =>
            {
                if (args.Contains("/CheckHealth"))
                {
                    for (var i = 1; i <= 450; i++)
                    {
                        progress?.Report($"LINE-{i:D3}");
                    }
                }

                return Task.FromResult(0);
            };

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                repairHarness.CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro"),
                new FakeWingetHarness().CreateService(),
                new FakeSnackbarService()
            );

            await vm.OnNavigatedToAsync();
            var readOnlyTool = Assert.Single(
                vm.RepairTools,
                t => t.Operation == WindowsRepairOperation.CheckHealthReadOnly
            );

            await vm.RunRepairToolCommand.ExecuteAsync(readOnlyTool);

            Assert.True(vm.HasLiveLog);
            var lines = vm.LiveLogText.Split(
                Environment.NewLine,
                StringSplitOptions.RemoveEmptyEntries
            );
            Assert.Equal(400, lines.Length);
            Assert.DoesNotContain("LINE-001", lines);
            Assert.Contains("LINE-450", lines);

            vm.ClearLogCommand.Execute(null);

            Assert.Equal(string.Empty, vm.LiveLogText);
            Assert.False(vm.HasLiveLog);
        });

    [Fact]
    public async Task InitializeOnceAsync_AwaitsEnsureSystemInfoBeforeProbingStatus()
    {
        var events = new List<string>();
        var currentEdition = WindowsEdition.Unknown;
        var currentEditionDisplay = "Desconhecido";
        var isLaptop = false;
        var ensureCompleted = false;

        var powerEnv = new FakePowerEnvironment(
            () =>
            {
                events.Add($"power-probe:ensure={ensureCompleted}");
                return isLaptop;
            }
        );
        var wuService = new WindowsUpdatePolicyService(
            () =>
            {
                events.Add($"wu-probe:ensure={ensureCompleted}");
                return currentEdition;
            },
            () => currentEditionDisplay,
            RegistryHive.CurrentUser,
            _wuPolicySubKey,
            NullLogger<WindowsUpdatePolicyService>.Instance
        );

        using var vm = CreateViewModel(
            powerEnv.CreateService(),
            CreateRepairHarness().CreateService(),
            wuService,
            new FakeWingetHarness().CreateService(),
            new FakeSnackbarService(),
            ensureSystemInfoAsync: async _ =>
            {
                events.Add("ensure-start");
                await Task.Yield();
                currentEdition = WindowsEdition.Pro;
                currentEditionDisplay = "Windows Pro (Professional)";
                isLaptop = true;
                ensureCompleted = true;
                events.Add("ensure-end");
            }
        );

        await vm.OnNavigatedToAsync();

        Assert.True(ensureCompleted);
        Assert.True(vm.IsWuEditionSupported);
        Assert.Equal("Windows Pro (Professional)", vm.WindowsEditionDisplay);
        Assert.True(vm.IsLaptopProfile);
        Assert.Equal("Portátil (AC Máx / DC Poupança)", vm.PowerPlanModeBadge);
        Assert.Equal("ensure-start", events[0]);
        Assert.Equal("ensure-end", events[1]);
        Assert.Contains(events, e => e == "power-probe:ensure=True");
        Assert.Contains(events, e => e == "wu-probe:ensure=True");
        Assert.DoesNotContain(events, e => e.EndsWith("ensure=False", StringComparison.Ordinal));
    }

    [Fact]
    public Task ApplySudPowerPlanCommand_BeforeInitialRefresh_AwaitsEnsureSystemInfoBeforeApplying() =>
        RunInStaThreadAsync(async () =>
        {
            var isLaptop = false;
            var powerEnv = new FakePowerEnvironment(() => isLaptop);

            using var vm = CreateViewModel(
                powerEnv.CreateService(),
                CreateRepairHarness().CreateService(),
                CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro (Professional)"),
                new FakeWingetHarness().CreateService(),
                new FakeSnackbarService(),
                ensureSystemInfoAsync: async _ =>
                {
                    await Task.Yield();
                    isLaptop = true;
                }
            );

            await vm.ApplySudPowerPlanCommand.ExecuteAsync(null);

            Assert.True(vm.IsSudPowerPlanActive);
            Assert.True(vm.IsLaptopProfile);
            Assert.Equal("Portátil (AC Máx / DC Poupança)", vm.PowerPlanModeBadge);

            var status = powerEnv.CreateService().GetStatus(_powerUndoPath);
            Assert.Equal(0u, status.PcieAspmAc);
            Assert.Equal(1u, status.PcieAspmDc);
            Assert.Equal(0u, status.UsbSuspendAc);
            Assert.Equal(1u, status.UsbSuspendDc);
        });

    [Fact]
    public async Task InitializeOnceAsync_WhenEnsureSystemInfoThrows_StillLoadsRepairAndWinget()
    {
        using var vm = CreateViewModel(
            new FakePowerEnvironment(isLaptop: false).CreateService(),
            CreateRepairHarness().CreateService(),
            CreateWuPolicyService(WindowsEdition.Pro, "Windows Pro (Professional)"),
            new FakeWingetHarness().CreateService(),
            new FakeSnackbarService(),
            ensureSystemInfoAsync: _ => Task.FromException(new InvalidOperationException("WMI failure"))
        );

        await vm.OnNavigatedToAsync();

        Assert.Equal(4, vm.RepairTools.Count);
        Assert.True(vm.IsWingetAvailable);
        Assert.Equal("v1.9.25200", vm.WingetVersionDisplay);
        Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
        Assert.Equal("Estado de manutenção atualizado.", vm.StatusMessage);
    }

    [Fact]
    public Task InitializeOnceAsync_WhenEnsureSystemInfoCancelled_SkipsProbesAndAwaitsWingetBeforeExit() =>
        RunInStaThreadAsync(async () =>
        {
            var powerProbed = false;
            var wuProbed = false;
            var wingetStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var wingetFinished = false;
            var ensureStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            var powerService = new SudPowerPlanService(
                getActiveSchemeId: () =>
                {
                    powerProbed = true;
                    return SudPowerPlanService.BalancedGuid;
                },
                listSchemes: () => [(SudPowerPlanService.BalancedGuid, "Balanced")],
                schemeExists: id => id == SudPowerPlanService.BalancedGuid,
                getSettingValue: (_, _, _, _) => null,
                setSetting: (_, _, _, _, _) => OpResult.Success(),
                setActiveScheme: _ => OpResult.Success(),
                deleteScheme: _ => OpResult.Success(),
                duplicateAndRenameScheme: (_, _, _, _) =>
                    Task.FromResult<(bool, Guid?, string?)>((false, null, "unused")),
                isLaptop: () => false,
                logger: NullLogger<SudPowerPlanService>.Instance
            );
            var wuService = new WindowsUpdatePolicyService(
                () =>
                {
                    wuProbed = true;
                    return WindowsEdition.Pro;
                },
                () => "Windows Pro (Professional)",
                RegistryHive.CurrentUser,
                _wuPolicySubKey,
                NullLogger<WindowsUpdatePolicyService>.Instance
            );
            var wingetService = new WingetCatalogService(
                async (_, _, ct) =>
                {
                    wingetStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        await Task.Delay(50, CancellationToken.None);
                        wingetFinished = true;
                        throw;
                    }

                    return (true, 0, "v1.9.25200", string.Empty, null);
                },
                NullLogger<WingetCatalogService>.Instance
            );

            using var vm = CreateViewModel(
                powerService,
                CreateRepairHarness().CreateService(),
                wuService,
                wingetService,
                new FakeSnackbarService(),
                ensureSystemInfoAsync: async ct =>
                {
                    ensureStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
            );

            var navTask = vm.OnNavigatedToAsync();
            await Task.WhenAll(ensureStarted.Task, wingetStarted.Task)
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            vm.OnNavigatedFrom();
            await navTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.True(wingetFinished);
            Assert.False(powerProbed);
            Assert.False(wuProbed);
            Assert.False(vm.IsRefreshing);
            Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
        });

    [Fact]
    public Task ApplyWuSecurityOnlyCommand_BeforeInitialRefresh_AwaitsEnsureSystemInfoBeforeProbingAndApplying() =>
        RunInStaThreadAsync(async () =>
        {
            var events = new List<string>();
            var ensureCompleted = false;
            var currentEdition = WindowsEdition.Unknown;
            var currentEditionDisplay = "Desconhecido";
            var snackbar = new FakeSnackbarService();
            var wuService = new WindowsUpdatePolicyService(
                () =>
                {
                    events.Add($"wu-probe:ensure={ensureCompleted}");
                    return currentEdition;
                },
                () => currentEditionDisplay,
                RegistryHive.CurrentUser,
                _wuPolicySubKey,
                NullLogger<WindowsUpdatePolicyService>.Instance
            );

            using var vm = CreateViewModel(
                new FakePowerEnvironment(isLaptop: false).CreateService(),
                CreateRepairHarness().CreateService(),
                wuService,
                new FakeWingetHarness().CreateService(),
                snackbar,
                ensureSystemInfoAsync: async _ =>
                {
                    events.Add("ensure-start");
                    await Task.Yield();
                    currentEdition = WindowsEdition.Pro;
                    currentEditionDisplay = "Windows Pro (Professional)";
                    ensureCompleted = true;
                    events.Add("ensure-end");
                }
            );

            await vm.ApplyWuSecurityOnlyCommand.ExecuteAsync(null);

            Assert.True(ensureCompleted);
            Assert.True(vm.IsWuEditionSupported);
            Assert.Equal("Windows Pro (Professional)", vm.WindowsEditionDisplay);
            Assert.Equal("ensure-start", events[0]);
            Assert.Equal("ensure-end", events[1]);
            Assert.DoesNotContain("wu-probe:ensure=False", events);
            Assert.True(
                events.Count(e => e == "wu-probe:ensure=True") >= 2,
                $"Expected re-probe and apply edition check after ensureSystemInfoAsync, saw: {string.Join(", ", events)}"
            );
            Assert.DoesNotContain(snackbar.Shown, s => s.Title == "Edição Não Suportada");
        });

    private MaintenancePageViewModel CreateViewModel(
        SudPowerPlanService powerPlanService,
        WindowsRepairService repairService,
        WindowsUpdatePolicyService wuPolicyService,
        WingetCatalogService wingetService,
        ISnackbarService snackbar,
        Func<string, string, string, CancellationToken, Task<bool>>? confirmActionAsync = null,
        Func<CancellationToken, Task>? ensureSystemInfoAsync = null
    ) =>
        new(
            powerPlanService,
            repairService,
            wuPolicyService,
            wingetService,
            snackbar,
            NullLogger<MaintenancePageViewModel>.Instance,
            confirmActionAsync ?? ((_, _, _, _) => Task.FromResult(false)),
            _powerUndoPath,
            _wuUndoPath,
            ensureSystemInfoAsync
        );

    private WindowsUpdatePolicyService CreateWuPolicyService(
        WindowsEdition edition,
        string editionDisplay
    ) =>
        new(
            () => edition,
            () => editionDisplay,
            RegistryHive.CurrentUser,
            _wuPolicySubKey,
            NullLogger<WindowsUpdatePolicyService>.Instance
        );

    private static FakeRepairHarness CreateRepairHarness() => new();

    private static Task RunInStaThreadAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(dispatcher)
            );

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
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });

            Dispatcher.Run();
        });

        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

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

    private sealed class FakePowerEnvironment(Func<bool> isLaptop)
    {
        public FakePowerEnvironment(bool isLaptop)
            : this(() => isLaptop) { }

        private readonly Dictionary<Guid, string> _schemes = new()
        {
            [SudPowerPlanService.BalancedGuid] = "Balanced",
            [SudPowerPlanService.HighPerformanceGuid] = "High performance",
        };
        private readonly Dictionary<(Guid Scheme, Guid Subgroup, Guid Setting), (uint Ac, uint Dc)> _settings =
            new();

        public Guid? ActiveSchemeId { get; private set; } = SudPowerPlanService.BalancedGuid;

        public SudPowerPlanService CreateService() =>
            new(
                getActiveSchemeId: () => ActiveSchemeId,
                listSchemes: () => _schemes.Select(kvp => (kvp.Key, kvp.Value)).ToList(),
                schemeExists: id => _schemes.ContainsKey(id),
                getSettingValue: (scheme, subgroup, setting, source) =>
                    _settings.TryGetValue((scheme, subgroup, setting), out var pair)
                        ? source == PowerSource.Ac
                            ? pair.Ac
                            : pair.Dc
                        : null,
                setSetting: (scheme, subgroup, setting, ac, dc) =>
                {
                    _settings.TryGetValue((scheme, subgroup, setting), out var current);
                    _settings[(scheme, subgroup, setting)] = (ac ?? current.Ac, dc ?? current.Dc);
                    return OpResult.Success();
                },
                setActiveScheme: id =>
                {
                    if (!_schemes.ContainsKey(id))
                        return OpResult.Fail("Missing scheme");
                    ActiveSchemeId = id;
                    return OpResult.Success();
                },
                deleteScheme: id =>
                {
                    _schemes.Remove(id);
                    return OpResult.Success();
                },
                duplicateAndRenameScheme: (_, name, _, _) =>
                {
                    var newId = Guid.NewGuid();
                    _schemes[newId] = name;
                    return Task.FromResult<(bool Succeeded, Guid? NewSchemeId, string? Error)>(
                        (true, newId, null)
                    );
                },
                isLaptop: isLaptop,
                logger: NullLogger<SudPowerPlanService>.Instance
            );
    }

    private sealed class FakeRepairHarness
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> ExecutedCommands { get; } =
            [];

        public Func<string, IReadOnlyList<string>, IProgress<string>?, CancellationToken, Task<int>> CommandHandler { get; set; } =
            (_, _, _, _) => Task.FromResult(0);

        public WindowsRepairService CreateService() =>
            new(
                runCommandAsync: (fileName, args, progress, ct) =>
                {
                    ExecutedCommands.Add((fileName, [.. args]));
                    return CommandHandler(fileName, args, progress, ct);
                },
                stopServiceAsync: (_, _) =>
                    Task.FromResult<(bool Succeeded, bool WasRunning, string? Error)>(
                        (true, false, null)
                    ),
                startServiceAsync: (_, _) =>
                    Task.FromResult<(bool Succeeded, string? Error)>((true, null)),
                renameDirectory: (_, _) => (true, null),
                utcNow: () => new DateTimeOffset(2026, 12, 21, 11, 0, 0, TimeSpan.Zero),
                windowsRootDirectory: @"C:\FakeWindows",
                logger: NullLogger<WindowsRepairService>.Instance
            );
    }

    private sealed class FakeWingetHarness
    {
        public string VersionStdOut { get; set; } = "v1.9.25200";
        public string UpgradeListStdOut { get; set; } = string.Empty;

        public Func<
            IReadOnlyList<string>,
            IProgress<string>?,
            CancellationToken,
            Task<(bool Started, int ExitCode, string StdOut, string StdErr, string? StartError)>
        >? PackageHandler { get; set; }

        public WingetCatalogService CreateService() =>
            new(
                runWingetAsync: (args, progress, ct) =>
                {
                    if (args.Count > 0 && args[0] == "--version")
                    {
                        return Task.FromResult<(
                            bool Started,
                            int ExitCode,
                            string StdOut,
                            string StdErr,
                            string? StartError
                        )>((true, 0, VersionStdOut, string.Empty, null));
                    }

                    if (args.Count > 0 && args[0] == "upgrade" && !args.Contains("--id"))
                    {
                        return Task.FromResult<(
                            bool Started,
                            int ExitCode,
                            string StdOut,
                            string StdErr,
                            string? StartError
                        )>((true, 0, UpgradeListStdOut, string.Empty, null));
                    }

                    return PackageHandler is not null
                        ? PackageHandler(args, progress, ct)
                        : Task.FromResult<(
                            bool Started,
                            int ExitCode,
                            string StdOut,
                            string StdErr,
                            string? StartError
                        )>((true, 0, "Done", string.Empty, null));
                },
                logger: NullLogger<WingetCatalogService>.Instance
            );
    }
}
