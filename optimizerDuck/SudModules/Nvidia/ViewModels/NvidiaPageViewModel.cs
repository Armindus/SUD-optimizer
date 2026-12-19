using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using optimizerDuck.Domain.Optimizations.Models.Cleanup;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;
using optimizerDuck.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.SudModules.Nvidia.ViewModels;

/// <summary>
/// ViewModel for the <c>NVIDIA &amp; GPU Pro</c> page: real-time GPU telemetry, G-Sync / High-Hz
/// global preset wizard, anti-meta per-game power profiles, and safe shader cache cleanup.
/// </summary>
public sealed partial class NvidiaPageViewModel : ViewModel, IDisposable
{
    private readonly SystemInfoService? _systemInfoService;
    private readonly NvidiaTelemetryService _telemetryService;
    private readonly NvidiaProfileService _profileService;
    private readonly GsyncWizardService _gsyncWizardService;
    private readonly NvidiaShaderCacheService _shaderCacheService;
    private readonly INvApiDrsClient _drsClient;
    private readonly ISnackbarService _snackbarService;
    private readonly ILogger<NvidiaPageViewModel> _logger;
    private readonly Func<SystemInfo?>? _getSystemInfo;
    private readonly Func<IReadOnlyList<string>>? _getGameSearchRoots;
    private readonly Func<string?>? _browseForExecutable;
    private readonly string? _undoStorePath;
    private readonly IReadOnlyList<ShaderCacheTargetDescriptor>? _shaderTargets;
    private readonly HashSet<string> _customExecutablePaths = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _scanCts;
    private DisplayRefreshInfo? _displayRefresh;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanApplyGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanRevertGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanManageGameProfiles))]
    [NotifyPropertyChangedFor(nameof(CanCleanShaderCache))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanApplyGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanRevertGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanManageGameProfiles))]
    [NotifyPropertyChangedFor(nameof(CanCleanShaderCache))]
    private bool _isApplyingChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanRevertGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanManageGameProfiles))]
    private bool _hasNvidiaGpu;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanRevertGsyncPreset))]
    [NotifyPropertyChangedFor(nameof(CanManageGameProfiles))]
    private bool _hasNvDrsAccess;

    [ObservableProperty]
    private NvidiaAvailability _availability = NvidiaAvailability.NoNvidiaGpu;

    [ObservableProperty]
    private string _statusMessage =
        "Pronto para diagnosticar GPU NVIDIA, G-Sync, perfis por jogo e Shader Cache.";

    [ObservableProperty]
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    private string _gpuHeaderLine = "A aguardar diagnóstico...";

    [ObservableProperty]
    private string _gpuMetricsLine = "Clique em 'Atualizar' para ler temperatura, clocks, VRAM e energia.";

    [ObservableProperty]
    private string _reBarBadgeText = "—";

    [ObservableProperty]
    private string _pcieHagsLine = "PCIe: — · HAGS: —";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMotherboardHint))]
    private string? _motherboardHint;

    [ObservableProperty]
    private string _displayRefreshSummary = "A aguardar leitura do monitor...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyGsyncPreset))]
    private int _recommendedMaxFps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGsyncAdvisory))]
    private string? _gsyncAdvisoryNote;

    [ObservableProperty]
    private string _gsyncCurrentStatusLine = "—";

    [ObservableProperty]
    private int _selectedShaderCachePresetIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertGsyncPreset))]
    private bool _hasGsyncUndoBaseline;

    [ObservableProperty]
    private string _globalPowerModeDisplay = "—";

    [ObservableProperty]
    private string _totalShaderCacheDisplay = "Total recuperável: —";

    /// <summary>Gets the discovered and user-added per-game NVDRS profiles.</summary>
    public ObservableCollection<DetectedGameProfile> GameProfiles { get; } = [];

    /// <summary>Gets the scanned NVIDIA and DirectX shader cache targets.</summary>
    public ObservableCollection<ShaderCacheTargetInfo> ShaderCacheTargets { get; } = [];

    /// <summary>Gets whether no scan or mutation is currently running.</summary>
    public bool CanRunActions => !IsScanning && !IsApplyingChange;

    /// <summary>Gets whether the G-Sync global preset can be applied.</summary>
    public bool CanApplyGsyncPreset =>
        HasNvidiaGpu && HasNvDrsAccess && RecommendedMaxFps > 0 && CanRunActions;

    /// <summary>Gets whether a persisted G-Sync global preset baseline can be reverted.</summary>
    public bool CanRevertGsyncPreset =>
        HasNvidiaGpu && HasNvDrsAccess && HasGsyncUndoBaseline && CanRunActions;

    /// <summary>Gets whether per-game NVDRS power profile commands can run.</summary>
    public bool CanManageGameProfiles => HasNvidiaGpu && HasNvDrsAccess && CanRunActions;

    /// <summary>Gets whether at least one existing shader cache directory has removable data.</summary>
    public bool CanCleanShaderCache =>
        CanRunActions && ShaderCacheTargets.Any(t => t.Exists && (t.FileCount > 0 || t.SizeBytes > 0));

    /// <summary>Gets whether a motherboard or power-state hint should be displayed.</summary>
    public bool HasMotherboardHint => !string.IsNullOrWhiteSpace(MotherboardHint);

    /// <summary>Gets whether a G-Sync refresh-rate advisory note should be displayed.</summary>
    public bool HasGsyncAdvisory => !string.IsNullOrWhiteSpace(GsyncAdvisoryNote);

    /// <summary>Initializes a new instance of <see cref="NvidiaPageViewModel"/> for DI.</summary>
    public NvidiaPageViewModel(
        SystemInfoService systemInfoService,
        NvidiaTelemetryService telemetryService,
        NvidiaProfileService profileService,
        GsyncWizardService gsyncWizardService,
        NvidiaShaderCacheService shaderCacheService,
        INvApiDrsClient drsClient,
        ISnackbarService snackbarService,
        ILogger<NvidiaPageViewModel> logger
    )
        : this(
            systemInfoService,
            telemetryService,
            profileService,
            gsyncWizardService,
            shaderCacheService,
            drsClient,
            snackbarService,
            logger,
            getSystemInfo: null,
            getGameSearchRoots: null,
            browseForExecutable: null,
            undoStorePath: null,
            shaderTargets: null
        ) { }

    internal NvidiaPageViewModel(
        SystemInfoService? systemInfoService,
        NvidiaTelemetryService telemetryService,
        NvidiaProfileService profileService,
        GsyncWizardService gsyncWizardService,
        NvidiaShaderCacheService shaderCacheService,
        INvApiDrsClient drsClient,
        ISnackbarService snackbarService,
        ILogger<NvidiaPageViewModel> logger,
        Func<SystemInfo?>? getSystemInfo = null,
        Func<IReadOnlyList<string>>? getGameSearchRoots = null,
        Func<string?>? browseForExecutable = null,
        string? undoStorePath = null,
        IReadOnlyList<ShaderCacheTargetDescriptor>? shaderTargets = null
    )
    {
        ArgumentNullException.ThrowIfNull(telemetryService);
        ArgumentNullException.ThrowIfNull(profileService);
        ArgumentNullException.ThrowIfNull(gsyncWizardService);
        ArgumentNullException.ThrowIfNull(shaderCacheService);
        ArgumentNullException.ThrowIfNull(drsClient);
        ArgumentNullException.ThrowIfNull(snackbarService);
        ArgumentNullException.ThrowIfNull(logger);

        _systemInfoService = systemInfoService;
        _telemetryService = telemetryService;
        _profileService = profileService;
        _gsyncWizardService = gsyncWizardService;
        _shaderCacheService = shaderCacheService;
        _drsClient = drsClient;
        _snackbarService = snackbarService;
        _logger = logger;
        _getSystemInfo = getSystemInfo;
        _getGameSearchRoots = getGameSearchRoots;
        _browseForExecutable = browseForExecutable;
        _undoStorePath = undoStorePath;
        _shaderTargets = shaderTargets;
    }

    /// <inheritdoc />
    protected override async Task InitializeOnceAsync()
    {
        await RefreshAsync();
    }

    /// <inheritdoc />
    public override void OnNavigatedFrom()
    {
        if (!_disposed)
        {
            _scanCts?.Cancel();
        }

        base.OnNavigatedFrom();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_disposed || IsScanning || IsApplyingChange)
        {
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        IsScanning = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = "A diagnosticar GPU NVIDIA, G-Sync, perfis por jogo e Shader Cache...";

        try
        {
            var systemInfo = await ResolveSystemInfoAsync(ct);
            var snapshotTask = _telemetryService.CaptureSnapshotAsync(systemInfo, ct);
            var targets = ResolveShaderTargets();
            var shaderScanTask = _shaderCacheService.ScanTargetsAsync(targets, ct);

            await Task.WhenAll(snapshotTask, shaderScanTask);

            var snapshot = await snapshotTask;
            var shaderResults = await shaderScanTask;
            var detectedGpuName = GetDetectedGpuName(systemInfo, snapshot.Availability);

            if (snapshot.Availability != NvidiaAvailability.Available || snapshot.Gpus.Count == 0)
            {
                ct.ThrowIfCancellationRequested();
                Availability = snapshot.Availability;
                ApplyShaderCacheResults(shaderResults);
                ApplyUnavailableState(snapshot, detectedGpuName);
                return;
            }

            var nvDrsAvailable = _drsClient.IsAvailable;
            var displayRefresh = await Task.Run(_gsyncWizardService.GetPrimaryDisplayRefresh, ct);
            GsyncPresetStatus? gsyncStatus = null;
            List<DetectedGameProfile>? discoveredGames = null;

            if (nvDrsAvailable)
            {
                gsyncStatus = await Task.Run(
                    () => _gsyncWizardService.ReadCurrentStatus(_undoStorePath),
                    ct
                );
                discoveredGames = await Task.Run(
                    () =>
                    {
                        var gameRoots =
                            _getGameSearchRoots?.Invoke()
                            ?? NvidiaProfileService.GetDefaultSearchRoots();
                        return DiscoverProfilesIncludingCustom(gameRoots);
                    },
                    ct
                );
            }

            ct.ThrowIfCancellationRequested();

            Availability = snapshot.Availability;
            ApplyShaderCacheResults(shaderResults);
            ApplyAvailableTelemetry(snapshot, snapshot.Gpus[0], nvDrsAvailable);
            ApplyDisplayRefresh(displayRefresh);

            if (nvDrsAvailable && gsyncStatus is not null && discoveredGames is not null)
            {
                ApplyGsyncStatus(gsyncStatus);
                GlobalPowerModeDisplay = FormatPowerMode(gsyncStatus.GlobalPowerMode);

                GameProfiles.Clear();
                foreach (var profile in discoveredGames)
                {
                    GameProfiles.Add(profile);
                }
            }
            else
            {
                HasGsyncUndoBaseline = false;
                GsyncCurrentStatusLine =
                    "Controlos NVDRS desativados: nvapi64.dll não está disponível.";
                GlobalPowerModeDisplay = "Indisponível (NVAPI)";
                GameProfiles.Clear();
            }
        }
        catch (OperationCanceledException)
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = "Diagnóstico NVIDIA cancelado.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NVIDIA diagnostics failed.");
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = $"Erro ao diagnosticar GPU NVIDIA: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ApplyGsyncPresetAsync()
    {
        if (
            !HasNvidiaGpu
            || !HasNvDrsAccess
            || IsApplyingChange
            || IsScanning
            || _displayRefresh is null
        )
        {
            return;
        }

        var preset = GetSelectedShaderCachePreset();
        var plan = GsyncWizardService.BuildPresetPlan(_displayRefresh.RefreshRateHz, preset);
        if (plan is null)
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var result = await Task.Run(
                () => _gsyncWizardService.ApplyPreset(plan, _undoStorePath)
            );
            if (!result.Succeeded)
            {
                ShowSnackbar(
                    "Erro no Preset G-Sync",
                    result.Error ?? "Não foi possível aplicar o preset G-Sync global.",
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
                return;
            }

            var updatedStatus = await Task.Run(
                () => _gsyncWizardService.ReadCurrentStatus(_undoStorePath)
            );
            ApplyGsyncStatus(updatedStatus);
            GlobalPowerModeDisplay = FormatPowerMode(updatedStatus.GlobalPowerMode);

            ShowSnackbar(
                "Preset G-Sync Aplicado",
                $"Limite global definido em {plan.TargetMaxFps} FPS (Hz - 4), fundo 30 FPS, V-Sync ligado e energia global Normal.",
                ControlAppearance.Success,
                SymbolRegular.CheckmarkCircle24,
                TimeSpan.FromSeconds(5)
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply G-Sync preset.");
            ShowSnackbar(
                "Erro no Preset G-Sync",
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
    private async Task RevertGsyncPresetAsync()
    {
        if (
            !HasNvidiaGpu
            || !HasNvDrsAccess
            || !HasGsyncUndoBaseline
            || IsApplyingChange
            || IsScanning
        )
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var result = await Task.Run(() => _gsyncWizardService.RevertPreset(_undoStorePath));
            var updatedStatus = await Task.Run(
                () => _gsyncWizardService.ReadCurrentStatus(_undoStorePath)
            );
            ApplyGsyncStatus(updatedStatus);
            GlobalPowerModeDisplay = FormatPowerMode(updatedStatus.GlobalPowerMode);

            if (!result.Succeeded)
            {
                ShowSnackbar(
                    "Erro ao Reverter Preset G-Sync",
                    result.Error ?? "Não foi possível reverter totalmente o preset G-Sync.",
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
                return;
            }

            ShowSnackbar(
                "Preset G-Sync Revertido",
                "As definições globais anteriores do driver NVIDIA foram restauradas.",
                ControlAppearance.Info,
                SymbolRegular.ArrowUndo24,
                TimeSpan.FromSeconds(4)
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to revert G-Sync preset.");
            ShowSnackbar(
                "Erro ao Reverter Preset G-Sync",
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
    private async Task ApplyGameMaxPerformanceAsync(DetectedGameProfile? profile)
    {
        if (profile is null || !HasNvidiaGpu || !HasNvDrsAccess || IsApplyingChange || IsScanning)
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var (succeeded, error) = await Task.Run(() =>
            {
                var ok = _profileService.ApplyGameMaxPerformance(
                    profile,
                    out var applyError,
                    _undoStorePath
                );
                return (ok, applyError);
            });

            if (!succeeded)
            {
                if (_drsClient.IsAvailable)
                {
                    var currentGlobalPower = await Task.Run(_profileService.ReadGlobalPowerMode);
                    GlobalPowerModeDisplay = FormatPowerMode(currentGlobalPower);
                }

                ShowSnackbar(
                    "Erro no Perfil do Jogo",
                    error ?? $"Não foi possível otimizar '{profile.DisplayName}'.",
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
                return;
            }

            var globalPower = await Task.Run(_profileService.ReadGlobalPowerMode);
            GlobalPowerModeDisplay = FormatPowerMode(globalPower);

            var updated = profile with
            {
                CurrentPowerMode = NvDrsPowerMode.PreferMaxPerformance,
                HasUndoBaseline = true,
            };
            ReplaceGameProfile(updated);

            ShowSnackbar(
                "Perfil de Jogo Atualizado",
                $"'{profile.DisplayName}' configurado para Desempenho Máximo. O perfil global permanece em Normal.",
                ControlAppearance.Success,
                SymbolRegular.CheckmarkCircle24,
                TimeSpan.FromSeconds(5)
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply max performance profile for {GameId}.", profile.GameId);
            ShowSnackbar(
                "Erro no Perfil do Jogo",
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
    private async Task RevertGamePowerModeAsync(DetectedGameProfile? profile)
    {
        if (
            profile is null
            || !profile.HasUndoBaseline
            || !HasNvidiaGpu
            || !HasNvDrsAccess
            || IsApplyingChange
            || IsScanning
        )
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var (succeeded, error) = await Task.Run(() =>
            {
                var ok = _profileService.RevertGamePowerMode(
                    profile.GameId,
                    out var revertError,
                    _undoStorePath
                );
                return (ok, revertError);
            });

            if (!succeeded)
            {
                ShowSnackbar(
                    "Erro ao Reverter Perfil",
                    error ?? $"Não foi possível reverter '{profile.DisplayName}'.",
                    ControlAppearance.Danger,
                    SymbolRegular.ErrorCircle24,
                    TimeSpan.FromSeconds(6)
                );
                return;
            }

            var globalPower = await Task.Run(_profileService.ReadGlobalPowerMode);
            GlobalPowerModeDisplay = FormatPowerMode(globalPower);

            var refreshed = await Task.Run(() => RefreshSingleGameProfile(profile));
            ReplaceGameProfile(refreshed);

            ShowSnackbar(
                "Perfil de Jogo Revertido",
                $"Modo de energia anterior restaurado para '{profile.DisplayName}'.",
                ControlAppearance.Info,
                SymbolRegular.ArrowUndo24,
                TimeSpan.FromSeconds(4)
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to revert power mode for {GameId}.", profile.GameId);
            ShowSnackbar(
                "Erro ao Reverter Perfil",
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
    private async Task AddCustomGameExecutableAsync()
    {
        if (!HasNvidiaGpu || !HasNvDrsAccess || IsApplyingChange || IsScanning)
        {
            return;
        }

        var selectedPath = (_browseForExecutable ?? BrowseForExecutableWithDialog)();
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var profile = await Task.Run(
                () => _profileService.CreateCustomGameProfile(selectedPath, _undoStorePath)
            );

            _customExecutablePaths.Add(profile.ExecutablePath);
            UpsertGameProfile(profile);

            ShowSnackbar(
                "Executável Adicionado",
                $"'{profile.DisplayName}' adicionado à lista de perfis por jogo.",
                ControlAppearance.Success,
                SymbolRegular.CheckmarkCircle24,
                TimeSpan.FromSeconds(4)
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add custom game executable {Path}.", selectedPath);
            ShowSnackbar(
                "Erro ao Adicionar Executável",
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
    private async Task CleanShaderCacheAsync()
    {
        if (IsApplyingChange || IsScanning)
        {
            return;
        }

        IsApplyingChange = true;
        try
        {
            var targets = ResolveShaderTargets();
            var result = await _shaderCacheService.CleanTargetsAsync(targets, CancellationToken.None);
            var refreshedTargets = await _shaderCacheService.ScanTargetsAsync(
                targets,
                CancellationToken.None
            );
            ApplyShaderCacheResults(refreshedTargets);

            var freedDisplay = CleanupItem.FormatBytes(result.FreedBytes);
            if (result.Succeeded)
            {
                var skippedNote =
                    result.LockedOrSkippedFiles > 0
                        ? $" ({result.LockedOrSkippedFiles} em uso ignorado(s))."
                        : ".";
                ShowSnackbar(
                    "Shader Cache Limpo",
                    $"Libertados {freedDisplay} ({result.DeletedFiles} ficheiro(s)){skippedNote}",
                    ControlAppearance.Success,
                    SymbolRegular.CheckmarkCircle24,
                    TimeSpan.FromSeconds(5)
                );
            }
            else
            {
                ShowSnackbar(
                    "Limpeza Parcial de Shader Cache",
                    $"Libertados {freedDisplay} ({result.DeletedFiles} ficheiro(s)); {result.LockedOrSkippedFiles} ficheiro(s) ignorado(s) ou com erro.",
                    ControlAppearance.Caution,
                    SymbolRegular.Warning24,
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shader cache cleanup failed.");
            ShowSnackbar(
                "Erro ao Limpar Shader Cache",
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

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
    }

    private async Task<SystemInfo?> ResolveSystemInfoAsync(CancellationToken ct)
    {
        if (_getSystemInfo is not null)
        {
            return _getSystemInfo();
        }

        if (_systemInfoService is null)
        {
            return null;
        }

        var snapshot = _systemInfoService.Snapshot;
        if (!snapshot.IsUnknown)
        {
            return snapshot;
        }

        try
        {
            return await _systemInfoService.EnsureSnapshotAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to populate SystemInfo before NVIDIA telemetry scan.");
            return _systemInfoService.Snapshot;
        }
    }

    private IReadOnlyList<ShaderCacheTargetDescriptor> ResolveShaderTargets() =>
        _shaderTargets ?? NvidiaShaderCacheService.GetDefaultTargetDescriptors();

    private List<DetectedGameProfile> DiscoverProfilesIncludingCustom(
        IReadOnlyList<string> searchRoots
    )
    {
        var profiles = new List<DetectedGameProfile>(
            _profileService.DiscoverInstalledGames(searchRoots, _undoStorePath)
        );
        var seenIds = new HashSet<string>(
            profiles.Select(p => p.GameId),
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var customPath in _customExecutablePaths)
        {
            try
            {
                if (!File.Exists(customPath))
                {
                    continue;
                }

                var custom = _profileService.CreateCustomGameProfile(customPath, _undoStorePath);
                if (seenIds.Add(custom.GameId))
                {
                    profiles.Add(custom);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to refresh custom game profile {Path}.", customPath);
            }
        }

        return profiles;
    }

    private DetectedGameProfile RefreshSingleGameProfile(DetectedGameProfile previous)
    {
        try
        {
            if (File.Exists(previous.ExecutablePath))
            {
                return _profileService.CreateCustomGameProfile(
                    previous.ExecutablePath,
                    _undoStorePath
                );
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to re-probe game profile {GameId}.", previous.GameId);
        }

        return previous with { CurrentPowerMode = NvDrsPowerMode.Unknown, HasUndoBaseline = false };
    }

    private void ReplaceGameProfile(DetectedGameProfile updated)
    {
        for (var i = 0; i < GameProfiles.Count; i++)
        {
            if (string.Equals(GameProfiles[i].GameId, updated.GameId, StringComparison.OrdinalIgnoreCase))
            {
                GameProfiles[i] = updated;
                return;
            }
        }
    }

    private void UpsertGameProfile(DetectedGameProfile profile)
    {
        for (var i = 0; i < GameProfiles.Count; i++)
        {
            if (string.Equals(GameProfiles[i].GameId, profile.GameId, StringComparison.OrdinalIgnoreCase))
            {
                GameProfiles[i] = profile;
                return;
            }
        }

        GameProfiles.Add(profile);
    }

    private void ApplyUnavailableState(NvidiaDiagnosticSnapshot snapshot, string? detectedGpuName)
    {
        HasNvidiaGpu = false;
        HasNvDrsAccess = false;
        _displayRefresh = null;
        RecommendedMaxFps = 0;
        GsyncAdvisoryNote = null;
        DisplayRefreshSummary = "Indisponível sem GPU / driver NVIDIA ativo.";
        GsyncCurrentStatusLine = "Requer GPU NVIDIA e drivers completos (NVAPI).";
        HasGsyncUndoBaseline = false;
        GlobalPowerModeDisplay = "Indisponível";
        MotherboardHint = null;
        ReBarBadgeText = "—";
        PcieHagsLine = FormatHagsOnly(snapshot.HagsEnabled);
        GameProfiles.Clear();

        if (detectedGpuName is not null)
        {
            GpuHeaderLine = $"GPU detetada: {detectedGpuName}";
            GpuMetricsLine =
                snapshot.Availability == NvidiaAvailability.NoNvidiaGpu
                    ? "Controlos NVIDIA (NVDRS) desativados neste sistema."
                    : "nvidia-smi.exe não disponível para telemetria em tempo real.";
            StatusMessage =
                snapshot.Availability == NvidiaAvailability.NoNvidiaGpu
                    ? $"Nenhuma GPU NVIDIA detetada ({detectedGpuName}). Os controlos NVDRS estão desativados, mas pode consultar e limpar o DirectX Shader Cache abaixo."
                    : $"GPU detetada ({detectedGpuName}), mas nvidia-smi.exe não está disponível. Os controlos NVDRS estão desativados; o estado de Shader Cache continua disponível abaixo.";
        }
        else
        {
            GpuHeaderLine = "Nenhuma GPU NVIDIA ativa";
            GpuMetricsLine = snapshot.DiagnosticNote ?? "Telemetria nvidia-smi indisponível.";
            StatusMessage =
                $"{snapshot.DiagnosticNote ?? "Nenhuma GPU NVIDIA detetada neste sistema."} Os controlos NVDRS estão desativados, mas o estado de Shader Cache continua disponível abaixo.";
        }

        StatusSeverity = InfoBarSeverity.Informational;
    }

    private void ApplyAvailableTelemetry(
        NvidiaDiagnosticSnapshot snapshot,
        NvidiaGpuTelemetry gpu,
        bool nvDrsAvailable
    )
    {
        HasNvidiaGpu = true;
        HasNvDrsAccess = nvDrsAvailable;

        var headerParts = new List<string> { gpu.Name };
        if (!string.IsNullOrWhiteSpace(gpu.DriverVersion))
        {
            headerParts.Add($"Driver {gpu.DriverVersion}");
        }

        if (!string.IsNullOrWhiteSpace(gpu.PState))
        {
            headerParts.Add(gpu.PState);
        }

        GpuHeaderLine = string.Join(" · ", headerParts);

        var metricParts = new List<string>();
        if (gpu.TemperatureC is { } temp)
        {
            metricParts.Add($"{temp:0.#} °C");
        }

        if (gpu.GraphicsClockMhz is { } gfxClock && gpu.MemoryClockMhz is { } memClock)
        {
            metricParts.Add($"{gfxClock} / {memClock} MHz");
        }
        else if (gpu.GraphicsClockMhz is { } singleGfx)
        {
            metricParts.Add($"{singleGfx} MHz core");
        }

        if (gpu.VramTotalMiB is { } vramTotal)
        {
            metricParts.Add(
                gpu.VramUsedMiB is { } vramUsed
                    ? $"{vramUsed} / {vramTotal} MiB VRAM"
                    : $"{vramTotal} MiB VRAM"
            );
        }

        if (gpu.PowerDrawWatts is { } draw && gpu.PowerLimitWatts is { } limit)
        {
            metricParts.Add($"{draw:0.#} / {limit:0.#} W");
        }
        else if (gpu.PowerLimitWatts is { } onlyLimit)
        {
            metricParts.Add($"Limite {onlyLimit:0.#} W");
        }

        GpuMetricsLine =
            metricParts.Count > 0 ? string.Join(" · ", metricParts) : "Telemetria básica disponível.";

        ReBarBadgeText = gpu.ResizableBar switch
        {
            ResizableBarStatus.Active => "ReBAR Ativo",
            ResizableBarStatus.Inactive => "ReBAR Inativo",
            _ => "ReBAR Desconhecido",
        };

        var busParts = new List<string>();
        if (gpu.PcieCurrentGen is { } curGen && gpu.PcieMaxGen is { } maxGen)
        {
            var widthPart =
                gpu.PcieCurrentWidth is { } curW && gpu.PcieMaxWidth is { } maxW
                    ? curW == maxW
                        ? $" x{curW}"
                        : $" x{curW}/x{maxW}"
                    : string.Empty;
            busParts.Add($"PCIe Gen{curGen}/{maxGen}{widthPart}");
        }

        busParts.Add(FormatHagsOnly(snapshot.HagsEnabled));
        PcieHagsLine = string.Join(" · ", busParts);

        MotherboardHint = snapshot.MotherboardHint;
        if (!nvDrsAvailable)
        {
            StatusSeverity = InfoBarSeverity.Warning;
            StatusMessage =
                $"Telemetria ativa ({gpu.Name}), mas nvapi64.dll / NVDRS não está disponível. Os controlos G-Sync e perfis por jogo estão desativados.";
        }
        else if (snapshot.MotherboardHint is not null)
        {
            StatusSeverity = InfoBarSeverity.Warning;
            StatusMessage =
                $"GPU NVIDIA detetada ({gpu.Name}) com alerta de configuração. Consulte a recomendação abaixo.";
        }
        else
        {
            StatusSeverity = InfoBarSeverity.Success;
            StatusMessage =
                $"GPU NVIDIA operacional ({gpu.Name}). O perfil global deve permanecer em Normal (GPU fria em repouso).";
        }
    }

    private void ApplyDisplayRefresh(DisplayRefreshInfo? display)
    {
        _displayRefresh = display;
        if (display is null)
        {
            RecommendedMaxFps = 0;
            DisplayRefreshSummary = "Taxa de atualização do monitor desconhecida.";
            GsyncAdvisoryNote = "Não foi possível ler a taxa de atualização do monitor principal.";
            return;
        }

        var plan = GsyncWizardService.BuildPresetPlan(
            display.RefreshRateHz,
            GetSelectedShaderCachePreset()
        );
        if (plan is null)
        {
            RecommendedMaxFps = 0;
            DisplayRefreshSummary = $"Monitor detetado ({display.DeviceName}), taxa inválida.";
            GsyncAdvisoryNote = "A taxa de atualização devolvida pelo Windows não é válida.";
            return;
        }

        DisplayRefreshSummary = $"Monitor principal: {plan.MonitorRefreshHz} Hz ({display.DeviceName})";
        RecommendedMaxFps = plan.TargetMaxFps;
        GsyncAdvisoryNote = plan.AdvisoryNote;
    }

    private void ApplyGsyncStatus(GsyncPresetStatus status)
    {
        HasGsyncUndoBaseline = status.HasUndoBaseline;

        var vsyncText = status.IsVSyncForcedOn ? "Ligado" : "Padrão / Outro";
        var fpsText = status.CurrentMaxFps is { } fps ? $"{fps} FPS" : "Sem limite";
        var bgText = status.CurrentBackgroundMaxFps is { } bg ? $"{bg} FPS" : "Sem limite";
        var cacheText = status.CurrentShaderCacheMb switch
        {
            NvApiDrsConstants.ShaderCacheUnlimited => "Ilimitado",
            NvApiDrsConstants.ShaderCache10GbMb => "10 GB",
            { } mb when mb > 0 => $"{mb} MB",
            _ => "Padrão do Driver",
        };

        GsyncCurrentStatusLine =
            $"Atual: V-Sync {vsyncText} · Max FPS: {fpsText} · Fundo: {bgText} · Shader Cache: {cacheText}";
    }

    private void ApplyShaderCacheResults(IReadOnlyList<ShaderCacheTargetInfo> results)
    {
        ShaderCacheTargets.Clear();
        long totalBytes = 0;
        long totalFiles = 0;

        foreach (var item in results)
        {
            ShaderCacheTargets.Add(item);
            if (item.Exists)
            {
                totalBytes += item.SizeBytes;
                totalFiles += item.FileCount;
            }
        }

        TotalShaderCacheDisplay =
            $"Total recuperável: {CleanupItem.FormatBytes(totalBytes)} ({totalFiles} ficheiro(s))";
        OnPropertyChanged(nameof(CanCleanShaderCache));
    }

    private NvDrsShaderCachePreset GetSelectedShaderCachePreset() =>
        SelectedShaderCachePresetIndex == 1
            ? NvDrsShaderCachePreset.Unlimited
            : NvDrsShaderCachePreset.Size10Gb;

    private static string? GetDetectedGpuName(
        SystemInfo? systemInfo,
        NvidiaAvailability availability
    )
    {
        if (systemInfo is not { IsUnknown: false })
        {
            return null;
        }

        string? name = null;
        if (availability == NvidiaAvailability.DriverToolsUnavailable)
        {
            name = systemInfo
                .Gpus.FirstOrDefault(gpu =>
                    gpu.Vendor == GpuVendor.Nvidia && !string.IsNullOrWhiteSpace(gpu.Name)
                )
                ?.Name;
        }

        name ??=
            systemInfo.PrimaryGpu?.Name
            ?? systemInfo.Gpus.FirstOrDefault(gpu => !string.IsNullOrWhiteSpace(gpu.Name))?.Name;

        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    private static string FormatHagsOnly(bool? hagsEnabled) =>
        hagsEnabled switch
        {
            true => "HAGS: Ativado",
            false => "HAGS: Desativado",
            null => "HAGS: Desconhecido",
        };

    private static string FormatPowerMode(NvDrsPowerMode mode) =>
        mode switch
        {
            NvDrsPowerMode.Normal => "Normal (Frio em Repouso)",
            NvDrsPowerMode.PreferMaxPerformance => "Preferir Desempenho Máximo",
            NvDrsPowerMode.Adaptive => "Adaptativo",
            _ => "Padrão do Driver",
        };

    private static string? BrowseForExecutableWithDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecionar executável do jogo",
            Filter = "Executáveis (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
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
