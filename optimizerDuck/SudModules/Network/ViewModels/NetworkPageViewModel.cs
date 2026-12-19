using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;
using optimizerDuck.UI.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace optimizerDuck.SudModules.Network.ViewModels;

public sealed partial class NetworkPageViewModel(
    DoubleNatAnalyzer doubleNatAnalyzer,
    DnsBenchmarkService dnsBenchmarkService,
    WifiDiagnosticsService wifiDiagnosticsService,
    LanScannerService lanScannerService,
    SpeedBufferbloatService speedBufferbloatService,
    ISnackbarService snackbarService,
    ILogger<NetworkPageViewModel> logger
) : ViewModel, IDisposable
{
    private readonly Lock _ctsLock = new();
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _speedTestCts;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanApplyDns))]
    [NotifyPropertyChangedFor(nameof(CanRevertDns))]
    [NotifyPropertyChangedFor(nameof(CanToggleUsbSuspend))]
    [NotifyPropertyChangedFor(nameof(CanToggleWifiPowerSaving))]
    [NotifyPropertyChangedFor(nameof(CanRunSpeedTest))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanApplyDns))]
    [NotifyPropertyChangedFor(nameof(CanRevertDns))]
    [NotifyPropertyChangedFor(nameof(CanToggleUsbSuspend))]
    [NotifyPropertyChangedFor(nameof(CanToggleWifiPowerSaving))]
    [NotifyPropertyChangedFor(nameof(CanRunSpeedTest))]
    private bool _isApplyingChange;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    [NotifyPropertyChangedFor(nameof(CanApplyDns))]
    [NotifyPropertyChangedFor(nameof(CanRevertDns))]
    [NotifyPropertyChangedFor(nameof(CanToggleUsbSuspend))]
    [NotifyPropertyChangedFor(nameof(CanToggleWifiPowerSaving))]
    [NotifyPropertyChangedFor(nameof(CanRunSpeedTest))]
    private bool _isRunningSpeedTest;

    [ObservableProperty]
    private string _statusMessage = "Pronto para diagnosticar Wi-Fi, DNS, rota do router e dispositivos na rede.";

    [ObservableProperty]
    private WifiStatus? _wifiStatus;

    [ObservableProperty]
    private DoubleNatReport? _doubleNatReport;

    [ObservableProperty]
    private RouterFingerprint? _routerFingerprint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyDns))]
    private bool _hasActiveInterface;

    [ObservableProperty]
    private string _activeInterfaceAlias = "Nenhuma interface ativa";

    [ObservableProperty]
    private string _activeDnsSummary = "—";

    [ObservableProperty]
    private string _wifiSummaryLine = "A aguardar diagnóstico...";

    [ObservableProperty]
    private string _wifiDetailsLine = "Clique em 'Analisar Rede' para ler sinal, canal, taxa de ligação e estado USB.";

    [ObservableProperty]
    private string _natHeadline = "—";

    [ObservableProperty]
    private string _natGuidance = "Deteta automaticamente Duplo NAT (dois routers em cascata) ou CGNAT.";

    [ObservableProperty]
    private InfoBarSeverity _natSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    private bool _usbSelectiveSuspendEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleUsbSuspend))]
    private bool _hasUsbSuspendInfo;

    [ObservableProperty]
    private bool _wifiPowerSavingMaxPerformance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleWifiPowerSaving))]
    private bool _hasWifiPowerSavingInfo;

    [ObservableProperty]
    private string _speedTestProgressMessage =
        "Clique em 'Testar Velocidade & Bufferbloat' para medir Download, Upload e picos de latência sob carga.";

    [ObservableProperty]
    private SpeedBufferbloatResult? _speedTestResult;

    [ObservableProperty]
    private string _speedGradeDisplay = "—";

    [ObservableProperty]
    private string _speedSummaryHeadline = "Teste ainda não executado";

    [ObservableProperty]
    private string _speedDetailsLine =
        "Mede latência em repouso, Download (10 MB) e Upload (4 MB) com pings paralelos para classificar o bufferbloat (A+ a F).";

    [ObservableProperty]
    private InfoBarSeverity _speedSeverity = InfoBarSeverity.Informational;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertDns))]
    private DnsUndoPlan? _lastDnsUndoPlan;

    public ObservableCollection<DnsBenchmarkResult> DnsResults { get; } = [];
    public ObservableCollection<LanDevice> LanDevices { get; } = [];
    public ObservableCollection<RouteHop> RouteHops { get; } = [];
    public IReadOnlyList<DnsProviderPreset> DnsPresets => DnsBenchmarkService.DefaultPresets;

    public bool CanRunActions => !IsScanning && !IsApplyingChange && !IsRunningSpeedTest;
    public bool CanApplyDns => HasActiveInterface && CanRunActions;
    public bool CanRevertDns => LastDnsUndoPlan is not null && CanRunActions;
    public bool CanToggleUsbSuspend => HasUsbSuspendInfo && CanRunActions;
    public bool CanToggleWifiPowerSaving => HasWifiPowerSavingInfo && CanRunActions;
    public bool CanRunSpeedTest => !IsRunningSpeedTest && !IsScanning && !IsApplyingChange;

    protected override async Task InitializeOnceAsync()
    {
        await RunFullScanAsync();
    }

    public override void OnNavigatedFrom()
    {
        lock (_ctsLock)
        {
            if (!_disposed)
            {
                _scanCts?.Cancel();
                _speedTestCts?.Cancel();
            }
        }

        base.OnNavigatedFrom();
    }

    [RelayCommand]
    private async Task RunFullScanAsync()
    {
        if (IsScanning || IsRunningSpeedTest)
            return;

        CancellationToken ct;
        lock (_ctsLock)
        {
            if (_disposed)
                return;

            _scanCts?.Cancel();
            _scanCts?.Dispose();
            _scanCts = new CancellationTokenSource();
            ct = _scanCts.Token;
        }

        IsScanning = true;
        StatusMessage = "A analisar Wi-Fi, rota do router (Duplo NAT), DNS e dispositivos na rede local...";

        try
        {
            var (ifaceAlias, currentDns) = DnsBenchmarkService.GetActiveIpv4Dns();
            HasActiveInterface = !string.IsNullOrWhiteSpace(ifaceAlias);
            ActiveInterfaceAlias = HasActiveInterface ? ifaceAlias! : "Nenhuma interface ativa";
            ActiveDnsSummary = currentDns.Count > 0 ? string.Join(", ", currentDns) : "Automático / Nenhum";

            if (HasActiveInterface)
            {
                LastDnsUndoPlan = DnsBenchmarkService.LoadPersistedUndoPlan(
                    DnsBenchmarkService.DefaultUndoStorePath,
                    ActiveInterfaceAlias
                );
            }

            var (localIp, subnetMask, gatewayIp) = LanScannerService.GetActiveIpv4Context();

            var dnsTargets = new List<(string Label, string ServerIp)>();
            if (currentDns.Count > 0)
                dnsTargets.Add(("DNS Atual", currentDns[0]));
            dnsTargets.Add(("Cloudflare", "1.1.1.1"));
            dnsTargets.Add(("Google", "8.8.8.8"));
            dnsTargets.Add(("Quad9", "9.9.9.9"));

            var wifiTask = wifiDiagnosticsService.GetCurrentStatusAsync(ct);
            var traceTask = doubleNatAnalyzer.TraceAsync("1.1.1.1", maxHops: 5, timeoutMs: 1200, ct);
            var dnsTask = dnsBenchmarkService.RunBenchmarkAsync(dnsTargets, ct);
            var fpTask = lanScannerService.FingerprintRouterAsync(gatewayIp, ct);
            var lanTask =
                localIp is not null && subnetMask is not null
                    ? lanScannerService.ScanLanAsync(localIp, subnetMask, gatewayIp, ct)
                    : Task.FromResult<IReadOnlyList<LanDevice>>([]);

            await Task.WhenAll(wifiTask, traceTask, dnsTask, fpTask, lanTask);

            ApplyWifiStatus(await wifiTask);
            ApplyNatReport(DoubleNatAnalyzer.Analyze(await traceTask), await fpTask);

            DnsResults.Clear();
            foreach (var r in await dnsTask)
                DnsResults.Add(r);

            LanDevices.Clear();
            foreach (var d in await lanTask)
                LanDevices.Add(d);

            StatusMessage =
                $"Diagnóstico concluído — {LanDevices.Count} dispositivo(s) na LAN | Interface: {ActiveInterfaceAlias}.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Diagnóstico cancelado.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Network diagnostics failed.");
            StatusMessage = $"Erro ao diagnosticar rede: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task ApplyDnsPresetAsync(DnsProviderPreset? preset)
    {
        if (preset is null || !HasActiveInterface || IsApplyingChange || IsRunningSpeedTest || _disposed)
            return;

        IsApplyingChange = true;
        try
        {
            var undoPlan = await dnsBenchmarkService.ApplyDnsAsync(
                ActiveInterfaceAlias,
                preset,
                CancellationToken.None
            );
            LastDnsUndoPlan = undoPlan;

            snackbarService.Show(
                "DNS Atualizado",
                $"Aplicado {preset.Name} ({preset.Primary}, {preset.Secondary}) em '{ActiveInterfaceAlias}' sem cortar a ligação.",
                ControlAppearance.Success,
                new SymbolIcon(SymbolRegular.CheckmarkCircle24),
                TimeSpan.FromSeconds(5)
            );

            await RunFullScanAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to apply DNS preset {PresetName}", preset.Name);
            snackbarService.Show(
                "Erro ao alterar DNS",
                ex.Message,
                ControlAppearance.Danger,
                new SymbolIcon(SymbolRegular.ErrorCircle24),
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task RevertDnsAsync()
    {
        if (LastDnsUndoPlan is null || IsApplyingChange || IsRunningSpeedTest || _disposed)
            return;

        IsApplyingChange = true;
        var planToRevert = LastDnsUndoPlan;
        try
        {
            var ok = await dnsBenchmarkService.RevertDnsAsync(planToRevert, CancellationToken.None);
            if (ok)
            {
                LastDnsUndoPlan = null;
                snackbarService.Show(
                    "DNS Revertido",
                    $"Configuração DNS anterior restaurada em '{planToRevert.InterfaceAlias}'.",
                    ControlAppearance.Info,
                    new SymbolIcon(SymbolRegular.ArrowUndo24),
                    TimeSpan.FromSeconds(4)
                );
                await RunFullScanAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to revert DNS on {InterfaceAlias}.", planToRevert.InterfaceAlias);
            snackbarService.Show(
                "Erro ao reverter DNS",
                ex.Message,
                ControlAppearance.Danger,
                new SymbolIcon(SymbolRegular.ErrorCircle24),
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task ToggleUsbSelectiveSuspendAsync()
    {
        if (!HasUsbSuspendInfo || IsApplyingChange || IsRunningSpeedTest || _disposed)
            return;

        IsApplyingChange = true;
        try
        {
            var targetEnabled = !UsbSelectiveSuspendEnabled;
            var ok = await wifiDiagnosticsService.SetUsbSelectiveSuspendAsync(
                targetEnabled,
                CancellationToken.None
            );

            if (ok)
            {
                UsbSelectiveSuspendEnabled = targetEnabled;
                snackbarService.Show(
                    "Suspensão Seletiva USB",
                    targetEnabled
                        ? "Suspensão Seletiva USB reativada no plano de energia atual."
                        : "Suspensão Seletiva USB desativada — adaptadores Wi-Fi USB mais estáveis.",
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.UsbPlug24),
                    TimeSpan.FromSeconds(4)
                );
            }
            else
            {
                OnPropertyChanged(nameof(UsbSelectiveSuspendEnabled));
                snackbarService.Show(
                    "Erro na Suspensão Seletiva USB",
                    "Não foi possível alterar a definição de energia USB (verifique privilégios de Administrador).",
                    ControlAppearance.Danger,
                    new SymbolIcon(SymbolRegular.ErrorCircle24),
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (Exception ex)
        {
            OnPropertyChanged(nameof(UsbSelectiveSuspendEnabled));
            logger.LogError(ex, "Failed to toggle USB selective suspend.");
            snackbarService.Show(
                "Erro na Suspensão Seletiva USB",
                ex.Message,
                ControlAppearance.Danger,
                new SymbolIcon(SymbolRegular.ErrorCircle24),
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task ToggleWifiPowerSavingAsync()
    {
        if (!HasWifiPowerSavingInfo || IsApplyingChange || IsRunningSpeedTest || _disposed)
            return;

        IsApplyingChange = true;
        try
        {
            var targetMaxPerf = !WifiPowerSavingMaxPerformance;
            var targetMode = targetMaxPerf
                ? WifiPowerSavingMode.MaximumPerformance
                : WifiPowerSavingMode.MediumPowerSaving;

            var ok = await wifiDiagnosticsService.SetWifiPowerSavingModeAsync(
                targetMode,
                CancellationToken.None
            );

            if (ok)
            {
                WifiPowerSavingMaxPerformance = targetMaxPerf;
                snackbarService.Show(
                    "Poupança de Energia Wi-Fi",
                    targetMaxPerf
                        ? "Adaptador Wi-Fi definido para Desempenho Máximo no plano de energia atual."
                        : "Modo de poupança equilibrado reativado para o adaptador Wi-Fi.",
                    ControlAppearance.Success,
                    new SymbolIcon(SymbolRegular.Wifi124),
                    TimeSpan.FromSeconds(4)
                );
            }
            else
            {
                OnPropertyChanged(nameof(WifiPowerSavingMaxPerformance));
                snackbarService.Show(
                    "Erro na Energia Wi-Fi",
                    "Não foi possível alterar o modo de poupança do adaptador Wi-Fi (verifique privilégios de Administrador).",
                    ControlAppearance.Danger,
                    new SymbolIcon(SymbolRegular.ErrorCircle24),
                    TimeSpan.FromSeconds(6)
                );
            }
        }
        catch (Exception ex)
        {
            OnPropertyChanged(nameof(WifiPowerSavingMaxPerformance));
            logger.LogError(ex, "Failed to toggle Wi-Fi adapter power saving mode.");
            snackbarService.Show(
                "Erro na Energia Wi-Fi",
                ex.Message,
                ControlAppearance.Danger,
                new SymbolIcon(SymbolRegular.ErrorCircle24),
                TimeSpan.FromSeconds(6)
            );
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task RunSpeedTestAsync()
    {
        if (IsRunningSpeedTest || IsScanning || IsApplyingChange)
            return;

        CancellationToken ct;
        lock (_ctsLock)
        {
            if (_disposed)
                return;

            _speedTestCts?.Cancel();
            _speedTestCts?.Dispose();
            _speedTestCts = new CancellationTokenSource();
            ct = _speedTestCts.Token;
        }
        IsRunningSpeedTest = true;
        SpeedSeverity = InfoBarSeverity.Informational;
        SpeedSummaryHeadline = "A executar teste de velocidade e bufferbloat...";
        SpeedTestProgressMessage = "A iniciar medições...";

        var progress = new Progress<string>(msg => SpeedTestProgressMessage = msg);

        try
        {
            var result = await speedBufferbloatService.RunTestAsync(progress, ct);
            ApplySpeedTestResult(result);
        }
        catch (OperationCanceledException)
        {
            SpeedSeverity = InfoBarSeverity.Informational;
            SpeedSummaryHeadline = "Teste de velocidade cancelado";
            SpeedTestProgressMessage = "Teste cancelado pelo utilizador.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Speed and bufferbloat test failed unexpectedly.");
            SpeedSeverity = InfoBarSeverity.Error;
            SpeedGradeDisplay = "—";
            SpeedSummaryHeadline = "Erro no teste de velocidade";
            SpeedDetailsLine = ex.Message;
            SpeedTestProgressMessage = ex.Message;
        }
        finally
        {
            IsRunningSpeedTest = false;
        }
    }

    [RelayCommand]
    private void CancelSpeedTest()
    {
        lock (_ctsLock)
        {
            if (!_disposed)
                _speedTestCts?.Cancel();
        }
    }

    private void ApplySpeedTestResult(SpeedBufferbloatResult result)
    {
        SpeedTestResult = result;
        SpeedGradeDisplay = result.GradeDisplay;

        if (!result.Succeeded)
        {
            SpeedSeverity = InfoBarSeverity.Error;
            SpeedSummaryHeadline = "Não foi possível medir a velocidade";
            SpeedDetailsLine = result.ErrorMessage ?? result.SummaryNote;
            SpeedTestProgressMessage = SpeedDetailsLine;
            return;
        }

        var dlText = result.DownloadMbps.HasValue ? $"{result.DownloadMbps.Value:0.0} Mbps" : "—";
        var ulText = result.UploadMbps.HasValue ? $"{result.UploadMbps.Value:0.0} Mbps" : "—";
        var idleText = result.IdleLatencyMs.HasValue ? $"{result.IdleLatencyMs.Value:0.0} ms" : "—";
        var jitterText = result.IdleJitterMs.HasValue ? $"{result.IdleJitterMs.Value:0.0} ms" : "—";
        var dlPingText = result.DownloadLoadedLatencyMs.HasValue
            ? $"{result.DownloadLoadedLatencyMs.Value:0.0} ms"
            : "—";
        var ulPingText = result.UploadLoadedLatencyMs.HasValue
            ? $"{result.UploadLoadedLatencyMs.Value:0.0} ms"
            : "—";

        SpeedSummaryHeadline =
            $"Download: {dlText}  |  Upload: {ulText}  |  Bufferbloat: {result.GradeDisplay}";
        SpeedDetailsLine =
            $"Ping Repouso: {idleText} (Jitter {jitterText}) • Sob Download: {dlPingText} • Sob Upload: {ulPingText}\n{result.SummaryNote}";
        SpeedTestProgressMessage = result.SummaryNote;

        SpeedSeverity = result.Grade switch
        {
            BufferbloatGrade.D or BufferbloatGrade.F => InfoBarSeverity.Error,
            _ when result.UploadSaturationWarning => InfoBarSeverity.Warning,
            BufferbloatGrade.APlus or BufferbloatGrade.A => InfoBarSeverity.Success,
            BufferbloatGrade.B => InfoBarSeverity.Informational,
            BufferbloatGrade.C => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Informational,
        };
    }

    private void ApplyWifiStatus(WifiStatus status)
    {
        WifiStatus = status;
        HasUsbSuspendInfo = status.UsbSelectiveSuspendEnabled.HasValue;
        UsbSelectiveSuspendEnabled = status.UsbSelectiveSuspendEnabled ?? false;
        HasWifiPowerSavingInfo = status.HasWifiAdapter && status.WifiPowerSavingMode.HasValue;
        WifiPowerSavingMaxPerformance =
            status.WifiPowerSavingMode == WifiPowerSavingMode.MaximumPerformance;

        if (!status.HasWifiAdapter)
        {
            WifiSummaryLine = "Sem adaptador Wi-Fi ativo (ligação por cabo Ethernet ou desligado)";
            WifiDetailsLine = "O diagnóstico de DNS, rota/Duplo NAT e rede local continua disponível abaixo.";
            return;
        }

        if (!status.IsConnected)
        {
            WifiSummaryLine = $"{status.AdapterDescription ?? status.InterfaceName} — Desligado";
            WifiDetailsLine = "Ligue-se a uma rede Wi-Fi para ver canal, sinal e taxa de ligação.";
            return;
        }

        var usbTag = status.IsLikelyUsbAdapter ? " • Adaptador USB" : string.Empty;
        WifiSummaryLine =
            $"{status.Ssid} ({status.Band ?? "?"} • Canal {status.Channel?.ToString() ?? "?"}) — Sinal {status.SignalPercent?.ToString() ?? "?"}% ({status.RssiDbm?.ToString() ?? "?"} dBm)";
        WifiDetailsLine =
            $"{status.AdapterDescription}{usbTag} | Link: {status.ReceiveMbps?.ToString("0.#") ?? "?"} / {status.TransmitMbps?.ToString("0.#") ?? "?"} Mbps";
    }

    private void ApplyNatReport(DoubleNatReport report, RouterFingerprint fp)
    {
        DoubleNatReport = report;
        RouterFingerprint = fp;

        RouteHops.Clear();
        foreach (var hop in report.Hops)
            RouteHops.Add(hop);

        var routerLabel =
            fp.DetectedVendor is not null
                ? $" ({fp.DetectedVendor}{(fp.ModelHint is not null ? $" — {fp.ModelHint}" : string.Empty)})"
                : string.Empty;

        switch (report.Topology)
        {
            case NatTopology.DirectPublic:
                NatSeverity = InfoBarSeverity.Success;
                NatHeadline = $"Rota Limpa — Sem Duplo NAT (Gateway {report.PrimaryGateway}{routerLabel})";
                NatGuidance = "O tráfego vai diretamente do router principal para a operadora, sem camadas NAT extra.";
                break;

            case NatTopology.DoubleNat:
            case NatTopology.DoubleNatAndCgnat:
                NatSeverity = InfoBarSeverity.Warning;
                NatHeadline =
                    $"Duplo NAT Detetado: {report.PrimaryGateway}{routerLabel} → {report.UpstreamGateway}";
                NatGuidance =
                    "Dois routers em cascata atrasam DNS e causam NAT restrito em jogos. Recomendação: entrar no router secundário e ativar 'Modo Ponto de Acesso (Access Point)'.";
                break;

            case NatTopology.CarrierGradeNat:
                NatSeverity = InfoBarSeverity.Informational;
                NatHeadline = $"CGNAT da Operadora ({report.PrimaryGateway} → {report.UpstreamGateway})";
                NatGuidance = "A rede local não tem Duplo NAT, mas a operadora partilha IPv4 via CGNAT.";
                break;

            default:
                NatSeverity = InfoBarSeverity.Error;
                NatHeadline =
                    report.PrimaryGateway is not null
                        ? $"Router local alcançável ({report.PrimaryGateway}), mas sem saída para a internet"
                        : "Sem resposta da rota externa";
                NatGuidance = "Verifique a ligação do router à operadora ou se a ligação à internet está ativa.";
                break;
        }
    }

    public void Dispose()
    {
        lock (_ctsLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            _scanCts?.Cancel();
            _scanCts?.Dispose();
            _scanCts = null;

            _speedTestCts?.Cancel();
            _speedTestCts?.Dispose();
            _speedTestCts = null;
        }
    }
}
