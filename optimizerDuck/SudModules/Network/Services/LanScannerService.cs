using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed partial class LanScannerService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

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

    public static IReadOnlyList<string> EnumerateSafeSlash24Targets(
        string? localIp,
        string? subnetMask
    )
    {
        if (
            string.IsNullOrWhiteSpace(localIp)
            || !IPAddress.TryParse(localIp.Trim(), out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork
        )
        {
            return [];
        }

        if (IPAddress.IsLoopback(ip))
            return [];

        var bytes = ip.GetAddressBytes();
        // Exclude link-local 169.254.0.0/16 and non-RFC1918 public addresses.
        if (bytes[0] == 169 && bytes[1] == 254)
            return [];

        if (!DoubleNatAnalyzer.IsPrivateRfc1918(localIp))
            return [];

        // Even when the mask is wider than /24 (e.g. /16 or /8), cap strictly to the local /24.
        _ = subnetMask;
        var prefix = $"{bytes[0]}.{bytes[1]}.{bytes[2]}";
        var hosts = new List<string>(254);
        for (var i = 1; i <= 254; i++)
            hosts.Add($"{prefix}.{i}");

        return hosts;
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

        foreach (Match match in ArpLineRegex().Matches(arpOutput))
        {
            var ipStr = match.Groups[1].Value;
            var macStr = match.Groups[2].Value.Replace(':', '-').ToUpperInvariant();

            if (!IPAddress.TryParse(ipStr, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                continue;

            var b = ip.GetAddressBytes();
            // Skip multicast (224.0.0.0/4) and broadcast (*.255 or 255.255.255.255)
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

    public static (string? LocalIp, string? SubnetMask, string? GatewayIp) GetActiveIpv4Context()
    {
        var active = NetworkInterface
            .GetAllNetworkInterfaces()
            .Where(nic =>
                nic.OperationalStatus == OperationalStatus.Up
                && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel
            )
            .OrderByDescending(nic => nic.GetIPProperties().GatewayAddresses.Count > 0)
            .ThenByDescending(nic => nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .FirstOrDefault();

        if (active is null)
            return (null, null, null);

        var props = active.GetIPProperties();
        var unicast = props.UnicastAddresses.FirstOrDefault(u =>
            u.Address.AddressFamily == AddressFamily.InterNetwork
        );
        var gateway = props.GatewayAddresses
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

        return (unicast?.Address.ToString(), unicast?.IPv4Mask?.ToString(), gateway?.ToString());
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

        // Include the local PC itself if not listed by ARP.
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
            .ThenBy(d => d.IpAddress, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<RouterFingerprint> FingerprintRouterAsync(
        string? gatewayIp,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(gatewayIp) || !DoubleNatAnalyzer.IsPrivateRfc1918(gatewayIp))
            return new RouterFingerprint(gatewayIp ?? string.Empty, null, null, HttpReachable: false);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{gatewayIp}/");
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            var serverHeader = response.Headers.Server.ToString();
            var html = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (html.Length > 4096)
                html = html[..4096];

            var (vendor, modelHint) = DetectRouterFromHtml(serverHeader, html);
            return new RouterFingerprint(gatewayIp, vendor, modelHint, HttpReachable: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new RouterFingerprint(gatewayIp, null, null, HttpReachable: false);
        }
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
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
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

    [GeneratedRegex(
        @"^\s*(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})\s+",
        RegexOptions.Multiline
    )]
    private static partial Regex ArpLineRegex();

    [GeneratedRegex(@"<meta\s+name=""version""\s+content=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaVersionRegex();

    [GeneratedRegex(@"<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTitleRegex();
}
