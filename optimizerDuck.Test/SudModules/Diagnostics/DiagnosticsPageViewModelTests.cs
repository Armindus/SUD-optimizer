using System.Reflection;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.Common.Extensions;
using optimizerDuck.Domain.Optimizations.Categories;
using optimizerDuck.Services.Optimization;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.SudModules.Diagnostics.ViewModels;
using optimizerDuck.SudModules.Diagnostics.Views;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Views;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Views;
using optimizerDuck.UI.Pages;
using optimizerDuck.UI.ViewModels.Optimizer;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Diagnostics;

public sealed class DiagnosticsPageViewModelTests : IDisposable
{
    private readonly string _tempRoot;

    public DiagnosticsPageViewModelTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"sud-diagnostics-vm-tests-{Guid.NewGuid():N}"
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
    public async Task RunScanCommand_FirstScanSetsBefore_SecondScanComputesBeforeAfterDelta()
    {
        var callCount = 0;
        var beforeSnapshot = CreateDegradedSnapshot(
            capturedAt: new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero)
        );
        var afterSnapshot = CreateHealthySnapshot(
            capturedAt: new DateTimeOffset(2026, 12, 19, 10, 20, 0, TimeSpan.Zero)
        );
        var snackbar = new FakeSnackbarService();
        var navigation = new FakeNavigationService();

        using var vm = CreateViewModel(
            snackbar,
            navigation,
            scanProvider: _ =>
                Task.FromResult(Interlocked.Increment(ref callCount) == 1 ? beforeSnapshot : afterSnapshot)
        );

        await vm.RunScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasSession);
        Assert.False(vm.HasComparison);
        Assert.NotNull(vm.CurrentSession);
        Assert.Null(vm.CurrentSession!.After);
        Assert.Null(vm.AfterScore);
        Assert.Equal(vm.BeforeScore, vm.ActiveScore);
        Assert.Equal(0, vm.ScoreDelta);
        Assert.Equal(5, vm.Pillars.Count);
        Assert.True(vm.HasFindings);
        Assert.False(vm.HasMetricDeltas);
        Assert.Contains(beforeSnapshot.MachineName, vm.SessionHeaderSummary, StringComparison.Ordinal);

        await vm.RunScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasComparison);
        Assert.NotNull(vm.CurrentSession!.After);
        Assert.NotNull(vm.AfterScore);
        Assert.True(vm.AfterScore!.Value > vm.BeforeScore);
        Assert.Equal(vm.AfterScore.Value - vm.BeforeScore, vm.ScoreDelta);
        Assert.StartsWith("+", vm.ScoreDeltaDisplay, StringComparison.Ordinal);
        Assert.EndsWith(" pts", vm.ScoreDeltaDisplay, StringComparison.Ordinal);
        Assert.Equal(HealthTrafficLight.Green, vm.ActiveTrafficLight);
        Assert.Equal("Excelente", vm.TrafficLightLabel);
        Assert.True(vm.HasMetricDeltas);
        Assert.Contains(vm.MetricDeltas, d => d.Improved);
        Assert.False(vm.HasFindings);
        Assert.Contains("Depois:", vm.SessionHeaderSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartNewSessionCommand_ResetsBaselineToFreshScan()
    {
        var scanIndex = 0;
        var snapshots = new[]
        {
            CreateDegradedSnapshot(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero)),
            CreateHealthySnapshot(new DateTimeOffset(2026, 12, 19, 10, 15, 0, TimeSpan.Zero)),
            CreateHealthySnapshot(new DateTimeOffset(2026, 12, 19, 11, 0, 0, TimeSpan.Zero)),
        };

        using var vm = CreateViewModel(
            new FakeSnackbarService(),
            new FakeNavigationService(),
            scanProvider: _ => Task.FromResult(snapshots[scanIndex++])
        );

        await vm.RunScanCommand.ExecuteAsync(null);
        await vm.RunScanCommand.ExecuteAsync(null);
        var previousSessionId = vm.CurrentSession!.SessionId;
        Assert.True(vm.HasComparison);

        await vm.StartNewSessionCommand.ExecuteAsync(null);

        Assert.True(vm.HasSession);
        Assert.False(vm.HasComparison);
        Assert.NotNull(vm.CurrentSession);
        Assert.NotEqual(previousSessionId, vm.CurrentSession!.SessionId);
        Assert.Null(vm.CurrentSession.After);
        Assert.Null(vm.AfterScore);
        Assert.Equal(100, vm.BeforeScore);
        Assert.Equal(100, vm.ActiveScore);
        Assert.Equal(0, vm.ScoreDelta);
        Assert.False(vm.HasMetricDeltas);
    }

    [Fact]
    public Task ExportReportCommand_WritesHtmlAndMarkdownToTempFolder() =>
        RunInStaThreadAsync(async () =>
        {
            var exportDir = Path.Combine(_tempRoot, "reports");
            var openedPaths = new List<string>();
            var snackbar = new FakeSnackbarService();
            var snapshot = CreateHealthySnapshot(
                new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero)
            );
            string? selectedDir = null;

            using var vm = CreateViewModel(
                snackbar,
                new FakeNavigationService(),
                scanProvider: _ => Task.FromResult(snapshot),
                selectExportDirectory: () => selectedDir,
                openPathAction: path => openedPaths.Add(path)
            );

            await vm.RunScanCommand.ExecuteAsync(null);

            // User cancels folder dialog -> silent no-op without error snackbar.
            await vm.ExportReportCommand.ExecuteAsync(null);
            Assert.False(vm.HasLastExportedReport);
            Assert.Empty(snackbar.Shown);

            selectedDir = exportDir;
            await vm.ExportReportCommand.ExecuteAsync(null);

            Assert.True(vm.HasLastExportedReport);
            Assert.NotNull(vm.LastExportedHtmlPath);
            Assert.True(File.Exists(vm.LastExportedHtmlPath));

            var mdFiles = Directory.GetFiles(exportDir, "*.md");
            var htmlFiles = Directory.GetFiles(exportDir, "*.html");
            Assert.Single(htmlFiles);
            Assert.Single(mdFiles);
            Assert.Equal(Path.GetFullPath(htmlFiles[0]), Path.GetFullPath(vm.LastExportedHtmlPath!));
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);

            vm.OpenLastReportCommand.Execute(null);
            var opened = Assert.Single(openedPaths);
            Assert.Equal(vm.LastExportedHtmlPath, opened);
        });

    [Fact]
    public Task DisableAndRevertCpuHogCommands_UpdateRadarListAndShowSnackbar() =>
        RunInStaThreadAsync(async () =>
        {
            var serviceExists = true;
            var serviceActive = true;
            var serviceStartup = "Automatic";
            var radarService = new CpuHogRadarService(
                readServiceState: name =>
                    string.Equals(name, "ESRV_SVC_QUEENCREEK", StringComparison.OrdinalIgnoreCase)
                        ? (serviceExists, serviceActive, serviceStartup)
                        : (false, false, null),
                setServiceState: (_, targetState, _) =>
                {
                    if (string.Equals(targetState, "Disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        serviceActive = false;
                        serviceStartup = "Disabled";
                    }
                    else
                    {
                        serviceActive = true;
                        serviceStartup = targetState;
                    }

                    return Task.FromResult<(bool Succeeded, string? Error)>((true, null));
                },
                readTaskState: _ => (false, false),
                setTaskEnabled: (_, _, _) =>
                    Task.FromResult<(bool Succeeded, string? Error)>((true, null)),
                readInstalledAppNames: () => []
            );

            var snackbar = new FakeSnackbarService();
            var snapshot = CreateHealthySnapshot(
                new DateTimeOffset(2026, 12, 19, 13, 0, 0, TimeSpan.Zero)
            );

            using var vm = CreateViewModel(
                snackbar,
                new FakeNavigationService(),
                scanProvider: _ => Task.FromResult(snapshot),
                cpuHogRadarService: radarService
            );

            await vm.RunScanCommand.ExecuteAsync(null);

            var activeItem = Assert.Single(vm.CpuHogs);
            Assert.True(vm.HasCpuHogs);
            Assert.True(activeItem.IsActive);
            Assert.False(activeItem.HasUndoBaseline);

            await vm.DisableCpuHogCommand.ExecuteAsync(activeItem);

            var disabledItem = Assert.Single(vm.CpuHogs);
            Assert.False(disabledItem.IsActive);
            Assert.True(disabledItem.HasUndoBaseline);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Success);

            await vm.RevertCpuHogCommand.ExecuteAsync(disabledItem);

            var revertedItem = Assert.Single(vm.CpuHogs);
            Assert.True(revertedItem.IsActive);
            Assert.False(revertedItem.HasUndoBaseline);
            Assert.Contains(snackbar.Shown, s => s.Appearance == ControlAppearance.Info);
        });

    [Fact]
    public void NavigateToFindingCommand_MapsTargetsToExpectedPages()
    {
        var navigation = new FakeNavigationService();
        var radarScrollRequested = false;

        using var vm = CreateViewModel(new FakeSnackbarService(), navigation);
        vm.BringCpuRadarIntoViewRequested += (_, _) => radarScrollRequested = true;

        vm.NavigateToFindingCommand.Execute(CreateFinding(DiagnosticActionTarget.NvidiaPage));
        vm.NavigateToFindingCommand.Execute(CreateFinding(DiagnosticActionTarget.NetworkPage));
        vm.NavigateToFindingCommand.Execute(CreateFinding(DiagnosticActionTarget.DiskCleanupPage));
        vm.NavigateToFindingCommand.Execute(CreateFinding(DiagnosticActionTarget.OptimizePage));
        vm.NavigateToFindingCommand.Execute(
            CreateFinding(DiagnosticActionTarget.DiagnosticsCpuRadar)
        );
        vm.NavigateToFindingCommand.Execute(CreateFinding(DiagnosticActionTarget.None));

        Assert.Equal(
            [
                typeof(NvidiaPage),
                typeof(NetworkPage),
                typeof(DiskCleanupPage),
                typeof(OptimizePage),
            ],
            navigation.NavigatedPageTypes
        );
        Assert.True(radarScrollRequested);
        Assert.Contains("Radar", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnNavigatedToAsync_WhenInitialAutoScanCancelled_ResetsStatusAndRetriesOnNextNavigation()
    {
        var callCount = 0;
        var firstScanStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var snackbar = new FakeSnackbarService();
        var healthySnapshot = CreateHealthySnapshot(
            new DateTimeOffset(2026, 12, 19, 14, 0, 0, TimeSpan.Zero)
        );

        using var vm = CreateViewModel(
            snackbar,
            new FakeNavigationService(),
            scanProvider: async ct =>
            {
                var attempt = Interlocked.Increment(ref callCount);
                if (attempt == 1)
                {
                    firstScanStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }

                return healthySnapshot;
            }
        );

        var firstNavTask = vm.OnNavigatedToAsync();
        await firstScanStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken
        );

        vm.OnNavigatedFrom();
        await firstNavTask.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken
        );

        Assert.False(vm.IsScanning);
        Assert.False(vm.HasSession);
        Assert.DoesNotContain("A analisar", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(InfoBarSeverity.Informational, vm.StatusSeverity);
        Assert.Empty(snackbar.Shown);
        Assert.Equal(1, callCount);

        await vm.OnNavigatedToAsync()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(2, callCount);
        Assert.False(vm.IsScanning);
        Assert.True(vm.HasSession);
        Assert.Equal(healthySnapshot.MachineName, vm.CurrentSession!.Before.MachineName);

        // Navigating back again once a session exists must not re-run the initial auto-scan.
        await vm.OnNavigatedToAsync()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, callCount);
    }

    [Fact]
    public async Task AddServiceGraph_RegistersDiagnosticsPageAndResolvesViewModelAndServices()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddOptimizerApplication(configuration);

        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(VisualAppShieldService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(CpuHogRadarService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(SystemHealthScannerService)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(DiagnosticReportExporter)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d =>
                d.ServiceType == typeof(DiagnosticsPageViewModel)
                && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.Contains(
            services,
            d => d.ServiceType == typeof(DiagnosticsPage) && d.Lifetime == ServiceLifetime.Singleton
        );
        Assert.NotNull(typeof(DiagnosticsPage).GetConstructor([typeof(DiagnosticsPageViewModel)]));

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        var visualShield = provider.GetRequiredService<VisualAppShieldService>();
        Assert.NotNull(provider.GetRequiredService<CpuHogRadarService>());
        Assert.NotNull(provider.GetRequiredService<SystemHealthScannerService>());
        Assert.NotNull(provider.GetRequiredService<DiagnosticReportExporter>());
        Assert.NotNull(provider.GetRequiredService<DiagnosticsPageViewModel>());

        // Verify Task 1 carryover: OptimizationPageRegistryExtensions.CreateViewModel injects VisualAppShieldService.
        var registry = provider.GetRequiredService<OptimizationRegistry>();
        await registry.EnsurePreloadedAsync();
        var createVmMethod = typeof(OptimizationPageRegistryExtensions).GetMethod(
            "CreateViewModel",
            BindingFlags.NonPublic | BindingFlags.Static
        );
        Assert.NotNull(createVmMethod);
        var categoryVm = Assert.IsType<OptimizationCategoryViewModel>(
            createVmMethod!.Invoke(null, [provider, typeof(AI)])
        );
        var shieldField = typeof(OptimizationCategoryViewModel).GetField(
            "_visualAppShield",
            BindingFlags.NonPublic | BindingFlags.Instance
        );
        Assert.NotNull(shieldField);
        Assert.Same(visualShield, shieldField!.GetValue(categoryVm));
    }

    private DiagnosticsPageViewModel CreateViewModel(
        ISnackbarService snackbar,
        INavigationService navigation,
        Func<CancellationToken, Task<DiagnosticSnapshot>>? scanProvider = null,
        CpuHogRadarService? cpuHogRadarService = null,
        Func<string?>? selectExportDirectory = null,
        Action<string>? openPathAction = null
    )
    {
        var radar =
            cpuHogRadarService
            ?? new CpuHogRadarService(
                readServiceState: _ => (false, false, null),
                setServiceState: (_, _, _) =>
                    Task.FromResult<(bool Succeeded, string? Error)>((true, null)),
                readTaskState: _ => (false, false),
                setTaskEnabled: (_, _, _) =>
                    Task.FromResult<(bool Succeeded, string? Error)>((true, null)),
                readInstalledAppNames: () => []
            );

        return new DiagnosticsPageViewModel(
            cpuHogRadarService: radar,
            reportExporter: new DiagnosticReportExporter(),
            navigationService: navigation,
            snackbarService: snackbar,
            logger: NullLogger<DiagnosticsPageViewModel>.Instance,
            scanProvider: scanProvider
                ?? (_ => Task.FromResult(CreateHealthySnapshot(DateTimeOffset.UtcNow))),
            selectExportDirectory: selectExportDirectory ?? (() => null),
            openPathAction: openPathAction ?? (_ => { }),
            sessionStorePath: Path.Combine(_tempRoot, "current-session.json"),
            cpuHogUndoStorePath: Path.Combine(_tempRoot, "sud-radar-undo.json")
        );
    }

    private static HealthFinding CreateFinding(DiagnosticActionTarget target) =>
        new(
            Id: $"test.{target}",
            Pillar: HealthPillar.SystemPower,
            Severity: FindingSeverity.Warning,
            PointsDeducted: 5,
            Title: $"Finding for {target}",
            MeasuredValue: "Measured",
            ExpectedBenefit: "Benefit",
            RecommendedAction: "Action",
            TargetPage: target
        );

    private static DiagnosticSnapshot CreateDegradedSnapshot(DateTimeOffset capturedAt) =>
        new(
            CapturedAtUtc: capturedAt,
            MachineName: "SUD-TEST-PC",
            OsDisplay: "Windows 11 Pro 24H2 (Build 26100)",
            CpuName: "Intel Core i3-12100F",
            CpuCoreCount: 4,
            RamTotalGb: 16.0,
            MotherboardName: "MSI B660M",
            PrimaryGpuName: "NVIDIA GeForce RTX 4060",
            HasNvidiaGpu: true,
            NvidiaReBarStatus: ResizableBarStatus.Inactive,
            NvidiaBar1MiB: 256,
            NvidiaPState: "P0",
            NvidiaTempC: 58.0,
            HagsEnabled: false,
            NatTopology: NatTopology.DoubleNat,
            CurrentDnsAvgMs: 145.0,
            HasWifiAdapter: true,
            IsLikelyUsbWifi: true,
            UsbSelectiveSuspendEnabled: true,
            WifiPowerSavingMode: WifiPowerSavingMode.MediumPowerSaving,
            IsVbsEnabled: true,
            ActivePowerPlanName: "Power saver",
            IsDesktop: true,
            UptimeDays: 10.0,
            AutomaticManagedPagefile: false,
            SystemDriveFreePercent: 10.0,
            LowestFixedDriveFreePercent: 10.0,
            HasMechanicalHddWithLowSpace: true,
            ShaderCacheTotalBytes: 2_147_483_648L,
            VisualApps:
            [
                new VisualAppMatch(
                    "TranslucentTB",
                    "TranslucentTB",
                    IsRunning: true,
                    IsInstalled: true,
                    "Transparência da barra de tarefas."
                ),
            ],
            ActiveCpuHogs:
            [
                new CpuHogItem(
                    "svc:ESRV_SVC_QUEENCREEK",
                    "Intel Energy Server / Telemetry",
                    CpuHogTargetKind.WindowsService,
                    "ESRV_SVC_QUEENCREEK",
                    "Telemetria Intel",
                    "Coleta contínua.",
                    IsActive: true,
                    HasUndoBaseline: false
                ),
            ],
            DuplicateApps:
            [
                new DuplicateAppGroup(
                    "Antivírus em Conflito",
                    ["Norton Security", "McAfee LiveSafe"],
                    "Mantenha apenas um antivírus."
                ),
            ]
        );

    private static DiagnosticSnapshot CreateHealthySnapshot(DateTimeOffset capturedAt) =>
        new(
            CapturedAtUtc: capturedAt,
            MachineName: "SUD-TEST-PC",
            OsDisplay: "Windows 11 Pro 24H2 (Build 26100)",
            CpuName: "Intel Core i3-12100F",
            CpuCoreCount: 4,
            RamTotalGb: 16.0,
            MotherboardName: "MSI B660M",
            PrimaryGpuName: "NVIDIA GeForce RTX 4060",
            HasNvidiaGpu: true,
            NvidiaReBarStatus: ResizableBarStatus.Active,
            NvidiaBar1MiB: 8192,
            NvidiaPState: "P8",
            NvidiaTempC: 36.0,
            HagsEnabled: true,
            NatTopology: NatTopology.DirectPublic,
            CurrentDnsAvgMs: 14.0,
            HasWifiAdapter: true,
            IsLikelyUsbWifi: true,
            UsbSelectiveSuspendEnabled: false,
            WifiPowerSavingMode: WifiPowerSavingMode.MaximumPerformance,
            IsVbsEnabled: false,
            ActivePowerPlanName: "Balanced",
            IsDesktop: true,
            UptimeDays: 0.5,
            AutomaticManagedPagefile: true,
            SystemDriveFreePercent: 52.0,
            LowestFixedDriveFreePercent: 52.0,
            HasMechanicalHddWithLowSpace: false,
            ShaderCacheTotalBytes: 120_000_000L,
            VisualApps: [],
            ActiveCpuHogs: [],
            DuplicateApps: []
        );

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

    private sealed class FakeNavigationService : INavigationService
    {
        public List<Type> NavigatedPageTypes { get; } = [];

        public INavigationView GetNavigationControl() => throw new NotSupportedException();

        public void SetNavigationControl(INavigationView navigation) { }

        public bool GoBack() => false;

        public bool Navigate(Type pageType)
        {
            NavigatedPageTypes.Add(pageType);
            return true;
        }

        public bool Navigate(Type pageType, object? dataContext)
        {
            NavigatedPageTypes.Add(pageType);
            return true;
        }

        public bool Navigate(string pageIdOrTargetTag) => false;

        public bool Navigate(string pageIdOrTargetTag, object? dataContext) => false;

        public bool NavigateWithHierarchy(Type pageType) => Navigate(pageType);

        public bool NavigateWithHierarchy(Type pageType, object? dataContext) =>
            Navigate(pageType, dataContext);
    }
}
