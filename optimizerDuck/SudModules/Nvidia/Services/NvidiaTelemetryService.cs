using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>
/// Captures real-time NVIDIA GPU telemetry from <c>nvidia-smi -q -x</c>, HAGS registry state,
/// Resizable BAR status, and motherboard-specific diagnostic guidance.
/// </summary>
public sealed class NvidiaTelemetryService
{
    private const string GraphicsDriversSubKey =
        @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string HagsValueName = "HwSchMode";
    private static readonly TimeSpan SmiTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<CancellationToken, Task<string?>> _runNvidiaSmiXml;
    private readonly Func<string, string, object?> _readRegistryValue;

    /// <summary>Initializes a new instance of the <see cref="NvidiaTelemetryService"/> class.</summary>
    public NvidiaTelemetryService()
        : this(null, null) { }

    internal NvidiaTelemetryService(
        Func<CancellationToken, Task<string?>>? runNvidiaSmiXml = null,
        Func<string, string, object?>? readRegistryValue = null
    )
    {
        _runNvidiaSmiXml = runNvidiaSmiXml ?? RunNvidiaSmiXmlAsync;
        _readRegistryValue = readRegistryValue ?? ReadLocalMachineRegistryValue;
    }

    /// <summary>
    /// Parses <c>nvidia-smi -q -x</c> XML output into structured GPU telemetry records.
    /// </summary>
    /// <param name="xml">The raw XML output from <c>nvidia-smi -q -x</c>.</param>
    /// <returns>A read-only list of parsed GPU telemetry entries, or an empty list if invalid.</returns>
    public static IReadOnlyList<NvidiaGpuTelemetry> ParseNvidiaSmiXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return [];

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
            };
            using var stringReader = new StringReader(xml);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            document = XDocument.Load(xmlReader);
        }
        catch (XmlException)
        {
            return [];
        }

        var root = document.Root;
        if (root is null)
            return [];

        var rootDriverVersion =
            ReadOptionalString(root.Element("kmd_version"))
            ?? ReadOptionalString(root.Element("driver_version"));

        var gpus = new List<NvidiaGpuTelemetry>();
        foreach (var gpu in root.Elements("gpu"))
        {
            var name = ReadOptionalString(gpu.Element("product_name")) ?? "NVIDIA GPU";
            var driverVersion =
                ReadOptionalString(gpu.Element("kmd_version"))
                ?? ReadOptionalString(gpu.Element("driver_version"))
                ?? rootDriverVersion;
            var pstate = ReadOptionalString(gpu.Element("performance_state"));

            var temperatureC = ParseLeadingDouble(
                gpu.Element("temperature")?.Element("gpu_temp")?.Value
            );

            var clocks = gpu.Element("clocks");
            var graphicsClockMhz = ParseLeadingInt(clocks?.Element("graphics_clock")?.Value);
            var memoryClockMhz = ParseLeadingInt(clocks?.Element("mem_clock")?.Value);

            var fbMemory = gpu.Element("fb_memory_usage");
            var vramTotalMiB = ParseLeadingInt(fbMemory?.Element("total")?.Value);
            var vramUsedMiB = ParseLeadingInt(fbMemory?.Element("used")?.Value);

            var bar1Memory = gpu.Element("bar1_memory_usage");
            var bar1TotalMiB = ParseLeadingInt(bar1Memory?.Element("total")?.Value);
            var bar1UsedMiB = ParseLeadingInt(bar1Memory?.Element("used")?.Value);

            var linkInfo = gpu.Element("pci")?.Element("pci_gpu_link_info");
            var pcieGen = linkInfo?.Element("pcie_gen");
            var linkWidths = linkInfo?.Element("link_widths");

            var pcieCurrentGen = ParseLeadingInt(pcieGen?.Element("current_link_gen")?.Value);
            var pcieMaxGen = ParseLeadingInt(pcieGen?.Element("max_link_gen")?.Value);
            var pcieCurrentWidth = ParseLeadingInt(
                linkWidths?.Element("current_link_width")?.Value
            );
            var pcieMaxWidth = ParseLeadingInt(linkWidths?.Element("max_link_width")?.Value);

            var (powerDrawWatts, powerLimitWatts) = ParsePowerReadings(gpu);
            var rebar = EvaluateResizableBar(bar1TotalMiB, vramTotalMiB);

            gpus.Add(
                new NvidiaGpuTelemetry(
                    Name: name,
                    DriverVersion: driverVersion,
                    PState: pstate,
                    TemperatureC: temperatureC,
                    GraphicsClockMhz: graphicsClockMhz,
                    MemoryClockMhz: memoryClockMhz,
                    VramTotalMiB: vramTotalMiB,
                    VramUsedMiB: vramUsedMiB,
                    Bar1TotalMiB: bar1TotalMiB,
                    Bar1UsedMiB: bar1UsedMiB,
                    PcieCurrentGen: pcieCurrentGen,
                    PcieMaxGen: pcieMaxGen,
                    PcieCurrentWidth: pcieCurrentWidth,
                    PcieMaxWidth: pcieMaxWidth,
                    PowerDrawWatts: powerDrawWatts,
                    PowerLimitWatts: powerLimitWatts,
                    ResizableBar: rebar
                )
            );
        }

        return gpus;
    }

    /// <summary>
    /// Evaluates whether Resizable BAR is active by comparing BAR1 aperture size to total VRAM.
    /// </summary>
    /// <param name="bar1TotalMiB">Total BAR1 aperture size in MiB.</param>
    /// <param name="vramTotalMiB">Total GPU framebuffer VRAM in MiB.</param>
    /// <returns>The inferred <see cref="ResizableBarStatus"/>.</returns>
    public static ResizableBarStatus EvaluateResizableBar(int? bar1TotalMiB, int? vramTotalMiB)
    {
        if (bar1TotalMiB is null)
            return ResizableBarStatus.Unknown;

        if (
            bar1TotalMiB >= 1024
            || (bar1TotalMiB > 0 && vramTotalMiB > 0 && bar1TotalMiB >= vramTotalMiB / 2)
        )
            return ResizableBarStatus.Active;

        return ResizableBarStatus.Inactive;
    }

    /// <summary>
    /// Reads Hardware-Accelerated GPU Scheduling (HAGS) state from the Windows GraphicsDrivers key.
    /// </summary>
    /// <param name="readRegistryValue">A callback that reads a value from HKLM by subkey and value name.</param>
    /// <returns><see langword="true"/> if HAGS is enabled; <see langword="false"/> if disabled; otherwise <see langword="null"/>.</returns>
    public static bool? ReadHagsEnabled(Func<string, string, object?> readRegistryValue)
    {
        ArgumentNullException.ThrowIfNull(readRegistryValue);

        var raw = readRegistryValue(GraphicsDriversSubKey, HagsValueName);
        int? numeric = raw switch
        {
            int i => i,
            uint u when u <= int.MaxValue => (int)u,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                => parsed,
            _ => null,
        };

        return numeric switch
        {
            2 => true,
            1 => false,
            _ => null,
        };
    }

    /// <summary>
    /// Builds an actionable motherboard and power-state diagnostic hint when an issue is detected.
    /// </summary>
    /// <param name="motherboardName">The detected motherboard model string.</param>
    /// <param name="rebarStatus">The evaluated Resizable BAR status.</param>
    /// <param name="pstate">The GPU performance state (e.g. <c>P0</c>, <c>P8</c>).</param>
    /// <param name="temperatureC">The current GPU temperature in Celsius.</param>
    /// <returns>A diagnostic hint string, or <see langword="null"/> when no warning applies.</returns>
    public static string? BuildMotherboardHint(
        string? motherboardName,
        ResizableBarStatus rebarStatus,
        string? pstate,
        double? temperatureC
    )
    {
        if (rebarStatus == ResizableBarStatus.Inactive)
        {
            if (IsKnownSrIovConflictBoard(motherboardName))
            {
                return "Placa ASUS/Intel série 400-500 detetada com Resizable BAR inativo: na BIOS, verifique conflitos com SR-IOV Support (desative SR-IOV se necessário) e ative Above 4G Decoding + Re-Size BAR Support.";
            }

            return "Resizable BAR está inativo. Na BIOS da motherboard, ative Above 4G Decoding e Resizable BAR (Re-Size BAR Support) para habilitar o acesso completo à VRAM.";
        }

        if (
            rebarStatus == ResizableBarStatus.Active
            && string.Equals(pstate, "P0", StringComparison.OrdinalIgnoreCase)
            && temperatureC >= 50.0
        )
        {
            return "A GPU está presa em P0 em idle com temperatura elevada: mantenha o modo de energia global em Normal e configure Prefer Maximum Performance apenas em perfis individuais por jogo.";
        }

        return null;
    }

    /// <summary>
    /// Captures a full real-time NVIDIA diagnostic snapshot without throwing on missing hardware or tools.
    /// </summary>
    /// <param name="systemInfo">Optional pre-scanned system hardware snapshot.</param>
    /// <param name="cancellationToken">A token to cancel the capture operation.</param>
    /// <returns>The captured <see cref="NvidiaDiagnosticSnapshot"/>.</returns>
    public async Task<NvidiaDiagnosticSnapshot> CaptureSnapshotAsync(
        SystemInfo? systemInfo,
        CancellationToken cancellationToken = default
    )
    {
        var motherboardName = systemInfo?.Firmware?.Motherboard;

        if (
            systemInfo is { IsUnknown: false }
            && systemInfo.Gpus.Count > 0
            && !systemInfo.Gpus.Any(gpu => gpu.Vendor == GpuVendor.Nvidia)
        )
        {
            return new NvidiaDiagnosticSnapshot(
                Availability: NvidiaAvailability.NoNvidiaGpu,
                Gpus: [],
                HagsEnabled: null,
                MotherboardName: motherboardName,
                MotherboardHint: null,
                DiagnosticNote: "Nenhuma GPU NVIDIA detetada neste sistema."
            );
        }

        var hagsEnabled = ReadHagsEnabled(_readRegistryValue);
        var xml = await _runNvidiaSmiXml(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return new NvidiaDiagnosticSnapshot(
                Availability: NvidiaAvailability.DriverToolsUnavailable,
                Gpus: [],
                HagsEnabled: hagsEnabled,
                MotherboardName: motherboardName,
                MotherboardHint: null,
                DiagnosticNote: "nvidia-smi.exe não encontrado ou sem resposta."
            );
        }

        var gpus = ParseNvidiaSmiXml(xml);
        if (gpus.Count == 0)
        {
            return new NvidiaDiagnosticSnapshot(
                Availability: NvidiaAvailability.DriverToolsUnavailable,
                Gpus: [],
                HagsEnabled: hagsEnabled,
                MotherboardName: motherboardName,
                MotherboardHint: null,
                DiagnosticNote: "Não foi possível interpretar a saída XML do nvidia-smi."
            );
        }

        var primaryGpu = gpus[0];
        var hint = BuildMotherboardHint(
            motherboardName,
            primaryGpu.ResizableBar,
            primaryGpu.PState,
            primaryGpu.TemperatureC
        );

        return new NvidiaDiagnosticSnapshot(
            Availability: NvidiaAvailability.Available,
            Gpus: gpus,
            HagsEnabled: hagsEnabled,
            MotherboardName: motherboardName,
            MotherboardHint: hint,
            DiagnosticNote: null
        );
    }

    private static (double? PowerDrawWatts, double? PowerLimitWatts) ParsePowerReadings(
        XElement gpu
    )
    {
        var gpuPower = gpu.Element("gpu_power_readings");
        var legacyPower = gpu.Element("power_readings");

        var powerDraw =
            ParseFirstDouble(
                gpuPower,
                "power_draw",
                "instant_power_draw",
                "average_power_draw"
            )
            ?? ParseFirstDouble(
                legacyPower,
                "power_draw",
                "instant_power_draw",
                "average_power_draw"
            );

        var powerLimit =
            ParseFirstDouble(
                gpuPower,
                "current_power_limit",
                "default_power_limit",
                "power_limit"
            )
            ?? ParseFirstDouble(
                legacyPower,
                "power_limit",
                "current_power_limit",
                "default_power_limit"
            );

        return (powerDraw, powerLimit);
    }

    private static double? ParseFirstDouble(XElement? container, params string[] elementNames)
    {
        if (container is null)
            return null;

        foreach (var name in elementNames)
        {
            var parsed = ParseLeadingDouble(container.Element(name)?.Value);
            if (parsed is not null)
                return parsed;
        }

        return null;
    }

    private static bool IsKnownSrIovConflictBoard(string? motherboardName)
    {
        if (string.IsNullOrWhiteSpace(motherboardName))
            return false;

        return motherboardName.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
            || motherboardName.Contains("H410", StringComparison.OrdinalIgnoreCase)
            || motherboardName.Contains("B460", StringComparison.OrdinalIgnoreCase)
            || motherboardName.Contains("H510", StringComparison.OrdinalIgnoreCase)
            || motherboardName.Contains("B560", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadOptionalString(XElement? element)
    {
        var raw = element?.Value;
        if (IsUnavailableValue(raw))
            return null;

        return raw!.Trim();
    }

    private static int? ParseLeadingInt(string? raw)
    {
        if (IsUnavailableValue(raw))
            return null;

        var token = ExtractLeadingNumberToken(raw!, allowDecimal: false);
        if (token.IsEmpty)
            return null;

        return int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }

    private static double? ParseLeadingDouble(string? raw)
    {
        if (IsUnavailableValue(raw))
            return null;

        var token = ExtractLeadingNumberToken(raw!, allowDecimal: true);
        if (token.IsEmpty)
            return null;

        return double.TryParse(
            token,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var val
        )
            ? val
            : null;
    }

    private static bool IsUnavailableValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw.AsSpan().Trim();
        return trimmed.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("[N/A]", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("[Not Supported]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Requested functionality", StringComparison.OrdinalIgnoreCase)
            || (trimmed.StartsWith('[') && trimmed.EndsWith(']'));
    }

    private static ReadOnlySpan<char> ExtractLeadingNumberToken(string raw, bool allowDecimal)
    {
        var span = raw.AsSpan().Trim();
        if (span.IsEmpty)
            return ReadOnlySpan<char>.Empty;

        var end = 0;
        if (span[0] is '+' or '-')
            end = 1;

        var hasDigit = false;
        var hasDot = false;
        while (end < span.Length)
        {
            var ch = span[end];
            if (char.IsAsciiDigit(ch))
            {
                hasDigit = true;
                end++;
            }
            else if (allowDecimal && ch == '.' && !hasDot)
            {
                hasDot = true;
                end++;
            }
            else
            {
                break;
            }
        }

        return hasDigit ? span[..end] : ReadOnlySpan<char>.Empty;
    }

    private static object? ReadLocalMachineRegistryValue(string subKeyPath, string valueName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
            return key?.GetValue(valueName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return null;
        }
    }

    private static async Task<string?> RunNvidiaSmiXmlAsync(CancellationToken cancellationToken)
    {
        var smiPath = FindNvidiaSmiPath();
        if (smiPath is null)
            return null;

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = smiPath,
                    Arguments = "-q -x",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                },
            };

            if (!process.Start())
                return null;

            Task<string>? stdoutTask = null;
            Task<string>? stderrTask = null;

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken
                );
                timeoutCts.CancelAfter(SmiTimeout);

                stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                _ = await stderrTask.ConfigureAwait(false);
                return process.ExitCode == 0 ? stdout : null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKillProcess(process);
                await ObserveStreamReadsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                return null;
            }
            catch (OperationCanceledException)
            {
                TryKillProcess(process);
                await ObserveStreamReadsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
                when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                TryKillProcess(process);
                await ObserveStreamReadsAsync(stdoutTask, stderrTask).ConfigureAwait(false);
                return null;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private static async Task ObserveStreamReadsAsync(Task? stdoutTask, Task? stderrTask)
    {
        if (stdoutTask is not null)
            await stdoutTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (stderrTask is not null)
            await stderrTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static string? FindNvidiaSmiPath()
    {
        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!string.IsNullOrWhiteSpace(systemDir))
        {
            var system32Path = Path.Combine(systemDir, "nvidia-smi.exe");
            if (File.Exists(system32Path))
                return system32Path;
        }

        var programFilesDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFilesDir))
        {
            var nvsmiPath = Path.Combine(
                programFilesDir,
                "NVIDIA Corporation",
                "NVSMI",
                "nvidia-smi.exe"
            );
            if (File.Exists(nvsmiPath))
                return nvsmiPath;
        }

        return null;
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Best-effort cleanup after timeout or cancellation.
        }
    }
}
