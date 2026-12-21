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
