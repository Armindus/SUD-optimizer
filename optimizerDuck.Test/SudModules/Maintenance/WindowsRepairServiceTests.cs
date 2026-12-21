using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;

namespace optimizerDuck.Test.SudModules.Maintenance;

public sealed class WindowsRepairServiceTests
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 21, 10, 30, 45, TimeSpan.Zero);

    [Fact]
    public async Task RunAsync_CheckHealthReadOnly_RunsCheckHealthThenScanHealth()
    {
        var harness = new RepairHarness();
        var progressLines = new List<string>();
        var progress = new SyncProgress(progressLines.Add);
        var service = harness.CreateService();

        var tool = Assert.Single(
            service.Tools,
            t => t.Operation == WindowsRepairOperation.CheckHealthReadOnly
        );
        Assert.True(tool.IsReadOnly);
        Assert.False(tool.RequiresRestart);

        var result = await service.RunAsync(
            WindowsRepairOperation.CheckHealthReadOnly,
            progress,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.False(result.RequiresRestart);
        Assert.Equal(2, harness.Commands.Count);
        Assert.Equal("dism.exe", harness.Commands[0].FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/CheckHealth"], harness.Commands[0].Arguments);
        Assert.Equal("dism.exe", harness.Commands[1].FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/ScanHealth"], harness.Commands[1].Arguments);
        Assert.NotEmpty(progressLines);
        Assert.NotEmpty(result.LogLines);
    }

    [Fact]
    public async Task RunAsync_RestoreSystemImageAndSfc_StopsBeforeSfcWhenDismFails()
    {
        var harness = new RepairHarness
        {
            CommandHandler = (fileName, args, _, _) =>
            {
                if (fileName == "dism.exe" && args.Contains("/RestoreHealth"))
                    return Task.FromResult(87);
                return Task.FromResult(0);
            },
        };
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.RestoreSystemImageAndSfc,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.False(result.WasCancelled);
        Assert.False(result.RequiresRestart);
        var call = Assert.Single(harness.Commands);
        Assert.Equal("dism.exe", call.FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/RestoreHealth"], call.Arguments);
    }

    [Fact]
    public async Task RunAsync_RestoreSystemImageAndSfc_RunsDismThenSfcAndReportsRestartRecommended()
    {
        var harness = new RepairHarness();
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.RestoreSystemImageAndSfc,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.True(result.RequiresRestart);
        Assert.Equal(2, harness.Commands.Count);
        Assert.Equal("dism.exe", harness.Commands[0].FileName);
        Assert.Equal(["/Online", "/Cleanup-Image", "/RestoreHealth"], harness.Commands[0].Arguments);
        Assert.Equal("sfc.exe", harness.Commands[1].FileName);
        Assert.Equal(["/scannow"], harness.Commands[1].Arguments);
    }

    [Fact]
    public async Task RunAsync_ResetWindowsUpdate_StopsServicesRenamesFoldersAndRestartsInReverseOrder()
    {
        var harness = new RepairHarness();
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetWindowsUpdate,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.True(result.RequiresRestart);
        Assert.Equal(["wuauserv", "bits", "cryptsvc", "msiserver"], harness.StoppedServices);
        Assert.Equal(
            [
                (
                    @"C:\Windows\SoftwareDistribution",
                    @"C:\Windows\SoftwareDistribution.sud.bak.20261221103045"
                ),
                (
                    @"C:\Windows\System32\catroot2",
                    @"C:\Windows\System32\catroot2.sud.bak.20261221103045"
                ),
            ],
            harness.RenamedDirectories
        );
        Assert.Equal(["msiserver", "cryptsvc", "bits", "wuauserv"], harness.StartedServices);
        Assert.All(harness.StartTokens, token => Assert.False(token.CanBeCanceled));
    }

    [Fact]
    public async Task RunAsync_ResetWindowsUpdate_WhenRenameFails_StillRestartsStoppedServicesInFinally()
    {
        var harness = new RepairHarness
        {
            RenameHandler = (source, _) =>
                source.EndsWith("SoftwareDistribution", StringComparison.OrdinalIgnoreCase)
                    ? (false, "Access denied")
                    : (true, null),
        };
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetWindowsUpdate,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.False(result.WasCancelled);
        Assert.False(result.RequiresRestart);
        Assert.Contains("Access denied", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["wuauserv", "bits", "cryptsvc", "msiserver"], harness.StoppedServices);
        Assert.Equal(["msiserver", "cryptsvc", "bits", "wuauserv"], harness.StartedServices);
        Assert.All(harness.StartTokens, token => Assert.False(token.CanBeCanceled));
        Assert.Contains(
            result.LogLines,
            line => line.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task RunAsync_ResetWindowsUpdate_WhenCancelledMidway_StillRestartsServicesAndMarksCancelled()
    {
        using var cts = new CancellationTokenSource();
        var harness = new RepairHarness
        {
            StopHandler = (serviceName, _) =>
            {
                if (serviceName == "cryptsvc")
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                }

                return Task.FromResult<(bool Succeeded, bool WasRunning, string? Error)>(
                    (true, true, null)
                );
            },
        };
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetWindowsUpdate,
            progress: null,
            cts.Token
        );

        Assert.False(result.Succeeded);
        Assert.True(result.WasCancelled);
        Assert.False(result.RequiresRestart);
        Assert.Empty(harness.RenamedDirectories);
        Assert.Equal(["cryptsvc", "bits", "wuauserv"], harness.StartedServices);
        Assert.All(harness.StartTokens, token => Assert.False(token.CanBeCanceled));
        Assert.Contains("Operação cancelada pelo utilizador.", result.LogLines);
    }

    [Fact]
    public async Task RunAsync_ResetNetworkStack_RunsFlushDnsWinsockAndIntIpResetWithRequiresRestart()
    {
        var harness = new RepairHarness();
        var service = harness.CreateService();

        var tool = Assert.Single(
            service.Tools,
            t => t.Operation == WindowsRepairOperation.ResetNetworkStack
        );
        Assert.True(tool.RequiresRestart);

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetNetworkStack,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.True(result.RequiresRestart);
        Assert.Equal(3, harness.Commands.Count);
        Assert.Equal("ipconfig.exe", harness.Commands[0].FileName);
        Assert.Equal(["/flushdns"], harness.Commands[0].Arguments);
        Assert.Equal("netsh.exe", harness.Commands[1].FileName);
        Assert.Equal(["winsock", "reset"], harness.Commands[1].Arguments);
        Assert.Equal("netsh.exe", harness.Commands[2].FileName);
        Assert.Equal(["int", "ip", "reset"], harness.Commands[2].Arguments);
    }

    [Fact]
    public void NormalizeProcessOutputLine_StripsUtf16NulCharactersFromSfcOutput()
    {
        const string rawSfcLine =
            "\uFEFFB\0e\0g\0i\0n\0n\0i\0n\0g\0 \0s\0y\0s\0t\0e\0m\0 \0s\0c\0a\0n\0.\0\r\0";

        var normalized = WindowsRepairService.NormalizeProcessOutputLine(rawSfcLine);

        Assert.Equal("Beginning system scan.", normalized);
        Assert.DoesNotContain('\0', normalized);
    }

    [Fact]
    public async Task RunAsync_ConcurrentCallWhileRunning_RejectsSecondCallCleanly()
    {
        var firstCommandStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var releaseFirstCommand = new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var harness = new RepairHarness
        {
            CommandHandler = async (_, args, _, _) =>
            {
                if (args.Contains("/CheckHealth"))
                {
                    firstCommandStarted.TrySetResult();
                    return await releaseFirstCommand.Task;
                }

                return 0;
            },
        };
        var service = harness.CreateService();

        var firstTask = service.RunAsync(
            WindowsRepairOperation.CheckHealthReadOnly,
            progress: null,
            TestContext.Current.CancellationToken
        );
        await firstCommandStarted.Task;

        var secondResult = await service.RunAsync(
            WindowsRepairOperation.ResetNetworkStack,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.False(secondResult.Succeeded);
        Assert.False(secondResult.WasCancelled);
        Assert.False(secondResult.RequiresRestart);
        Assert.Equal("Já existe uma operação de reparação em curso.", secondResult.Summary);
        Assert.Single(harness.Commands);

        releaseFirstCommand.TrySetResult(0);
        var firstResult = await firstTask;

        Assert.True(firstResult.Succeeded, firstResult.Summary);
        Assert.Equal(2, harness.Commands.Count);
    }

    [Fact]
    public async Task StartServiceWithTransitionsAsync_WhenInitiallyStopPending_WaitsUntilStoppedThenStartsAndWaitsForRunning()
    {
        const uint serviceStopped = 1;
        const uint serviceStartPending = 2;
        const uint serviceStopPending = 3;
        const uint serviceRunning = 4;

        var states = new Queue<uint>([
            serviceStopPending,
            serviceStopPending,
            serviceStopped,
            serviceStartPending,
            serviceRunning,
        ]);
        var events = new List<string>();
        var startCalls = 0;

        var (succeeded, error) = await WindowsRepairService.StartServiceWithTransitionsAsync(
            "wuauserv",
            () =>
            {
                var state = states.Dequeue();
                events.Add($"query:{state}");
                return (true, state, 0, 0);
            },
            () =>
            {
                startCalls++;
                events.Add("start");
                return (true, 0);
            },
            TimeSpan.FromMilliseconds(1),
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken
        );

        Assert.True(succeeded, error);
        Assert.Null(error);
        Assert.Equal(1, startCalls);
        Assert.Equal(
            [
                "query:3",
                "query:3",
                "query:1",
                "start",
                "query:2",
                "query:4",
            ],
            events
        );
    }

    [Fact]
    public async Task StartServiceWithTransitionsAsync_WhenErrorAlreadyRunningAndStopPending_WaitsForStopThenRetriesOnceAndSucceeds()
    {
        const uint serviceStopped = 1;
        const uint serviceStopPending = 3;
        const uint serviceRunning = 4;
        const int errorServiceAlreadyRunning = 1056;

        var states = new Queue<uint>([
            serviceStopped,
            serviceStopPending,
            serviceStopPending,
            serviceStopped,
            serviceRunning,
        ]);
        var startResults = new Queue<(bool Ok, int Error)>([
            (false, errorServiceAlreadyRunning),
            (true, 0),
        ]);
        var events = new List<string>();

        var (succeeded, error) = await WindowsRepairService.StartServiceWithTransitionsAsync(
            "bits",
            () =>
            {
                var state = states.Dequeue();
                events.Add($"query:{state}");
                return (true, state, 0, 0);
            },
            () =>
            {
                var result = startResults.Dequeue();
                events.Add($"start:{result.Ok}:{result.Error}");
                return result;
            },
            TimeSpan.FromMilliseconds(1),
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken
        );

        Assert.True(succeeded, error);
        Assert.Null(error);
        Assert.Equal(
            [
                "query:1",
                "start:False:1056",
                "query:3",
                "query:3",
                "query:1",
                "start:True:0",
                "query:4",
            ],
            events
        );
    }

    [Theory]
    [InlineData(1u)] // ServiceStopped unexpectedly after ERROR_SERVICE_ALREADY_RUNNING
    [InlineData(3u)] // Still ServiceStopPending even after waiting and retrying once
    public async Task StartServiceWithTransitionsAsync_WhenErrorAlreadyRunningDoesNotReachRunning_Fails(
        uint stateAfter1056
    )
    {
        const uint serviceStopped = 1;
        const uint serviceStopPending = 3;
        const int errorServiceAlreadyRunning = 1056;

        var states =
            stateAfter1056 == serviceStopPending
                ? new Queue<uint>([serviceStopped, serviceStopPending, serviceStopped, serviceStopPending])
                : new Queue<uint>([serviceStopped, stateAfter1056]);
        var startCalls = 0;

        var (succeeded, error) = await WindowsRepairService.StartServiceWithTransitionsAsync(
            "cryptsvc",
            () => (true, states.Dequeue(), 0, 0),
            () =>
            {
                startCalls++;
                return (false, errorServiceAlreadyRunning);
            },
            TimeSpan.FromMilliseconds(1),
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken
        );

        Assert.False(succeeded);
        Assert.NotNull(error);
        Assert.Contains("1056", error, StringComparison.Ordinal);
        Assert.Equal(stateAfter1056 == serviceStopPending ? 2 : 1, startCalls);
    }

    [Fact]
    public async Task RunAsync_ResetWindowsUpdate_WhenServiceRestartFails_ReportsFailureKeepsRequiresRestartAndNamesService()
    {
        var harness = new RepairHarness
        {
            StartHandler = (serviceName, _) =>
                string.Equals(serviceName, "wuauserv", StringComparison.OrdinalIgnoreCase)
                    ? Task.FromResult<(bool Succeeded, string? Error)>((false, "SCM denied"))
                    : Task.FromResult<(bool Succeeded, string? Error)>((true, null)),
        };
        var service = harness.CreateService();

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetWindowsUpdate,
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.False(result.WasCancelled);
        Assert.True(result.RequiresRestart);
        Assert.Equal(["msiserver", "cryptsvc", "bits", "wuauserv"], harness.StartedServices);
        Assert.Contains("wuauserv", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_ResetWindowsUpdate_WhenProgressThrowsDuringRestart_StillRestartsAllServices()
    {
        var harness = new RepairHarness();
        var service = harness.CreateService();
        var progress = new SyncProgress(message =>
        {
            if (message.Contains("reiniciar serviço", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Simulated UI progress failure");
        });

        var result = await service.RunAsync(
            WindowsRepairOperation.ResetWindowsUpdate,
            progress,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.True(result.RequiresRestart);
        Assert.Equal(["msiserver", "cryptsvc", "bits", "wuauserv"], harness.StartedServices);
    }

    [Fact]
    public async Task DrainStreamTasksAsync_WhenStreamNeverCompletes_ReturnsPromptlyWithoutThrowing()
    {
        var neverCompleting = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var exception = await Record.ExceptionAsync(() =>
            WindowsRepairService
                .DrainStreamTasksAsync(
                    Task.CompletedTask,
                    neverCompleting.Task,
                    TimeSpan.FromMilliseconds(50)
                )
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)
        );

        Assert.Null(exception);
    }

    [Fact]
    public async Task DrainStreamTasksAsync_WhenStreamFaultsWithUnexpectedException_CompletesWithoutThrowing()
    {
        var faulted = Task.FromException(new InvalidOperationException("boom"));

        var exception = await Record.ExceptionAsync(() =>
            WindowsRepairService
                .DrainStreamTasksAsync(Task.CompletedTask, faulted, TimeSpan.FromSeconds(1))
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)
        );

        Assert.Null(exception);
    }

    private sealed class SyncProgress(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }

    private sealed class RepairHarness
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Commands { get; } = [];
        public List<string> StoppedServices { get; } = [];
        public List<string> StartedServices { get; } = [];
        public List<CancellationToken> StartTokens { get; } = [];
        public List<(string Source, string Destination)> RenamedDirectories { get; } = [];

        public Func<string, IReadOnlyList<string>, IProgress<string>?, CancellationToken, Task<int>>
            CommandHandler { get; init; } =
            (_, _, progress, _) =>
            {
                progress?.Report("OK");
                return Task.FromResult(0);
            };

        public Func<
            string,
            CancellationToken,
            Task<(bool Succeeded, bool WasRunning, string? Error)>
        > StopHandler { get; init; } =
            (_, _) =>
                Task.FromResult<(bool Succeeded, bool WasRunning, string? Error)>(
                    (true, true, null)
                );

        public Func<string, CancellationToken, Task<(bool Succeeded, string? Error)>> StartHandler
        {
            get;
            init;
        } = (_, _) => Task.FromResult<(bool Succeeded, string? Error)>((true, null));

        public Func<string, string, (bool Succeeded, string? Error)> RenameHandler { get; init; } =
            (_, _) => (true, null);

        public WindowsRepairService CreateService() =>
            new(
                runCommandAsync: (fileName, args, progress, ct) =>
                {
                    Commands.Add((fileName, args));
                    return CommandHandler(fileName, args, progress, ct);
                },
                stopServiceAsync: (serviceName, ct) =>
                {
                    StoppedServices.Add(serviceName);
                    return StopHandler(serviceName, ct);
                },
                startServiceAsync: (serviceName, ct) =>
                {
                    StartedServices.Add(serviceName);
                    StartTokens.Add(ct);
                    return StartHandler(serviceName, ct);
                },
                renameDirectory: (source, destination) =>
                {
                    RenamedDirectories.Add((source, destination));
                    return RenameHandler(source, destination);
                },
                utcNow: () => FixedUtcNow,
                windowsRootDirectory: @"C:\Windows",
                logger: NullLogger<WindowsRepairService>.Instance
            );
    }
}
