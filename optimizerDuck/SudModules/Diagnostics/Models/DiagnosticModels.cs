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
