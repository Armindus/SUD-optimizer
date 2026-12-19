using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed partial class WifiDiagnosticsService
{
    private const string UsbSubgroupGuid = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspendGuid = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
    private const string WirelessSubgroupGuid = "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1";
    private const string WirelessPowerSavingGuid = "12bbebe6-58d6-4636-95bb-3217ef867c1a";

    static WifiDiagnosticsService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static WifiStatus ParseNetshInterfaces(
        string? output,
        bool? usbSelectiveSuspendEnabled = null,
        WifiPowerSavingMode? wifiPowerSavingMode = null
    )
    {
        if (string.IsNullOrWhiteSpace(output))
            return EmptyWifiStatus(usbSelectiveSuspendEnabled, wifiPowerSavingMode);

        var parsedInterfaces = new List<WifiStatus>();
        string? name = null;
        string? description = null;
        string? state = null;
        string? ssid = null;
        string? band = null;
        int? channel = null;
        double? rxMbps = null;
        double? txMbps = null;
        int? signal = null;
        int? rssi = null;

        void FlushCurrent()
        {
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(description))
                return;

            var isConnected =
                !string.IsNullOrWhiteSpace(state)
                && (
                    state.Equals("connected", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("conectado", StringComparison.OrdinalIgnoreCase)
                    || state.Equals("ligado", StringComparison.OrdinalIgnoreCase)
                );

            var isLikelyUsb =
                !string.IsNullOrWhiteSpace(description)
                && description.Contains("USB", StringComparison.OrdinalIgnoreCase);

            parsedInterfaces.Add(
                new WifiStatus(
                    HasWifiAdapter: true,
                    IsConnected: isConnected,
                    InterfaceName: name,
                    AdapterDescription: description,
                    Ssid: ssid,
                    Band: band,
                    Channel: channel,
                    ReceiveMbps: rxMbps,
                    TransmitMbps: txMbps,
                    SignalPercent: signal,
                    RssiDbm: rssi,
                    IsLikelyUsbAdapter: isLikelyUsb,
                    UsbSelectiveSuspendEnabled: usbSelectiveSuspendEnabled,
                    WifiPowerSavingMode: wifiPowerSavingMode
                )
            );
        }

        foreach (var rawLine in output.Split('\n'))
        {
            var colonIdx = rawLine.IndexOf(':');
            if (colonIdx <= 0)
                continue;

            var key = rawLine[..colonIdx].Trim();
            var value = rawLine[(colonIdx + 1)..].Trim();

            if (MatchesAny(key, "Name", "Nome"))
            {
                if (name is not null)
                {
                    FlushCurrent();
                    description = null;
                    state = null;
                    ssid = null;
                    band = null;
                    channel = null;
                    rxMbps = null;
                    txMbps = null;
                    signal = null;
                    rssi = null;
                }

                name = value;
            }
            else if (key.StartsWith("Descri", StringComparison.OrdinalIgnoreCase))
            {
                description = value;
            }
            else if (MatchesAny(key, "State", "Estado"))
            {
                state = value;
            }
            else if (key.Equals("SSID", StringComparison.OrdinalIgnoreCase))
            {
                ssid = value;
            }
            else if (MatchesAny(key, "Band", "Banda"))
            {
                band = value;
            }
            else if (MatchesAny(key, "Channel", "Canal"))
            {
                channel = TryParseInt(value);
            }
            else if (
                key.StartsWith("Receive rate", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("Taxa de rece", StringComparison.OrdinalIgnoreCase)
            )
            {
                rxMbps = TryParseDouble(value);
            }
            else if (
                key.StartsWith("Transmit rate", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("Taxa de trans", StringComparison.OrdinalIgnoreCase)
            )
            {
                txMbps = TryParseDouble(value);
            }
            else if (MatchesAny(key, "Signal", "Sinal"))
            {
                signal = TryParseInt(value.TrimEnd('%', ' '));
            }
            else if (key.Equals("Rssi", StringComparison.OrdinalIgnoreCase))
            {
                rssi = TryParseInt(value);
            }
        }

        FlushCurrent();

        if (parsedInterfaces.Count == 0)
            return EmptyWifiStatus(usbSelectiveSuspendEnabled, wifiPowerSavingMode);

        return parsedInterfaces.FirstOrDefault(i => i.IsConnected) ?? parsedInterfaces[0];
    }

    public static int? ParsePowerSettingHexIndex(string? powercfgOutput)
    {
        if (string.IsNullOrWhiteSpace(powercfgOutput))
            return null;

        // Locale-independent: in `powercfg /q`, only the Current AC and Current DC index lines use
        // hexadecimal `0x...` values (Possible Setting Index uses decimal 000/001), and AC always
        // appears first across EN, PT-PT, PT-BR, and all other Windows locales.
        var match = HexSettingIndexRegex().Match(powercfgOutput);
        if (!match.Success)
            return null;

        if (
            !int.TryParse(
                match.Groups[1].Value,
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var val
            )
        )
        {
            return null;
        }

        return val;
    }

    public static bool? ParseUsbSuspendActive(string? powercfgOutput) =>
        ParsePowerSettingHexIndex(powercfgOutput) is { } val ? val != 0 : null;

    public static WifiPowerSavingMode? ParseWifiPowerSavingMode(string? powercfgOutput) =>
        ParsePowerSettingHexIndex(powercfgOutput) is >= 0 and <= 3 and var val
            ? (WifiPowerSavingMode)val
            : null;

    public async Task<WifiStatus> GetCurrentStatusAsync(
        CancellationToken cancellationToken = default
    )
    {
        var netshTask = RunProcessCaptureAsync("netsh.exe", "wlan show interfaces", cancellationToken);
        var usbPowerTask = RunProcessCaptureAsync(
            "powercfg.exe",
            $"/q SCHEME_CURRENT {UsbSubgroupGuid} {UsbSelectiveSuspendGuid}",
            cancellationToken
        );
        var wifiPowerTask = RunProcessCaptureAsync(
            "powercfg.exe",
            $"/q SCHEME_CURRENT {WirelessSubgroupGuid} {WirelessPowerSavingGuid}",
            cancellationToken
        );

        await Task.WhenAll(netshTask, usbPowerTask, wifiPowerTask).ConfigureAwait(false);

        var (_, netshOut, _) = await netshTask.ConfigureAwait(false);
        var (_, usbOut, _) = await usbPowerTask.ConfigureAwait(false);
        var (_, wifiOut, _) = await wifiPowerTask.ConfigureAwait(false);

        var usbSuspend = ParseUsbSuspendActive(usbOut);
        var wifiPowerMode = ParseWifiPowerSavingMode(wifiOut);
        return ParseNetshInterfaces(netshOut, usbSuspend, wifiPowerMode);
    }

    public async Task<bool> SetUsbSelectiveSuspendAsync(
        bool enabled,
        CancellationToken cancellationToken = default
    ) =>
        await SetPowerSettingIndexAsync(
                UsbSubgroupGuid,
                UsbSelectiveSuspendGuid,
                enabled ? 1 : 0,
                cancellationToken
            )
            .ConfigureAwait(false);

    public async Task<bool> SetWifiPowerSavingModeAsync(
        WifiPowerSavingMode mode,
        CancellationToken cancellationToken = default
    ) =>
        await SetPowerSettingIndexAsync(
                WirelessSubgroupGuid,
                WirelessPowerSavingGuid,
                (int)mode,
                cancellationToken
            )
            .ConfigureAwait(false);

    private static async Task<bool> SetPowerSettingIndexAsync(
        string subgroupGuid,
        string settingGuid,
        int valueIndex,
        CancellationToken cancellationToken
    )
    {
        var value = valueIndex.ToString(CultureInfo.InvariantCulture);
        var (acCode, _, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                $"/setacvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {value}",
                cancellationToken
            )
            .ConfigureAwait(false);
        var (dcCode, _, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                $"/setdcvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {value}",
                cancellationToken
            )
            .ConfigureAwait(false);
        var (activeCode, _, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                "/setactive SCHEME_CURRENT",
                cancellationToken
            )
            .ConfigureAwait(false);

        return acCode == 0 && dcCode == 0 && activeCode == 0;
    }

    private static WifiStatus EmptyWifiStatus(
        bool? usbSuspend,
        WifiPowerSavingMode? wifiPowerMode
    ) =>
        new(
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
            UsbSelectiveSuspendEnabled: usbSuspend,
            WifiPowerSavingMode: wifiPowerMode
        );

    private static bool MatchesAny(string key, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            if (key.Equals(c, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static int? TryParseInt(string value) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    private static double? TryParseDouble(string value)
    {
        var normalized = value.Trim().Replace(',', '.');
        return double.TryParse(
            normalized,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var d
        )
            ? d
            : null;
    }

    private static Encoding GetOemEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunProcessCaptureAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var oemEncoding = GetOemEncoding();
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = oemEncoding,
                StandardErrorEncoding = oemEncoding,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
                return (-1, string.Empty, string.Empty);

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var waitTask = process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask, waitTask).ConfigureAwait(false);
            return (
                process.ExitCode,
                await stdoutTask.ConfigureAwait(false),
                await stderrTask.ConfigureAwait(false)
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    [GeneratedRegex(@":\s*0x([0-9a-fA-F]{1,8})\b")]
    private static partial Regex HexSettingIndexRegex();
}
