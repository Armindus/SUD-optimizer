using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed partial class WifiDiagnosticsService
{
    private const string UsbSubgroupGuid = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspendGuid = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    public static WifiStatus ParseNetshInterfaces(string? output, bool? usbSelectiveSuspendEnabled = null)
    {
        if (string.IsNullOrWhiteSpace(output))
            return EmptyWifiStatus(usbSelectiveSuspendEnabled);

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

        foreach (var rawLine in output.Split('\n'))
        {
            var colonIdx = rawLine.IndexOf(':');
            if (colonIdx <= 0)
                continue;

            var key = rawLine[..colonIdx].Trim();
            var value = rawLine[(colonIdx + 1)..].Trim();

            if (MatchesAny(key, "Name", "Nome"))
            {
                // Stop if a second interface block starts after we already parsed the first.
                if (name is not null)
                    break;
                name = value;
            }
            else if (MatchesAny(key, "Description", "Descrição", "Descricao"))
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

        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(description))
            return EmptyWifiStatus(usbSelectiveSuspendEnabled);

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

        return new WifiStatus(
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
            UsbSelectiveSuspendEnabled: usbSelectiveSuspendEnabled
        );
    }

    public static bool? ParseUsbSuspendActive(string? powercfgOutput)
    {
        if (string.IsNullOrWhiteSpace(powercfgOutput))
            return null;

        var match = AcIndexRegex().Match(powercfgOutput);
        if (!match.Success)
            return null;

        if (!int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var val))
            return null;

        return val != 0;
    }

    public async Task<WifiStatus> GetCurrentStatusAsync(
        CancellationToken cancellationToken = default
    )
    {
        var netshTask = RunProcessCaptureAsync("netsh.exe", "wlan show interfaces", cancellationToken);
        var powerTask = RunProcessCaptureAsync(
            "powercfg.exe",
            $"/q SCHEME_CURRENT {UsbSubgroupGuid} {UsbSelectiveSuspendGuid}",
            cancellationToken
        );

        await Task.WhenAll(netshTask, powerTask).ConfigureAwait(false);

        var (_, netshOut) = await netshTask.ConfigureAwait(false);
        var (_, powerOut) = await powerTask.ConfigureAwait(false);

        var usbSuspend = ParseUsbSuspendActive(powerOut);
        return ParseNetshInterfaces(netshOut, usbSuspend);
    }

    public async Task<bool> SetUsbSelectiveSuspendAsync(
        bool enabled,
        CancellationToken cancellationToken = default
    )
    {
        var value = enabled ? "1" : "0";
        var (acCode, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                $"/setacvalueindex SCHEME_CURRENT {UsbSubgroupGuid} {UsbSelectiveSuspendGuid} {value}",
                cancellationToken
            )
            .ConfigureAwait(false);
        var (dcCode, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                $"/setdcvalueindex SCHEME_CURRENT {UsbSubgroupGuid} {UsbSelectiveSuspendGuid} {value}",
                cancellationToken
            )
            .ConfigureAwait(false);
        var (activeCode, _) = await RunProcessCaptureAsync(
                "powercfg.exe",
                "/setactive SCHEME_CURRENT",
                cancellationToken
            )
            .ConfigureAwait(false);

        return acCode == 0 && dcCode == 0 && activeCode == 0;
    }

    private static WifiStatus EmptyWifiStatus(bool? usbSuspend) =>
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
            UsbSelectiveSuspendEnabled: usbSuspend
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

    private static async Task<(int ExitCode, string Output)> RunProcessCaptureAsync(
        string fileName,
        string arguments,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
                return (-1, string.Empty);

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            return (process.ExitCode, stdout);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (-1, string.Empty);
        }
    }

    [GeneratedRegex(@"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AcIndexRegex();
}
