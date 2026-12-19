using System.Globalization;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Evaluates a <see cref="DiagnosticSnapshot"/> into a transparent 0–100 health score across
///     five weighted pillars and computes measured Before/After comparison deltas.
/// </summary>
public static class HealthScoreCalculator
{
    private const int GpuMaxScore = 25;
    private const int NetworkMaxScore = 20;
    private const int SystemPowerMaxScore = 20;
    private const int StorageMaxScore = 15;
    private const int ProcessesPrivacyMaxScore = 20;
    private const long OneGibBytes = 1_073_741_824L;
    private const double OneMibBytes = 1_048_576.0;

    /// <summary>
    ///     Calculates the 0–100 health score, traffic-light status, pillar breakdown, and
    ///     prioritized actionable findings for the provided snapshot.
    /// </summary>
    public static HealthEvaluation Evaluate(DiagnosticSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var findings = new List<HealthFinding>();

        var gpuScore = EvaluateGpu(snapshot, findings);
        var networkScore = EvaluateNetwork(snapshot, findings);
        var systemPowerScore = EvaluateSystemPower(snapshot, findings);
        var storageScore = EvaluateStorage(snapshot, findings);
        var processesPrivacyScore = EvaluateProcessesPrivacy(snapshot, findings);

        var pillars = new List<PillarScore>(5)
        {
            new(HealthPillar.Gpu, "GPU & Gráficos", gpuScore, GpuMaxScore),
            new(HealthPillar.Network, "Rede & DNS", networkScore, NetworkMaxScore),
            new(
                HealthPillar.SystemPower,
                "Sistema & Energia",
                systemPowerScore,
                SystemPowerMaxScore
            ),
            new(HealthPillar.Storage, "Armazenamento & Limpeza", storageScore, StorageMaxScore),
            new(
                HealthPillar.ProcessesPrivacy,
                "Processos & Privacidade",
                processesPrivacyScore,
                ProcessesPrivacyMaxScore
            ),
        };

        var totalScore = Math.Clamp(pillars.Sum(p => p.Score), 0, 100);
        var trafficLight = totalScore switch
        {
            >= 80 => HealthTrafficLight.Green,
            >= 50 => HealthTrafficLight.Yellow,
            _ => HealthTrafficLight.Red,
        };

        findings.Sort(
            static (a, b) =>
            {
                var severityCompare = b.Severity.CompareTo(a.Severity);
                if (severityCompare != 0)
                    return severityCompare;

                var pointsCompare = b.PointsDeducted.CompareTo(a.PointsDeducted);
                if (pointsCompare != 0)
                    return pointsCompare;

                return string.Compare(a.Id, b.Id, StringComparison.Ordinal);
            }
        );

        return new HealthEvaluation(totalScore, trafficLight, pillars, findings);
    }

    /// <summary>
    ///     Compares a baseline snapshot against a follow-up snapshot and produces score and metric
    ///     deltas for every measurable value present in both captures.
    /// </summary>
    public static HealthComparisonReport Compare(
        DiagnosticSnapshot before,
        DiagnosticSnapshot after
    )
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var beforeEval = Evaluate(before);
        var afterEval = Evaluate(after);
        var scoreDelta = afterEval.TotalScore - beforeEval.TotalScore;
        var deltas = new List<MetricDelta>();

        if (before.CurrentDnsAvgMs.HasValue && after.CurrentDnsAvgMs.HasValue)
        {
            deltas.Add(
                new MetricDelta(
                    "Latência DNS",
                    FormatMs(before.CurrentDnsAvgMs.Value),
                    FormatMs(after.CurrentDnsAvgMs.Value),
                    after.CurrentDnsAvgMs.Value < before.CurrentDnsAvgMs.Value
                )
            );
        }

        if (
            (before.HasNvidiaGpu || after.HasNvidiaGpu)
            && before.NvidiaBar1MiB.HasValue
            && after.NvidiaBar1MiB.HasValue
        )
        {
            deltas.Add(
                new MetricDelta(
                    "Resizable BAR (BAR1)",
                    string.Create(CultureInfo.InvariantCulture, $"{before.NvidiaBar1MiB.Value} MiB"),
                    string.Create(CultureInfo.InvariantCulture, $"{after.NvidiaBar1MiB.Value} MiB"),
                    after.NvidiaBar1MiB.Value > before.NvidiaBar1MiB.Value
                )
            );
        }

        if (
            (before.HasNvidiaGpu || after.HasNvidiaGpu)
            && HasGpuStateReading(before)
            && HasGpuStateReading(after)
        )
        {
            deltas.Add(
                new MetricDelta(
                    "GPU P-State / Temp",
                    FormatGpuState(before.NvidiaPState, before.NvidiaTempC),
                    FormatGpuState(after.NvidiaPState, after.NvidiaTempC),
                    DidGpuIdleImprove(before, after)
                )
            );
        }

        if (
            before.NatTopology != NatTopology.Disconnected
            && after.NatTopology != NatTopology.Disconnected
        )
        {
            deltas.Add(
                new MetricDelta(
                    "Topologia NAT",
                    FormatNatTopology(before.NatTopology),
                    FormatNatTopology(after.NatTopology),
                    GetNatSeverity(after.NatTopology) < GetNatSeverity(before.NatTopology)
                )
            );
        }

        var beforeHogCount = (before.ActiveCpuHogs ?? []).Count(h => h.IsActive);
        var afterHogCount = (after.ActiveCpuHogs ?? []).Count(h => h.IsActive);
        deltas.Add(
            new MetricDelta(
                "CPU Hogs ativos",
                beforeHogCount.ToString(CultureInfo.InvariantCulture),
                afterHogCount.ToString(CultureInfo.InvariantCulture),
                afterHogCount < beforeHogCount
            )
        );

        if (before.SystemDriveFreePercent.HasValue && after.SystemDriveFreePercent.HasValue)
        {
            deltas.Add(
                new MetricDelta(
                    "Espaço livre no disco do sistema",
                    FormatPercent(before.SystemDriveFreePercent.Value),
                    FormatPercent(after.SystemDriveFreePercent.Value),
                    after.SystemDriveFreePercent.Value > before.SystemDriveFreePercent.Value
                )
            );
        }

        deltas.Add(
            new MetricDelta(
                "Cache de Shaders",
                FormatMegabytes(before.ShaderCacheTotalBytes),
                FormatMegabytes(after.ShaderCacheTotalBytes),
                after.ShaderCacheTotalBytes < before.ShaderCacheTotalBytes
            )
        );

        return new HealthComparisonReport(beforeEval, afterEval, scoreDelta, deltas);
    }

    private static int EvaluateGpu(DiagnosticSnapshot snapshot, List<HealthFinding> findings)
    {
        if (!snapshot.HasNvidiaGpu)
            return GpuMaxScore;

        var deducted = 0;

        if (snapshot.NvidiaReBarStatus == ResizableBarStatus.Inactive)
        {
            deducted += 10;
            var measured = snapshot.NvidiaBar1MiB.HasValue
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{snapshot.NvidiaBar1MiB.Value} MiB BAR1"
                )
                : "Inativo";
            findings.Add(
                new HealthFinding(
                    "gpu.rebar.inactive",
                    HealthPillar.Gpu,
                    FindingSeverity.Warning,
                    10,
                    "Resizable BAR inativo",
                    measured,
                    "Melhor eficiência de acesso da CPU à VRAM e ganhos de FPS/stutter em jogos suportados.",
                    "Ative Above 4G Decoding e Resizable BAR (Re-Size BAR Support) na BIOS da motherboard.",
                    DiagnosticActionTarget.NvidiaPage
                )
            );
        }

        if (
            string.Equals(snapshot.NvidiaPState, "P0", StringComparison.OrdinalIgnoreCase)
            && snapshot.NvidiaTempC >= 50.0
        )
        {
            deducted += 10;
            findings.Add(
                new HealthFinding(
                    "gpu.pstate.p0_hot",
                    HealthPillar.Gpu,
                    FindingSeverity.Critical,
                    10,
                    "GPU presa em P0 com temperatura elevada",
                    string.Create(CultureInfo.InvariantCulture, $"P0 ({snapshot.NvidiaTempC.Value:0.0} °C)"),
                    "Redução de consumo, temperatura e ruído em repouso (descida esperada para P8).",
                    "Defina o modo de gestão de energia global como Normal e use Prefer Maximum Performance apenas por jogo.",
                    DiagnosticActionTarget.NvidiaPage
                )
            );
        }

        if (snapshot.HagsEnabled == false)
        {
            deducted += 5;
            findings.Add(
                new HealthFinding(
                    "gpu.hags.disabled",
                    HealthPillar.Gpu,
                    FindingSeverity.Info,
                    5,
                    "Agendamento de GPU acelerado por hardware (HAGS) desativado",
                    "Desativado",
                    "Menor overhead de agendamento da GPU e suporte a recursos modernos como Frame Generation.",
                    "Ative o Agendamento de GPU acelerado por hardware nas configurações gráficas do Windows.",
                    DiagnosticActionTarget.NvidiaPage
                )
            );
        }

        return Math.Clamp(GpuMaxScore - deducted, 0, GpuMaxScore);
    }

    private static int EvaluateNetwork(DiagnosticSnapshot snapshot, List<HealthFinding> findings)
    {
        var deducted = 0;

        if (snapshot.NatTopology is NatTopology.DoubleNat or NatTopology.DoubleNatAndCgnat)
        {
            deducted += 8;
            findings.Add(
                new HealthFinding(
                    "network.nat.double",
                    HealthPillar.Network,
                    FindingSeverity.Warning,
                    8,
                    "Duplo NAT detetado",
                    FormatNatTopology(snapshot.NatTopology),
                    "Roteamento mais direto, menor latência e menos problemas em jogos e VPNs.",
                    "Coloque o router secundário em modo Access Point/Bridge para eliminar o NAT duplo.",
                    DiagnosticActionTarget.NetworkPage
                )
            );
        }

        if (snapshot.CurrentDnsAvgMs >= 100.0)
        {
            deducted += 6;
            findings.Add(
                new HealthFinding(
                    "network.dns.slow",
                    HealthPillar.Network,
                    FindingSeverity.Warning,
                    6,
                    "Latência DNS elevada",
                    FormatMs(snapshot.CurrentDnsAvgMs.Value),
                    "Resolução de domínios mais rápida ao abrir sites, jogos e atualizações.",
                    "Execute o benchmark de DNS e aplique um servidor mais rápido com backup reversível.",
                    DiagnosticActionTarget.NetworkPage
                )
            );
        }

        if (
            snapshot.HasWifiAdapter
            && snapshot.IsLikelyUsbWifi
            && snapshot.UsbSelectiveSuspendEnabled == true
        )
        {
            deducted += 4;
            findings.Add(
                new HealthFinding(
                    "network.wifi.usb_suspend",
                    HealthPillar.Network,
                    FindingSeverity.Warning,
                    4,
                    "Suspensão seletiva USB ativa com Wi-Fi USB",
                    "Ativa",
                    "Menos quedas de ligação e picos de ping causados pela poupança de energia na porta USB.",
                    "Desative a suspensão seletiva USB no plano de energia ativo.",
                    DiagnosticActionTarget.NetworkPage
                )
            );
        }

        if (
            snapshot.HasWifiAdapter
            && snapshot.WifiPowerSavingMode
                is not null
                    and not WifiPowerSavingMode.MaximumPerformance
        )
        {
            deducted += 2;
            findings.Add(
                new HealthFinding(
                    "network.wifi.power_saving",
                    HealthPillar.Network,
                    FindingSeverity.Info,
                    2,
                    "Poupança de energia ativa no adaptador Wi-Fi",
                    FormatWifiPowerSavingMode(snapshot.WifiPowerSavingMode.Value),
                    "Maior estabilidade de throughput e latência mais consistente na rede sem fios.",
                    "Defina o modo de energia do adaptador sem fios para Desempenho Máximo.",
                    DiagnosticActionTarget.NetworkPage
                )
            );
        }

        return Math.Clamp(NetworkMaxScore - deducted, 0, NetworkMaxScore);
    }

    private static int EvaluateSystemPower(
        DiagnosticSnapshot snapshot,
        List<HealthFinding> findings
    )
    {
        var deducted = 0;

        if (snapshot.IsVbsEnabled && snapshot.CpuCoreCount is > 0 and <= 4)
        {
            deducted += 8;
            findings.Add(
                new HealthFinding(
                    "system.vbs.low_core_cpu",
                    HealthPillar.SystemPower,
                    FindingSeverity.Warning,
                    8,
                    "VBS/HVCI ativo em CPU de 4 núcleos ou menos",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Ativo ({snapshot.CpuCoreCount} núcleos)"
                    ),
                    "Menor overhead de virtualização em jogos e tarefas exigentes em CPUs com poucos núcleos.",
                    "Avalie desativar a Integridade de Memória (HVCI) caso não precise desse isolamento extra.",
                    DiagnosticActionTarget.OptimizePage
                )
            );
        }

        if (snapshot.AutomaticManagedPagefile == false)
        {
            deducted += 5;
            findings.Add(
                new HealthFinding(
                    "system.pagefile.manual",
                    HealthPillar.SystemPower,
                    FindingSeverity.Warning,
                    5,
                    "Ficheiro de paginação (pagefile) em tamanho manual",
                    "Manual / fixo",
                    "Melhor estabilidade sob picos de uso de memória e menor risco de crashes por falta de commit.",
                    "Reative a gestão automática do tamanho do ficheiro de paginação pelo Windows.",
                    DiagnosticActionTarget.OptimizePage
                )
            );
        }

        if (snapshot.IsDesktop && IsPowerSaverPlan(snapshot.ActivePowerPlanName))
        {
            deducted += 5;
            findings.Add(
                new HealthFinding(
                    "system.power.saver_desktop",
                    HealthPillar.SystemPower,
                    FindingSeverity.Warning,
                    5,
                    "Desktop em plano de poupança de energia",
                    snapshot.ActivePowerPlanName!,
                    "Melhor resposta de clocks de CPU e menor latência em carga.",
                    "Mude para o plano Equilibrado ou Alto Desempenho.",
                    DiagnosticActionTarget.OptimizePage
                )
            );
        }

        if (snapshot.UptimeDays >= 7.0)
        {
            deducted += 2;
            findings.Add(
                new HealthFinding(
                    "system.uptime.high",
                    HealthPillar.SystemPower,
                    FindingSeverity.Info,
                    2,
                    "Tempo ligado prolongado sem reinício",
                    string.Create(CultureInfo.InvariantCulture, $"{snapshot.UptimeDays:0.0} dias"),
                    "Conclusão de atualizações pendentes e limpeza de memória/estado acumulado do kernel.",
                    "Reinicie o computador em breve (use Reiniciar em vez de apenas Desligar com Fast Startup).",
                    DiagnosticActionTarget.None
                )
            );
        }

        return Math.Clamp(SystemPowerMaxScore - deducted, 0, SystemPowerMaxScore);
    }

    private static int EvaluateStorage(DiagnosticSnapshot snapshot, List<HealthFinding> findings)
    {
        var deducted = 0;

        if (snapshot.LowestFixedDriveFreePercent < 15.0)
        {
            deducted += 8;
            findings.Add(
                new HealthFinding(
                    "storage.drive.critical_space",
                    HealthPillar.Storage,
                    FindingSeverity.Critical,
                    8,
                    "Espaço livre crítico num disco fixo",
                    FormatPercent(snapshot.LowestFixedDriveFreePercent.Value),
                    "Evita lentidão acentuada, falhas em atualizações e desgaste prematuro em SSDs.",
                    "Execute a limpeza de disco e liberte espaço até ficar acima de 20–25% livre.",
                    DiagnosticActionTarget.DiskCleanupPage
                )
            );
        }
        else if (snapshot.LowestFixedDriveFreePercent < 25.0)
        {
            deducted += 4;
            findings.Add(
                new HealthFinding(
                    "storage.drive.low_space",
                    HealthPillar.Storage,
                    FindingSeverity.Warning,
                    4,
                    "Espaço livre reduzido num disco fixo",
                    FormatPercent(snapshot.LowestFixedDriveFreePercent.Value),
                    "Mantém melhor desempenho de escrita e margem segura para atualizações do sistema.",
                    "Limpe ficheiros temporários e programas sem uso na página de limpeza.",
                    DiagnosticActionTarget.DiskCleanupPage
                )
            );
        }

        if (snapshot.HasMechanicalHddWithLowSpace)
        {
            deducted += 4;
            findings.Add(
                new HealthFinding(
                    "storage.hdd.low_space",
                    HealthPillar.Storage,
                    FindingSeverity.Warning,
                    4,
                    "HDD mecânico com pouco espaço livre",
                    "Baixa margem livre",
                    "Menor fragmentação e tempos de leitura/escrita mais consistentes em discos mecânicos.",
                    "Liberte espaço no disco mecânico e considere mover ficheiros raramente usados.",
                    DiagnosticActionTarget.DiskCleanupPage
                )
            );
        }

        if (snapshot.ShaderCacheTotalBytes >= OneGibBytes)
        {
            deducted += 3;
            findings.Add(
                new HealthFinding(
                    "storage.shader_cache.large",
                    HealthPillar.Storage,
                    FindingSeverity.Info,
                    3,
                    "Cache de shaders volumosa",
                    FormatGigabytes(snapshot.ShaderCacheTotalBytes),
                    "Recuperação imediata de espaço em disco; os shaders são recompilados conforme necessário.",
                    "Limpe as caches antigas de shaders (DXCache, GLCache e D3DSCache) se precisar de espaço.",
                    DiagnosticActionTarget.NvidiaPage
                )
            );
        }

        return Math.Clamp(StorageMaxScore - deducted, 0, StorageMaxScore);
    }

    private static int EvaluateProcessesPrivacy(
        DiagnosticSnapshot snapshot,
        List<HealthFinding> findings
    )
    {
        var deducted = 0;

        var activeHogs = (snapshot.ActiveCpuHogs ?? []).Where(h => h.IsActive).ToList();
        if (activeHogs.Count > 0)
        {
            var penalty = Math.Min(12, activeHogs.Count * 4);
            deducted += penalty;
            findings.Add(
                new HealthFinding(
                    "processes.cpu_hogs",
                    HealthPillar.ProcessesPrivacy,
                    FindingSeverity.Warning,
                    penalty,
                    "Serviços ou tarefas de fundo desnecessários ativos",
                    string.Create(CultureInfo.InvariantCulture, $"{activeHogs.Count} ativo(s)"),
                    "Menor consumo de CPU em repouso e menos processos a disputar recursos durante jogos.",
                    "Abra o Radar de CPU e desative os itens dispensáveis com backup reversível.",
                    DiagnosticActionTarget.DiagnosticsCpuRadar
                )
            );
        }

        var duplicateGroups = snapshot.DuplicateApps ?? [];
        if (duplicateGroups.Count > 0)
        {
            var penalty = Math.Min(8, duplicateGroups.Count * 4);
            deducted += penalty;
            findings.Add(
                new HealthFinding(
                    "processes.duplicate_apps",
                    HealthPillar.ProcessesPrivacy,
                    FindingSeverity.Warning,
                    penalty,
                    "Aplicações duplicadas ou em conflito detetadas",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{duplicateGroups.Count} grupo(s)"
                    ),
                    "Elimina conflitos de drivers/sensores e serviços redundantes em segundo plano.",
                    "Reveja os grupos no Radar de Diagnóstico e mantenha apenas uma versão ou solução por categoria.",
                    DiagnosticActionTarget.DiagnosticsCpuRadar
                )
            );
        }

        return Math.Clamp(ProcessesPrivacyMaxScore - deducted, 0, ProcessesPrivacyMaxScore);
    }

    private static bool IsPowerSaverPlan(string? powerPlanName)
    {
        if (string.IsNullOrWhiteSpace(powerPlanName))
            return false;

        return powerPlanName.Contains("Power saver", StringComparison.OrdinalIgnoreCase)
            || powerPlanName.Contains("Poupança", StringComparison.OrdinalIgnoreCase)
            || powerPlanName.Contains("Economia", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasGpuStateReading(DiagnosticSnapshot snapshot) =>
        !string.IsNullOrWhiteSpace(snapshot.NvidiaPState) || snapshot.NvidiaTempC.HasValue;

    private static bool DidGpuIdleImprove(DiagnosticSnapshot before, DiagnosticSnapshot after)
    {
        var beforeLevel = ParsePStateLevel(before.NvidiaPState);
        var afterLevel = ParsePStateLevel(after.NvidiaPState);
        if (beforeLevel.HasValue && afterLevel.HasValue && beforeLevel.Value != afterLevel.Value)
            return afterLevel.Value > beforeLevel.Value;

        if (before.NvidiaTempC.HasValue && after.NvidiaTempC.HasValue)
            return after.NvidiaTempC.Value < before.NvidiaTempC.Value;

        return false;
    }

    private static int? ParsePStateLevel(string? pState)
    {
        if (string.IsNullOrWhiteSpace(pState))
            return null;

        var trimmed = pState.Trim();
        if (
            trimmed.Length >= 2
            && (trimmed[0] == 'P' || trimmed[0] == 'p')
            && int.TryParse(
                trimmed.AsSpan(1),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var level
            )
        )
        {
            return level;
        }

        return null;
    }

    private static int GetNatSeverity(NatTopology topology) =>
        topology switch
        {
            NatTopology.DirectPublic => 0,
            NatTopology.CarrierGradeNat => 1,
            NatTopology.DoubleNat => 2,
            NatTopology.DoubleNatAndCgnat => 3,
            _ => 4,
        };

    private static string FormatNatTopology(NatTopology topology) =>
        topology switch
        {
            NatTopology.DirectPublic => "Direto (Público)",
            NatTopology.DoubleNat => "Duplo NAT",
            NatTopology.CarrierGradeNat => "CGNAT",
            NatTopology.DoubleNatAndCgnat => "Duplo NAT + CGNAT",
            _ => "Sem ligação",
        };

    private static string FormatWifiPowerSavingMode(WifiPowerSavingMode mode) =>
        mode switch
        {
            WifiPowerSavingMode.MaximumPerformance => "Desempenho máximo",
            WifiPowerSavingMode.LowPowerSaving => "Poupança baixa",
            WifiPowerSavingMode.MediumPowerSaving => "Poupança média",
            WifiPowerSavingMode.MaximumPowerSaving => "Poupança máxima",
            _ => mode.ToString(),
        };

    private static string FormatGpuState(string? pState, double? tempC)
    {
        var hasState = !string.IsNullOrWhiteSpace(pState);
        if (hasState && tempC.HasValue)
            return string.Create(CultureInfo.InvariantCulture, $"{pState!.Trim()} · {tempC.Value:0.0} °C");
        if (hasState)
            return pState!.Trim();
        if (tempC.HasValue)
            return string.Create(CultureInfo.InvariantCulture, $"{tempC.Value:0.0} °C");
        return "—";
    }

    private static string FormatMs(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:0.0} ms");

    private static string FormatPercent(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:0.0}%");

    private static string FormatMegabytes(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{bytes / OneMibBytes:0.0} MB");

    private static string FormatGigabytes(long bytes) =>
        string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)OneGibBytes:0.00} GB");
}
