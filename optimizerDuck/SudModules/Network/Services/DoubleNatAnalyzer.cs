using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed class DoubleNatAnalyzer
{
    private static readonly byte[] TracePayload = new byte[32];

    public static bool IsPrivateRfc1918(string? ipAddress)
    {
        if (!TryParseIPv4Bytes(ipAddress, out var b))
            return false;

        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }

    public static bool IsCgnat(string? ipAddress)
    {
        if (!TryParseIPv4Bytes(ipAddress, out var b))
            return false;

        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    public static DoubleNatReport Analyze(IReadOnlyList<RouteHop> hops)
    {
        ArgumentNullException.ThrowIfNull(hops);

        var responding = hops.Where(h => !string.IsNullOrWhiteSpace(h.IpAddress)).ToList();
        if (responding.Count == 0)
        {
            return new DoubleNatReport(
                NatTopology.Disconnected,
                null,
                null,
                "DoubleNat.Disconnected",
                hops
            );
        }

        var privateHops = new List<string>();
        string? cgnatHop = null;
        var sawPublicHop = false;

        foreach (var hop in responding)
        {
            var ip = hop.IpAddress!;
            if (IsPrivateRfc1918(ip))
            {
                if (!privateHops.Contains(ip, StringComparer.Ordinal))
                    privateHops.Add(ip);
                continue;
            }

            if (IsCgnat(ip))
            {
                cgnatHop ??= ip;
                continue;
            }

            // Reached first public hop.
            sawPublicHop = true;
            break;
        }

        var primary = privateHops.Count > 0 ? privateHops[0] : responding[0].IpAddress;

        if (privateHops.Count >= 2 && cgnatHop is not null)
        {
            return new DoubleNatReport(
                NatTopology.DoubleNatAndCgnat,
                privateHops[0],
                privateHops[1],
                "DoubleNat.SwitchToAccessPoint",
                hops
            );
        }

        if (privateHops.Count >= 2)
        {
            return new DoubleNatReport(
                NatTopology.DoubleNat,
                privateHops[0],
                privateHops[1],
                "DoubleNat.SwitchToAccessPoint",
                hops
            );
        }

        if (cgnatHop is not null)
        {
            return new DoubleNatReport(
                NatTopology.CarrierGradeNat,
                primary,
                cgnatHop,
                "DoubleNat.CgnatDetected",
                hops
            );
        }

        if (!sawPublicHop)
        {
            return new DoubleNatReport(
                NatTopology.Disconnected,
                primary,
                null,
                "DoubleNat.WanUnreachable",
                hops
            );
        }

        return new DoubleNatReport(
            NatTopology.DirectPublic,
            primary,
            null,
            "DoubleNat.HealthyDirect",
            hops
        );
    }

    public async Task<IReadOnlyList<RouteHop>> TraceAsync(
        string target = "1.1.1.1",
        int maxHops = 5,
        int timeoutMs = 1200,
        CancellationToken cancellationToken = default
    )
    {
        var hops = new List<RouteHop>(maxHops);

        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var ping = new Ping();
                var options = new PingOptions(ttl, dontFragment: true);
                var reply = await ping
                    .SendPingAsync(
                        target,
                        TimeSpan.FromMilliseconds(timeoutMs),
                        TracePayload,
                        options,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (reply.Status is IPStatus.Success or IPStatus.TtlExpired && reply.Address is not null)
                {
                    hops.Add(new RouteHop(ttl, reply.Address.ToString(), (int)reply.RoundtripTime));
                    if (reply.Status == IPStatus.Success)
                        break;
                }
                else
                {
                    hops.Add(new RouteHop(ttl, null, null));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                hops.Add(new RouteHop(ttl, null, null));
            }
        }

        return hops;
    }

    private static bool TryParseIPv4Bytes(string? ipAddress, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(ipAddress))
            return false;

        if (!IPAddress.TryParse(ipAddress.Trim(), out var parsed))
            return false;

        if (parsed.AddressFamily != AddressFamily.InterNetwork)
            return false;

        bytes = parsed.GetAddressBytes();
        return bytes.Length == 4;
    }
}
