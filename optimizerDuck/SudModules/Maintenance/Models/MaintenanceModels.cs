using optimizerDuck.Services.System;

namespace optimizerDuck.SudModules.Maintenance.Models;

/// <summary>Live status of the SUD Ultimate power plan and its persisted undo baseline.</summary>
public sealed record SudPowerPlanStatus(
    Guid? ActiveSchemeId,
    string ActiveSchemeName,
    Guid? SudSchemeId,
    bool IsSudUltimateActive,
    bool HasUndoBaseline,
    Guid? PreviousSchemeId,
    bool IsLaptop,
    uint? PcieAspmAc,
    uint? PcieAspmDc,
    uint? UsbSuspendAc,
    uint? UsbSuspendDc
);

/// <summary>Persisted first-write-wins baseline used to revert SUD Ultimate cleanly.</summary>
public sealed record SudPowerPlanUndoState(
    Guid PreviousActiveSchemeId,
    Guid SudSchemeId,
    bool CreatedBySud,
    DateTimeOffset AppliedAtUtc
);

/// <summary>Outcome of a maintenance action surfaced to the user interface.</summary>
public sealed record MaintenanceActionResult(
    bool Succeeded,
    string Message,
    bool RequiresRestart = false
);

/// <summary>Supported official Windows repair workflows executed by the repair toolbox.</summary>
public enum WindowsRepairOperation
{
    /// <summary>Read-only DISM health check and scan without modifying system files.</summary>
    CheckHealthReadOnly,

    /// <summary>Runs DISM /RestoreHealth followed by SFC /scannow.</summary>
    RestoreSystemImageAndSfc,

    /// <summary>Stops Update services, renames cache folders reversibly, and restarts services.</summary>
    ResetWindowsUpdate,

    /// <summary>Flushes DNS and resets Winsock and TCP/IP stacks.</summary>
    ResetNetworkStack,
}

/// <summary>Metadata describing a Windows repair operation presented to the user.</summary>
public sealed record WindowsRepairToolInfo(
    WindowsRepairOperation Operation,
    string Title,
    string Description,
    string WarningSummary,
    bool IsReadOnly,
    bool RequiresRestart,
    string EstimatedDuration
);

/// <summary>Final outcome and collected output lines for a Windows repair run.</summary>
public sealed record WindowsRepairResult(
    WindowsRepairOperation Operation,
    bool Succeeded,
    bool WasCancelled,
    bool RequiresRestart,
    string Summary,
    IReadOnlyList<string> LogLines
);

/// <summary>Observed state of the Windows Update security-only deferral policy.</summary>
public enum WindowsUpdatePolicyState
{
    /// <summary>None of the managed policy values are present in the Registry.</summary>
    Off,

    /// <summary>At least one managed value exists, but not all 5 match the exact targets.</summary>
    Partial,

    /// <summary>All 5 managed policy values exist and match their exact target DWORD values.</summary>
    Active,
}

/// <summary>Live status of Windows Edition eligibility, policy values, and undo availability.</summary>
public sealed record WindowsUpdatePolicyStatus(
    WindowsEdition Edition,
    string EditionDisplay,
    bool IsEditionSupported,
    string EditionSupportMessage,
    WindowsUpdatePolicyState State,
    bool HasUndoBaseline,
    int? DeferFeatureUpdatesDays,
    int? DeferQualityUpdatesDays,
    bool? NoAutoRebootWithLoggedOnUsers
);

/// <summary>Serialized snapshot of a single Registry value prior to modification.</summary>
public sealed record RegistryValueBackup(
    string RelativeSubKey,
    string ValueName,
    bool Existed,
    string? ValueKind,
    string? SerializedValue
);

/// <summary>Persisted first-write-wins undo state for Windows Update policy changes.</summary>
public sealed record WindowsUpdatePolicyUndoState(
    DateTimeOffset AppliedAtUtc,
    IReadOnlyList<RegistryValueBackup> Backups
);

/// <summary>Curated application entry available for installation through Winget.</summary>
public sealed record WingetCatalogApp(
    string PackageId,
    string DisplayName,
    string Category,
    string Description
);

/// <summary>Available package upgrade parsed from live Winget upgrade output.</summary>
public sealed record WingetUpgradeItem(
    string Name,
    string PackageId,
    string CurrentVersion,
    string AvailableVersion,
    string Source
);

/// <summary>Availability status and detected version of the local Winget CLI.</summary>
public sealed record WingetAvailabilityStatus(
    bool IsAvailable,
    string? Version,
    string Message
);

/// <summary>Final outcome and collected output lines for a Winget install or upgrade run.</summary>
public sealed record WingetOperationResult(
    string PackageId,
    bool Succeeded,
    bool WasCancelled,
    int ExitCode,
    string Summary,
    IReadOnlyList<string> LogLines
);
