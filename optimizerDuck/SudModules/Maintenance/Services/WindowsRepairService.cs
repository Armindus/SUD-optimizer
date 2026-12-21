using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using optimizerDuck.SudModules.Maintenance.Models;

namespace optimizerDuck.SudModules.Maintenance.Services;

/// <summary>
///     Runs official Windows repair workflows (DISM, SFC, Windows Update component reset, and
///     network stack reset) with live streaming output, process-tree cancellation, and guaranteed
///     service restoration.
/// </summary>
public sealed partial class WindowsRepairService
{
    private const string BusyMessage = "Já existe uma operação de reparação em curso.";
    private const string CancelledMessage = "Operação cancelada pelo utilizador.";

    private static readonly TimeSpan ServiceOperationTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ServicePollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan StreamDrainTimeout = TimeSpan.FromSeconds(4);

    private static readonly string[] WindowsUpdateServices =
    [
        "wuauserv",
        "bits",
        "cryptsvc",
        "msiserver",
    ];

    private static readonly IReadOnlyList<WindowsRepairToolInfo> RepairTools =
    [
        new(
            WindowsRepairOperation.CheckHealthReadOnly,
            "Diagnóstico de Saúde do Sistema (Só Leitura)",
            "Executa DISM /CheckHealth e /ScanHealth para detetar corrupção na imagem do Windows sem alterar ficheiros.",
            "Nenhuma alteração é feita ao sistema. Seguro para executar a qualquer momento.",
            IsReadOnly: true,
            RequiresRestart: false,
            EstimatedDuration: "2 a 10 minutos"
        ),
        new(
            WindowsRepairOperation.RestoreSystemImageAndSfc,
            "Reparar Imagem do Windows e SFC",
            "Executa DISM /RestoreHealth seguido de SFC /scannow para reparar ficheiros de sistema e a imagem do Windows.",
            "Pode requerer ligação à Internet caso o DISM precise de descarregar componentes. Recomenda-se reiniciar após concluir.",
            IsReadOnly: false,
            RequiresRestart: true,
            EstimatedDuration: "10 a 30 minutos"
        ),
        new(
            WindowsRepairOperation.ResetWindowsUpdate,
            "Repor Componentes do Windows Update",
            "Para os serviços de atualização, renomeia SoftwareDistribution e catroot2 de forma reversível (.sud.bak) e reinicia os serviços.",
            "Interrompe temporariamente o Windows Update e a Microsoft Store. Nenhum ficheiro é eliminado; o Windows recria as pastas automaticamente.",
            IsReadOnly: false,
            RequiresRestart: true,
            EstimatedDuration: "1 a 3 minutos"
        ),
        new(
            WindowsRepairOperation.ResetNetworkStack,
            "Repor Pilha de Rede (DNS, Winsock e TCP/IP)",
            "Executa ipconfig /flushdns, netsh winsock reset e netsh int ip reset para corrigir falhas de ligação e resolução DNS.",
            "Pode repor configurações manuais de rede, VPN ou proxy e exige reinício obrigatório do computador para concluir.",
            IsReadOnly: false,
            RequiresRestart: true,
            EstimatedDuration: "1 minuto"
        ),
    ];

    private readonly Func<
        string,
        IReadOnlyList<string>,
        IProgress<string>?,
        CancellationToken,
        Task<int>
    > _runCommandAsync;
    private readonly Func<
        string,
        CancellationToken,
        Task<(bool Succeeded, bool WasRunning, string? Error)>
    > _stopServiceAsync;
    private readonly Func<
        string,
        CancellationToken,
        Task<(bool Succeeded, string? Error)>
    > _startServiceAsync;
    private readonly Func<string, string, (bool Succeeded, string? Error)> _renameDirectory;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly string _windowsRootDirectory;
    private readonly ILogger<WindowsRepairService> _logger;

    private int _isRunning;

    /// <summary>Gets the catalog of supported Windows repair tools and safety metadata.</summary>
    /// <value>A read-only list containing the four built-in Windows repair operations.</value>
    public IReadOnlyList<WindowsRepairToolInfo> Tools => RepairTools;

    /// <summary>Initializes a new instance of the <see cref="WindowsRepairService" /> class.</summary>
    /// <param name="logger">The logger used to record repair progress warnings and failures.</param>
    public WindowsRepairService(ILogger<WindowsRepairService> logger)
        : this(
            RunCommandLiveAsync,
            StopServiceLiveAsync,
            StartServiceLiveAsync,
            RenameDirectoryLive,
            () => DateTimeOffset.UtcNow,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Require(logger, nameof(logger))
        ) { }

    internal WindowsRepairService(
        Func<
            string,
            IReadOnlyList<string>,
            IProgress<string>?,
            CancellationToken,
            Task<int>
        > runCommandAsync,
        Func<
            string,
            CancellationToken,
            Task<(bool Succeeded, bool WasRunning, string? Error)>
        > stopServiceAsync,
        Func<string, CancellationToken, Task<(bool Succeeded, string? Error)>> startServiceAsync,
        Func<string, string, (bool Succeeded, string? Error)> renameDirectory,
        Func<DateTimeOffset> utcNow,
        string windowsRootDirectory,
        ILogger<WindowsRepairService> logger
    )
    {
        ArgumentNullException.ThrowIfNull(runCommandAsync);
        ArgumentNullException.ThrowIfNull(stopServiceAsync);
        ArgumentNullException.ThrowIfNull(startServiceAsync);
        ArgumentNullException.ThrowIfNull(renameDirectory);
        ArgumentNullException.ThrowIfNull(utcNow);
        ArgumentException.ThrowIfNullOrWhiteSpace(windowsRootDirectory);
        ArgumentNullException.ThrowIfNull(logger);

        _runCommandAsync = runCommandAsync;
        _stopServiceAsync = stopServiceAsync;
        _startServiceAsync = startServiceAsync;
        _renameDirectory = renameDirectory;
        _utcNow = utcNow;
        _windowsRootDirectory = windowsRootDirectory;
        _logger = logger;
    }

    /// <summary>
    ///     Executes the specified Windows repair operation while streaming normalized output lines
    ///     and guaranteeing safe cancellation and service restoration.
    /// </summary>
    /// <param name="operation">One of the enumeration values that specifies the repair workflow.</param>
    /// <param name="progress">An optional reporter receiving normalized output lines in real time.</param>
    /// <param name="cancellationToken">A token to cancel the running repair operation.</param>
    /// <returns>The final outcome, restart requirement, summary, and collected log lines.</returns>
    public async Task<WindowsRepairResult> RunAsync(
        WindowsRepairOperation operation,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            return new WindowsRepairResult(
                operation,
                Succeeded: false,
                WasCancelled: false,
                RequiresRestart: false,
                Summary: BusyMessage,
                LogLines: [BusyMessage]
            );
        }

        var logLock = new Lock();
        var logLines = new List<string>();
        var collector = new CallbackProgress(line =>
        {
            var normalized = NormalizeProcessOutputLine(line);
            if (normalized.Length == 0)
                return;

            lock (logLock)
            {
                logLines.Add(normalized);
            }

            progress?.Report(normalized);
        });

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (succeeded, wasCancelled, requiresRestart, summary) = operation switch
            {
                WindowsRepairOperation.CheckHealthReadOnly => await RunCheckHealthAsync(
                        collector,
                        cancellationToken
                    )
                    .ConfigureAwait(false),
                WindowsRepairOperation.RestoreSystemImageAndSfc =>
                    await RunRestoreSystemImageAndSfcAsync(collector, cancellationToken)
                        .ConfigureAwait(false),
                WindowsRepairOperation.ResetWindowsUpdate => await RunResetWindowsUpdateAsync(
                        collector,
                        cancellationToken
                    )
                    .ConfigureAwait(false),
                WindowsRepairOperation.ResetNetworkStack => await RunResetNetworkStackAsync(
                        collector,
                        cancellationToken
                    )
                    .ConfigureAwait(false),
                _ => new RepairOutcome(
                    false,
                    false,
                    false,
                    $"Operação de reparação desconhecida: {operation}."
                ),
            };

            return new WindowsRepairResult(
                operation,
                succeeded,
                wasCancelled,
                requiresRestart,
                summary,
                SnapshotLogs(logLock, logLines)
            );
        }
        catch (OperationCanceledException)
        {
            collector.Report(CancelledMessage);
            return new WindowsRepairResult(
                operation,
                Succeeded: false,
                WasCancelled: true,
                RequiresRestart: false,
                Summary: CancelledMessage,
                LogLines: SnapshotLogs(logLock, logLines)
            );
        }
        catch (Exception ex)
        {
            var message = $"Erro inesperado durante a reparação: {ex.Message}";
            _logger.LogError(ex, "Unexpected error executing repair operation {Operation}", operation);
            collector.Report(message);
            return new WindowsRepairResult(
                operation,
                Succeeded: false,
                WasCancelled: false,
                RequiresRestart: false,
                Summary: message,
                LogLines: SnapshotLogs(logLock, logLines)
            );
        }
        finally
        {
            Interlocked.Exchange(ref _isRunning, 0);
        }
    }

    internal static string NormalizeProcessOutputLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return string.Empty;

        // sfc.exe writes UTF-16LE without a BOM; strip stray NUL, BOM, and CR characters.
        return line.Replace("\0", string.Empty)
            .Replace("\uFEFF", string.Empty)
            .Replace("\r", string.Empty)
            .Trim();
    }

    internal static string ResolveSystemBinary(string fileName)
    {
        if (Path.IsPathRooted(fileName))
            return fileName;

        var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return string.IsNullOrWhiteSpace(systemDirectory)
            ? fileName
            : Path.Combine(systemDirectory, fileName);
    }

    private async Task<RepairOutcome> RunCheckHealthAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken
    )
    {
        var steps = new (string Label, string FileName, string[] Args)[]
        {
            ("DISM /CheckHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/CheckHealth"]),
            ("DISM /ScanHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth"]),
        };

        var failure = await RunCommandSequenceAsync(steps, progress, cancellationToken)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure.Value;

        const string summary =
            "Diagnóstico de saúde concluído sem erros. Nenhuma alteração foi efetuada.";
        progress.Report(summary);
        return new RepairOutcome(true, false, false, summary);
    }

    private async Task<RepairOutcome> RunRestoreSystemImageAndSfcAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken
    )
    {
        var steps = new (string Label, string FileName, string[] Args)[]
        {
            ("DISM /RestoreHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/RestoreHealth"]),
            ("SFC /scannow", "sfc.exe", ["/scannow"]),
        };

        var failure = await RunCommandSequenceAsync(steps, progress, cancellationToken)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure.Value;

        const string summary =
            "Reparação da imagem do Windows e verificação SFC concluídas. Recomenda-se reiniciar o computador.";
        progress.Report(summary);
        return new RepairOutcome(true, false, true, summary);
    }

    private async Task<RepairOutcome> RunResetNetworkStackAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken
    )
    {
        var steps = new (string Label, string FileName, string[] Args)[]
        {
            ("ipconfig /flushdns", "ipconfig.exe", ["/flushdns"]),
            ("netsh winsock reset", "netsh.exe", ["winsock", "reset"]),
            ("netsh int ip reset", "netsh.exe", ["int", "ip", "reset"]),
        };

        var failure = await RunCommandSequenceAsync(steps, progress, cancellationToken)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure.Value;

        const string summary =
            "Pilha de rede reposta com sucesso. É obrigatório reiniciar o computador para concluir.";
        progress.Report(summary);
        return new RepairOutcome(true, false, true, summary);
    }

    private async Task<RepairOutcome?> RunCommandSequenceAsync(
        IReadOnlyList<(string Label, string FileName, string[] Args)> steps,
        IProgress<string> progress,
        CancellationToken cancellationToken
    )
    {
        foreach (var (label, fileName, args) in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report($"A executar {label}...");

            var exitCode = await _runCommandAsync(fileName, args, progress, cancellationToken)
                .ConfigureAwait(false);
            if (exitCode != 0)
            {
                var error = $"A etapa '{label}' falhou com código de saída {exitCode}.";
                progress.Report(error);
                return new RepairOutcome(false, false, false, error);
            }

            progress.Report($"Etapa '{label}' concluída.");
        }

        return null;
    }

    private async Task<RepairOutcome> RunResetWindowsUpdateAsync(
        IProgress<string> progress,
        CancellationToken cancellationToken
    )
    {
        var servicesToRestart = new List<string>(WindowsUpdateServices.Length);
        var restartFailures = new List<string>();
        var succeeded = false;
        var wasCancelled = false;
        var requiresRestart = false;
        var summary = string.Empty;

        try
        {
            foreach (var serviceName in WindowsUpdateServices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report($"A parar serviço '{serviceName}'...");

                (bool Succeeded, bool WasRunning, string? Error) stopResult;
                try
                {
                    stopResult = await _stopServiceAsync(serviceName, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The SCM stop request may already have been accepted before cancellation fired.
                    servicesToRestart.Add(serviceName);
                    throw;
                }

                if (stopResult.WasRunning)
                    servicesToRestart.Add(serviceName);

                if (!stopResult.Succeeded)
                {
                    summary =
                        $"Não foi possível parar o serviço '{serviceName}': {stopResult.Error ?? "erro desconhecido"}";
                    progress.Report(summary);
                    return new RepairOutcome(false, false, false, summary);
                }

                progress.Report(
                    stopResult.WasRunning
                        ? $"Serviço '{serviceName}' parado."
                        : $"Serviço '{serviceName}' já estava parado ou não está instalado."
                );
            }

            cancellationToken.ThrowIfCancellationRequested();

            var timestamp = _utcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var renameTargets = new (string Source, string Destination)[]
            {
                (
                    Path.Combine(_windowsRootDirectory, "SoftwareDistribution"),
                    Path.Combine(_windowsRootDirectory, $"SoftwareDistribution.sud.bak.{timestamp}")
                ),
                (
                    Path.Combine(_windowsRootDirectory, "System32", "catroot2"),
                    Path.Combine(
                        _windowsRootDirectory,
                        "System32",
                        $"catroot2.sud.bak.{timestamp}"
                    )
                ),
            };

            foreach (var (source, destination) in renameTargets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Report($"A renomear '{source}' para '{destination}'...");

                var (renamed, renameError) = _renameDirectory(source, destination);
                if (!renamed)
                {
                    summary =
                        $"Não foi possível renomear '{source}': {renameError ?? "erro desconhecido"}";
                    progress.Report(summary);
                    return new RepairOutcome(false, false, false, summary);
                }

                progress.Report($"Pasta processada com segurança: '{source}'.");
            }

            succeeded = true;
            requiresRestart = true;
            summary =
                "Componentes do Windows Update repostos com sucesso (cópias .sud.bak preservadas). Recomenda-se reiniciar o computador.";
            progress.Report(summary);
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            summary = CancelledMessage;
            progress.Report(CancelledMessage);
        }
        finally
        {
            // Always restart stopped services in reverse order regardless of errors or cancellation.
            for (var i = servicesToRestart.Count - 1; i >= 0; i--)
            {
                var serviceName = servicesToRestart[i];
                TryReportProgress(progress, $"A reiniciar serviço '{serviceName}'...");

                try
                {
                    var (started, startError) = await _startServiceAsync(
                            serviceName,
                            CancellationToken.None
                        )
                        .ConfigureAwait(false);
                    if (started)
                    {
                        TryReportProgress(progress, $"Serviço '{serviceName}' reiniciado.");
                    }
                    else
                    {
                        restartFailures.Add(serviceName);
                        var warning =
                            $"Aviso: falha ao reiniciar o serviço '{serviceName}': {startError ?? "erro desconhecido"}";
                        TryReportProgress(progress, warning);
                        _logger.LogWarning(
                            "Failed to restart Windows Update service {ServiceName}: {Error}",
                            serviceName,
                            startError
                        );
                    }
                }
                catch (Exception ex)
                {
                    restartFailures.Add(serviceName);
                    var warning =
                        $"Aviso: exceção ao reiniciar o serviço '{serviceName}': {ex.Message}";
                    TryReportProgress(progress, warning);
                    _logger.LogWarning(
                        ex,
                        "Exception restarting Windows Update service {ServiceName}",
                        serviceName
                    );
                }
            }
        }

        if (succeeded && restartFailures.Count > 0)
        {
            succeeded = false;
            summary =
                $"As pastas do Windows Update foram renomeadas, mas falhou o reinício dos serviços: {string.Join(", ", restartFailures)}. Recomenda-se reiniciar o computador.";
            TryReportProgress(progress, summary);
        }

        return new RepairOutcome(succeeded, wasCancelled, requiresRestart, summary);
    }

    private void TryReportProgress(IProgress<string>? progress, string message)
    {
        if (progress is null)
            return;

        try
        {
            progress.Report(message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to report repair progress message.");
        }
    }

    private static string[] SnapshotLogs(Lock logLock, List<string> logLines)
    {
        lock (logLock)
        {
            return [.. logLines];
        }
    }

    private static async Task<int> RunCommandLiveAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        IProgress<string>? progress,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = ResolveSystemBinary(fileName);
        var isSfc = string.Equals(
            Path.GetFileName(resolvedPath),
            "sfc.exe",
            StringComparison.OrdinalIgnoreCase
        );

        var startInfo = new ProcessStartInfo
        {
            FileName = resolvedPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (isSfc)
        {
            startInfo.StandardOutputEncoding = Encoding.Unicode;
            startInfo.StandardErrorEncoding = Encoding.Unicode;
        }

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            progress?.Report($"Não foi possível iniciar '{fileName}': {ex.Message}");
            return -1;
        }

        if (process is null)
        {
            progress?.Report($"Não foi possível iniciar o processo '{fileName}'.");
            return -1;
        }

        using (process)
        using (
            cancellationToken.Register(
                static state => TryKillProcessTree((Process)state!),
                process
            )
        )
        {
            Task? stdoutTask = null;
            Task? stderrTask = null;
            try
            {
                stdoutTask = ReadStreamLinesAsync(
                    process.StandardOutput,
                    progress,
                    cancellationToken
                );
                stderrTask = ReadStreamLinesAsync(
                    process.StandardError,
                    progress,
                    cancellationToken
                );

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await DrainStreamTasksAsync(stdoutTask, stderrTask, StreamDrainTimeout)
                    .ConfigureAwait(false);
                return process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                TryKillProcessTree(process);
                await ObserveStreamTasksAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                progress?.Report($"Erro ao executar '{fileName}': {ex.Message}");
                return -1;
            }
        }
    }

    private static async Task ReadStreamLinesAsync(
        StreamReader reader,
        IProgress<string>? progress,
        CancellationToken cancellationToken
    )
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            var normalized = NormalizeProcessOutputLine(line);
            if (normalized.Length > 0)
                progress?.Report(normalized);
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort process tree cleanup.
        }
    }

    internal static async Task DrainStreamTasksAsync(
        Task? stdoutTask,
        Task? stderrTask,
        TimeSpan drainTimeout
    )
    {
        var pending = new List<Task>(2);
        if (stdoutTask is not null)
            pending.Add(stdoutTask);
        if (stderrTask is not null)
            pending.Add(stderrTask);

        if (pending.Count == 0)
            return;

        try
        {
            await Task.WhenAll(pending).WaitAsync(drainTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is TimeoutException
                or OperationCanceledException
                or IOException
                or ObjectDisposedException
            )
        {
            // Best-effort bounded drain: detached child processes may keep inherited pipes open.
        }
        finally
        {
            ObservePendingTaskFaults(stdoutTask);
            ObservePendingTaskFaults(stderrTask);
        }
    }

    private static Task ObserveStreamTasksAsync(Task? stdoutTask, Task? stderrTask) =>
        DrainStreamTasksAsync(stdoutTask, stderrTask, StreamDrainTimeout);

    private static void ObservePendingTaskFaults(Task? task)
    {
        if (task is null)
            return;

        if (task.IsFaulted)
        {
            _ = task.Exception;
            return;
        }

        if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
        }
    }

    private static async Task<(
        bool Succeeded,
        bool WasRunning,
        string? Error
    )> StopServiceLiveAsync(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var manager = ScmInterop.OpenSCManager(null, null, ScmInterop.ScManagerConnect);
        if (manager == IntPtr.Zero)
            return (false, false, $"OpenSCManager falhou (erro Win32 {Marshal.GetLastWin32Error()}).");

        try
        {
            var service = ScmInterop.OpenService(
                manager,
                serviceName,
                ScmInterop.ServiceQueryStatus | ScmInterop.ServiceStop
            );
            if (service == IntPtr.Zero)
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError == ScmInterop.ErrorServiceDoesNotExist)
                    return (true, false, null);

                return (
                    false,
                    false,
                    $"Não foi possível abrir o serviço '{serviceName}' (erro Win32 {openError})."
                );
            }

            try
            {
                if (!ScmInterop.QueryServiceStatus(service, out var status))
                {
                    return (
                        false,
                        false,
                        $"Não foi possível consultar o estado do serviço '{serviceName}' (erro Win32 {Marshal.GetLastWin32Error()})."
                    );
                }

                if (status.CurrentState == ScmInterop.ServiceStopped)
                    return (true, false, null);

                var wasRunning = status.CurrentState != ScmInterop.ServiceStopPending;
                if (
                    status.CurrentState != ScmInterop.ServiceStopPending
                    && !ScmInterop.ControlService(
                        service,
                        ScmInterop.ServiceControlStop,
                        out _
                    )
                )
                {
                    var stopError = Marshal.GetLastWin32Error();
                    if (stopError == ScmInterop.ErrorServiceNotActive)
                        return (true, false, null);

                    var message =
                        stopError == ScmInterop.ErrorDependentServicesRunning
                            ? $"O serviço '{serviceName}' possui serviços dependentes em execução (erro Win32 {stopError})."
                            : $"Não foi possível parar o serviço '{serviceName}' (erro Win32 {stopError}).";
                    return (false, wasRunning, message);
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken
                );
                timeoutCts.CancelAfter(ServiceOperationTimeout);

                while (true)
                {
                    try
                    {
                        await Task.Delay(ServicePollInterval, timeoutCts.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        return (
                            false,
                            wasRunning,
                            $"Tempo limite excedido ao aguardar a paragem do serviço '{serviceName}'."
                        );
                    }

                    if (!ScmInterop.QueryServiceStatus(service, out status))
                    {
                        return (
                            false,
                            wasRunning,
                            $"Não foi possível consultar o estado do serviço '{serviceName}' (erro Win32 {Marshal.GetLastWin32Error()})."
                        );
                    }

                    if (status.CurrentState == ScmInterop.ServiceStopped)
                        return (true, wasRunning, null);
                }
            }
            finally
            {
                ScmInterop.CloseServiceHandle(service);
            }
        }
        finally
        {
            ScmInterop.CloseServiceHandle(manager);
        }
    }

    private static async Task<(bool Succeeded, string? Error)> StartServiceLiveAsync(
        string serviceName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var manager = ScmInterop.OpenSCManager(null, null, ScmInterop.ScManagerConnect);
        if (manager == IntPtr.Zero)
            return (false, $"OpenSCManager falhou (erro Win32 {Marshal.GetLastWin32Error()}).");

        try
        {
            var service = ScmInterop.OpenService(
                manager,
                serviceName,
                ScmInterop.ServiceQueryStatus | ScmInterop.ServiceStart
            );
            if (service == IntPtr.Zero)
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError == ScmInterop.ErrorServiceDoesNotExist)
                    return (true, null);

                return (
                    false,
                    $"Não foi possível abrir o serviço '{serviceName}' (erro Win32 {openError})."
                );
            }

            try
            {
                return await StartServiceWithTransitionsAsync(
                        serviceName,
                        () =>
                            ScmInterop.QueryServiceStatus(service, out var status)
                                ? (true, status.CurrentState, status.Win32ExitCode, 0)
                                : (false, 0u, 0u, Marshal.GetLastWin32Error()),
                        () =>
                            ScmInterop.StartService(service, 0, IntPtr.Zero)
                                ? (true, 0)
                                : (false, Marshal.GetLastWin32Error()),
                        ServicePollInterval,
                        ServiceOperationTimeout,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                ScmInterop.CloseServiceHandle(service);
            }
        }
        finally
        {
            ScmInterop.CloseServiceHandle(manager);
        }
    }

    internal static async Task<(bool Succeeded, string? Error)> StartServiceWithTransitionsAsync(
        string serviceName,
        Func<(bool Ok, uint CurrentState, uint Win32ExitCode, int Error)> queryStatus,
        Func<(bool Ok, int Error)> startService,
        TimeSpan pollInterval,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = queryStatus();
        if (!query.Ok)
        {
            return (
                false,
                $"Não foi possível consultar o estado do serviço '{serviceName}' (erro Win32 {query.Error})."
            );
        }

        if (query.CurrentState == ScmInterop.ServiceRunning)
            return (true, null);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var currentState = query.CurrentState;
        var retriedAfterStopPending = false;

        while (currentState != ScmInterop.ServiceStartPending)
        {
            if (currentState == ScmInterop.ServiceRunning)
                return (true, null);

            if (currentState == ScmInterop.ServiceStopPending)
            {
                var waitStop = await WaitUntilStoppedAsync(
                        serviceName,
                        queryStatus,
                        pollInterval,
                        timeoutCts.Token,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (!waitStop.Succeeded)
                    return (false, waitStop.Error);

                if (waitStop.CurrentState == ScmInterop.ServiceRunning)
                    return (true, null);

                if (waitStop.CurrentState == ScmInterop.ServiceStartPending)
                    break;
            }

            var start = startService();
            if (start.Ok)
                break;

            if (start.Error == ScmInterop.ErrorServiceDisabled)
                return (true, null);

            if (start.Error == ScmInterop.ErrorServiceAlreadyRunning)
            {
                query = queryStatus();
                if (!query.Ok)
                {
                    return (
                        false,
                        $"Não foi possível consultar o estado do serviço '{serviceName}' após erro 1056 (erro Win32 {query.Error})."
                    );
                }

                if (query.CurrentState == ScmInterop.ServiceRunning)
                    return (true, null);

                if (query.CurrentState == ScmInterop.ServiceStartPending)
                    break;

                if (
                    query.CurrentState == ScmInterop.ServiceStopPending
                    && !retriedAfterStopPending
                )
                {
                    retriedAfterStopPending = true;
                    currentState = ScmInterop.ServiceStopPending;
                    continue;
                }

                return (
                    false,
                    $"O serviço '{serviceName}' devolveu ERROR_SERVICE_ALREADY_RUNNING (1056), mas o estado atual é {query.CurrentState}."
                );
            }

            return (
                false,
                $"Não foi possível iniciar o serviço '{serviceName}' (erro Win32 {start.Error})."
            );
        }

        while (true)
        {
            try
            {
                await Task.Delay(pollInterval, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (
                    false,
                    $"Tempo limite excedido ao aguardar o início do serviço '{serviceName}'."
                );
            }

            query = queryStatus();
            if (!query.Ok)
            {
                return (
                    false,
                    $"Não foi possível consultar o estado do serviço '{serviceName}' (erro Win32 {query.Error})."
                );
            }

            if (query.CurrentState == ScmInterop.ServiceRunning)
                return (true, null);

            if (query.CurrentState == ScmInterop.ServiceStopped)
            {
                return query.Win32ExitCode == 0
                    ? (true, null)
                    : (
                        false,
                        $"O serviço '{serviceName}' parou inesperadamente ao iniciar (erro Win32 {query.Win32ExitCode})."
                    );
            }
        }
    }

    private static async Task<(
        bool Succeeded,
        uint CurrentState,
        string? Error
    )> WaitUntilStoppedAsync(
        string serviceName,
        Func<(bool Ok, uint CurrentState, uint Win32ExitCode, int Error)> queryStatus,
        TimeSpan pollInterval,
        CancellationToken timeoutToken,
        CancellationToken callerToken
    )
    {
        while (true)
        {
            try
            {
                await Task.Delay(pollInterval, timeoutToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
            {
                return (
                    false,
                    0,
                    $"Tempo limite excedido ao aguardar a paragem do serviço '{serviceName}' antes de reiniciar."
                );
            }

            var query = queryStatus();
            if (!query.Ok)
            {
                return (
                    false,
                    0,
                    $"Não foi possível consultar o estado do serviço '{serviceName}' (erro Win32 {query.Error})."
                );
            }

            if (
                query.CurrentState == ScmInterop.ServiceStopped
                || query.CurrentState == ScmInterop.ServiceRunning
                || query.CurrentState == ScmInterop.ServiceStartPending
            )
                return (true, query.CurrentState, null);
        }
    }

    private static (bool Succeeded, string? Error) RenameDirectoryLive(
        string source,
        string destination
    )
    {
        try
        {
            if (!Directory.Exists(source))
                return (true, null);

            var target = destination;
            if (Directory.Exists(target))
                target = $"{destination}.{Guid.NewGuid():N}";

            Directory.Move(source, target);
            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (false, ex.Message);
        }
    }

    private static T Require<T>(T value, string paramName)
        where T : class => value ?? throw new ArgumentNullException(paramName);

    private readonly record struct RepairOutcome(
        bool Succeeded,
        bool WasCancelled,
        bool RequiresRestart,
        string Summary
    );

    private sealed class CallbackProgress(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }

    private static partial class ScmInterop
    {
        public const int ScManagerConnect = 0x0001;
        public const int ServiceQueryStatus = 0x0004;
        public const int ServiceStart = 0x0010;
        public const int ServiceStop = 0x0020;

        public const uint ServiceControlStop = 0x00000001;

        public const uint ServiceStopped = 0x00000001;
        public const uint ServiceStartPending = 0x00000002;
        public const uint ServiceStopPending = 0x00000003;
        public const uint ServiceRunning = 0x00000004;

        public const int ErrorDependentServicesRunning = 1051;
        public const int ErrorServiceAlreadyRunning = 1056;
        public const int ErrorServiceDisabled = 1058;
        public const int ErrorServiceDoesNotExist = 1060;
        public const int ErrorServiceNotActive = 1062;

        [StructLayout(LayoutKind.Sequential)]
        public struct ServiceStatus
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
        }

        [LibraryImport(
            "advapi32.dll",
            EntryPoint = "OpenSCManagerW",
            SetLastError = true,
            StringMarshalling = StringMarshalling.Utf16
        )]
        public static partial IntPtr OpenSCManager(
            string? machineName,
            string? databaseName,
            int desiredAccess
        );

        [LibraryImport(
            "advapi32.dll",
            EntryPoint = "OpenServiceW",
            SetLastError = true,
            StringMarshalling = StringMarshalling.Utf16
        )]
        public static partial IntPtr OpenService(
            IntPtr scManager,
            string serviceName,
            int desiredAccess
        );

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool QueryServiceStatus(
            IntPtr service,
            out ServiceStatus serviceStatus
        );

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool ControlService(
            IntPtr service,
            uint control,
            out ServiceStatus serviceStatus
        );

        [LibraryImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool StartService(
            IntPtr service,
            uint numServiceArgs,
            IntPtr serviceArgVectors
        );

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool CloseServiceHandle(IntPtr serviceHandle);
    }
}
