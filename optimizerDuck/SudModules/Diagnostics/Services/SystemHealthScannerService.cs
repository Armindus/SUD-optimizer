using System.Runtime.InteropServices;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;
using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Orchestrates read-only host probes in parallel to produce a unified
///     <see cref="DiagnosticSnapshot"/> with per-probe error isolation.
/// </summary>
public sealed class SystemHealthScannerService
{
    private const double LowHddFreeSpaceThresholdPercent = 25.0;

    private readonly SystemInfoService _systemInfoService;
    private readonly NvidiaTelemetryService _nvidiaTelemetryService;
    private readonly WifiDiagnosticsService _wifiDiagnosticsService;
    private readonly DoubleNatAnalyzer _doubleNatAnalyzer;
    private readonly DnsBenchmarkService _dnsBenchmarkService;
    private readonly NvidiaShaderCacheService _nvidiaShaderCacheService;
    private readonly VisualAppShieldService _visualAppShieldService;
    private readonly CpuHogRadarService _cpuHogRadarService;

    /// <summary>
    ///     Initializes a new instance using the registered hardware, network, NVIDIA, and
    ///     diagnostic singleton services.
    /// </summary>
    public SystemHealthScannerService(
        SystemInfoService systemInfoService,
        NvidiaTelemetryService nvidiaTelemetryService,
        WifiDiagnosticsService wifiDiagnosticsService,
        DoubleNatAnalyzer doubleNatAnalyzer,
        DnsBenchmarkService dnsBenchmarkService,
        NvidiaShaderCacheService nvidiaShaderCacheService,
        VisualAppShieldService visualAppShieldService,
        CpuHogRadarService cpuHogRadarService
    )
    {
        ArgumentNullException.ThrowIfNull(systemInfoService);
        ArgumentNullException.ThrowIfNull(nvidiaTelemetryService);
        ArgumentNullException.ThrowIfNull(wifiDiagnosticsService);
        ArgumentNullException.ThrowIfNull(doubleNatAnalyzer);
        ArgumentNullException.ThrowIfNull(dnsBenchmarkService);
        ArgumentNullException.ThrowIfNull(nvidiaShaderCacheService);
        ArgumentNullException.ThrowIfNull(visualAppShieldService);
        ArgumentNullException.ThrowIfNull(cpuHogRadarService);

        _systemInfoService = systemInfoService;
        _nvidiaTelemetryService = nvidiaTelemetryService;
        _wifiDiagnosticsService = wifiDiagnosticsService;
        _doubleNatAnalyzer = doubleNatAnalyzer;
        _dnsBenchmarkService = dnsBenchmarkService;
        _nvidiaShaderCacheService = nvidiaShaderCacheService;
        _visualAppShieldService = visualAppShieldService;
        _cpuHogRadarService = cpuHogRadarService;
    }

    /// <summary>
    ///     Runs all read-only diagnostic probes in parallel and returns a consolidated snapshot.
    ///     Individual probe failures degrade to unknown/default values without aborting the scan.
    /// </summary>
    public async Task<DiagnosticSnapshot> RunAutoScanAsync(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var systemInfoTask = ProbeSystemInfoAsync(cancellationToken);
        var nvidiaTask = ProbeNvidiaAfterSystemInfoAsync(systemInfoTask, cancellationToken);
        var wifiTask = ProbeWifiAsync(cancellationToken);
        var natTopologyTask = ProbeNatTopologyAsync(cancellationToken);
        var dnsLatencyTask = ProbeCurrentDnsLatencyAsync(cancellationToken);
        var shaderCacheBytesTask = ProbeShaderCacheBytesAsync(cancellationToken);
        var visualAppsTask = ProbeVisualAppsAsync(cancellationToken);
        var activeCpuHogsTask = ProbeActiveCpuHogsAsync(cancellationToken);
        var duplicateAppsTask = ProbeDuplicateAppsAsync(cancellationToken);
        var automaticPagefileTask = ProbeAutomaticManagedPagefileAsync(cancellationToken);

        await Task.WhenAll(
                systemInfoTask,
                nvidiaTask,
                wifiTask,
                natTopologyTask,
                dnsLatencyTask,
                shaderCacheBytesTask,
                visualAppsTask,
                activeCpuHogsTask,
                duplicateAppsTask,
                automaticPagefileTask
            )
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var systemInfo = await systemInfoTask.ConfigureAwait(false);
        var nvidiaSnapshot = await nvidiaTask.ConfigureAwait(false);
        var wifiStatus = await wifiTask.ConfigureAwait(false);
        var natTopology = await natTopologyTask.ConfigureAwait(false);
        var dnsAvgMs = await dnsLatencyTask.ConfigureAwait(false);
        var shaderCacheBytes = await shaderCacheBytesTask.ConfigureAwait(false);
        var visualApps = await visualAppsTask.ConfigureAwait(false);
        var activeCpuHogs = await activeCpuHogsTask.ConfigureAwait(false);
        var duplicateApps = await duplicateAppsTask.ConfigureAwait(false);
        var automaticManagedPagefile = await automaticPagefileTask.ConfigureAwait(false);

        var primaryNvidiaGpu =
            nvidiaSnapshot.Gpus.Count > 0 ? nvidiaSnapshot.Gpus[0] : null;
        var hasNvidiaGpu =
            nvidiaSnapshot.Availability == NvidiaAvailability.Available
            || systemInfo.Gpus.Any(g => g.Vendor == GpuVendor.Nvidia);

        var (systemDriveFreePercent, lowestFixedDriveFreePercent, hasMechanicalHddWithLowSpace) =
            AnalyzeStorage(systemInfo.Storage);

        return new DiagnosticSnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            MachineName: Environment.MachineName,
            OsDisplay: FormatOsDisplay(systemInfo.Windows),
            CpuName: systemInfo.Cpu.Name ?? "Desconhecido",
            CpuCoreCount: systemInfo.Cpu.CoreCount,
            RamTotalGb: Math.Round(systemInfo.Memory.TotalGB, 1),
            MotherboardName: systemInfo.Firmware.Motherboard,
            PrimaryGpuName: primaryNvidiaGpu?.Name
                ?? systemInfo.PrimaryGpu?.Name
                ?? "Desconhecida",
            HasNvidiaGpu: hasNvidiaGpu,
            NvidiaReBarStatus: primaryNvidiaGpu?.ResizableBar ?? ResizableBarStatus.Unknown,
            NvidiaBar1MiB: primaryNvidiaGpu?.Bar1TotalMiB,
            NvidiaPState: primaryNvidiaGpu?.PState,
            NvidiaTempC: primaryNvidiaGpu?.TemperatureC,
            HagsEnabled: hasNvidiaGpu ? nvidiaSnapshot.HagsEnabled : null,
            NatTopology: natTopology,
            CurrentDnsAvgMs: dnsAvgMs,
            HasWifiAdapter: wifiStatus.HasWifiAdapter,
            IsLikelyUsbWifi: wifiStatus.IsLikelyUsbAdapter,
            UsbSelectiveSuspendEnabled: wifiStatus.UsbSelectiveSuspendEnabled,
            WifiPowerSavingMode: wifiStatus.WifiPowerSavingMode,
            IsVbsEnabled: systemInfo.Security.VirtualizationBasedSecurity == VbsState.Enabled
                || systemInfo.Security.MemoryIntegrity == VbsState.Enabled,
            ActivePowerPlanName: systemInfo.Power.SchemeName,
            IsDesktop: systemInfo.Windows.DeviceKind == DeviceKind.Desktop,
            UptimeDays: Math.Round(systemInfo.Runtime.Uptime.TotalDays, 2),
            AutomaticManagedPagefile: automaticManagedPagefile,
            SystemDriveFreePercent: systemDriveFreePercent,
            LowestFixedDriveFreePercent: lowestFixedDriveFreePercent,
            HasMechanicalHddWithLowSpace: hasMechanicalHddWithLowSpace,
            ShaderCacheTotalBytes: shaderCacheBytes,
            VisualApps: visualApps,
            ActiveCpuHogs: activeCpuHogs,
            DuplicateApps: duplicateApps
        );
    }

    private async Task<SystemInfo> ProbeSystemInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _systemInfoService.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return _systemInfoService.Snapshot;
        }
    }

    private async Task<NvidiaDiagnosticSnapshot> ProbeNvidiaAfterSystemInfoAsync(
        Task<SystemInfo> systemInfoTask,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var systemInfo = await systemInfoTask.ConfigureAwait(false);
            return await _nvidiaTelemetryService
                .CaptureSnapshotAsync(systemInfo, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new NvidiaDiagnosticSnapshot(
                NvidiaAvailability.DriverToolsUnavailable,
                [],
                null,
                null,
                null,
                null
            );
        }
    }

    private async Task<WifiStatus> ProbeWifiAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _wifiDiagnosticsService
                .GetCurrentStatusAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new WifiStatus(
                HasWifiAdapter: false,
                IsConnected: false,
                InterfaceName: null,
                AdapterDescription: null,
                Ssid: null,
                Band: null,
                Channel: null,
                ReceiveMbps: null,
                TransmitMbps: null,
                SignalPercent: null,
                RssiDbm: null,
                IsLikelyUsbAdapter: false,
                UsbSelectiveSuspendEnabled: null,
                WifiPowerSavingMode: null
            );
        }
    }

    private async Task<NatTopology> ProbeNatTopologyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var hops = await _doubleNatAnalyzer
                .TraceAsync("1.1.1.1", maxHops: 4, timeoutMs: 1200, cancellationToken)
                .ConfigureAwait(false);
            return DoubleNatAnalyzer.Analyze(hops).Topology;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return NatTopology.Disconnected;
        }
    }

    private async Task<double?> ProbeCurrentDnsLatencyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var (_, servers) = await Task.Run(
                    DnsBenchmarkService.GetActiveIpv4Dns,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (servers.Count == 0)
                return null;

            var results = await _dnsBenchmarkService
                .RunBenchmarkAsync([("Atual", servers[0])], cancellationToken)
                .ConfigureAwait(false);
            return results.FirstOrDefault(r => r.Succeeded)?.AverageMs;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<long> ProbeShaderCacheBytesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var targets = NvidiaShaderCacheService.GetDefaultTargetDescriptors();
            var scanned = await _nvidiaShaderCacheService
                .ScanTargetsAsync(targets, cancellationToken)
                .ConfigureAwait(false);
            return scanned.Sum(t => t.SizeBytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return 0L;
        }
    }

    private async Task<IReadOnlyList<VisualAppMatch>> ProbeVisualAppsAsync(
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await Task.Run(_visualAppShieldService.DetectProtectedApps, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<CpuHogItem>> ProbeActiveCpuHogsAsync(
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await Task.Run(
                    () => _cpuHogRadarService.ScanCpuHogs().Where(h => h.IsActive).ToList(),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<DuplicateAppGroup>> ProbeDuplicateAppsAsync(
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await Task.Run(
                    () => _cpuHogRadarService.DetectDuplicateApps(),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private static async Task<bool?> ProbeAutomaticManagedPagefileAsync(
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await Task.Run(
                    static () =>
                        WmiHelper.QueryFirst(
                            "SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem",
                            static mo => WmiHelper.GetBool(mo, "AutomaticManagedPagefile")
                        ),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    internal static (
        double? SystemDriveFreePercent,
        double? LowestFixedDriveFreePercent,
        bool HasMechanicalHddWithLowSpace
    ) AnalyzeStorage(StorageInfo storage)
    {
        double? systemFree = null;
        double? lowestFree = null;
        var hasLowSpaceHdd = false;

        foreach (var volume in storage.Volumes)
        {
            if (
                volume.IsRemovable
                || volume.TotalBytes <= 0
                || IsOpticalFileSystem(volume.FileSystem)
            )
                continue;

            var freePercent = Math.Round(volume.FreeBytes * 100.0 / volume.TotalBytes, 1);

            if (volume.IsSystemDrive)
                systemFree = freePercent;

            if (lowestFree is null || freePercent < lowestFree.Value)
                lowestFree = freePercent;

            if (
                volume.MediaType == StorageMediaType.Hdd
                && freePercent < LowHddFreeSpaceThresholdPercent
            )
            {
                hasLowSpaceHdd = true;
            }
        }

        return (systemFree, lowestFree, hasLowSpaceHdd);
    }

    private static bool IsOpticalFileSystem(string? fileSystem)
    {
        if (string.IsNullOrWhiteSpace(fileSystem))
            return false;

        var trimmed = fileSystem.Trim();
        return string.Equals(trimmed, "CDFS", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "UDF", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatOsDisplay(WindowsInfo windows)
    {
        if (windows.BuildNumber is not { } build)
            return RuntimeInformation.OSDescription;

        var family =
            windows.IsWindows11 ? "Windows 11"
            : windows.IsWindows10 ? "Windows 10"
            : "Windows";
        var edition = string.IsNullOrWhiteSpace(windows.EditionId)
            ? string.Empty
            : $" {windows.EditionId}";
        var version = string.IsNullOrWhiteSpace(windows.DisplayVersion)
            ? string.Empty
            : $" {windows.DisplayVersion}";
        return $"{family}{edition}{version} (Build {build})";
    }
}
