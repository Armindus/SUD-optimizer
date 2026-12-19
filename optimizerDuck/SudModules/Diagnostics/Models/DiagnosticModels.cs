using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Diagnostics.Models;

/// <summary>
///     Represents a visual customization app detected on the host that may be impacted by a tweak.
/// </summary>
public sealed record VisualAppMatch(
    string AppName,
    string ProcessName,
    bool IsRunning,
    bool IsInstalled,
    string ImpactSummary
);

/// <summary>
///     Describes a protective confirmation alert shown before applying an optimization that affects
///     detected visual customization apps.
/// </summary>
public sealed record VisualShieldAlert(
    string OptimizationId,
    IReadOnlyList<VisualAppMatch> AffectedApps,
    string WarningTitle,
    string WarningMessage
);

/// <summary>
///     Identifies the Windows mechanism controlled by a CPU hog radar entry.
/// </summary>
public enum CpuHogTargetKind
{
    WindowsService,
    ScheduledTask,
}

/// <summary>
///     Represents a curated background service or scheduled task detected on the host.
/// </summary>
public sealed record CpuHogItem(
    string Id,
    string DisplayName,
    CpuHogTargetKind Kind,
    string TargetName,
    string Category,
    string Reason,
    bool IsActive,
    bool HasUndoBaseline
);

/// <summary>
///     Represents a group of duplicate or conflicting installed applications.
/// </summary>
public sealed record DuplicateAppGroup(
    string FamilyName,
    IReadOnlyList<string> InstalledVersions,
    string Recommendation
);

/// <summary>
///     Outcome of disabling or reverting a CPU hog radar item.
/// </summary>
public sealed record CpuHogActionResult(bool Succeeded, string? ErrorMessage);

/// <summary>
///     Persisted first-write-wins baseline required to revert a disabled CPU hog target.
/// </summary>
public sealed record CpuHogUndoEntry(
    string ItemId,
    CpuHogTargetKind Kind,
    string TargetName,
    string PreviousState
);

/// <summary>
///     Identifies the weighted scoring pillar associated with a diagnostic finding.
/// </summary>
public enum HealthPillar
{
    Gpu,
    Network,
    SystemPower,
    Storage,
    ProcessesPrivacy,
}

/// <summary>
///     Classifies the urgency of a diagnostic health finding.
/// </summary>
public enum FindingSeverity
{
    Info,
    Warning,
    Critical,
}

/// <summary>
///     Traffic-light summary bucket derived from the total 0–100 health score.
/// </summary>
public enum HealthTrafficLight
{
    Green,
    Yellow,
    Red,
}

/// <summary>
///     Identifies the destination page or panel that can remediate a diagnostic finding.
/// </summary>
public enum DiagnosticActionTarget
{
    None,
    NvidiaPage,
    NetworkPage,
    DiskCleanupPage,
    OptimizePage,
    DiagnosticsCpuRadar,
}

/// <summary>
///     Represents a single verifiable issue deducted from the system health score.
/// </summary>
public sealed record HealthFinding(
    string Id,
    HealthPillar Pillar,
    FindingSeverity Severity,
    int PointsDeducted,
    string Title,
    string MeasuredValue,
    string ExpectedBenefit,
    string RecommendedAction,
    DiagnosticActionTarget TargetPage
);

/// <summary>
///     Represents the clamped score earned for one weighted health pillar.
/// </summary>
public sealed record PillarScore(
    HealthPillar Pillar,
    string DisplayName,
    int Score,
    int MaxScore
);

/// <summary>
///     Full 0–100 health evaluation output produced from a diagnostic snapshot.
/// </summary>
public sealed record HealthEvaluation(
    int TotalScore,
    HealthTrafficLight TrafficLight,
    IReadOnlyList<PillarScore> Pillars,
    IReadOnlyList<HealthFinding> Findings
);

/// <summary>
///     Point-in-time read-only capture of hardware, GPU, network, storage, power, and process
///     metrics used for transparent health scoring and Before/After comparisons.
/// </summary>
public sealed record DiagnosticSnapshot(
    DateTimeOffset CapturedAtUtc,
    string MachineName,
    string OsDisplay,
    string CpuName,
    int CpuCoreCount,
    double RamTotalGb,
    string? MotherboardName,
    string PrimaryGpuName,
    bool HasNvidiaGpu,
    ResizableBarStatus NvidiaReBarStatus,
    int? NvidiaBar1MiB,
    string? NvidiaPState,
    double? NvidiaTempC,
    bool? HagsEnabled,
    NatTopology NatTopology,
    double? CurrentDnsAvgMs,
    bool HasWifiAdapter,
    bool IsLikelyUsbWifi,
    bool? UsbSelectiveSuspendEnabled,
    WifiPowerSavingMode? WifiPowerSavingMode,
    bool IsVbsEnabled,
    string? ActivePowerPlanName,
    bool IsDesktop,
    double UptimeDays,
    bool? AutomaticManagedPagefile,
    double? SystemDriveFreePercent,
    double? LowestFixedDriveFreePercent,
    bool HasMechanicalHddWithLowSpace,
    long ShaderCacheTotalBytes,
    IReadOnlyList<VisualAppMatch> VisualApps,
    IReadOnlyList<CpuHogItem> ActiveCpuHogs,
    IReadOnlyList<DuplicateAppGroup> DuplicateApps
);

/// <summary>
///     Represents a single measurable metric change between Before and After snapshots.
/// </summary>
public sealed record MetricDelta(
    string Label,
    string BeforeValue,
    string AfterValue,
    bool Improved
);

/// <summary>
///     Compares baseline and follow-up diagnostic evaluations and concrete metric deltas.
/// </summary>
public sealed record HealthComparisonReport(
    HealthEvaluation BeforeEvaluation,
    HealthEvaluation AfterEvaluation,
    int ScoreDelta,
    IReadOnlyList<MetricDelta> MetricDeltas
);

/// <summary>
///     Persisted maintenance session preserving the initial Before snapshot while allowing
///     subsequent rescans to update After.
/// </summary>
public sealed record DiagnosticSession(
    string SessionId,
    DateTimeOffset StartedAtUtc,
    DiagnosticSnapshot Before,
    DiagnosticSnapshot? After
);
