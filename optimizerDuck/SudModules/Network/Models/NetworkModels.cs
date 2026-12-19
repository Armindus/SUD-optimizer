namespace optimizerDuck.SudModules.Network.Models;

public enum NatTopology
{
    DirectPublic,
    DoubleNat,
    CarrierGradeNat,
    DoubleNatAndCgnat,
    Disconnected,
}

public sealed record RouteHop(int HopNumber, string? IpAddress, int? LatencyMs)
{
    public string DisplayLine =>
        IpAddress is not null
            ? $"Salto {HopNumber}: {IpAddress}{(LatencyMs.HasValue ? $" ({LatencyMs.Value} ms)" : string.Empty)}"
            : $"Salto {HopNumber}: * (sem resposta)";
}

public sealed record DoubleNatReport(
    NatTopology Topology,
    string? PrimaryGateway,
    string? UpstreamGateway,
    string? GuidanceKey,
    IReadOnlyList<RouteHop> Hops
);

public sealed record DnsProviderPreset(string Name, string Primary, string Secondary);

public sealed record DnsBenchmarkResult(
    string Label,
    string ServerIp,
    double AverageMs,
    double MaxMs,
    bool Succeeded
)
{
    public string AverageDisplay => Succeeded ? $"Média: {AverageMs:0.0} ms" : "Sem resposta";
    public string MaxDisplay => Succeeded ? $"Pico: {MaxMs:0.0} ms" : "—";
}

public sealed record DnsUndoPlan(
    string InterfaceAlias,
    bool WasDhcp,
    IReadOnlyList<string> PreviousServers,
    string UndoCommand
);

public sealed record NetworkAdapterCandidate(
    string Name,
    string Description,
    string? IPv4Address,
    string? SubnetMask,
    string? IPv4Gateway,
    long SpeedBps,
    bool IsWireless
);

public enum WifiPowerSavingMode
{
    MaximumPerformance = 0,
    LowPowerSaving = 1,
    MediumPowerSaving = 2,
    MaximumPowerSaving = 3,
}

public sealed record WifiStatus(
    bool HasWifiAdapter,
    bool IsConnected,
    string? InterfaceName,
    string? AdapterDescription,
    string? Ssid,
    string? Band,
    int? Channel,
    double? ReceiveMbps,
    double? TransmitMbps,
    int? SignalPercent,
    int? RssiDbm,
    bool IsLikelyUsbAdapter,
    bool? UsbSelectiveSuspendEnabled,
    WifiPowerSavingMode? WifiPowerSavingMode = null
);

public sealed record LanDevice(
    string IpAddress,
    string MacAddress,
    string Vendor,
    int? RttMs,
    bool IsGateway,
    bool IsLocalMachine
)
{
    public string RoleBadge =>
        IsGateway ? "Router" : IsLocalMachine ? "Este PC" : string.Empty;

    public bool HasRoleBadge => !string.IsNullOrEmpty(RoleBadge);
}

public sealed record RouterFingerprint(
    string GatewayIp,
    string? DetectedVendor,
    string? ModelHint,
    bool HttpReachable
);

public enum BufferbloatGrade
{
    Unknown,
    APlus,
    A,
    B,
    C,
    D,
    F,
}

public sealed record SpeedBufferbloatResult(
    bool Succeeded,
    double? IdleLatencyMs,
    double? IdleJitterMs,
    double? DownloadMbps,
    double? DownloadLoadedLatencyMs,
    double? UploadMbps,
    double? UploadLoadedLatencyMs,
    BufferbloatGrade Grade,
    bool UploadSaturationWarning,
    string SummaryNote,
    string? ErrorMessage
)
{
    public string GradeDisplay =>
        Grade switch
        {
            BufferbloatGrade.APlus => "A+",
            BufferbloatGrade.A => "A",
            BufferbloatGrade.B => "B",
            BufferbloatGrade.C => "C",
            BufferbloatGrade.D => "D",
            BufferbloatGrade.F => "F",
            _ => "—",
        };
}
