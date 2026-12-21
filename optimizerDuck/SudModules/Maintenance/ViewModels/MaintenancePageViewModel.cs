using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using optimizerDuck.Common.Helpers;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;
using optimizerDuck.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Wpf.Ui.Extensions;

namespace optimizerDuck.SudModules.Maintenance.ViewModels;

/// <summary>
///     ViewModel for the <c>Manutenção &amp; Winget</c> page: SUD Ultimate power plan management,
///     edition-gated Windows Update security-only policy, official Windows repair toolbox with live
///     streaming logs, and curated Winget installer/updater.
/// </summary>
public sealed partial class MaintenancePageViewModel : ViewModel, IDisposable
{
    private const int MaxLiveLogLines = 400;
    private const string AllCategoriesLabel = "Todos";

    private static readonly IReadOnlyList<string> DefaultCatalogCategories =
    [
        AllCategoriesLabel,
        "Essenciais",
        "Browsers",
        "Gaming & Hardware",
        "Runtimes",
    ];

    private readonly SudPowerPlanService _powerPlanService;
    private readonly WindowsRepairService _repairService;
    private readonly WindowsUpdatePolicyService _wuPolicyService;
    private readonly WingetCatalogService _wingetService;
    private readonly ISnackbarService _snackbarService;
    private readonly ILogger<MaintenancePageViewModel> _logger;
    private readonly Func<CancellationToken, Task> _ensureSystemInfoAsync;
    private readonly Func<string, string, string, CancellationToken, Task<bool>> _confirmActionAsync;
    private readonly string? _powerPlanUndoStorePath;
    private readonly string? _wuPolicyUndoStorePath;

    private readonly Lock _ctsLock = new();
    private readonly Lock _logLock = new();
    private readonly Queue<string> _liveLogLines = new();

    private CancellationTokenSource? _activeCts;
    private bool _ctsOwnedByOperation;
    private bool _isActiveOperationReadOnly;
    private bool _isLogFlushPending;
    private bool _retryInitialRefreshOnNavigate;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanRevertSudPowerPlan))]
    [NotifyPropertyChangedFor(nameof(CanApplyWuPolicy))]
    [NotifyPropertyChangedFor(nameof(CanRevertWuPolicy))]
    [NotifyPropertyChangedFor(nameof(CanRunWinget))]
    [NotifyCanExecuteChangedFor(nameof(ApplySudPowerPlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevertSudPowerPlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyWuSecurityOnlyCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevertWuPolicyCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isRefreshing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanCancelOperation))]
    [NotifyPropertyChangedFor(nameof(ShowLiveLogCard))]
    [NotifyPropertyChangedFor(nameof(CanRevertSudPowerPlan))]
    [NotifyPropertyChangedFor(nameof(CanApplyWuPolicy))]
    [NotifyPropertyChangedFor(nameof(CanRevertWuPolicy))]
    [NotifyPropertyChangedFor(nameof(CanRunWinget))]
    [NotifyCanExecuteChangedFor(nameof(ApplySudPowerPlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevertSudPowerPlanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyWuSecurityOnlyCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevertWuPolicyCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelActiveOperationCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage =
        "Pronto para gerir plano de energia, Windows Update, reparação oficial e Winget.";

    [ObservableProperty]
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLiveLog))]
    [NotifyPropertyChangedFor(nameof(ShowLiveLogCard))]
    private string _liveLogText = string.Empty;

    // Section 1: SUD Ultimate Power Plan
    [ObservableProperty]
    private string _activePowerPlanName = "—";

    [ObservableProperty]
    private string _powerPlanModeBadge = "—";

    [ObservableProperty]
    private string _powerPlanSettingsSummary = "A ler definições de energia...";

    [ObservableProperty]
    private bool _isSudPowerPlanActive;

    [ObservableProperty]
    private bool _isLaptopProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertSudPowerPlan))]
    [NotifyCanExecuteChangedFor(nameof(RevertSudPowerPlanCommand))]
    private bool _hasPowerPlanUndo;

    // Section 2: Windows Update "Só Segurança"
    [ObservableProperty]
    private string _windowsEditionDisplay = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyWuPolicy))]
    [NotifyCanExecuteChangedFor(nameof(ApplyWuSecurityOnlyCommand))]
    private bool _isWuEditionSupported;

    [ObservableProperty]
    private string _wuEditionMessage = string.Empty;

    [ObservableProperty]
    private WindowsUpdatePolicyState _wuPolicyState = WindowsUpdatePolicyState.Off;

    [ObservableProperty]
    private string _wuPolicyStateDisplay = "Inativo";

    [ObservableProperty]
    private string _wuPolicyDetailsLine = "A ler políticas do Windows Update...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertWuPolicy))]
    [NotifyCanExecuteChangedFor(nameof(RevertWuPolicyCommand))]
    private bool _hasWuPolicyUndo;

    // Section 4: Winget Installer & Updater
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunWinget))]
    private bool _isWingetAvailable;

    [ObservableProperty]
    private string _wingetVersionDisplay = "—";

    [ObservableProperty]
    private string _wingetStatusMessage = "A verificar disponibilidade do Winget...";

    [ObservableProperty]
    private string _selectedCatalogCategory = AllCategoriesLabel;

    [ObservableProperty]
    private bool _hasAvailableUpgrades;

    [ObservableProperty]
    private string _upgradesSummary = "Clique em 'Procurar Atualizações' para consultar pacotes.";

    /// <summary>Gets the built-in official Windows repair workflows.</summary>
    public ObservableCollection<WindowsRepairToolInfo> RepairTools { get; } = [];

    /// <summary>Gets the available category filters for the curated Winget catalog.</summary>
    public IReadOnlyList<string> CatalogCategories => DefaultCatalogCategories;

    /// <summary>Gets the curated Winget apps matching <see cref="SelectedCatalogCategory" />.</summary>
    public ObservableCollection<WingetCatalogApp> FilteredCatalogApps { get; } = [];

    /// <summary>Gets the available Winget upgrades discovered by the last scan.</summary>
    public ObservableCollection<WingetUpgradeItem> AvailableUpgrades { get; } = [];

    /// <summary>Gets whether no refresh or mutating operation is currently running.</summary>
    public bool CanRunActions => !IsRefreshing && !IsBusy;

    /// <summary>Gets whether an active operation can be cancelled by the user.</summary>
    public bool CanCancelOperation => IsBusy;

    /// <summary>Gets whether the live console card contains output lines.</summary>
    public bool HasLiveLog => !string.IsNullOrEmpty(LiveLogText);

    /// <summary>Gets whether the live console card should be shown.</summary>
    public bool ShowLiveLogCard => HasLiveLog || IsBusy;

    /// <summary>Gets whether reverting the SUD Ultimate power plan is currently enabled.</summary>
    public bool CanRevertSudPowerPlan => CanRunActions && HasPowerPlanUndo;

    /// <summary>Gets whether applying the Windows Update policy is currently allowed.</summary>
    public bool CanApplyWuPolicy => CanRunActions && IsWuEditionSupported;

    /// <summary>Gets whether reverting the Windows Update policy is currently enabled.</summary>
    public bool CanRevertWuPolicy => CanRunActions && HasWuPolicyUndo;

    /// <summary>Gets whether Winget actions can be invoked right now.</summary>
    public bool CanRunWinget => CanRunActions && IsWingetAvailable;

    /// <summary>Initializes a new instance of <see cref="MaintenancePageViewModel" /> for DI.</summary>
    public MaintenancePageViewModel(
        SudPowerPlanService powerPlanService,
        WindowsRepairService repairService,
        WindowsUpdatePolicyService wuPolicyService,
        WingetCatalogService wingetService,
        SystemInfoService systemInfoService,
        IContentDialogService contentDialogService,
        ISnackbarService snackbarService,
        ILogger<MaintenancePageViewModel> logger
    )
        : this(
            powerPlanService,
            repairService,
            wuPolicyService,
            wingetService,
            snackbarService,
            logger,
            confirmActionAsync: async (title, message, confirmLabel, ct) =>
            {
                var dialogResult = await contentDialogService.ShowSimpleDialogAsync(
                    new SimpleContentDialogCreateOptions
                    {
                        Title = title,
                        Content = message,
                        PrimaryButtonText = confirmLabel,
                        CloseButtonText = "Cancelar",
                        DefaultButton = ContentDialogButton.Close,
                    },
                    ct
                );
                return dialogResult == ContentDialogResult.Primary;
            },
            powerPlanUndoStorePath: null,
            wuPolicyUndoStorePath: null,
            ensureSystemInfoAsync: Require(systemInfoService, nameof(systemInfoService))
                .EnsureSnapshotAsync
        )
    {
        ArgumentNullException.ThrowIfNull(contentDialogService);
    }

    internal MaintenancePageViewModel(
        SudPowerPlanService powerPlanService,
        WindowsRepairService repairService,
        WindowsUpdatePolicyService wuPolicyService,
        WingetCatalogService wingetService,
        ISnackbarService snackbarService,
        ILogger<MaintenancePageViewModel> logger,
        Func<string, string, string, CancellationToken, Task<bool>>? confirmActionAsync = null,
        string? powerPlanUndoStorePath = null,
        string? wuPolicyUndoStorePath = null,
        Func<CancellationToken, Task>? ensureSystemInfoAsync = null
    )
    {
        ArgumentNullException.ThrowIfNull(powerPlanService);
        ArgumentNullException.ThrowIfNull(repairService);
        ArgumentNullException.ThrowIfNull(wuPolicyService);
        ArgumentNullException.ThrowIfNull(wingetService);
        ArgumentNullException.ThrowIfNull(snackbarService);
        ArgumentNullException.ThrowIfNull(logger);

        _powerPlanService = powerPlanService;
        _repairService = repairService;
        _wuPolicyService = wuPolicyService;
        _wingetService = wingetService;
        _snackbarService = snackbarService;
        _logger = logger;
        _ensureSystemInfoAsync = ensureSystemInfoAsync ?? (_ => Task.CompletedTask);
        _confirmActionAsync = confirmActionAsync ?? ((_, _, _, _) => Task.FromResult(false));
        _powerPlanUndoStorePath = powerPlanUndoStorePath;
        _wuPolicyUndoStorePath = wuPolicyUndoStorePath;
    }

    /// <inheritdoc />
    public override async Task OnNavigatedToAsync()
    {
        var wasAlreadyInitialized = IsInitialized;
        await base.OnNavigatedToAsync();

        if (wasAlreadyInitialized && _retryInitialRefreshOnNavigate && CanRunActions && !_disposed)
        {
            _retryInitialRefreshOnNavigate = false;
            await RefreshAllAsync(suppressCancellationStatus: true);
        }
    }

    /// <inheritdoc />
    protected override async Task InitializeOnceAsync()
    {
        await RefreshAllAsync(suppressCancellationStatus: true);
    }

    /// <inheritdoc />
    public override void OnNavigatedFrom()
    {
        lock (_ctsLock)
        {
            // Keep active mutating repairs/installs alive if the user checks another tab.
            if (!_disposed && _isActiveOperationReadOnly)
            {
                _activeCts?.Cancel();
            }
        }

        base.OnNavigatedFrom();
    }

    partial void OnSelectedCatalogCategoryChanged(string value)
    {
        ApplyCatalogFilter();
    }

    [RelayCommand(CanExecute = nameof(CanRunActions))]
    private async Task RefreshAsync()
    {
        await RefreshAllAsync(suppressCancellationStatus: false);
    }

    [RelayCommand(CanExecute = nameof(CanRunActions))]
    private async Task ApplySudPowerPlanAsync()
    {
        if (_disposed || !CanRunActions)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A criar e ativar o plano de energia SUD Ultimate...";

        try
        {
            await EnsureSystemInfoSafelyAsync(token);

            var result = await Task.Run(
                () => _powerPlanService.ApplySudUltimateAsync(_powerPlanUndoStorePath, token),
                token
            );

            await RefreshPowerPlanOnlyAsync();

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Success;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Plano SUD Ultimate Ativado",
                    result.Message,
                    ControlAppearance.Success,
                    SymbolRegular.CheckmarkCircle24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Falha no Plano de Energia",
                    result.Message,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Aplicação do plano de energia cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply SUD Ultimate power plan.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao aplicar plano de energia: {ex.Message}";
            ShowSnackbar(
                "Erro no Plano de Energia",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertSudPowerPlan))]
    private async Task RevertSudPowerPlanAsync()
    {
        if (_disposed || !CanRevertSudPowerPlan)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A restaurar o plano de energia anterior...";

        try
        {
            var result = await Task.Run(
                () => _powerPlanService.RevertSudUltimateAsync(_powerPlanUndoStorePath, token),
                token
            );

            await RefreshPowerPlanOnlyAsync();

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Plano de Energia Revertido",
                    result.Message,
                    ControlAppearance.Info,
                    SymbolRegular.ArrowUndo24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Falha ao Reverter Plano",
                    result.Message,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Reversão do plano de energia cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to revert SUD Ultimate power plan.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao reverter plano de energia: {ex.Message}";
            ShowSnackbar(
                "Erro no Plano de Energia",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplyWuPolicy))]
    private async Task ApplyWuSecurityOnlyAsync()
    {
        if (_disposed || !CanRunActions)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A aplicar políticas oficiais do Windows Update (Só Segurança)...";

        try
        {
            await EnsureSystemInfoSafelyAsync(token);

            if (!IsWuEditionSupported)
            {
                var status = await Task.Run(
                    () => _wuPolicyService.GetStatus(_wuPolicyUndoStorePath),
                    token
                );
                ApplyWuPolicyStatus(status);
                if (!status.IsEditionSupported)
                {
                    var refusalMessage = string.IsNullOrWhiteSpace(WuEditionMessage)
                        ? "Esta edição do Windows não suporta políticas de adiamento do Windows Update."
                        : WuEditionMessage;
                    StatusSeverity = InfoBarSeverity.Warning;
                    StatusMessage = refusalMessage;
                    ShowSnackbar(
                        "Edição Não Suportada",
                        refusalMessage,
                        ControlAppearance.Caution,
                        SymbolRegular.Warning24,
                        TimeSpan.FromSeconds(6)
                    );
                    return;
                }
            }

            var result = await Task.Run(
                () => _wuPolicyService.ApplySecurityOnlyPolicy(_wuPolicyUndoStorePath),
                token
            );

            await RefreshWuPolicyOnlyAsync();

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Success;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Política Aplicada",
                    result.Message,
                    ControlAppearance.Success,
                    SymbolRegular.CheckmarkCircle24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Política Não Aplicada",
                    result.Message,
                    ControlAppearance.Caution,
                    SymbolRegular.Warning24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Aplicação da política do Windows Update cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply Windows Update security-only policy.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao aplicar política do Windows Update: {ex.Message}";
            ShowSnackbar(
                "Erro no Windows Update",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRevertWuPolicy))]
    private async Task RevertWuPolicyAsync()
    {
        if (_disposed || !CanRevertWuPolicy)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A restaurar políticas anteriores do Windows Update...";

        try
        {
            var result = await Task.Run(
                () => _wuPolicyService.RevertPolicy(_wuPolicyUndoStorePath),
                token
            );

            await RefreshWuPolicyOnlyAsync();

            if (result.Succeeded)
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Política Revertida",
                    result.Message,
                    ControlAppearance.Info,
                    SymbolRegular.ArrowUndo24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = result.Message;
                ShowSnackbar(
                    "Falha ao Reverter Política",
                    result.Message,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Reversão da política do Windows Update cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to revert Windows Update security-only policy.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao reverter política do Windows Update: {ex.Message}";
            ShowSnackbar(
                "Erro no Windows Update",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunRepairToolAsync(WindowsRepairToolInfo? tool)
    {
        if (tool is null || _disposed || !CanRunActions)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        try
        {
            if (!tool.IsReadOnly)
            {
                var confirmed = await _confirmActionAsync(
                    tool.Title,
                    tool.WarningSummary,
                    "Executar",
                    token
                );
                if (!confirmed)
                {
                    return;
                }
            }

            ClearLiveLogBuffer();
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = $"A executar '{tool.Title}'...";

            var progress = CreateLiveLogProgress();
            var result = await Task.Run(
                () => _repairService.RunAsync(tool.Operation, progress, token),
                CancellationToken.None
            );

            if (result.WasCancelled)
            {
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage = result.Summary;
                ShowSnackbar(
                    "Operação Cancelada",
                    result.Summary,
                    ControlAppearance.Info,
                    SymbolRegular.Info24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else if (result.Succeeded)
            {
                var message = result.RequiresRestart
                    ? $"{result.Summary} (Reinício necessário/recomendado)"
                    : result.Summary;
                StatusSeverity = result.RequiresRestart
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success;
                StatusMessage = message;
                ShowSnackbar(
                    result.RequiresRestart ? "Concluído — Reinício Recomendado" : "Reparação Concluída",
                    message,
                    result.RequiresRestart ? ControlAppearance.Caution : ControlAppearance.Success,
                    result.RequiresRestart
                        ? SymbolRegular.Warning24
                        : SymbolRegular.CheckmarkCircle24,
                    TimeSpan.FromSeconds(7)
                );
            }
            else
            {
                StatusSeverity = InfoBarSeverity.Error;
                StatusMessage = result.Summary;
                ShowSnackbar(
                    "Falha na Reparação",
                    result.Summary,
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = $"Operação '{tool.Title}' cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Repair operation {Operation} failed unexpectedly.", tool.Operation);
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao executar '{tool.Title}': {ex.Message}";
            ShowSnackbar(
                "Erro na Reparação",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task InstallWingetAppAsync(WingetCatalogApp? app)
    {
        if (app is null || _disposed || !CanRunActions || !IsWingetAvailable)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        ClearLiveLogBuffer();
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = $"A instalar '{app.DisplayName}' via Winget...";

        try
        {
            var progress = CreateLiveLogProgress();
            var result = await Task.Run(
                () => _wingetService.InstallPackageAsync(app.PackageId, progress, token),
                CancellationToken.None
            );

            HandleWingetOperationResult(app.DisplayName, "Instalação", result);
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = $"Instalação de '{app.DisplayName}' cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Winget install failed for {PackageId}.", app.PackageId);
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao instalar '{app.DisplayName}': {ex.Message}";
            ShowSnackbar(
                "Erro no Winget",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ScanWingetUpgradesAsync()
    {
        if (_disposed || !CanRunActions || !IsWingetAvailable)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: true);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A procurar atualizações disponíveis no Winget...";

        try
        {
            var (succeeded, items, message) = await Task.Run(
                () => _wingetService.ListUpgradesAsync(token),
                token
            );

            if (succeeded)
            {
                ReplaceCollection(AvailableUpgrades, items);
                UpdateUpgradesSummary();
                StatusSeverity = InfoBarSeverity.Informational;
                StatusMessage = message;
            }
            else
            {
                UpgradesSummary = message;
                StatusSeverity = InfoBarSeverity.Warning;
                StatusMessage = message;
                ShowSnackbar(
                    "Falha ao Consultar Atualizações",
                    message,
                    ControlAppearance.Caution,
                    SymbolRegular.Warning24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Pesquisa de atualizações Winget cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Winget upgrade scan failed.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao procurar atualizações: {ex.Message}";
            ShowSnackbar(
                "Erro no Winget",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task UpgradeWingetAppAsync(WingetUpgradeItem? item)
    {
        if (item is null || _disposed || !CanRunActions || !IsWingetAvailable)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: false);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        IsBusy = true;
        ClearLiveLogBuffer();
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = $"A atualizar '{item.Name}' via Winget...";

        try
        {
            var progress = CreateLiveLogProgress();
            var result = await Task.Run(
                () => _wingetService.UpgradePackageAsync(item.PackageId, progress, token),
                CancellationToken.None
            );

            if (result.Succeeded)
            {
                var existing = AvailableUpgrades.FirstOrDefault(u =>
                    string.Equals(u.PackageId, item.PackageId, StringComparison.OrdinalIgnoreCase)
                );
                if (existing is not null)
                {
                    AvailableUpgrades.Remove(existing);
                }

                UpdateUpgradesSummary();
            }

            HandleWingetOperationResult(item.Name, "Atualização", result);
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = $"Atualização de '{item.Name}' cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Winget upgrade failed for {PackageId}.", item.PackageId);
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao atualizar '{item.Name}': {ex.Message}";
            ShowSnackbar(
                "Erro no Winget",
                ex.Message,
                ControlAppearance.Danger,
                SymbolRegular.ErrorCircle24,
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            EndOperation(operation.Source);
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void CancelActiveOperation()
    {
        lock (_ctsLock)
        {
            if (!_disposed)
            {
                _activeCts?.Cancel();
            }
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        ClearLiveLogBuffer();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? ctsToDispose = null;
        lock (_ctsLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeCts?.Cancel();
            if (!_ctsOwnedByOperation)
            {
                ctsToDispose = _activeCts;
            }

            _activeCts = null;
        }

        // Only dispose when no ActiveOperation owns the CTS; in-flight ops dispose on completion.
        ctsToDispose?.Dispose();
    }

    private async Task RefreshAllAsync(bool suppressCancellationStatus)
    {
        if (_disposed || !CanRunActions)
        {
            return;
        }

        using var operation = BeginOperation(isReadOnly: true);
        if (operation is null)
        {
            return;
        }

        var token = operation.Token;
        _retryInitialRefreshOnNavigate = false;
        IsRefreshing = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage =
            "A ler plano de energia, edição/políticas do Windows Update e disponibilidade do Winget...";

        try
        {
            var wingetTask = Task.Run(
                () => _wingetService.CheckAvailabilityAsync(token),
                token
            );

            try
            {
                await EnsureSystemInfoSafelyAsync(token);
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                _ = wingetTask.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted
                        | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default
                );
                throw;
            }

            var powerTask = Task.Run(
                () => _powerPlanService.GetStatus(_powerPlanUndoStorePath),
                token
            );
            var wuTask = Task.Run(
                () => _wuPolicyService.GetStatus(_wuPolicyUndoStorePath),
                token
            );

            await Task.WhenAll(powerTask, wuTask, wingetTask);
            token.ThrowIfCancellationRequested();

            ApplyPowerPlanStatus(powerTask.Result);
            ApplyWuPolicyStatus(wuTask.Result);
            ApplyWingetStatus(wingetTask.Result);

            if (RepairTools.Count == 0)
            {
                ReplaceCollection(RepairTools, _repairService.Tools);
            }

            ApplyCatalogFilter();

            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Estado de manutenção atualizado.";
        }
        catch (OperationCanceledException)
        {
            if (suppressCancellationStatus)
            {
                _retryInitialRefreshOnNavigate = true;
            }

            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = suppressCancellationStatus
                ? "Leitura inicial cancelada. Clique em 'Atualizar' para carregar o estado."
                : "Atualização cancelada.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh maintenance page status.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao atualizar estado de manutenção: {ex.Message}";
        }
        finally
        {
            EndOperation(operation.Source);
            IsRefreshing = false;
        }
    }

    private async Task RefreshPowerPlanOnlyAsync()
    {
        var status = await Task.Run(() => _powerPlanService.GetStatus(_powerPlanUndoStorePath));
        ApplyPowerPlanStatus(status);
    }

    private async Task RefreshWuPolicyOnlyAsync()
    {
        var status = await Task.Run(() => _wuPolicyService.GetStatus(_wuPolicyUndoStorePath));
        ApplyWuPolicyStatus(status);
    }

    private void ApplyPowerPlanStatus(SudPowerPlanStatus status)
    {
        ActivePowerPlanName = status.ActiveSchemeName;
        IsSudPowerPlanActive = status.IsSudUltimateActive;
        IsLaptopProfile = status.IsLaptop;
        HasPowerPlanUndo = status.HasUndoBaseline;
        PowerPlanModeBadge = status.IsLaptop
            ? "Portátil (AC Máx / DC Poupança)"
            : "Desktop (AC + DC Máx)";
        PowerPlanSettingsSummary =
            $"PCIe ASPM: AC {FormatPowerSettingValue(status.PcieAspmAc, isPcie: true)} · DC {FormatPowerSettingValue(status.PcieAspmDc, isPcie: true)} | Suspensão USB: AC {FormatPowerSettingValue(status.UsbSuspendAc, isPcie: false)} · DC {FormatPowerSettingValue(status.UsbSuspendDc, isPcie: false)}";
    }

    private void ApplyWuPolicyStatus(WindowsUpdatePolicyStatus status)
    {
        WindowsEditionDisplay = status.EditionDisplay;
        IsWuEditionSupported = status.IsEditionSupported;
        WuEditionMessage = status.EditionSupportMessage;
        WuPolicyState = status.State;
        WuPolicyStateDisplay = status.State switch
        {
            WindowsUpdatePolicyState.Active => "Ativo",
            WindowsUpdatePolicyState.Partial => "Parcial",
            _ => "Inativo",
        };
        HasWuPolicyUndo = status.HasUndoBaseline;

        var featureText = status.DeferFeatureUpdatesDays.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{status.DeferFeatureUpdatesDays.Value} dias")
            : "Padrão";
        var qualityText = status.DeferQualityUpdatesDays.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{status.DeferQualityUpdatesDays.Value} dias")
            : "Padrão";
        var rebootText = status.NoAutoRebootWithLoggedOnUsers switch
        {
            true => "Bloqueado",
            false => "Permitido",
            null => "Padrão",
        };
        WuPolicyDetailsLine =
            $"Adiamento de recursos: {featureText} · Atualizações de qualidade: {qualityText} · Reinício automático com sessão ativa: {rebootText}";
    }

    private void ApplyWingetStatus(WingetAvailabilityStatus status)
    {
        IsWingetAvailable = status.IsAvailable;
        WingetVersionDisplay = status.IsAvailable
            ? status.Version ?? "Disponível"
            : "Indisponível";
        WingetStatusMessage = status.Message;
    }

    private void ApplyCatalogFilter()
    {
        var category = SelectedCatalogCategory;
        var filtered =
            string.IsNullOrWhiteSpace(category)
            || string.Equals(category, AllCategoriesLabel, StringComparison.OrdinalIgnoreCase)
                ? _wingetService.Catalog
                : _wingetService.Catalog.Where(a =>
                    string.Equals(a.Category, category, StringComparison.OrdinalIgnoreCase)
                );

        ReplaceCollection(FilteredCatalogApps, filtered);
    }

    private void UpdateUpgradesSummary()
    {
        HasAvailableUpgrades = AvailableUpgrades.Count > 0;
        UpgradesSummary = AvailableUpgrades.Count switch
        {
            0 => "Não existem atualizações disponíveis.",
            1 => "1 atualização disponível.",
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"{AvailableUpgrades.Count} atualizações disponíveis."
            ),
        };
    }

    private void HandleWingetOperationResult(
        string displayName,
        string actionLabel,
        WingetOperationResult result
    )
    {
        if (result.WasCancelled)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = result.Summary;
            ShowSnackbar(
                $"{actionLabel} Cancelada",
                result.Summary,
                ControlAppearance.Info,
                SymbolRegular.Info24,
                TimeSpan.FromSeconds(5)
            );
            return;
        }

        if (result.Succeeded)
        {
            StatusSeverity = InfoBarSeverity.Success;
            StatusMessage = result.Summary;
            ShowSnackbar(
                $"{actionLabel} Concluída",
                $"{displayName}: {result.Summary}",
                ControlAppearance.Success,
                SymbolRegular.CheckmarkCircle24,
                TimeSpan.FromSeconds(5)
            );
            return;
        }

        StatusSeverity = InfoBarSeverity.Error;
        StatusMessage = result.Summary;
        ShowSnackbar(
            $"Falha na {actionLabel}",
            $"{displayName}: {result.Summary}",
            ControlAppearance.Danger,
            SymbolRegular.ErrorCircle24,
            TimeSpan.FromSeconds(6)
        );
    }

    private ActiveOperation? BeginOperation(bool isReadOnly)
    {
        lock (_ctsLock)
        {
            if (_disposed)
            {
                return null;
            }

            if (_activeCts is not null)
            {
                return null;
            }

            var cts = new CancellationTokenSource();
            var token = cts.Token;
            _activeCts = cts;
            _ctsOwnedByOperation = true;
            _isActiveOperationReadOnly = isReadOnly;
            return new ActiveOperation(cts, token);
        }
    }

    private void EndOperation(CancellationTokenSource source)
    {
        lock (_ctsLock)
        {
            if (ReferenceEquals(_activeCts, source))
            {
                _activeCts = null;
                _ctsOwnedByOperation = false;
                _isActiveOperationReadOnly = false;
            }
        }
    }

    private IProgress<string> CreateLiveLogProgress() => new CallbackProgress(AppendLiveLogLine);

    private void AppendLiveLogLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        bool shouldScheduleFlush;
        lock (_logLock)
        {
            _liveLogLines.Enqueue(line.TrimEnd());
            while (_liveLogLines.Count > MaxLiveLogLines)
            {
                _liveLogLines.Dequeue();
            }

            shouldScheduleFlush = ScheduleLogFlushLocked();
        }

        if (shouldScheduleFlush)
        {
            _ = UiThread.InvokeAsync(FlushLiveLogOnUiThread);
        }
    }

    private void ClearLiveLogBuffer()
    {
        bool shouldScheduleFlush;
        lock (_logLock)
        {
            _liveLogLines.Clear();
            shouldScheduleFlush = ScheduleLogFlushLocked();
        }

        if (shouldScheduleFlush)
        {
            _ = UiThread.InvokeAsync(FlushLiveLogOnUiThread);
        }
    }

    private bool ScheduleLogFlushLocked()
    {
        if (_isLogFlushPending)
        {
            return false;
        }

        _isLogFlushPending = true;
        return true;
    }

    private void FlushLiveLogOnUiThread()
    {
        string snapshot;
        lock (_logLock)
        {
            _isLogFlushPending = false;
            snapshot =
                _liveLogLines.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, _liveLogLines);
        }

        LiveLogText = snapshot;
    }

    private static string FormatPowerSettingValue(uint? value, bool isPcie) =>
        value switch
        {
            null => "Indisponível",
            0 => isPcie ? "Off" : "Desativada",
            1 => isPcie ? "Moderado" : "Ativada",
            2 when isPcie => "Máx. poupança",
            _ => value.Value.ToString(CultureInfo.InvariantCulture),
        };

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

    private async Task EnsureSystemInfoSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _ensureSystemInfoAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to ensure SystemInfo snapshot before reading maintenance state; continuing with cached snapshot."
            );
        }
    }

    private static T Require<T>(T value, string paramName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        return value;
    }

    private sealed class ActiveOperation(CancellationTokenSource source, CancellationToken token)
        : IDisposable
    {
        public CancellationTokenSource Source { get; } = source;
        public CancellationToken Token { get; } = token;

        public void Dispose()
        {
            Source.Dispose();
        }
    }

    private sealed class CallbackProgress(Action<string> callback) : IProgress<string>
    {
        public void Report(string value) => callback(value);
    }
}
