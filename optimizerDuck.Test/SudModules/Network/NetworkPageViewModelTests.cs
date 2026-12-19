using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;
using optimizerDuck.SudModules.Network.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.Test.SudModules.Network;

public sealed class NetworkPageViewModelTests
{
    [Fact]
    public async Task RunSpeedTestCommand_Success_PopulatesMetricsAndShowsGrade()
    {
        var phase = 0;
        using var handler = new StubHttpHandler(
            onGet: async ct =>
            {
                Volatile.Write(ref phase, 1);
                await Task.Delay(180, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[256 * 1024]),
                };
            },
            onPost: async ct =>
            {
                Volatile.Write(ref phase, 2);
                await Task.Delay(180, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );

        using var httpClient = new HttpClient(handler);
        using var speedService = new SpeedBufferbloatService(
            httpClient,
            _ => Task.FromResult<double?>(Volatile.Read(ref phase) == 0 ? 12.0 : 22.0),
            downloadBytes: 1024 * 1024,
            uploadBytes: 1024 * 1024,
            idleSampleCount: 3,
            loadedProbeIntervalMs: 60
        );

        var snackbar = new StubSnackbarService();
        using var lanScanner = new LanScannerService();
        using var vm = new NetworkPageViewModel(
            new DoubleNatAnalyzer(),
            new DnsBenchmarkService(),
            new WifiDiagnosticsService(),
            lanScanner,
            speedService,
            snackbar,
            NullLogger<NetworkPageViewModel>.Instance
        );

        await RunInStaThreadAsync(() => vm.RunSpeedTestCommand.ExecuteAsync(null));

        Assert.NotNull(vm.SpeedTestResult);
        Assert.True(vm.SpeedTestResult.Succeeded);
        Assert.Equal("A", vm.SpeedGradeDisplay);
        Assert.Equal(InfoBarSeverity.Success, vm.SpeedSeverity);
        Assert.Contains("Download", vm.SpeedSummaryHeadline, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.IsRunningSpeedTest);
    }

    [Fact]
    public async Task RunSpeedTestCommand_Failure_ShowsErrorStateWithoutThrowing()
    {
        using var handler = new StubHttpHandler(
            onGet: _ => throw new HttpRequestException("No internet"),
            onPost: _ => throw new HttpRequestException("No internet")
        );
        using var httpClient = new HttpClient(handler);
        using var speedService = new SpeedBufferbloatService(
            httpClient,
            _ => Task.FromResult<double?>(null),
            downloadBytes: 64 * 1024,
            uploadBytes: 64 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 60
        );

        var snackbar = new StubSnackbarService();
        using var lanScanner = new LanScannerService();
        using var vm = new NetworkPageViewModel(
            new DoubleNatAnalyzer(),
            new DnsBenchmarkService(),
            new WifiDiagnosticsService(),
            lanScanner,
            speedService,
            snackbar,
            NullLogger<NetworkPageViewModel>.Instance
        );

        await RunInStaThreadAsync(() => vm.RunSpeedTestCommand.ExecuteAsync(null));

        Assert.NotNull(vm.SpeedTestResult);
        Assert.False(vm.SpeedTestResult.Succeeded);
        Assert.Equal("—", vm.SpeedGradeDisplay);
        Assert.Equal(InfoBarSeverity.Error, vm.SpeedSeverity);
        Assert.False(vm.IsRunningSpeedTest);
    }

    [Fact]
    public void ToggleWifiPowerSavingCommand_WhenUnavailable_IsDisabled()
    {
        using var speedService = new SpeedBufferbloatService();
        using var lanScanner = new LanScannerService();
        using var vm = new NetworkPageViewModel(
            new DoubleNatAnalyzer(),
            new DnsBenchmarkService(),
            new WifiDiagnosticsService(),
            lanScanner,
            speedService,
            new StubSnackbarService(),
            NullLogger<NetworkPageViewModel>.Instance
        );

        Assert.False(vm.HasWifiPowerSavingInfo);
        Assert.False(vm.CanToggleWifiPowerSaving);
    }

    [Fact]
    public void AddServiceGraph_ResolvesSpeedBufferbloatAndNetworkPageViewModel()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptimizerApplication(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        Assert.NotNull(provider.GetRequiredService<SpeedBufferbloatService>());
        Assert.NotNull(provider.GetRequiredService<NetworkPageViewModel>());
    }

    [Fact]
    public void CommandGating_SpeedTestAndScanAreMutuallyExclusive()
    {
        using var speedService = new SpeedBufferbloatService();
        using var lanScanner = new LanScannerService();
        using var vm = new NetworkPageViewModel(
            new DoubleNatAnalyzer(),
            new DnsBenchmarkService(),
            new WifiDiagnosticsService(),
            lanScanner,
            speedService,
            new StubSnackbarService(),
            NullLogger<NetworkPageViewModel>.Instance
        );

        vm.IsScanning = true;
        Assert.False(vm.CanRunSpeedTest);

        vm.IsScanning = false;
        Assert.True(vm.CanRunSpeedTest);

        vm.IsRunningSpeedTest = true;
        Assert.False(vm.CanRunActions);
        Assert.False(vm.CanApplyDns);
        Assert.False(vm.CanRevertDns);
        Assert.False(vm.CanToggleUsbSuspend);
        Assert.False(vm.CanToggleWifiPowerSaving);
    }

    [Fact]
    public async Task RunSpeedTestCommand_SevereBufferbloatWithSlowUpload_KeepsErrorSeverity()
    {
        var phase = 0;
        using var handler = new StubHttpHandler(
            onGet: async ct =>
            {
                Volatile.Write(ref phase, 1);
                await Task.Delay(120, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[128 * 1024]),
                };
            },
            onPost: async ct =>
            {
                Volatile.Write(ref phase, 2);
                await Task.Delay(120, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );

        using var httpClient = new HttpClient(handler);
        using var speedService = new SpeedBufferbloatService(
            httpClient,
            _ => Task.FromResult<double?>(Volatile.Read(ref phase) == 0 ? 15.0 : 380.0),
            downloadBytes: 128 * 1024,
            uploadBytes: 128 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 250
        );

        using var lanScanner = new LanScannerService();
        using var vm = new NetworkPageViewModel(
            new DoubleNatAnalyzer(),
            new DnsBenchmarkService(),
            new WifiDiagnosticsService(),
            lanScanner,
            speedService,
            new StubSnackbarService(),
            NullLogger<NetworkPageViewModel>.Instance
        );

        await RunInStaThreadAsync(() => vm.RunSpeedTestCommand.ExecuteAsync(null));

        Assert.NotNull(vm.SpeedTestResult);
        Assert.Equal(BufferbloatGrade.F, vm.SpeedTestResult.Grade);
        Assert.True(vm.SpeedTestResult.UploadSaturationWarning);
        Assert.Equal(InfoBarSeverity.Error, vm.SpeedSeverity);
    }

    private static Task RunInStaThreadAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher)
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
                    dispatcher.BeginInvokeShutdown(
                        System.Windows.Threading.DispatcherPriority.Background
                    );
                }
            });
            System.Windows.Threading.Dispatcher.Run();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class StubSnackbarService : ISnackbarService
    {
        public TimeSpan DefaultTimeOut { get; set; } = TimeSpan.FromSeconds(3);
        public void SetSnackbarPresenter(SnackbarPresenter contentPresenter) { }
        public SnackbarPresenter GetSnackbarPresenter() => null!;
        public void Show(
            string title,
            string message,
            ControlAppearance appearance,
            IconElement? icon,
            TimeSpan timeout
        ) { }
    }

    private sealed class StubHttpHandler(
        Func<CancellationToken, Task<HttpResponseMessage>> onGet,
        Func<CancellationToken, Task<HttpResponseMessage>> onPost
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            request.Method == HttpMethod.Post
                ? onPost(cancellationToken)
                : onGet(cancellationToken);
    }
}
