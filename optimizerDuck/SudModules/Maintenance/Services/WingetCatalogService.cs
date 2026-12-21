using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using optimizerDuck.SudModules.Maintenance.Models;

namespace optimizerDuck.SudModules.Maintenance.Services;

/// <summary>
///     Provides a curated Winget package catalog, live upgrade discovery, and safe package
///     installation and upgrade execution using strict package ID validation and
///     <see cref="ProcessStartInfo.ArgumentList" />.
/// </summary>
public sealed partial class WingetCatalogService
{
    private const string WingetMissingMessage =
        "Winget não encontrado. Instale o 'App Installer' na Microsoft Store.";
    private const string CancelledMessage = "Operação cancelada pelo utilizador.";

    private const int ExitCodeUpdateNotApplicable = unchecked((int)0x8A15002B);
    private const int ExitCodePackageAlreadyInstalled = unchecked((int)0x8A150061);

    private static readonly TimeSpan AvailabilityTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StreamDrainTimeout = TimeSpan.FromSeconds(4);

    private static readonly HashSet<string> UnknownVersionTokens = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "Unknown",
        "Desconhecido",
        "Desconocido",
        "Inconnu",
        "Unbekannt",
        "Sconosciuto",
        "Nieznany",
        "N/A",
    };

    private static readonly IReadOnlyList<WingetCatalogApp> CuratedCatalog =
    [
        // Essenciais
        new(
            "7zip.7zip",
            "7-Zip",
            "Essenciais",
            "Compactador e extrator leve de ficheiros 7z, ZIP, RAR e TAR."
        ),
        new(
            "Notepad++.Notepad++",
            "Notepad++",
            "Essenciais",
            "Editor de texto e código rápido com destaque de sintaxe."
        ),
        new(
            "voidtools.Everything",
            "Everything Search",
            "Essenciais",
            "Pesquisa instantânea de ficheiros e pastas por nome em NTFS."
        ),
        new(
            "VideoLAN.VLC",
            "VLC Media Player",
            "Essenciais",
            "Reprodutor multimédia gratuito com suporte integrado para codecs."
        ),
        new(
            "ShareX.ShareX",
            "ShareX",
            "Essenciais",
            "Captura de ecrã, gravação leve e ferramentas de produtividade."
        ),
        new(
            "SumatraPDF.SumatraPDF",
            "SumatraPDF",
            "Essenciais",
            "Leitor ultraleve de PDF, ePub, MOBI e banda desenhada."
        ),
        // Browsers
        new(
            "Mozilla.Firefox",
            "Mozilla Firefox",
            "Browsers",
            "Navegador focado em privacidade, extensões e desempenho consistente."
        ),
        new(
            "Brave.Brave",
            "Brave Browser",
            "Browsers",
            "Navegador baseado em Chromium com bloqueador de anúncios e rastreadores."
        ),
        new(
            "Google.Chrome",
            "Google Chrome",
            "Browsers",
            "Navegador amplamente compatível com serviços web e extensões."
        ),
        // Gaming & Hardware
        new(
            "Valve.Steam",
            "Steam",
            "Gaming & Hardware",
            "Plataforma principal de biblioteca, downloads e atualização de jogos PC."
        ),
        new(
            "Discord.Discord",
            "Discord",
            "Gaming & Hardware",
            "Comunicação por voz, vídeo e comunidades para jogos e equipas."
        ),
        new(
            "Guru3D.Afterburner",
            "MSI Afterburner",
            "Gaming & Hardware",
            "Controlo de GPU, curvas de ventoinhas e monitorização em jogo."
        ),
        new(
            "TechPowerUp.GPU-Z",
            "GPU-Z",
            "Gaming & Hardware",
            "Diagnóstico detalhado da placa gráfica, sensores e estado do barramento."
        ),
        new(
            "REALiX.HWiNFO",
            "HWiNFO64",
            "Gaming & Hardware",
            "Monitorização abrangente de temperaturas, voltagens e sensores de hardware."
        ),
        new(
            "Wagnardsoft.DisplayDriverUninstaller",
            "Display Driver Uninstaller (DDU)",
            "Gaming & Hardware",
            "Remoção limpa de drivers gráficos AMD, NVIDIA e Intel."
        ),
        // Runtimes
        new(
            "Microsoft.VCRedist.2015+.x64",
            "Visual C++ 2015–2022 Redistributable (x64)",
            "Runtimes",
            "Bibliotecas C++ 64-bit necessárias para jogos e aplicações nativas."
        ),
        new(
            "Microsoft.VCRedist.2015+.x86",
            "Visual C++ 2015–2022 Redistributable (x86)",
            "Runtimes",
            "Bibliotecas C++ 32-bit necessárias para jogos e utilitários antigos."
        ),
        new(
            "Microsoft.DotNet.DesktopRuntime.8",
            ".NET 8 Desktop Runtime",
            "Runtimes",
            "Ambiente de execução necessário para aplicações desktop .NET 8."
        ),
        new(
            "Microsoft.DotNet.DesktopRuntime.10",
            ".NET 10 Desktop Runtime",
            "Runtimes",
            "Ambiente de execução necessário para aplicações desktop .NET 10."
        ),
    ];

    private readonly Func<
        IReadOnlyList<string>,
        IProgress<string>?,
        CancellationToken,
        Task<(bool Started, int ExitCode, string StdOut, string StdErr, string? StartError)>
    > _runWingetAsync;
    private readonly ILogger<WingetCatalogService> _logger;

    /// <summary>Gets the curated catalog of verified Winget packages.</summary>
    /// <value>A read-only list of applications grouped into four maintenance categories.</value>
    public IReadOnlyList<WingetCatalogApp> Catalog => CuratedCatalog;

    /// <summary>Initializes a new instance of the <see cref="WingetCatalogService" /> class.</summary>
    /// <param name="logger">The logger used to record Winget execution warnings and errors.</param>
    public WingetCatalogService(ILogger<WingetCatalogService> logger)
        : this(RunWingetLiveAsync, Require(logger, nameof(logger))) { }

    internal WingetCatalogService(
        Func<
            IReadOnlyList<string>,
            IProgress<string>?,
            CancellationToken,
            Task<(bool Started, int ExitCode, string StdOut, string StdErr, string? StartError)>
        > runWingetAsync,
        ILogger<WingetCatalogService> logger
    )
    {
        ArgumentNullException.ThrowIfNull(runWingetAsync);
        ArgumentNullException.ThrowIfNull(logger);

        _runWingetAsync = runWingetAsync;
        _logger = logger;
    }

    /// <summary>Validates that a candidate Winget package identifier contains only safe characters.</summary>
    /// <param name="packageId">The package identifier to validate.</param>
    /// <returns>
    ///     <see langword="true" /> if <paramref name="packageId" /> matches the strict Winget
    ///     identifier pattern without traversal sequences or leading flags; otherwise,
    ///     <see langword="false" />.
    /// </returns>
    public static bool IsValidPackageId(string? packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return false;

        if (packageId.Contains("..", StringComparison.Ordinal))
            return false;

        return PackageIdRegex().IsMatch(packageId);
    }

    /// <summary>Checks whether <c>winget.exe</c> is installed and responsive on this machine.</summary>
    /// <param name="cancellationToken">A token to cancel the availability check.</param>
    /// <returns>The availability status, detected version string, and user-facing guidance message.</returns>
    public async Task<WingetAvailabilityStatus> CheckAvailabilityAsync(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(AvailabilityTimeout);

        try
        {
            var result = await _runWingetAsync(["--version"], null, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!result.Started || result.ExitCode != 0)
            {
                var startError = SanitizeProgressLine(result.StartError ?? string.Empty);
                if (!result.Started)
                {
                    if (startError.Length > 0)
                    {
                        _logger.LogInformation(
                            "Winget is unavailable: {StartError}",
                            startError
                        );
                    }

                    return new WingetAvailabilityStatus(false, null, WingetMissingMessage);
                }

                if (startError.Length > 0)
                {
                    _logger.LogWarning(
                        "Winget availability check failed after start (exit code {ExitCode}): {StartError}",
                        result.ExitCode,
                        startError
                    );
                    return new WingetAvailabilityStatus(
                        false,
                        null,
                        $"Erro ao verificar o Winget (código de saída {result.ExitCode}): {startError}"
                    );
                }

                return new WingetAvailabilityStatus(false, null, WingetMissingMessage);
            }

            var version = ExtractFirstNonEmptyLine(result.StdOut);
            return string.IsNullOrEmpty(version)
                ? new WingetAvailabilityStatus(true, null, "Winget disponível.")
                : new WingetAvailabilityStatus(true, version, $"Winget disponível ({version}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WingetAvailabilityStatus(
                false,
                null,
                "Tempo limite excedido ao verificar o Winget. Verifique se o 'App Installer' está instalado."
            );
        }
    }

    /// <summary>Lists packages that have available upgrades reported by Winget.</summary>
    /// <param name="cancellationToken">A token to cancel the upgrade query.</param>
    /// <returns>A tuple indicating success, the parsed upgrade items, and a localized status message.</returns>
    public async Task<(
        bool Succeeded,
        IReadOnlyList<WingetUpgradeItem> Items,
        string Message
    )> ListUpgradesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _runWingetAsync(
                ["upgrade", "--accept-source-agreements", "--disable-interactivity"],
                null,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (!result.Started)
            return (false, [], WingetMissingMessage);

        if (result.ExitCode == ExitCodeUpdateNotApplicable)
            return (true, [], "Não existem atualizações disponíveis.");

        if (result.ExitCode != 0)
        {
            var startError = SanitizeProgressLine(result.StartError ?? string.Empty);
            if (startError.Length > 0)
            {
                _logger.LogWarning(
                    "Winget upgrade listing failed (exit code {ExitCode}): {StartError}",
                    result.ExitCode,
                    startError
                );
            }

            var outputDetails = ExtractFirstNonEmptyLine(result.StdErr)
                ?? ExtractFirstNonEmptyLine(result.StdOut);
            var details = outputDetails switch
            {
                null when startError.Length > 0 => startError,
                not null when startError.Length > 0
                    && !outputDetails.Contains(startError, StringComparison.Ordinal) =>
                    $"{outputDetails} ({startError})",
                _ => outputDetails,
            };
            var message = string.IsNullOrWhiteSpace(details)
                ? $"Falha ao listar atualizações do Winget (código de saída {result.ExitCode})."
                : $"Falha ao listar atualizações do Winget (código de saída {result.ExitCode}): {details}";
            return (false, [], message);
        }

        var items = ParseUpgradeTable(result.StdOut);
        var summary = items.Count switch
        {
            0 => "Não existem atualizações disponíveis.",
            1 => "1 atualização disponível.",
            _ => $"{items.Count} atualizações disponíveis.",
        };

        return (true, items, summary);
    }

    /// <summary>Installs the specified Winget package silently using exact ID matching.</summary>
    /// <param name="packageId">The validated Winget package identifier to install.</param>
    /// <param name="progress">An optional reporter receiving sanitized output lines in real time.</param>
    /// <param name="cancellationToken">A token to cancel the installation.</param>
    /// <returns>The outcome, exit code, summary message, and collected output lines.</returns>
    public Task<WingetOperationResult> InstallPackageAsync(
        string packageId,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default
    ) => ExecutePackageCommandAsync("install", packageId, progress, cancellationToken);

    /// <summary>Upgrades the specified Winget package silently using exact ID matching.</summary>
    /// <param name="packageId">The validated Winget package identifier to upgrade.</param>
    /// <param name="progress">An optional reporter receiving sanitized output lines in real time.</param>
    /// <param name="cancellationToken">A token to cancel the upgrade.</param>
    /// <returns>The outcome, exit code, summary message, and collected output lines.</returns>
    public Task<WingetOperationResult> UpgradePackageAsync(
        string packageId,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default
    ) => ExecutePackageCommandAsync("upgrade", packageId, progress, cancellationToken);

    internal static IReadOnlyList<WingetUpgradeItem> ParseUpgradeTable(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var rawLines = output.Split('\n');
        var lines = new List<string>(rawLines.Length);
        foreach (var raw in rawLines)
            lines.Add(NormalizeTableLine(raw));

        var items = new List<WingetUpgradeItem>();
        List<int>? lastColumns = null;
        var inExplicitSection = false;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (IsSeparatorLine(line))
            {
                if (i == 0)
                    continue;

                var columns = GetHeaderColumnStarts(lines[i - 1]);
                if (columns.Count < 4)
                    continue;

                lastColumns = columns;
                inExplicitSection = false;
                i++;

                while (i < lines.Count)
                {
                    var row = lines[i];
                    if (string.IsNullOrWhiteSpace(row) || IsSeparatorLine(row))
                    {
                        i--;
                        break;
                    }

                    if (TryParseUpgradeRow(row, columns, out var item))
                        items.Add(item);

                    i++;
                }

                continue;
            }

            if (IsExplicitTargetingHeading(line))
            {
                inExplicitSection = true;
                continue;
            }

            if (
                inExplicitSection
                && lastColumns is not null
                && !string.IsNullOrWhiteSpace(line)
                && (i + 1 >= lines.Count || !IsSeparatorLine(lines[i + 1]))
                && TryParseUpgradeRow(line, lastColumns, out var explicitItem)
            )
            {
                items.Add(explicitItem);
            }
        }

        return items;
    }

    private async Task<WingetOperationResult> ExecutePackageCommandAsync(
        string verb,
        string packageId,
        IProgress<string>? progress,
        CancellationToken cancellationToken
    )
    {
        if (!IsValidPackageId(packageId))
        {
            var invalidMessage = $"Identificador de pacote Winget inválido: '{packageId}'.";
            return new WingetOperationResult(
                packageId ?? string.Empty,
                Succeeded: false,
                WasCancelled: false,
                ExitCode: -1,
                Summary: invalidMessage,
                LogLines: [invalidMessage]
            );
        }

        var logLock = new Lock();
        var logLines = new List<string>();
        var receivedProgress = 0;
        var collector = new CallbackProgress(line =>
        {
            var sanitized = SanitizeProgressLine(line);
            if (sanitized.Length == 0)
                return;

            Interlocked.Exchange(ref receivedProgress, 1);
            lock (logLock)
            {
                logLines.Add(sanitized);
            }

            progress?.Report(sanitized);
        });

        string[] arguments =
        [
            verb,
            "--id",
            packageId,
            "--exact",
            "--silent",
            "--accept-package-agreements",
            "--accept-source-agreements",
            "--disable-interactivity",
        ];

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await _runWingetAsync(arguments, collector, cancellationToken)
                .ConfigureAwait(false);

            if (Volatile.Read(ref receivedProgress) == 0)
            {
                AppendLinesFromOutput(result.StdOut, collector);
                AppendLinesFromOutput(result.StdErr, collector);
            }

            if (!result.Started)
            {
                var startError = SanitizeProgressLine(result.StartError ?? string.Empty);
                if (startError.Length > 0)
                {
                    _logger.LogInformation(
                        "Winget failed to start for {Verb} {PackageId}: {StartError}",
                        verb,
                        packageId,
                        startError
                    );
                }

                var summary = startError.Length == 0
                    ? WingetMissingMessage
                    : $"{WingetMissingMessage} ({startError})";
                collector.Report(summary);
                return new WingetOperationResult(
                    packageId,
                    Succeeded: false,
                    WasCancelled: false,
                    ExitCode: result.ExitCode,
                    Summary: summary,
                    LogLines: SnapshotLogs(logLock, logLines)
                );
            }

            if (result.ExitCode == 0)
            {
                var summary = verb == "install"
                    ? $"{packageId} instalado com sucesso."
                    : $"{packageId} atualizado com sucesso.";
                return new WingetOperationResult(
                    packageId,
                    Succeeded: true,
                    WasCancelled: false,
                    ExitCode: 0,
                    Summary: summary,
                    LogLines: SnapshotLogs(logLock, logLines)
                );
            }

            if (result.ExitCode == ExitCodePackageAlreadyInstalled)
            {
                var summary = $"{packageId} já está instalado na versão mais recente.";
                return new WingetOperationResult(
                    packageId,
                    Succeeded: true,
                    WasCancelled: false,
                    ExitCode: result.ExitCode,
                    Summary: summary,
                    LogLines: SnapshotLogs(logLock, logLines)
                );
            }

            if (result.ExitCode == ExitCodeUpdateNotApplicable)
            {
                var summary = $"{packageId} já está atualizado (nenhuma atualização aplicável).";
                return new WingetOperationResult(
                    packageId,
                    Succeeded: true,
                    WasCancelled: false,
                    ExitCode: result.ExitCode,
                    Summary: summary,
                    LogLines: SnapshotLogs(logLock, logLines)
                );
            }

            var actionLabel = verb == "install" ? "instalar" : "atualizar";
            var postStartError = SanitizeProgressLine(result.StartError ?? string.Empty);
            if (postStartError.Length > 0)
            {
                _logger.LogWarning(
                    "Winget {Verb} failed for {PackageId} (exit code {ExitCode}): {StartError}",
                    verb,
                    packageId,
                    result.ExitCode,
                    postStartError
                );

                if (!ContainsLogLine(logLock, logLines, postStartError))
                    collector.Report(postStartError);
            }

            var failureSummary = postStartError.Length > 0
                ? $"Falha ao {actionLabel} {packageId} (código de saída {result.ExitCode}): {postStartError}"
                : $"Falha ao {actionLabel} {packageId} (código de saída {result.ExitCode}).";
            return new WingetOperationResult(
                packageId,
                Succeeded: false,
                WasCancelled: false,
                ExitCode: result.ExitCode,
                Summary: failureSummary,
                LogLines: SnapshotLogs(logLock, logLines)
            );
        }
        catch (OperationCanceledException)
        {
            collector.Report(CancelledMessage);
            return new WingetOperationResult(
                packageId,
                Succeeded: false,
                WasCancelled: true,
                ExitCode: -1,
                Summary: CancelledMessage,
                LogLines: SnapshotLogs(logLock, logLines)
            );
        }
        catch (Exception ex)
        {
            var errorMessage = $"Erro inesperado ao executar Winget para '{packageId}': {ex.Message}";
            _logger.LogError(
                ex,
                "Unexpected error executing winget {Verb} for package {PackageId}",
                verb,
                packageId
            );
            collector.Report(errorMessage);
            return new WingetOperationResult(
                packageId,
                Succeeded: false,
                WasCancelled: false,
                ExitCode: -1,
                Summary: errorMessage,
                LogLines: SnapshotLogs(logLock, logLines)
            );
        }
    }

    private static async Task<(
        bool Started,
        int ExitCode,
        string StdOut,
        string StdErr,
        string? StartError
    )> RunWingetLiveAsync(
        IReadOnlyList<string> arguments,
        IProgress<string>? progress,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = "winget.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
            when (ex is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return (false, -1, string.Empty, string.Empty, ex.Message);
        }

        if (process is null)
            return (false, -1, string.Empty, string.Empty, "Não foi possível iniciar o processo winget.exe.");

        using (process)
        using (
            cancellationToken.Register(
                static state => TryKillProcessTree((Process)state!),
                process
            )
        )
        {
            Task<string>? stdoutTask = null;
            Task<string>? stderrTask = null;
            try
            {
                stdoutTask = ReadStreamAsync(process.StandardOutput, progress, cancellationToken);
                stderrTask = ReadStreamAsync(process.StandardError, progress, cancellationToken);

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await DrainStreamTasksAsync(stdoutTask, stderrTask, StreamDrainTimeout)
                    .ConfigureAwait(false);
                var stdOut = stdoutTask.IsCompletedSuccessfully
                    ? stdoutTask.Result
                    : string.Empty;
                var stdErr = stderrTask.IsCompletedSuccessfully
                    ? stderrTask.Result
                    : string.Empty;
                return (true, process.ExitCode, stdOut, stdErr, null);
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
                return (true, -1, string.Empty, string.Empty, ex.Message);
            }
        }
    }

    private static async Task<string> ReadStreamAsync(
        StreamReader reader,
        IProgress<string>? progress,
        CancellationToken cancellationToken
    )
    {
        var rawOutput = new StringBuilder();
        var lineBuffer = new StringBuilder();
        var buffer = new char[1024];

        while (true)
        {
            var charsRead = await reader
                .ReadAsync(buffer.AsMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (charsRead == 0)
                break;

            rawOutput.Append(buffer, 0, charsRead);
            for (var i = 0; i < charsRead; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    var sanitized = SanitizeProgressLine(lineBuffer.ToString());
                    if (sanitized.Length > 0)
                        progress?.Report(sanitized);
                    lineBuffer.Clear();
                }
                else
                {
                    lineBuffer.Append(ch);
                }
            }
        }

        if (lineBuffer.Length > 0)
        {
            var sanitized = SanitizeProgressLine(lineBuffer.ToString());
            if (sanitized.Length > 0)
                progress?.Report(sanitized);
        }

        return rawOutput.ToString();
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
            // Best-effort bounded drain: detached child installers may keep inherited pipes open.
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

    private static string NormalizeTableLine(string rawLine)
    {
        if (string.IsNullOrEmpty(rawLine))
            return string.Empty;

        var cleaned = AnsiEscapeRegex()
            .Replace(rawLine, string.Empty)
            .Replace("\0", string.Empty)
            .Replace("\uFEFF", string.Empty)
            .TrimEnd('\r');

        var lastCr = cleaned.LastIndexOf('\r');
        if (lastCr >= 0)
            cleaned = cleaned[(lastCr + 1)..];

        return cleaned.TrimEnd();
    }

    private static string SanitizeProgressLine(string rawLine) =>
        NormalizeTableLine(rawLine).Trim();

    private static string? ExtractFirstNonEmptyLine(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        foreach (var rawLine in output.Split('\n'))
        {
            var sanitized = SanitizeProgressLine(rawLine);
            if (sanitized.Length > 0)
                return sanitized;
        }

        return null;
    }

    private static void AppendLinesFromOutput(string output, IProgress<string> collector)
    {
        if (string.IsNullOrWhiteSpace(output))
            return;

        foreach (var rawLine in output.Split('\n'))
            collector.Report(rawLine);
    }

    private static bool IsSeparatorLine(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 10)
            return false;

        foreach (var ch in trimmed)
        {
            if (ch != '-')
                return false;
        }

        return true;
    }

    private static bool IsExplicitTargetingHeading(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || !trimmed.EndsWith(':'))
            return false;

        return trimmed.Contains("explicit", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("explícit", StringComparison.OrdinalIgnoreCase);
    }

    private static List<int> GetHeaderColumnStarts(string headerLine)
    {
        var columns = FindColumnStarts(headerLine, minGapSpaces: 2);
        return columns.Count >= 4 ? columns : FindColumnStarts(headerLine, minGapSpaces: 1);
    }

    private static List<int> FindColumnStarts(string headerLine, int minGapSpaces)
    {
        var starts = new List<int>();
        var i = 0;

        while (i < headerLine.Length && char.IsWhiteSpace(headerLine[i]))
            i++;

        if (i >= headerLine.Length)
            return starts;

        starts.Add(i);

        var gapSpaces = 0;
        for (; i < headerLine.Length; i++)
        {
            if (char.IsWhiteSpace(headerLine[i]))
            {
                gapSpaces++;
                continue;
            }

            if (gapSpaces >= minGapSpaces)
                starts.Add(i);

            gapSpaces = 0;
        }

        return starts;
    }

    private static bool TryParseUpgradeRow(
        string row,
        IReadOnlyList<int> columns,
        out WingetUpgradeItem item
    )
    {
        if (TryParseRowWithOffsets(row, columns, out item))
            return true;

        var hasSourceColumn = columns.Count >= 5;
        if (TryParseRowWithRightAnchor(row, hasSourceColumn, out item))
            return true;

        if (hasSourceColumn && TryParseRowWithRightAnchor(row, hasSourceColumn: false, out item))
            return true;

        item = default!;
        return false;
    }

    private static bool TryParseRowWithOffsets(
        string row,
        IReadOnlyList<int> columns,
        out WingetUpgradeItem item
    )
    {
        item = default!;
        if (columns.Count < 4 || row.Length <= columns[2])
            return false;

        for (var c = 1; c < columns.Count; c++)
        {
            var boundary = columns[c];
            if (
                boundary > 0
                && boundary < row.Length
                && !char.IsWhiteSpace(row[boundary - 1])
                && !char.IsWhiteSpace(row[boundary])
            )
            {
                return false;
            }
        }

        var name = SliceColumn(row, columns[0], columns[1]);
        var packageId = SliceColumn(row, columns[1], columns[2]);
        var version = SliceColumn(row, columns[2], columns[3]);
        var availableEnd = columns.Count >= 5 ? columns[4] : row.Length;
        var available = SliceColumn(row, columns[3], availableEnd);
        var source = columns.Count >= 5 ? SliceColumn(row, columns[4], row.Length) : string.Empty;

        if (
            name.Length == 0
            || !IsValidPackageId(packageId)
            || !LooksLikeVersion(version)
            || !LooksLikeVersion(available)
            || !IsValidSource(source)
        )
        {
            return false;
        }

        item = new WingetUpgradeItem(name, packageId, version, available, source);
        return true;
    }

    private static bool TryParseRowWithRightAnchor(
        string row,
        bool hasSourceColumn,
        out WingetUpgradeItem item
    )
    {
        item = default!;
        var tokens = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var minTokens = hasSourceColumn ? 5 : 4;
        if (tokens.Length < minTokens)
            return false;

        var idx = tokens.Length - 1;
        var source = string.Empty;
        if (hasSourceColumn)
        {
            source = tokens[idx--];
            if (source.Length == 0 || !IsValidSource(source))
                return false;
        }

        var available = ReadVersionFromRight(tokens, ref idx);
        var version = ReadVersionFromRight(tokens, ref idx);
        if (idx < 1)
            return false;

        var packageId = tokens[idx--];
        var name = string.Join(' ', tokens[..(idx + 1)]);

        if (
            name.Length == 0
            || !IsValidPackageId(packageId)
            || !LooksLikePackageIdForFallback(packageId)
            || !LooksLikeVersion(version)
            || !LooksLikeVersion(available)
        )
        {
            return false;
        }

        item = new WingetUpgradeItem(name, packageId, version, available, source);
        return true;
    }

    private static string SliceColumn(string row, int start, int end)
    {
        if (start >= row.Length)
            return string.Empty;

        var clampedEnd = Math.Min(end, row.Length);
        return clampedEnd <= start ? string.Empty : row[start..clampedEnd].Trim();
    }

    private static string ReadVersionFromRight(string[] tokens, ref int index)
    {
        if (index < 0)
            return string.Empty;

        var current = tokens[index--];
        if (
            index >= 0
            && tokens[index] is "<" or ">" or "<=" or ">="
        )
        {
            var comparator = tokens[index--];
            return $"{comparator} {current}";
        }

        return current;
    }

    private static bool LooksLikePackageIdForFallback(string packageId)
    {
        if (packageId.Contains('.', StringComparison.Ordinal))
            return true;

        // Microsoft Store IDs (e.g. XP9KHM4BK9FZ7Q) contain no dot and use uppercase alphanumeric chars.
        if (packageId.Length < 10)
            return false;

        foreach (var ch in packageId)
        {
            if (!char.IsAsciiLetterUpper(ch) && !char.IsAsciiDigit(ch))
                return false;
        }

        return true;
    }

    private static bool LooksLikeVersion(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
            return false;

        if (UnknownVersionTokens.Contains(value))
            return true;

        if (value.EndsWith(':') || value.EndsWith(',') || value.EndsWith(';'))
            return false;

        foreach (var ch in value)
        {
            if (char.IsAsciiDigit(ch))
                return true;
        }

        return false;
    }

    private static bool IsValidSource(string source)
    {
        if (source.Length == 0)
            return true;

        if (source.EndsWith('.') || source.EndsWith(':') || source.EndsWith(','))
            return false;

        foreach (var ch in source)
        {
            if (char.IsWhiteSpace(ch))
                return false;
        }

        return true;
    }

    private static bool ContainsLogLine(Lock logLock, List<string> logLines, string line)
    {
        lock (logLock)
        {
            return logLines.Contains(line, StringComparer.Ordinal);
        }
    }

    private static string[] SnapshotLogs(Lock logLock, List<string> logLines)
    {
        lock (logLock)
        {
            return [.. logLines];
        }
    }

    private static T Require<T>(T value, string paramName)
        where T : class => value ?? throw new ArgumentNullException(paramName);

    [GeneratedRegex(
        @"\A[A-Za-z0-9][A-Za-z0-9._+\-]{1,120}\z",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex PackageIdRegex();

    [GeneratedRegex(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex AnsiEscapeRegex();

    private sealed class CallbackProgress(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }
}
