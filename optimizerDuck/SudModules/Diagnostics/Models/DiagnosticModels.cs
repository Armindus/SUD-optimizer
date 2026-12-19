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
