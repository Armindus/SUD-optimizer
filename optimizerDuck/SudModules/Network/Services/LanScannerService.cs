using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed partial class LanScannerService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    private static readonly string[] VirtualAdapterKeywords =
    [
        "vEthernet",
        "Hyper-V",
        "WSL",
        "Docker",
        "VMware",
        "VirtualBox",
        "TAP-Windows",
        "WireGuard",
        "Tailscale",
        "ZeroTier",
        "NordLynx",
        "OpenVPN",
        "Radmin VPN",
        "Hamachi",
        "Kernel Debug",
        "Wi-Fi Direct",
    ];

    private static readonly Dictionary<string, string> OuiVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A8-29-48"] = "TP-Link",
        ["98-48-27"] = "TP-Link",
        ["50-C7-BF"] = "TP-Link",
        ["B0-BE-76"] = "TP-Link",
        ["C0-06-C3"] = "TP-Link",
        ["A8-9C-ED"] = "Xiaomi",
        ["64-CC-2E"] = "Xiaomi",
        ["78-11-DC"] = "Xiaomi",
        ["28-6C-07"] = "Xiaomi",
        ["60-3D-26"] = "Technicolor / ISP Router",
        ["24-4B-FE"] = "ASUS",
        ["04-D4-C4"] = "ASUS",
        ["B0-6E-BF"] = "ASUS",
        ["3C-22-FB"] = "Apple",
        ["A4-83-E7"] = "Apple",
        ["F0-18-98"] = "Apple",
        ["BC-9F-EF"] = "Apple",
        ["5C-F9-38"] = "Apple",
        ["34-23-BA"] = "Samsung",
        ["CC-07-AB"] = "Samsung",
        ["8C-77-12"] = "Samsung",
        ["A0-C5-89"] = "Intel",
        ["DC-71-96"] = "Intel",
        ["00-E0-4C"] = "Realtek",
        ["52-54-00"] = "QEMU / Virtual",
        ["00-15-5D"] = "Microsoft Hyper-V",
        ["00-50-56"] = "VMware",
        ["00-1A-2B"] = "Sagemcom / ISP Router",
        ["E8-AD-A6"] = "Sagemcom / ISP Router",
        ["00-1E-10"] = "Huawei",
        ["48-46-FB"] = "Huawei",
        ["70-72-3C"] = "Huawei",
        ["74-DA-38"] = "Edimax",
        ["B4-75-0E"] = "Belkin / Linksys",
        ["C0-56-27"] = "Belkin / Linksys",
        ["28-C6-8E"] = "Netgear",
        ["9C-3D-CF"] = "Netgear",
        ["1C-7E-E5"] = "D-Link",
        ["D4-CA-6D"] = "MikroTik",
        ["78-8A-20"] = "Ubiquiti",
        ["FC-EC-DA"] = "Ubiquiti",
        ["B8-27-EB"] = "Raspberry Pi",
        ["DC-A6-32"] = "Raspberry Pi",
    };

    public LanScannerService()
        : this(CreateDefaultHttpClient(), ownsHttpClient: true)
    {
    }

    public LanScannerService(HttpClient httpClient)
        : this(httpClient, ownsHttpClient: false)
    {
    }

    private LanScannerService(HttpClient httpClient, bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    public static bool IsVirtualAdapter(string? name, string? description)
    {
        var combined = $"{name} {description}";
        foreach (var kw in VirtualAdapterKeywords)
        {
            if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static NetworkAdapterCandidate? SelectBestPhysicalAdapter(
        IEnumerable<NetworkAdapterCandidate> candidates
    )
    {
        ArgumentNullException.ThrowIfNull(candidates);

        return candidates
            .Where(c =>
                !string.IsNullOrWhiteSpace(c.IPv4Address)
                && IPAddress.TryParse(c.IPv4Address, out var ip)
                && ip.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.IsLoopback(ip)
                && !(ip.GetAddressBytes()[0] == 169 && ip.GetAddressBytes()[1] == 254)
            )
            .OrderByDescending(c => !string.IsNullOrWhiteSpace(c.IPv4Gateway))
            .ThenByDescending(c => !IsVirtualAdapter(c.Name, c.Description))
            .ThenByDescending(c => c.SpeedBps)
            .FirstOrDefault();
    }

    public static NetworkAdapterCandidate? GetBestActiveAdapter()
    {
        var candidates = NetworkInterface
            .GetAllNetworkInterfaces()
            .Where(nic =>
                nic.OperationalStatus == OperationalStatus.Up
                && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel
            )
            .Select(nic =>
            {
                var props = nic.GetIPProperties();
                var unicast = props.UnicastAddresses.FirstOrDefault(u =>
                    u.Address.AddressFamily == AddressFamily.InterNetwork
                );
                var gateway = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

                return new NetworkAdapterCandidate(
                    nic.Name,
                    nic.Description,
                    unicast?.Address.ToString(),
                    unicast?.IPv4Mask?.ToString(),
                    gateway?.ToString(),
                    nic.Speed,
                    nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                );
            });

        return SelectBestPhysicalAdapter(candidates);
    }

    public static (string? LocalIp, string? SubnetMask, string? GatewayIp) GetActiveIpv4Context()
    {
        var best = GetBestActiveAdapter();
        return best is null ? (null, null, null) : (best.IPv4Address, best.SubnetMask, best.IPv4Gateway);
    }

    public static IReadOnlyList<string> EnumerateSafeSlash24Targets(
        string? localIp,
        string? subnetMask
    )
    {
        if (
            string.IsNullOrWhiteSpace(localIp)
            || string.IsNullOrWhiteSpace(subnetMask)
            || !IPAddress.TryParse(localIp.Trim(), out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork
            || !IPAddress.TryParse(subnetMask.Trim(), out var mask)
            || mask.AddressFamily != AddressFamily.InterNetwork
        )
        {
            return [];
        }

        if (IPAddress.IsLoopback(ip))
            return [];

        var ipBytes = ip.GetAddressBytes();
        if (ipBytes[0] == 169 && ipBytes[1] == 254)
            return [];

        if (!DoubleNatAnalyzer.IsPrivateRfc1918(localIp))
            return [];

        var maskUInt = BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        if (!TryGetPrefixLength(maskUInt, out var prefixLength))
            return [];

        if (prefixLength >= 31)
            return [];

        // If narrower than /24 (/25.. /30), scan only the actual subnet host range.
        if (prefixLength > 24)
        {
            var ipUInt = BinaryPrimitives.ReadUInt32BigEndian(ipBytes);
            var network = ipUInt & maskUInt;
            var broadcast = network | ~maskUInt;
            var hostCount = (int)(broadcast - network - 1);
            var narrowHosts = new List<string>(hostCount);
            Span<byte> buf = stackalloc byte[4];
            for (var addr = network + 1; addr < broadcast; addr++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(buf, addr);
                narrowHosts.Add(new IPAddress(buf).ToString());
            }

            return narrowHosts;
        }

        // For /24 or wider (/16, /8), cap strictly to the local /24 (max 254 hosts).
        var prefix = $"{ipBytes[0]}.{ipBytes[1]}.{ipBytes[2]}";
        var hosts = new List<string>(254);
        for (var i = 1; i <= 254; i++)
            hosts.Add($"{prefix}.{i}");

        return hosts;
    }

    public static int CompareIpv4Numeric(string? a, string? b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal))
            return 0;

        IPAddress? ipA = null;
        IPAddress? ipB = null;
        var aOk =
            !string.IsNullOrWhiteSpace(a)
            && IPAddress.TryParse(a, out ipA)
            && ipA.AddressFamily == AddressFamily.InterNetwork;
        var bOk =
            !string.IsNullOrWhiteSpace(b)
            && IPAddress.TryParse(b, out ipB)
            && ipB.AddressFamily == AddressFamily.InterNetwork;

        if (aOk && bOk && ipA is not null && ipB is not null)
        {
            var valA = BinaryPrimitives.ReadUInt32BigEndian(ipA.GetAddressBytes());
            var valB = BinaryPrimitives.ReadUInt32BigEndian(ipB.GetAddressBytes());
            return valA.CompareTo(valB);
        }

        return StringComparer.Ordinal.Compare(a, b);
    }

    public static string LookupVendor(string? macAddress)
    {
        if (string.IsNullOrWhiteSpace(macAddress))
            return "Desconhecido";

        var normalized = macAddress.Trim().Replace(':', '-').ToUpperInvariant();
        if (normalized.Length < 8)
            return "Desconhecido";

        var oui = normalized[..8];
        return OuiVendors.TryGetValue(oui, out var vendor) ? vendor : "Desconhecido";
    }

    public static IReadOnlyList<LanDevice> ParseArpTable(
        string? arpOutput,
        string? gatewayIp,
        string? localIp,
        IReadOnlyDictionary<string, int>? rttMap = null
    )
    {
        if (string.IsNullOrWhiteSpace(arpOutput))
            return [];

        var devices = new List<LanDevice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hasInterfaceHeaders = ArpInterfaceHeaderRegex().IsMatch(arpOutput);
        var inMatchingInterface = !hasInterfaceHeaders || string.IsNullOrWhiteSpace(localIp);

        foreach (var rawLine in arpOutput.Split('\n'))
        {
            var headerMatch = ArpInterfaceHeaderRegex().Match(rawLine);
            if (headerMatch.Success)
            {
                inMatchingInterface =
                    string.IsNullOrWhiteSpace(localIp)
                    || string.Equals(headerMatch.Groups[1].Value, localIp, StringComparison.Ordinal);
                continue;
            }

            if (!inMatchingInterface)
                continue;

            var match = ArpLineRegex().Match(rawLine);
            if (!match.Success)
                continue;

            var ipStr = match.Groups[1].Value;
            var macStr = match.Groups[2].Value.Replace(':', '-').ToUpperInvariant();

            if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                continue;

            var b = ip.GetAddressBytes();
            if (b[0] >= 224 || b[3] == 255 || macStr == "FF-FF-FF-FF-FF-FF")
                continue;

            if (!seen.Add(ipStr))
                continue;

            int? rtt = rttMap is not null && rttMap.TryGetValue(ipStr, out var ms) ? ms : null;
            devices.Add(
                new LanDevice(
                    IpAddress: ipStr,
                    MacAddress: macStr,
                    Vendor: LookupVendor(macStr),
                    RttMs: rtt,
                    IsGateway: string.Equals(ipStr, gatewayIp, StringComparison.Ordinal),
                    IsLocalMachine: string.Equals(ipStr, localIp, StringComparison.Ordinal)
                )
            );
        }

        return devices;
    }

    public async Task<IReadOnlyList<LanDevice>> ScanLanAsync(
        string localIp,
        string subnetMask,
        string? gatewayIp,
        CancellationToken cancellationToken = default
    )
    {
        var targets = EnumerateSafeSlash24Targets(localIp, subnetMask);
        if (targets.Count == 0)
            return [];

        var rttMap = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(32);

        var tasks = targets.Select(async target =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var ping = new Ping();
                var reply = await ping
                    .SendPingAsync(target, TimeSpan.FromMilliseconds(450), null, null, cancellationToken)
                    .ConfigureAwait(false);

                if (reply.Status == IPStatus.Success)
                    rttMap[target] = (int)reply.RoundtripTime;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore unreachable hosts.
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var arpOutput = await RunArpAsync(cancellationToken).ConfigureAwait(false);
        var devices = ParseArpTable(arpOutput, gatewayIp, localIp, rttMap).ToList();

        if (!devices.Any(d => d.IpAddress.Equals(localIp, StringComparison.Ordinal)))
        {
            devices.Add(
                new LanDevice(
                    IpAddress: localIp,
                    MacAddress: "Este PC",
                    Vendor: Environment.MachineName,
                    RttMs: 0,
                    IsGateway: false,
                    IsLocalMachine: true
                )
            );
        }

        return devices
            .OrderByDescending(d => d.IsGateway)
            .ThenByDescending(d => d.IsLocalMachine)
            .ThenBy(d => d.IpAddress, Comparer<string>.Create(CompareIpv4Numeric))
            .ToList();
    }

    public async Task<RouterFingerprint> FingerprintRouterAsync(
        string? gatewayIp,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(gatewayIp) || !DoubleNatAnalyzer.IsPrivateRfc1918(gatewayIp))
            return new RouterFingerprint(gatewayIp ?? string.Empty, null, null, HttpReachable: false);

        var trimmedGateway = gatewayIp.Trim();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{trimmedGateway}/");
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            var serverHeader = response.Headers.Server.ToString();
            var html = await ReadCappedStringAsync(response.Content, maxBytes: 4096, timeoutCts.Token)
                .ConfigureAwait(false);

            var (vendor, modelHint) = DetectRouterFromHtml(serverHeader, html);
            return new RouterFingerprint(trimmedGateway, vendor, modelHint, HttpReachable: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new RouterFingerprint(trimmedGateway, null, null, HttpReachable: false);
        }
    }

    private static async Task<string> ReadCappedStringAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken
    )
    {
        await using var stream = await content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        var buffer = new byte[maxBytes];
        var totalRead = 0;

        while (totalRead < maxBytes)
        {
            var read = await stream
                .ReadAsync(buffer.AsMemory(totalRead, maxBytes - totalRead), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                break;

            totalRead += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, totalRead);
    }

    private static bool TryGetPrefixLength(uint mask, out int prefixLength)
    {
        // A valid contiguous IPv4 subnet mask has all 1s followed by all 0s.
        var inverted = ~mask;
        if (((inverted + 1) & inverted) != 0)
        {
            prefixLength = 0;
            return false;
        }

        prefixLength = System.Numerics.BitOperations.PopCount(mask);
        return prefixLength > 0;
    }

    private static (string? Vendor, string? ModelHint) DetectRouterFromHtml(
        string serverHeader,
        string html
    )
    {
        string? vendor = null;
        string? modelHint = null;

        var combined = $"{serverHeader} {html}";
        if (
            combined.Contains("tpEncrypt", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("tp-link", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("tplink", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("content=\"tpos\"", StringComparison.OrdinalIgnoreCase)
        )
        {
            vendor = "TP-Link";
        }
        else if (combined.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
        {
            vendor = "ASUS";
        }
        else if (combined.Contains("Technicolor", StringComparison.OrdinalIgnoreCase))
        {
            vendor = "Technicolor";
        }
        else if (combined.Contains("Sagemcom", StringComparison.OrdinalIgnoreCase))
        {
            vendor = "Sagemcom";
        }
        else if (combined.Contains("Huawei", StringComparison.OrdinalIgnoreCase))
        {
            vendor = "Huawei";
        }

        var metaVer = MetaVersionRegex().Match(html);
        if (metaVer.Success)
        {
            modelHint = metaVer.Groups[1].Value.Trim();
        }
        else
        {
            var titleMatch = HtmlTitleRegex().Match(html);
            if (titleMatch.Success)
            {
                var title = titleMatch.Groups[1].Value.Trim();
                if (!title.Equals("Opening...", StringComparison.OrdinalIgnoreCase) && title.Length > 0)
                    modelHint = title;
            }
        }

        return (vendor, modelHint);
    }

    private static HttpClient CreateDefaultHttpClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(2),
        };

    private static async Task<string> RunArpAsync(CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "arp.exe",
                Arguments = "-a",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
                return string.Empty;

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var waitTask = process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask, waitTask).ConfigureAwait(false);
            return await stdoutTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }
    }

    [GeneratedRegex(@"^\s*Interface:\s*(\d{1,3}(?:\.\d{1,3}){3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArpInterfaceHeaderRegex();

    [GeneratedRegex(
        @"^\s*(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})\s+"
    )]
    private static partial Regex ArpLineRegex();

    [GeneratedRegex(@"<meta\s+name=""version""\s+content=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaVersionRegex();

    [GeneratedRegex(@"<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTitleRegex();
}
