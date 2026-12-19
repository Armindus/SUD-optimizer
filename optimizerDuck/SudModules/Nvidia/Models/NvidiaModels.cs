namespace optimizerDuck.SudModules.Nvidia.Models;

/// <summary>Availability state of NVIDIA hardware and management tooling on the host.</summary>
public enum NvidiaAvailability
{
    Available,
    NoNvidiaGpu,
    DriverToolsUnavailable,
}

/// <summary>Resizable BAR status derived from BAR1 aperture vs. total VRAM.</summary>
public enum ResizableBarStatus
{
    Unknown,
    Active,
    Inactive,
}

/// <summary>Power management mode exposed through NVIDIA Driver Settings (NVDRS).</summary>
public enum NvDrsPowerMode
{
    Unknown,
    Normal,
    PreferMaxPerformance,
    Adaptive,
}

/// <summary>Shader cache size preset exposed through NVIDIA Driver Settings (NVDRS).</summary>
public enum NvDrsShaderCachePreset
{
    DriverDefault,
    Size10Gb,
    Unlimited,
}

/// <summary>Telemetry snapshot for a single NVIDIA GPU parsed from <c>nvidia-smi -q -x</c>.</summary>
public sealed record NvidiaGpuTelemetry(
    string Name,
    string? DriverVersion,
    string? PState,
    double? TemperatureC,
    int? GraphicsClockMhz,
    int? MemoryClockMhz,
    int? VramTotalMiB,
    int? VramUsedMiB,
    int? Bar1TotalMiB,
    int? Bar1UsedMiB,
    int? PcieCurrentGen,
    int? PcieMaxGen,
    int? PcieCurrentWidth,
    int? PcieMaxWidth,
    double? PowerDrawWatts,
    double? PowerLimitWatts,
    ResizableBarStatus ResizableBar
);

/// <summary>Aggregated NVIDIA real-time diagnostic snapshot for the current host.</summary>
public sealed record NvidiaDiagnosticSnapshot(
    NvidiaAvailability Availability,
    IReadOnlyList<NvidiaGpuTelemetry> Gpus,
    bool? HagsEnabled,
    string? MotherboardName,
    string? MotherboardHint,
    string? DiagnosticNote
);
