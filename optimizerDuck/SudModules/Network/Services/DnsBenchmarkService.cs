using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed class DnsBenchmarkService
{
    public static IReadOnlyList<DnsProviderPreset> DefaultPresets { get; } =
    [
        new("Cloudflare + Google", "1.1.1.1", "8.8.8.8"),
        new("Cloudflare", "1.1.1.1", "1.0.0.1"),
        new("Google", "8.8.8.8", "8.8.4.4"),
        new("Quad9", "9.9.9.9", "149.112.112.112"),
    ];

    private static readonly string[] BenchmarkDomains =
    [
        "google.com",
        "cloudflare.com",
        "youtube.com",
    ];

    public static DnsUndoPlan BuildUndoPlan(
        string interfaceAlias,
        bool isDhcp,
        IReadOnlyList<string> currentServers
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceAlias);
        ArgumentNullException.ThrowIfNull(currentServers);

        var escapedAlias = EscapePowerShellSingleQuoted(interfaceAlias);
        if (isDhcp || currentServers.Count == 0)
        {
            return new DnsUndoPlan(
                interfaceAlias,
                WasDhcp: true,
                currentServers,
                $"Set-DnsClientServerAddress -InterfaceAlias '{escapedAlias}' -ResetServerAddresses; ipconfig /flushdns"
            );
        }

        var serverList = string.Join(
            ",",
            currentServers.Select(s => $"'{EscapePowerShellSingleQuoted(s)}'")
        );
        return new DnsUndoPlan(
            interfaceAlias,
            WasDhcp: false,
            currentServers,
            $"Set-DnsClientServerAddress -InterfaceAlias '{escapedAlias}' -ServerAddresses ({serverList}); ipconfig /flushdns"
        );
    }

    public static string BuildApplyCommand(string interfaceAlias, DnsProviderPreset preset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceAlias);
        ArgumentNullException.ThrowIfNull(preset);

        var escapedAlias = EscapePowerShellSingleQuoted(interfaceAlias);
        var p1 = EscapePowerShellSingleQuoted(preset.Primary);
        var p2 = EscapePowerShellSingleQuoted(preset.Secondary);

        return $"Set-DnsClientServerAddress -InterfaceAlias '{escapedAlias}' -ServerAddresses ('{p1}','{p2}'); ipconfig /flushdns";
    }

    public static byte[] BuildDnsQueryPacket(string domain, ushort transactionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);

        var buffer = new List<byte>(64)
        {
            (byte)(transactionId >> 8),
            (byte)(transactionId & 0xFF),
            0x01,
            0x00, // Standard query, Recursion Desired (RD = 1)
            0x00,
            0x01, // QDCOUNT = 1
            0x00,
            0x00, // ANCOUNT = 0
            0x00,
            0x00, // NSCOUNT = 0
            0x00,
            0x00, // ARCOUNT = 0
        };

        foreach (var label in domain.Trim('.').Split('.'))
        {
            var labelBytes = Encoding.ASCII.GetBytes(label);
            buffer.Add((byte)labelBytes.Length);
            buffer.AddRange(labelBytes);
        }

        buffer.Add(0x00); // Root label terminator
        buffer.Add(0x00);
        buffer.Add(0x01); // QTYPE = A
        buffer.Add(0x00);
        buffer.Add(0x01); // QCLASS = IN

        return [.. buffer];
    }

    public static (string? InterfaceAlias, IReadOnlyList<string> DnsServers) GetActiveIpv4Dns()
    {
        var active = NetworkInterface
            .GetAllNetworkInterfaces()
            .Where(nic =>
                nic.OperationalStatus == OperationalStatus.Up
                && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel
            )
            .OrderByDescending(nic => nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .ThenByDescending(nic => nic.Speed)
            .FirstOrDefault();

        if (active is null)
            return (null, []);

        var servers = active
            .GetIPProperties()
            .DnsAddresses.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            .Select(ip => ip.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return (active.Name, servers);
    }

    public async Task<IReadOnlyList<DnsBenchmarkResult>> RunBenchmarkAsync(
        IReadOnlyList<(string Label, string ServerIp)> targets,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(targets);

        var results = new List<DnsBenchmarkResult>(targets.Count);
        foreach (var (label, serverIp) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await BenchmarkSingleServerAsync(label, serverIp, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<DnsUndoPlan> ApplyDnsAsync(
        string interfaceAlias,
        DnsProviderPreset preset,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interfaceAlias);
        ArgumentNullException.ThrowIfNull(preset);

        var (wasDhcp, previousServers) = await ReadInterfaceDnsModeAsync(
                interfaceAlias,
                cancellationToken
            )
            .ConfigureAwait(false);

        var undoPlan = BuildUndoPlan(interfaceAlias, wasDhcp, previousServers);
        var applyCmd = BuildApplyCommand(interfaceAlias, preset);

        var exitCode = await RunPowerShellCommandAsync(applyCmd, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
            throw new InvalidOperationException($"Failed to apply DNS settings (exit code {exitCode}).");

        return undoPlan;
    }

    public async Task<bool> RevertDnsAsync(
        DnsUndoPlan undoPlan,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(undoPlan);
        var exitCode = await RunPowerShellCommandAsync(undoPlan.UndoCommand, cancellationToken)
            .ConfigureAwait(false);
        return exitCode == 0;
    }

    private static async Task<DnsBenchmarkResult> BenchmarkSingleServerAsync(
        string label,
        string serverIp,
        CancellationToken cancellationToken
    )
    {
        if (!IPAddress.TryParse(serverIp, out var ip))
            return new DnsBenchmarkResult(label, serverIp, 0, 0, Succeeded: false);

        var latencies = new List<double>(BenchmarkDomains.Length);
        ushort txId = 0x4200;

        foreach (var domain in BenchmarkDomains)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ms = await QuerySingleUdpAsync(ip, domain, ++txId, cancellationToken).ConfigureAwait(false);
            if (ms.HasValue)
                latencies.Add(ms.Value);
        }

        if (latencies.Count == 0)
            return new DnsBenchmarkResult(label, serverIp, 0, 0, Succeeded: false);

        return new DnsBenchmarkResult(
            label,
            serverIp,
            Math.Round(latencies.Average(), 1),
            Math.Round(latencies.Max(), 1),
            Succeeded: true
        );
    }

    private static async Task<double?> QuerySingleUdpAsync(
        IPAddress server,
        string domain,
        ushort txId,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using var udp = new UdpClient();
            var endpoint = new IPEndPoint(server, 53);
            var query = BuildDnsQueryPacket(domain, txId);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, endpoint, timeoutCts.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (response.Buffer.Length >= 2 && response.Buffer[0] == (byte)(txId >> 8) && response.Buffer[1] == (byte)(txId & 0xFF))
                return sw.Elapsed.TotalMilliseconds;

            return null;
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

    private static async Task<(bool IsDhcp, IReadOnlyList<string> Servers)> ReadInterfaceDnsModeAsync(
        string interfaceAlias,
        CancellationToken cancellationToken
    )
    {
        var escaped = EscapePowerShellSingleQuoted(interfaceAlias);
        var script =
            $"$a = Get-DnsClientServerAddress -InterfaceAlias '{escaped}' -AddressFamily IPv4 -ErrorAction SilentlyContinue; "
            + $"$reg = Get-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\Tcpip\\Parameters\\Interfaces\\*' -ErrorAction SilentlyContinue | Where-Object {{ $_.NameServer }}; "
            + "$nic = Get-NetAdapter -Name '"
            + escaped
            + "' -ErrorAction SilentlyContinue; "
            + "$ifaceKey = if ($nic) { \"HKLM:\\SYSTEM\\CurrentControlSet\\Services\\Tcpip\\Parameters\\Interfaces\\$($nic.InterfaceGuid)\" } else { $null }; "
            + "$staticNs = if ($ifaceKey -and (Test-Path $ifaceKey)) { (Get-ItemProperty $ifaceKey -Name NameServer -ErrorAction SilentlyContinue).NameServer } else { '' }; "
            + "$isDhcp = [string]::IsNullOrWhiteSpace($staticNs); "
            + "Write-Output (\"DHCP=\" + $isDhcp); "
            + "Write-Output (\"SERVERS=\" + (($a.ServerAddresses) -join ','))";

        var (_, stdout) = await RunPowerShellCaptureAsync(script, cancellationToken).ConfigureAwait(false);
        var isDhcp = true;
        var servers = new List<string>();

        foreach (var rawLine in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("DHCP=", StringComparison.OrdinalIgnoreCase))
            {
                _ = bool.TryParse(line["DHCP=".Length..], out isDhcp);
            }
            else if (line.StartsWith("SERVERS=", StringComparison.OrdinalIgnoreCase))
            {
                servers.AddRange(
                    line["SERVERS=".Length..]
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                );
            }
        }

        return (isDhcp, servers);
    }

    private static async Task<int> RunPowerShellCommandAsync(
        string command,
        CancellationToken cancellationToken
    )
    {
        var (exitCode, _) = await RunPowerShellCaptureAsync(command, cancellationToken)
            .ConfigureAwait(false);
        return exitCode;
    }

    private static async Task<(int ExitCode, string Output)> RunPowerShellCaptureAsync(
        string command,
        CancellationToken cancellationToken
    )
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start powershell.exe.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        return (process.ExitCode, stdout);
    }

    private static string EscapePowerShellSingleQuoted(string value) => value.Replace("'", "''");
}
