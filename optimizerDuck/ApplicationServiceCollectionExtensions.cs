using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using optimizerDuck.Common.Extensions;
using optimizerDuck.Common.Helpers;
using optimizerDuck.Domain.Abstractions;
using optimizerDuck.Domain.Configuration;
using optimizerDuck.Services.Configuration;
using optimizerDuck.Services.Customize;
using optimizerDuck.Services.Optimization;
using optimizerDuck.Services.Revert;
using optimizerDuck.Services.System;
using optimizerDuck.Services.System.Primitives;
using optimizerDuck.Services.UI;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.SudModules.Diagnostics.ViewModels;
using optimizerDuck.SudModules.Diagnostics.Views;
using optimizerDuck.SudModules.Maintenance.Services;
using optimizerDuck.SudModules.Maintenance.ViewModels;
using optimizerDuck.SudModules.Maintenance.Views;
using optimizerDuck.SudModules.Network.Services;
using optimizerDuck.SudModules.Network.ViewModels;
using optimizerDuck.SudModules.Network.Views;
using optimizerDuck.SudModules.Nvidia.Services;
using optimizerDuck.SudModules.Nvidia.ViewModels;
using optimizerDuck.SudModules.Nvidia.Views;
using optimizerDuck.UI.Pages;
using optimizerDuck.UI.ViewModels;
using optimizerDuck.UI.ViewModels.Dialogs;
using optimizerDuck.UI.ViewModels.Pages;
using optimizerDuck.UI.ViewModels.Windows;
using optimizerDuck.UI.Windows;
using Wpf.Ui;
using Wpf.Ui.DependencyInjection;

namespace optimizerDuck;

/// <summary>
///     Application DI registrations, separated from the hosting bootstrap in
///     <see cref="App"/> so the whole graph can be built in a test.
/// </summary>
public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the WPF shell, pages, view models, and application services.
    /// </summary>
    /// <remarks>
    ///     Every service here is a singleton: the app has a single window and a single
    ///     settings file. Per-operation state (the <c>ChangeSet</c>) is created by
    ///     <c>OptimizationService</c> for each apply, not by DI.
    /// </remarks>
    public static IServiceCollection AddOptimizerApplication(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<AppSettings>(configuration);

        // Registered explicitly so the graph is buildable without the host builder, which
        // otherwise supplies IConfiguration implicitly.
        services.AddSingleton<IConfiguration>(configuration);

        services.AddNavigationViewPageProvider();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IContentDialogService, ContentDialogService>();
        services.AddSingleton<ISnackbarService, SnackbarService>();

        services.AddSingleton<MainWindow>();
        services.AddSingleton<MainWindowViewModel>();

        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<DashboardPage>();
        services.AddSingleton<OptimizeViewModel>();
        services.AddSingleton<OptimizePage>();
        services.AddSingleton<LegacyRevertsViewModel>();
        services.AddSingleton<LegacyRevertsPage>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<SettingsPage>();
        services.AddSingleton<BloatwareViewModel>();
        services.AddSingleton<BloatwarePage>();
        services.AddSingleton<DiskCleanupViewModel>();
        services.AddSingleton<DiskCleanupPage>();
        services.AddSingleton<StartupManagerViewModel>();
        services.AddSingleton<StartupManagerPage>();
        services.AddSingleton<ScheduledTasksViewModel>();
        services.AddSingleton<ScheduledTasksPage>();

        // SUD Optimizer modular extensions (Phase 1: Network & Router)
        services.AddSingleton<DoubleNatAnalyzer>();
        services.AddSingleton<DnsBenchmarkService>();
        services.AddSingleton<WifiDiagnosticsService>();
        services.AddSingleton<LanScannerService>();
        services.AddSingleton<SpeedBufferbloatService>();
        services.AddSingleton<NetworkPageViewModel>();
        services.AddSingleton<NetworkPage>();

        // SUD Optimizer modular extensions (Phase 2: NVIDIA & GPU Pro)
        services.AddSingleton<INvApiDrsClient, NvApiDrsNativeClient>();
        services.AddSingleton<NvidiaTelemetryService>();
        services.AddSingleton<NvidiaProfileService>();
        services.AddSingleton<GsyncWizardService>();
        services.AddSingleton<NvidiaShaderCacheService>();
        services.AddSingleton<NvidiaPageViewModel>();
        services.AddSingleton<NvidiaPage>();

        // SUD Optimizer modular extensions (Phase 3: Diagnostics & Reports)
        services.AddSingleton<VisualAppShieldService>();
        services.AddSingleton<CpuHogRadarService>();
        services.AddSingleton<SystemHealthScannerService>();
        services.AddSingleton<DiagnosticReportExporter>();
        services.AddSingleton<DiagnosticsPageViewModel>();
        services.AddSingleton<DiagnosticsPage>();

        // SUD Optimizer modular extensions (Phase 4: Maintenance, Power Plan & Winget)
        services.AddSingleton<SudPowerPlanService>();
        services.AddSingleton<WindowsRepairService>();
        services.AddSingleton<WindowsUpdatePolicyService>();
        services.AddSingleton<WingetCatalogService>();
        services.AddSingleton<MaintenancePageViewModel>();
        services.AddSingleton<MaintenancePage>();

        services.AddTransient<LegalDialogViewModel>();
        services.AddTransient<optimizerDuck.UI.Dialogs.LegalDialog>();

        services.AddSingleton<CustomizeViewModel>();
        services.AddSingleton<CustomizePage>();
        services.AddAllCustomizeCategoryPages();

        services.AddAllOptimizationPages();

        services.AddSingleton<ConfigManager>();
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<ProcessRunner>();
        services.AddSingleton<PowerPlanService>();
        services.AddSingleton<SystemRestoreService>();
        services.AddSingleton<ShellService>();
        services.AddSingleton<RevertManager>();
        services.AddSingleton<OptimizationRegistry>();
        services.AddSingleton<CustomizeRegistry>();
        services.AddSingleton<OperationRunner>();
        services.AddSingleton<ToolRunPresenter>();
        services.AddSingleton<OptimizationService>();
        services.AddSingleton<BloatwareService>();
        services.AddSingleton<DiskCleanupService>();
        services.AddSingleton<StartupManagerService>();
        services.AddSingleton<SystemInfoService>();
        services.AddSingleton<StreamService>();
        services.AddSingleton<UpdaterService>();
        services.AddSingleton<IRegistryWatcher, RegistryWatcher>();
        services.AddSingleton<UserErrorSurface>();

        return services;
    }
}
