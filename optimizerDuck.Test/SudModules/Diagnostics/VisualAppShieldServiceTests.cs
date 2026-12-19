using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using optimizerDuck.Domain.Abstractions;
using optimizerDuck.Domain.Configuration;
using optimizerDuck.Domain.Optimizations.Models;
using optimizerDuck.Domain.UI;
using optimizerDuck.Services.Optimization;
using optimizerDuck.Services.Revert;
using optimizerDuck.Services.System;
using optimizerDuck.Services.System.Primitives;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.Test.TestDoubles;
using optimizerDuck.UI.ViewModels.Optimizer;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Diagnostics;

public sealed class VisualAppShieldServiceTests
{
    [Fact]
    public void DetectProtectedApps_DetectsTranslucentTbRainmeterAndTrafficMonitor()
    {
        var service = new VisualAppShieldService(
            getRunningProcessNames: () => ["TranslucentTB", "Rainmeter", "explorer"],
            getInstalledDisplayNames: () => ["TrafficMonitor v1.85", "7-Zip"]
        );

        var matches = service.DetectProtectedApps();

        Assert.Equal(3, matches.Count);

        var translucent = Assert.Single(matches, m => m.AppName == "TranslucentTB");
        Assert.True(translucent.IsRunning);
        Assert.False(translucent.IsInstalled);

        var rainmeter = Assert.Single(matches, m => m.AppName == "Rainmeter");
        Assert.True(rainmeter.IsRunning);
        Assert.False(rainmeter.IsInstalled);

        var traffic = Assert.Single(matches, m => m.AppName == "TrafficMonitor");
        Assert.False(traffic.IsRunning);
        Assert.True(traffic.IsInstalled);
    }

    [Fact]
    public void DetectProtectedApps_DetectsWallpaperEngine64AndStartAllBack()
    {
        var service = new VisualAppShieldService(
            getRunningProcessNames: () => ["wallpaper64"],
            getInstalledDisplayNames: () => ["StartAllBack 3.9"]
        );

        var matches = service.DetectProtectedApps();

        Assert.Equal(2, matches.Count);

        var wallpaper = Assert.Single(matches, m => m.AppName == "Wallpaper Engine");
        Assert.True(wallpaper.IsRunning);
        Assert.Equal("wallpaper64", wallpaper.ProcessName);
        Assert.False(wallpaper.IsInstalled);

        var startAllBack = Assert.Single(matches, m => m.AppName == "StartAllBack");
        Assert.False(startAllBack.IsRunning);
        Assert.True(startAllBack.IsInstalled);
    }

    [Fact]
    public void EvaluateProtection_DisableVisualEffectsWithTranslucentTbAndRainmeter_ReturnsAlertNamingBothApps()
    {
        var service = new VisualAppShieldService(
            getRunningProcessNames: () => ["translucenttb"],
            getInstalledDisplayNames: () => ["Rainmeter 4.5.18"]
        );

        var alert = service.EvaluateProtection(
            VisualAppShieldService.DisableVisualEffectsId.ToLowerInvariant()
        );

        Assert.NotNull(alert);
        Assert.Equal(2, alert.AffectedApps.Count);
        Assert.Contains("TranslucentTB", alert.WarningMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Rainmeter", alert.WarningMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(alert.WarningTitle));
    }

    [Fact]
    public void EvaluateProtection_DisableBackgroundApps_OnlyFlagsAppsAffectedByBackgroundToggle()
    {
        var rainmeterOnly = new VisualAppShieldService(
            getRunningProcessNames: () => ["Rainmeter", "TrafficMonitor", "wallpaper64"],
            getInstalledDisplayNames: () => ["StartAllBack"]
        );

        Assert.Null(rainmeterOnly.EvaluateProtection(VisualAppShieldService.DisableBackgroundAppsId));

        var withTranslucentTb = new VisualAppShieldService(
            getRunningProcessNames: () => ["Rainmeter"],
            getInstalledDisplayNames: () => ["28017CharlesMilette.TranslucentTB_v826wp6bftszj"]
        );

        var alert = withTranslucentTb.EvaluateProtection(
            VisualAppShieldService.DisableBackgroundAppsId
        );

        Assert.NotNull(alert);
        var match = Assert.Single(alert.AffectedApps);
        Assert.Equal("TranslucentTB", match.AppName);
        Assert.Contains("TranslucentTB", alert.WarningMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EvaluateProtection_UnrelatedOptimizationOrNoVisualApps_ReturnsNull()
    {
        var withApps = new VisualAppShieldService(
            getRunningProcessNames: () => ["TranslucentTB", "Rainmeter"],
            getInstalledDisplayNames: () => ["Wallpaper Engine"]
        );

        Assert.Null(withApps.EvaluateProtection(null));
        Assert.Null(withApps.EvaluateProtection(string.Empty));
        Assert.Null(withApps.EvaluateProtection("CD436A05-51F1-46E9-B4DE-5262EE7F812A"));

        var withoutApps = new VisualAppShieldService(
            getRunningProcessNames: () => ["explorer", "svchost"],
            getInstalledDisplayNames: () => ["Mozilla Firefox"]
        );

        Assert.Null(withoutApps.EvaluateProtection(VisualAppShieldService.DisableVisualEffectsId));
        Assert.Null(withoutApps.EvaluateProtection(VisualAppShieldService.DisableBackgroundAppsId));
    }

    [Fact]
    public void IsProtectedOptimization_MatchesOnlyConfiguredGuids()
    {
        var service = new VisualAppShieldService(
            getRunningProcessNames: () => throw new InvalidOperationException("Should not probe"),
            getInstalledDisplayNames: () => throw new InvalidOperationException("Should not probe")
        );

        Assert.True(
            service.IsProtectedOptimization(VisualAppShieldService.DisableVisualEffectsId)
        );
        Assert.True(
            service.IsProtectedOptimization(
                VisualAppShieldService.DisableVisualEffectsId.ToLowerInvariant()
            )
        );
        Assert.True(
            service.IsProtectedOptimization(VisualAppShieldService.DisableBackgroundAppsId)
        );
        Assert.False(service.IsProtectedOptimization("CD436A05-51F1-46E9-B4DE-5262EE7F812A"));
        Assert.False(service.IsProtectedOptimization(null));
        Assert.False(service.IsProtectedOptimization(string.Empty));
    }

    [Fact]
    public Task ToggleOptimization_WhenVisualShieldDeclines_BlocksApplyAndDoesNotBlockRevert() =>
        RunInStaThreadAsync(async () =>
        {
            var uiThreadId = Environment.CurrentManagedThreadId;
            var shieldProbeThreadIds = new List<int>();
            var visualEffectsId = Guid.Parse(VisualAppShieldService.DisableVisualEffectsId);
            var optimization = new TrackingOptimization { Id = visualEffectsId };
            var category = new StubOptimizationCategory(optimization);

            var dialogService = new RecordingContentDialogService
            {
                NextResult = ContentDialogResult.None,
            };
            var snackbar = new StubSnackbarService();
            var logger = new RecordingLogger<OptimizationCategoryViewModel>();
            var revertManager = new RevertManager(
                NullLogger<RevertManager>.Instance,
                TestShell.New(),
                new PowerPlanService(NullLogger<PowerPlanService>.Instance),
                TimeProvider.System
            );
            var runner = TestRunner.New(revertManager);
            var optimizationService = new OptimizationService(
                runner,
                revertManager,
                NullLoggerFactory.Instance,
                dialogService,
                new SystemRestoreService(NullLogger<SystemRestoreService>.Instance),
                NullLogger<OptimizationService>.Instance
            )
            {
                WasRequestedRestorePoint = true,
            };
            var shield = new VisualAppShieldService(
                getRunningProcessNames: () =>
                {
                    shieldProbeThreadIds.Add(Environment.CurrentManagedThreadId);
                    return ["TranslucentTB", "Rainmeter"];
                },
                getInstalledDisplayNames: () => []
            );
            var vm = new OptimizationCategoryViewModel(
                category,
                optimizationService,
                revertManager,
                snackbar,
                dialogService,
                new SystemInfoService(NullLogger<SystemInfoService>.Instance),
                logger,
                new StaticOptionsMonitor<AppSettings>(new AppSettings()),
                shield
            );

            var resetNotifications = 0;
            optimization.State.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(OptimizationState.IsUndoSelected))
                    resetNotifications++;
            };

            await vm.ToggleOptimizationCommand.ExecuteAsync(optimization);

            Assert.NotEmpty(shieldProbeThreadIds);
            Assert.All(shieldProbeThreadIds, id => Assert.NotEqual(uiThreadId, id));
            Assert.Equal(0, optimization.ApplyCalls);
            Assert.DoesNotContain(logger.Messages, m => m.Contains("START applying"));
            Assert.True(resetNotifications >= 1);
            var shieldDialog = Assert.Single(dialogService.ShownDialogs);
            Assert.Equal(ContentDialogButton.Close, shieldDialog.DefaultButton);
            Assert.Equal("Aplicar Mesmo Assim", shieldDialog.PrimaryButtonText);
            Assert.Equal("Cancelar (Recomendado)", shieldDialog.CloseButtonText);
            Assert.Equal(ControlAppearance.Caution, shieldDialog.PrimaryButtonAppearance);
            var panel = Assert.IsType<StackPanel>(shieldDialog.Content);
            var infoBar = Assert.Single(panel.Children.OfType<InfoBar>());
            Assert.Equal(InfoBarSeverity.Warning, infoBar.Severity);
            Assert.Contains("TranslucentTB", infoBar.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Rainmeter", infoBar.Message, StringComparison.OrdinalIgnoreCase);

            // Reverting must never be interrupted by the visual shield dialog.
            dialogService.ShownDialogs.Clear();
            logger.Messages.Clear();
            optimization.State.IsApplied = true;
            optimization.State.Presence = OptimizationPresence.Applied;

            await vm.ToggleOptimizationCommand.ExecuteAsync(optimization);

            Assert.DoesNotContain(
                dialogService.ShownDialogs,
                d => d.PrimaryButtonText == "Aplicar Mesmo Assim"
            );
            Assert.Contains(logger.Messages, m => m.Contains("START reverting"));
            Assert.Equal(0, optimization.ApplyCalls);

            // Confirming the visual shield dialog explicitly proceeds to ApplyOptimizationAsync.
            dialogService.ShownDialogs.Clear();
            logger.Messages.Clear();
            dialogService.NextResult = ContentDialogResult.Primary;
            optimization.State.IsApplied = false;
            optimization.State.Presence = OptimizationPresence.NotApplied;

            await vm.ToggleOptimizationCommand.ExecuteAsync(optimization);

            Assert.Contains(
                dialogService.ShownDialogs,
                d => d.PrimaryButtonText == "Aplicar Mesmo Assim"
            );
            Assert.Contains(logger.Messages, m => m.Contains("START applying"));
        });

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
        })
        {
            IsBackground = true,
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class TrackingOptimization : StubOptimization
    {
        public int ApplyCalls { get; private set; }

        public override Task<ApplyResult> ApplyAsync(
            IProgress<ProcessingProgress> progress,
            OptimizationContext context
        )
        {
            ApplyCalls++;
            return Task.FromResult(ApplyResult.True());
        }
    }

    private sealed class StubOptimizationCategory(params IOptimization[] optimizations)
        : IOptimizationCategory
    {
        public string Name => "Test";
        public OptimizationCategoryOrder Order { get; init; } =
            OptimizationCategoryOrder.UserExperience;
        public ObservableCollection<IOptimization> Optimizations { get; init; } =
            new(optimizations);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }

    private sealed class StubSnackbarService : ISnackbarService
    {
        public TimeSpan DefaultTimeOut { get; set; } = TimeSpan.FromSeconds(3);

        public SnackbarPresenter? GetSnackbarPresenter() => null;

        public void SetSnackbarPresenter(SnackbarPresenter presenter) { }

        public void Show(
            string title,
            string message,
            ControlAppearance appearance,
            IconElement? icon,
            TimeSpan timeout
        ) { }
    }

    private sealed class RecordingContentDialogService : IContentDialogService
    {
        public List<ContentDialog> ShownDialogs { get; } = [];
        public ContentDialogResult NextResult { get; set; } = ContentDialogResult.None;

        public Task<ContentDialogResult> ShowAsync(
            ContentDialog dialog,
            CancellationToken cancellationToken
        )
        {
            ShownDialogs.Add(dialog);
            return Task.FromResult(NextResult);
        }

        public ContentPresenter? GetDialogHost() => null;

        public ContentDialogHost? GetDialogHostEx() => null;

        public void SetDialogHost(ContentDialogHost dialogHost) { }

        public void SetDialogHost(ContentPresenter contentPresenter) { }

        public ContentPresenter? GetContentPresenter() => null;

        public void SetContentPresenter(ContentPresenter contentPresenter) { }
    }
}
