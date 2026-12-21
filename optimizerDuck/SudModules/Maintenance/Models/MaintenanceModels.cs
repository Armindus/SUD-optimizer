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
