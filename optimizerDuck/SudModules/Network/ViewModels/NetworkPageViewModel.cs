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
    ISnackbarService snackbarService,
    ILogger<NetworkPageViewModel> logger
) : ViewModel, IDisposable
{
    private CancellationTokenSource? _scanCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunActions))]
    private bool _isApplyingChange;

    [ObservableProperty]
    private string _statusMessage = "Pronto para diagnosticar Wi-Fi, DNS, rota do router e dispositivos na rede.";

    [ObservableProperty]
    private WifiStatus? _wifiStatus;

    [ObservableProperty]
    private DoubleNatReport? _doubleNatReport;

    [ObservableProperty]
    private RouterFingerprint? _routerFingerprint;

    [ObservableProperty]
    private string _activeInterfaceAlias = "Wi-Fi";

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
    private bool _hasUsbSuspendInfo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRevertDns))]
    private DnsUndoPlan? _lastDnsUndoPlan;

    public ObservableCollection<DnsBenchmarkResult> DnsResults { get; } = [];
    public ObservableCollection<LanDevice> LanDevices { get; } = [];
    public IReadOnlyList<DnsProviderPreset> DnsPresets => DnsBenchmarkService.DefaultPresets;

    public bool CanRunActions => !IsScanning && !IsApplyingChange;
    public bool CanRevertDns => LastDnsUndoPlan is not null && CanRunActions;

    protected override async Task InitializeOnceAsync()
    {
        await RunFullScanAsync();
    }

    public override void OnNavigatedFrom()
    {
        _scanCts?.Cancel();
        base.OnNavigatedFrom();
    }

    [RelayCommand]
    private async Task RunFullScanAsync()
    {
        if (IsScanning)
            return;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        IsScanning = true;
        StatusMessage = "A analisar Wi-Fi, rota do router (Duplo NAT), DNS e dispositivos na rede local...";

        try
        {
            var (ifaceAlias, currentDns) = DnsBenchmarkService.GetActiveIpv4Dns();
            ActiveInterfaceAlias = ifaceAlias ?? "Wi-Fi";
            ActiveDnsSummary = currentDns.Count > 0 ? string.Join(", ", currentDns) : "Automático / Nenhum";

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
        if (preset is null || IsApplyingChange)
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
        if (LastDnsUndoPlan is null || IsApplyingChange)
            return;

        IsApplyingChange = true;
        try
        {
            var ok = await dnsBenchmarkService.RevertDnsAsync(LastDnsUndoPlan, CancellationToken.None);
            if (ok)
            {
                LastDnsUndoPlan = null;
                snackbarService.Show(
                    "DNS Revertido",
                    $"Configuração DNS anterior restaurada em '{ActiveInterfaceAlias}'.",
                    ControlAppearance.Info,
                    new SymbolIcon(SymbolRegular.ArrowUndo24),
                    TimeSpan.FromSeconds(4)
                );
                await RunFullScanAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to revert DNS.");
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    [RelayCommand]
    private async Task ToggleUsbSelectiveSuspendAsync()
    {
        if (IsApplyingChange)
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
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to toggle USB selective suspend.");
        }
        finally
        {
            IsApplyingChange = false;
        }
    }

    private void ApplyWifiStatus(WifiStatus status)
    {
        WifiStatus = status;
        HasUsbSuspendInfo = status.UsbSelectiveSuspendEnabled.HasValue;
        UsbSelectiveSuspendEnabled = status.UsbSelectiveSuspendEnabled ?? false;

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
                NatHeadline = "Sem resposta da rota externa";
                NatGuidance = "Verifique se a ligação à internet está ativa.";
                break;
        }
    }

    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
    }
}
