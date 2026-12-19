using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.SudModules.Network.Views;
using optimizerDuck.SudModules.Nvidia.Views;
using optimizerDuck.UI.Pages;
using optimizerDuck.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.SudModules.Diagnostics.ViewModels;

/// <summary>
///     ViewModel for the <c>Diagnóstico &amp; Relatório</c> page: automatic Before/After health
///     scanning, 5-pillar scoring, reversible CPU hog radar, visual app shield status, duplicate
///     software overview, and offline HTML/Markdown report export.
/// </summary>
public sealed partial class DiagnosticsPageViewModel : ViewModel, IDisposable
{
    private readonly CpuHogRadarService _cpuHogRadarService;
    private readonly DiagnosticReportExporter _reportExporter;
    private readonly INavigationService _navigationService;
    private readonly ISnackbarService _snackbarService;
    private readonly ILogger<DiagnosticsPageViewModel> _logger;
    private readonly Func<CancellationToken, Task<DiagnosticSnapshot>> _scanProvider;
    private readonly Func<string?> _selectExportDirectory;
    private readonly Action<string> _openPathAction;
    private readonly bool _usesDefaultOpenPath;
    private readonly string? _sessionStorePath;
    private readonly string? _cpuHogUndoStorePath;

    private readonly Lock _ctsLock = new();
    private CancellationTokenSource? _activeCts;
    private bool _retryInitialScanOnNavigate;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanExportReport))]
    [NotifyPropertyChangedFor(nameof(CanOpenLastReport))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanExportReport))]
    [NotifyPropertyChangedFor(nameof(CanOpenLastReport))]
    private bool _isApplyingChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanExportReport))]
    [NotifyPropertyChangedFor(nameof(CanOpenLastReport))]
    private bool _isExporting;

    [ObservableProperty]
    private string _statusMessage =
        "Pronto para executar o diagnóstico de saúde do sistema e gerar comparação Antes / Depois.";

    [ObservableProperty]
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    private DiagnosticSession? _currentSession;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExportReport))]
    private bool _hasSession;

    [ObservableProperty]
    private bool _hasComparison;

    [ObservableProperty]
    private int _beforeScore;

    [ObservableProperty]
    private int? _afterScore;

    [ObservableProperty]
    private int _activeScore;

    [ObservableProperty]
    private int _scoreDelta;

    [ObservableProperty]
    private string _scoreDeltaDisplay = "0 pts";

    [ObservableProperty]
    private string _trafficLightLabel = "—";

    [ObservableProperty]
    private HealthTrafficLight _activeTrafficLight = HealthTrafficLight.Yellow;

    [ObservableProperty]
    private string _sessionHeaderSummary = "A aguardar primeira leitura...";

    [ObservableProperty]
    private string _hardwareSummaryLine = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastExportedReport))]
    [NotifyPropertyChangedFor(nameof(CanOpenLastReport))]
    private string? _lastExportedHtmlPath;

    [ObservableProperty]
    private bool _hasFindings;

    [ObservableProperty]
    private bool _hasMetricDeltas;

    [ObservableProperty]
    private bool _hasVisualApps;

    [ObservableProperty]
    private bool _hasCpuHogs;

    [ObservableProperty]
    private bool _hasDuplicateApps;

    /// <summary>Raised when a finding asks the view to scroll the CPU radar section into view.</summary>
    public event EventHandler? BringCpuRadarIntoViewRequested;

    /// <summary>Gets the 5 weighted health pillar scores for the active evaluation.</summary>
    public ObservableCollection<PillarScore> Pillars { get; } = [];

    /// <summary>Gets the prioritized actionable findings for the active evaluation.</summary>
    public ObservableCollection<HealthFinding> Findings { get; } = [];

    /// <summary>Gets concrete measured Before/After metric changes.</summary>
    public ObservableCollection<MetricDelta> MetricDeltas { get; } = [];

    /// <summary>Gets visual customization apps detected and protected by the shield.</summary>
    public ObservableCollection<VisualAppMatch> VisualApps { get; } = [];

    /// <summary>Gets curated background CPU hog services and tasks with undo status.</summary>
    public ObservableCollection<CpuHogItem> CpuHogs { get; } = [];

    /// <summary>Gets duplicate or conflicting installed application groups.</summary>
    public ObservableCollection<DuplicateAppGroup> DuplicateApps { get; } = [];

    /// <summary>Gets whether no scan, mutation, or export is currently running.</summary>
    public bool CanRunActions => !IsScanning && !IsApplyingChange && !IsExporting;

    /// <summary>Gets whether a report can be exported from the current session.</summary>
    public bool CanExportReport => HasSession && CanRunActions;

    /// <summary>Gets whether a report HTML path has been exported in this view session.</summary>
    public bool HasLastExportedReport => !string.IsNullOrWhiteSpace(LastExportedHtmlPath);

    /// <summary>Gets whether the last exported HTML report can be opened now.</summary>
    public bool CanOpenLastReport => HasLastExportedReport && CanRunActions;

    /// <summary>Initializes a new instance of <see cref="DiagnosticsPageViewModel"/> for DI.</summary>
    public DiagnosticsPageViewModel(
        SystemHealthScannerService scannerService,
        VisualAppShieldService visualAppShieldService,
        CpuHogRadarService cpuHogRadarService,
        DiagnosticReportExporter reportExporter,
        INavigationService navigationService,
        ISnackbarService snackbarService,
        ILogger<DiagnosticsPageViewModel> logger
    )
        : this(
            cpuHogRadarService,
            reportExporter,
            navigationService,
            snackbarService,
            logger,
            scanProvider: (
                scannerService ?? throw new ArgumentNullException(nameof(scannerService))
            ).RunAutoScanAsync,
            selectExportDirectory: null,
            openPathAction: null,
            sessionStorePath: null,
            cpuHogUndoStorePath: null
        )
    {
        ArgumentNullException.ThrowIfNull(visualAppShieldService);
    }

    internal DiagnosticsPageViewModel(
        CpuHogRadarService cpuHogRadarService,
        DiagnosticReportExporter reportExporter,
        INavigationService navigationService,
        ISnackbarService snackbarService,
        ILogger<DiagnosticsPageViewModel> logger,
        Func<CancellationToken, Task<DiagnosticSnapshot>>? scanProvider = null,
        Func<string?>? selectExportDirectory = null,
        Action<string>? openPathAction = null,
        string? sessionStorePath = null,
        string? cpuHogUndoStorePath = null
    )
    {
        ArgumentNullException.ThrowIfNull(cpuHogRadarService);
        ArgumentNullException.ThrowIfNull(reportExporter);
        ArgumentNullException.ThrowIfNull(navigationService);
        ArgumentNullException.ThrowIfNull(snackbarService);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(scanProvider);

        _cpuHogRadarService = cpuHogRadarService;
        _reportExporter = reportExporter;
        _navigationService = navigationService;
        _snackbarService = snackbarService;
        _logger = logger;
        _scanProvider = scanProvider;
        _selectExportDirectory = selectExportDirectory ?? SelectExportDirectoryWithDialog;
        _usesDefaultOpenPath = openPathAction is null;
        _openPathAction = openPathAction ?? OpenPathWithShell;
        _sessionStorePath = sessionStorePath;
        _cpuHogUndoStorePath = cpuHogUndoStorePath;
    }

    /// <inheritdoc />
    public override async Task OnNavigatedToAsync()
    {
        var wasAlreadyInitialized = IsInitialized;
        await base.OnNavigatedToAsync();

        if (
            wasAlreadyInitialized
            && _retryInitialScanOnNavigate
            && !HasSession
            && CanRunActions
            && !_disposed
        )
        {
            _retryInitialScanOnNavigate = false;
            await RunScanInternalAsync(resetSession: false, suppressCancellationStatus: true);
        }
    }

    /// <inheritdoc />
    protected override async Task InitializeOnceAsync()
    {
        await RunScanInternalAsync(resetSession: false, suppressCancellationStatus: true);
    }

    /// <inheritdoc />
    public override void OnNavigatedFrom()
    {
        lock (_ctsLock)
        {
            if (!_disposed)
            {
                _activeCts?.Cancel();
            }
        }

        base.OnNavigatedFrom();
    }

    [RelayCommand]
    private async Task RunScanAsync()
    {
        await RunScanInternalAsync(resetSession: false, suppressCancellationStatus: false);
    }

    [RelayCommand]
    private async Task StartNewSessionAsync()
    {
        await RunScanInternalAsync(resetSession: true, suppressCancellationStatus: false);
    }

    [RelayCommand]
    private async Task DisableCpuHogAsync(CpuHogItem? item)
    {
        if (item is null || _disposed || !CanRunActions)
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var result = await Task.Run(() =>
                _cpuHogRadarService.DisableCpuHogAsync(
                    item,
                    _cpuHogUndoStorePath,
                    CancellationToken.None
                )
            );
            var refreshed = await Task.Run(() =>
                _cpuHogRadarService.ScanCpuHogs(_cpuHogUndoStorePath)
            );
            ApplyCpuHogs(refreshed);

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Success;
                StatusMessage = $"'{item.DisplayName}' desativado com backup reversível salvo.";
                ShowSnackbar(
                    "Item Desativado (Reversível)",
                    $"'{item.DisplayName}' foi desativado e pode ser revertido a qualquer momento.",
                    ControlAppearance.Success,
                    SymbolRegular.CheckmarkCircle24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                var errorText =
                    result.ErrorMessage ?? $"Não foi possível desativar '{item.DisplayName}'.";
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = errorText;
                ShowSnackbar(
                    "Falha ao Desativar Item",
                    errorText,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to disable CPU hog item {ItemId}.", item.Id);
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao desativar '{item.DisplayName}': {ex.Message}";
            ShowSnackbar(
                "Erro no Radar de CPU",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task RevertCpuHogAsync(CpuHogItem? item)
    {
        if (item is null || !item.HasUndoBaseline || _disposed || !CanRunActions)
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var result = await Task.Run(() =>
                _cpuHogRadarService.RevertCpuHogAsync(
                    item.Id,
                    _cpuHogUndoStorePath,
                    CancellationToken.None
                )
            );
            var refreshed = await Task.Run(() =>
                _cpuHogRadarService.ScanCpuHogs(_cpuHogUndoStorePath)
            );
            ApplyCpuHogs(refreshed);

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage = $"Estado original restaurado para '{item.DisplayName}'.";
                ShowSnackbar(
                    "Item Revertido",
                    $"O estado anterior de '{item.DisplayName}' foi restaurado.",
                    ControlAppearance.Info,
                    SymbolRegular.ArrowUndo24,
                    TimeSpan.FromSeconds(4)
                );
            }
            else
            {
                var errorText =
                    result.ErrorMessage ?? $"Não foi possível reverter '{item.DisplayName}'.";
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = errorText;
                ShowSnackbar(
                    "Falha ao Reverter Item",
                    errorText,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to revert CPU hog item {ItemId}.", item.Id);
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao reverter '{item.DisplayName}': {ex.Message}";
            ShowSnackbar(
                "Erro no Radar de CPU",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task ExportReportAsync()
    {
        if (_disposed || !CanRunActions || CurrentSession is null)
        {
            return;
        }

        var selectedDirectory = _selectExportDirectory();
        if (string.IsNullOrWhiteSpace(selectedDirectory))
        {
            return;
        }

        var ct = ReplaceActiveCts();
        if (ct is null)
        {
            return;
        }

        IsExporting = true;
        try
        {
            var (htmlPath, markdownPath) = await _reportExporter.ExportToFilesAsync(
                CurrentSession,
                selectedDirectory,
                ct.Value
            );

            LastExportedHtmlPath = htmlPath;
            var htmlName = Path.GetFileName(htmlPath);
            var mdName = Path.GetFileName(markdownPath);

            StatusSeverity = InfoBarSeverity.Success;
            StatusMessage = $"Relatórios exportados: {htmlName} e {mdName}.";
            ShowSnackbar(
                "Relatório Exportado",
                $"Guardado em '{selectedDirectory}': {htmlName} e {mdName}.",
                ControlAppearance.Success,
                SymbolRegular.CheckmarkCircle24,
                TimeSpan.FromSeconds(5)
            );
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Exportação do relatório cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export diagnostic reports.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao exportar relatório: {ex.Message}";
            ShowSnackbar(
                "Erro ao Exportar Relatório",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    private void OpenLastReport()
    {
        if (!HasLastExportedReport || _disposed)
        {
            return;
        }

        var path = LastExportedHtmlPath!;
        if (_usesDefaultOpenPath && !File.Exists(path))
        {
            ShowSnackbar(
                "Ficheiro Não Encontrado",
                $"O relatório '{path}' já não existe no disco.",
                ControlAppearance.Caution,
                SymbolRegular.Warning24,
                TimeSpan.FromSeconds(5)
            );
            return;
        }

        try
        {
            _openPathAction(path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open exported HTML report {Path}.", path);
            ShowSnackbar(
                "Erro ao Abrir Relatório",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
    }

    [RelayCommand]
    private void NavigateToFinding(HealthFinding? finding)
    {
        if (finding is null)
        {
            return;
        }

        switch (finding.TargetPage)
        {
            case DiagnosticActionTarget.NvidiaPage:
                _navigationService.Navigate(typeof(NvidiaPage));
                break;

            case DiagnosticActionTarget.NetworkPage:
                _navigationService.Navigate(typeof(NetworkPage));
                break;

            case DiagnosticActionTarget.DiskCleanupPage:
                _navigationService.Navigate(typeof(DiskCleanupPage));
                break;

            case DiagnosticActionTarget.OptimizePage:
                _navigationService.Navigate(typeof(OptimizePage));
                break;

            case DiagnosticActionTarget.DiagnosticsCpuRadar:
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage =
                    "Consulte o Radar de Processos CPU & Serviços (secção 3 abaixo) para desativar ou reverter itens com segurança.";
                BringCpuRadarIntoViewRequested?.Invoke(this, EventArgs.Empty);
                break;

            case DiagnosticActionTarget.None:
            default:
                break;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_ctsLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeCts?.Cancel();
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private async Task RunScanInternalAsync(bool resetSession, bool suppressCancellationStatus)
    {
        if (_disposed || !CanRunActions)
        {
            return;
        }

        var ct = ReplaceActiveCts();
        if (ct is null)
        {
            return;
        }

        _retryInitialScanOnNavigate = false;
        IsScanning = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = resetSession
            ? "A iniciar nova sessão e a capturar baseline inicial (Antes)..."
            : "A analisar GPU, rede, energia, armazenamento, processos e apps visuais...";

        try
        {
            var snapshot = await _scanProvider(ct.Value);
            var radarItems = await Task.Run(
                () => _cpuHogRadarService.ScanCpuHogs(_cpuHogUndoStorePath),
                ct.Value
            );

            ct.Value.ThrowIfCancellationRequested();

            var session = resetSession
                ? DiagnosticSessionStore.StartNewSession(snapshot, _sessionStorePath)
                : DiagnosticSessionStore.RecordSnapshot(snapshot, _sessionStorePath);

            ApplySession(session, radarItems);

            if (resetSession)
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage =
                    $"Nova sessão iniciada — baseline Antes gravada com Score {ActiveScore}/100 ({TrafficLightLabel}).";
            }
            else if (HasComparison)
            {
                StatusSeverity =
                    ScoreDelta >= 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
                StatusMessage =
                    $"Re-scan concluído — Antes: {BeforeScore}/100 · Depois: {AfterScore}/100 ({ScoreDeltaDisplay}).";
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage =
                    $"Diagnóstico inicial concluído — Score {ActiveScore}/100 ({TrafficLightLabel}). Clique em 'Re-Scan / Medir Depois' após otimizar.";
            }
        }
        catch (OperationCanceledException)
        {
            if (suppressCancellationStatus && !HasSession)
            {
                _retryInitialScanOnNavigate = true;
            }

            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = suppressCancellationStatus
                ? "Diagnóstico cancelado. Clique em 'Re-Scan / Medir Depois' para iniciar."
                : "Diagnóstico cancelado.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "System health diagnostic scan failed.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao executar diagnóstico: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    private CancellationToken? ReplaceActiveCts()
    {
        lock (_ctsLock)
        {
            if (_disposed)
            {
                return null;
            }

            _activeCts?.Cancel();
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            return _activeCts.Token;
        }
    }

    private void ApplySession(DiagnosticSession session, IReadOnlyList<CpuHogItem> radarItems)
    {
        var hasAfter = session.After is not null;
        var comparison = hasAfter
            ? HealthScoreCalculator.Compare(session.Before, session.After!)
            : null;
        var beforeEval =
            comparison?.BeforeEvaluation ?? HealthScoreCalculator.Evaluate(session.Before);
        var activeEval = comparison?.AfterEvaluation ?? beforeEval;
        var activeSnapshot = session.After ?? session.Before;

        CurrentSession = session;
        HasSession = true;
        HasComparison = hasAfter;

        BeforeScore = beforeEval.TotalScore;
        AfterScore = hasAfter ? activeEval.TotalScore : null;
        ActiveScore = activeEval.TotalScore;
        ScoreDelta = comparison?.ScoreDelta ?? 0;
        ScoreDeltaDisplay =
            comparison is not null ? FormatSignedDelta(comparison.ScoreDelta) : "0 pts";
        ActiveTrafficLight = activeEval.TrafficLight;
        TrafficLightLabel = activeEval.TrafficLight switch
        {
            HealthTrafficLight.Green => "Excelente",
            HealthTrafficLight.Yellow => "Atenção",
            _ => "Crítico",
        };

        var beforeStamp = FormatLocalTimestamp(session.Before.CapturedAtUtc);
        SessionHeaderSummary = hasAfter
            ? $"{activeSnapshot.MachineName} · Antes: {beforeStamp} · Depois: {FormatLocalTimestamp(session.After!.CapturedAtUtc)}"
            : $"{activeSnapshot.MachineName} · Antes: {beforeStamp}";

        HardwareSummaryLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{activeSnapshot.OsDisplay} · {activeSnapshot.CpuName} ({activeSnapshot.CpuCoreCount} núcleos) · {activeSnapshot.RamTotalGb:0.0} GB RAM · {activeSnapshot.PrimaryGpuName}"
        );

        ReplaceCollection(Pillars, activeEval.Pillars);
        ReplaceCollection(Findings, activeEval.Findings);
        HasFindings = Findings.Count > 0;

        ReplaceCollection(MetricDeltas, comparison?.MetricDeltas ?? []);
        HasMetricDeltas = MetricDeltas.Count > 0;

        ReplaceCollection(VisualApps, activeSnapshot.VisualApps ?? []);
        HasVisualApps = VisualApps.Count > 0;

        ReplaceCollection(DuplicateApps, activeSnapshot.DuplicateApps ?? []);
        HasDuplicateApps = DuplicateApps.Count > 0;

        ApplyCpuHogs(radarItems);
    }

    private void ApplyCpuHogs(IReadOnlyList<CpuHogItem> items)
    {
        ReplaceCollection(CpuHogs, items);
        HasCpuHogs = CpuHogs.Count > 0;
    }

    private static void ReplaceCollection<T>(
        ObservableCollection<T> target,
        IEnumerable<T> items
    )
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private static string FormatSignedDelta(int delta) =>
        delta > 0
            ? string.Create(CultureInfo.InvariantCulture, $"+{delta} pts")
            : string.Create(CultureInfo.InvariantCulture, $"{delta} pts");

    private static string FormatLocalTimestamp(DateTimeOffset utcTimestamp) =>
        utcTimestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string? SelectExportDirectoryWithDialog()
    {
        var defaultDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "SUD Optimizer Reports"
        );
        try
        {
            Directory.CreateDirectory(defaultDirectory);
        }
        catch
        {
            // Fall back to default dialog directory when Documents folder cannot be created.
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Escolher pasta para guardar o relatório",
            Multiselect = false,
        };
        if (Directory.Exists(defaultDirectory))
        {
            dialog.InitialDirectory = defaultDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static void OpenPathWithShell(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void ShowSnackbar(
        string title,
        string message,
        ControlAppearance appearance,
        SymbolRegular icon,
        TimeSpan timeout
    )
    {
        _snackbarService.Show(title, message, appearance, new SymbolIcon(icon), timeout);
    }
}
