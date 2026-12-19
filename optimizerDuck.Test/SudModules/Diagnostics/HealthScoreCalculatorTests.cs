using System.IO;
using System.Text;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.Test.SudModules.Diagnostics;

public sealed class HealthScoreCalculatorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sessionPath;

    public HealthScoreCalculatorTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "sud-diagnostics-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
        _sessionPath = Path.Combine(_tempDir, "Sessions", "current-session.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void Evaluate_OptimalHealthyPc_Scores100Green()
    {
        var snapshot = CreateHealthyNvidiaWifiSnapshot();

        var evaluation = HealthScoreCalculator.Evaluate(snapshot);

        Assert.Equal(100, evaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Green, evaluation.TrafficLight);
        Assert.Empty(evaluation.Findings);
        Assert.Equal(5, evaluation.Pillars.Count);
        Assert.All(evaluation.Pillars, p => Assert.Equal(p.MaxScore, p.Score));
        Assert.Equal(100, evaluation.Pillars.Sum(p => p.MaxScore));
    }

    [Fact]
    public void Evaluate_NonNvidiaEthernetPc_DoesNotPenalizeMissingNvidiaOrWifi()
    {
        var snapshot = CreateHealthyNvidiaWifiSnapshot() with
        {
            PrimaryGpuName = "AMD Radeon RX 7800 XT",
            HasNvidiaGpu = false,
            NvidiaReBarStatus = ResizableBarStatus.Inactive,
            NvidiaBar1MiB = 256,
            NvidiaPState = "P0",
            NvidiaTempC = 65.0,
            HagsEnabled = false,
            HasWifiAdapter = false,
            IsLikelyUsbWifi = true,
            UsbSelectiveSuspendEnabled = true,
            WifiPowerSavingMode = WifiPowerSavingMode.MaximumPowerSaving,
        };

        var evaluation = HealthScoreCalculator.Evaluate(snapshot);

        Assert.Equal(100, evaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Green, evaluation.TrafficLight);
        Assert.Empty(evaluation.Findings);
        Assert.Equal(25, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Gpu).Score);
        Assert.Equal(20, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Network).Score);
    }

    [Fact]
    public void Evaluate_MultipleRealProblems_ProducesExpectedDeductionsAndFindings()
    {
        var snapshot = CreateHealthyNvidiaWifiSnapshot() with
        {
            CpuCoreCount = 4,
            NvidiaReBarStatus = ResizableBarStatus.Inactive,
            NvidiaBar1MiB = 256,
            NvidiaPState = "P0",
            NvidiaTempC = 55.0,
            HagsEnabled = true,
            NatTopology = NatTopology.DoubleNat,
            CurrentDnsAvgMs = 450.0,
            IsVbsEnabled = true,
            AutomaticManagedPagefile = true,
            ActivePowerPlanName = "Balanced",
            UptimeDays = 1.0,
            SystemDriveFreePercent = 12.0,
            LowestFixedDriveFreePercent = 12.0,
            HasMechanicalHddWithLowSpace = true,
            ShaderCacheTotalBytes = 100_000_000L,
            ActiveCpuHogs =
            [
                CreateActiveHog("svc:ESRV_SVC_QUEENCREEK", "Intel Energy Server"),
                CreateActiveHog("svc:ArmourySocketServer", "ASUS Armoury Socket"),
                CreateActiveHog("task:P508PowerAgent_sdk", "ASUS Power Agent"),
            ],
            DuplicateApps = [],
        };

        var evaluation = HealthScoreCalculator.Evaluate(snapshot);

        Assert.Equal(34, evaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Red, evaluation.TrafficLight);
        Assert.Equal(5, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Gpu).Score);
        Assert.Equal(6, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Network).Score);
        Assert.Equal(12, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.SystemPower).Score);
        Assert.Equal(3, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Storage).Score);
        Assert.Equal(
            8,
            evaluation.Pillars.Single(p => p.Pillar == HealthPillar.ProcessesPrivacy).Score
        );

        Assert.True(evaluation.Findings.Count >= 7);
        Assert.Equal(FindingSeverity.Critical, evaluation.Findings[0].Severity);
        Assert.Equal(FindingSeverity.Critical, evaluation.Findings[1].Severity);

        // Verify sorting: Severity descending (Critical -> Warning -> Info), then PointsDeducted descending.
        for (var i = 1; i < evaluation.Findings.Count; i++)
        {
            var prev = evaluation.Findings[i - 1];
            var curr = evaluation.Findings[i];
            Assert.True(
                prev.Severity > curr.Severity
                    || (
                        prev.Severity == curr.Severity
                        && prev.PointsDeducted >= curr.PointsDeducted
                    )
            );
        }
    }

    [Fact]
    public void Evaluate_CapsProcessDeductions_AndRespectsLaptopAndUnknownValues()
    {
        var snapshot = CreateHealthyNvidiaWifiSnapshot() with
        {
            IsDesktop = false,
            ActivePowerPlanName = "Economia de energia",
            LowestFixedDriveFreePercent = null,
            SystemDriveFreePercent = null,
            CurrentDnsAvgMs = null,
            HagsEnabled = null,
            AutomaticManagedPagefile = null,
            ActiveCpuHogs =
            [
                CreateActiveHog("hog1", "Hog 1"),
                CreateActiveHog("hog2", "Hog 2"),
                CreateActiveHog("hog3", "Hog 3"),
                CreateActiveHog("hog4", "Hog 4"),
                CreateActiveHog("hog5", "Hog 5"),
            ],
            DuplicateApps =
            [
                new DuplicateAppGroup("Fam1", ["A", "B"], "Keep one"),
                new DuplicateAppGroup("Fam2", ["C", "D"], "Keep one"),
                new DuplicateAppGroup("Fam3", ["E", "F"], "Keep one"),
            ],
        };

        var evaluation = HealthScoreCalculator.Evaluate(snapshot);

        // Only ProcessesPrivacy penalized: min(12, 5*4) + min(8, 3*4) = 20 -> 0/20, total 80 (Green).
        Assert.Equal(80, evaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Green, evaluation.TrafficLight);
        Assert.Equal(
            0,
            evaluation.Pillars.Single(p => p.Pillar == HealthPillar.ProcessesPrivacy).Score
        );
        Assert.Equal(20, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.SystemPower).Score);
        Assert.Equal(15, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Storage).Score);
        Assert.Equal(2, evaluation.Findings.Count);
    }

    [Fact]
    public void Compare_BeforeAndAfterSnapshots_ComputesPositiveDeltaAndMeasuredGains()
    {
        var before = CreateHealthyNvidiaWifiSnapshot() with
        {
            NvidiaReBarStatus = ResizableBarStatus.Inactive,
            NvidiaBar1MiB = 256,
            NvidiaPState = "P0",
            NvidiaTempC = 58.0,
            NatTopology = NatTopology.DoubleNat,
            CurrentDnsAvgMs = 588.0,
            SystemDriveFreePercent = 18.0,
            LowestFixedDriveFreePercent = 18.0,
            ShaderCacheTotalBytes = 2_147_483_648L,
            ActiveCpuHogs =
            [
                CreateActiveHog("svc:1", "Hog 1"),
                CreateActiveHog("svc:2", "Hog 2"),
                CreateActiveHog("task:3", "Hog 3"),
            ],
        };

        var after = before with
        {
            CapturedAtUtc = before.CapturedAtUtc.AddMinutes(15),
            NvidiaReBarStatus = ResizableBarStatus.Active,
            NvidiaBar1MiB = 8192,
            NvidiaPState = "P8",
            NvidiaTempC = 37.0,
            NatTopology = NatTopology.DirectPublic,
            CurrentDnsAvgMs = 34.0,
            SystemDriveFreePercent = 35.0,
            LowestFixedDriveFreePercent = 35.0,
            ShaderCacheTotalBytes = 104_857_600L,
            ActiveCpuHogs = [],
        };

        var report = HealthScoreCalculator.Compare(before, after);

        Assert.True(report.ScoreDelta > 0);
        Assert.Equal(
            report.AfterEvaluation.TotalScore - report.BeforeEvaluation.TotalScore,
            report.ScoreDelta
        );
        Assert.Equal(100, report.AfterEvaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Green, report.AfterEvaluation.TrafficLight);

        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("DNS", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("BAR", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("P-State", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("NAT", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("CPU", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("Espaço", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
        Assert.Contains(
            report.MetricDeltas,
            d => d.Label.Contains("Shader", StringComparison.OrdinalIgnoreCase) && d.Improved
        );
    }

    [Fact]
    public void DiagnosticSessionStore_PreservesBeforeAcrossRescans_AndResetsOnNewSession()
    {
        Assert.Null(DiagnosticSessionStore.Load(_sessionPath));

        var first = CreateHealthyNvidiaWifiSnapshot() with
        {
            MachineName = "PC-BEFORE",
            CurrentDnsAvgMs = 450.0,
        };
        var second = first with
        {
            CapturedAtUtc = first.CapturedAtUtc.AddMinutes(5),
            CurrentDnsAvgMs = 120.0,
        };
        var third = first with
        {
            CapturedAtUtc = first.CapturedAtUtc.AddMinutes(10),
            CurrentDnsAvgMs = 28.0,
        };

        var session1 = DiagnosticSessionStore.RecordSnapshot(first, _sessionPath);
        Assert.Equal(first, session1.Before);
        Assert.Null(session1.After);
        Assert.False(string.IsNullOrWhiteSpace(session1.SessionId));

        var session2 = DiagnosticSessionStore.RecordSnapshot(second, _sessionPath);
        Assert.Equal(session1.SessionId, session2.SessionId);
        AssertSnapshotEqual(first, session2.Before);
        Assert.NotNull(session2.After);
        AssertSnapshotEqual(second, session2.After);

        var session3 = DiagnosticSessionStore.RecordSnapshot(third, _sessionPath);
        Assert.Equal(session1.SessionId, session3.SessionId);
        AssertSnapshotEqual(first, session3.Before);
        Assert.NotNull(session3.After);
        AssertSnapshotEqual(third, session3.After);

        var reloaded = DiagnosticSessionStore.Load(_sessionPath);
        Assert.NotNull(reloaded);
        Assert.Equal(session1.SessionId, reloaded.SessionId);
        AssertSnapshotEqual(first, reloaded.Before);
        Assert.NotNull(reloaded.After);
        AssertSnapshotEqual(third, reloaded.After);

        var resetSnap = third with
        {
            CapturedAtUtc = third.CapturedAtUtc.AddHours(1),
            MachineName = "PC-NEW-SESSION",
        };
        var newSession = DiagnosticSessionStore.StartNewSession(resetSnap, _sessionPath);
        Assert.NotEqual(session1.SessionId, newSession.SessionId);
        Assert.Equal(resetSnap, newSession.Before);
        Assert.Null(newSession.After);

        var reloadedNew = DiagnosticSessionStore.Load(_sessionPath);
        Assert.NotNull(reloadedNew);
        Assert.Equal(newSession.SessionId, reloadedNew.SessionId);
        AssertSnapshotEqual(resetSnap, reloadedNew.Before);
        Assert.Null(reloadedNew.After);

        DiagnosticSessionStore.ClearSession(_sessionPath);
        Assert.Null(DiagnosticSessionStore.Load(_sessionPath));
    }

    [Fact]
    public void DiagnosticSessionStore_CorruptJson_LoadReturnsNullAndRecordStartsFreshSession()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_sessionPath)!);
        File.WriteAllText(_sessionPath, "{ broken json !!!", Encoding.UTF8);

        Assert.Null(DiagnosticSessionStore.Load(_sessionPath));

        var freshSnapshot = CreateHealthyNvidiaWifiSnapshot() with { MachineName = "PC-FRESH" };
        var session = DiagnosticSessionStore.RecordSnapshot(freshSnapshot, _sessionPath);

        Assert.False(string.IsNullOrWhiteSpace(session.SessionId));
        Assert.Equal(freshSnapshot, session.Before);
        Assert.Null(session.After);

        var reloaded = DiagnosticSessionStore.Load(_sessionPath);
        Assert.NotNull(reloaded);
        Assert.Equal(session.SessionId, reloaded.SessionId);
        AssertSnapshotEqual(freshSnapshot, reloaded.Before);
        Assert.Null(reloaded.After);
    }

    [Fact]
    public void Evaluate_YellowTrafficLight_AndStorageAndPowerThresholds()
    {
        // Power saver desktop (-5), manual pagefile (-5), uptime >= 7d (-2), low drive 20% (-4),
        // shader cache >= 1 GiB (-3), HAGS off (-5) => -24 => 76 (Yellow).
        var snapshot = CreateHealthyNvidiaWifiSnapshot() with
        {
            HagsEnabled = false,
            IsDesktop = true,
            ActivePowerPlanName = "Power saver",
            AutomaticManagedPagefile = false,
            UptimeDays = 8.5,
            LowestFixedDriveFreePercent = 20.0,
            ShaderCacheTotalBytes = 1_073_741_824L,
        };

        var evaluation = HealthScoreCalculator.Evaluate(snapshot);

        Assert.Equal(76, evaluation.TotalScore);
        Assert.Equal(HealthTrafficLight.Yellow, evaluation.TrafficLight);
        Assert.Equal(20, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Gpu).Score);
        Assert.Equal(8, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.SystemPower).Score);
        Assert.Equal(8, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Storage).Score);
    }

    [Fact]
    public void Compare_WhenOnlyOneSnapshotDisconnected_OmitsNatTopologyDelta()
    {
        var before = CreateHealthyNvidiaWifiSnapshot() with
        {
            NatTopology = NatTopology.Disconnected,
        };
        var after = before with
        {
            CapturedAtUtc = before.CapturedAtUtc.AddMinutes(5),
            NatTopology = NatTopology.DoubleNat,
        };

        var report = HealthScoreCalculator.Compare(before, after);

        Assert.DoesNotContain(
            report.MetricDeltas,
            d => d.Label.Contains("NAT", StringComparison.OrdinalIgnoreCase)
        );

        var reverseReport = HealthScoreCalculator.Compare(after, before);
        Assert.DoesNotContain(
            reverseReport.MetricDeltas,
            d => d.Label.Contains("NAT", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void DiagnosticSessionStore_LockedFile_NeverThrows()
    {
        var baseline = CreateHealthyNvidiaWifiSnapshot() with { MachineName = "PC-BASELINE" };
        var baselineSession = DiagnosticSessionStore.RecordSnapshot(baseline, _sessionPath);

        var duringLock = baseline with
        {
            CapturedAtUtc = baseline.CapturedAtUtc.AddMinutes(5),
            MachineName = "PC-DURING-LOCK",
        };
        using (new FileStream(_sessionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(DiagnosticSessionStore.Load(_sessionPath));
            var recorded = DiagnosticSessionStore.RecordSnapshot(duringLock, _sessionPath);
            Assert.Equal(duringLock, recorded.Before);

            var started = DiagnosticSessionStore.StartNewSession(duringLock, _sessionPath);
            Assert.Equal(duringLock, started.Before);

            DiagnosticSessionStore.ClearSession(_sessionPath);
        }

        var reloadedAfterUnlock = DiagnosticSessionStore.Load(_sessionPath);
        Assert.NotNull(reloadedAfterUnlock);
        Assert.Equal(baselineSession.SessionId, reloadedAfterUnlock.SessionId);
        AssertSnapshotEqual(baseline, reloadedAfterUnlock.Before);
        Assert.Null(reloadedAfterUnlock.After);
    }

    [Fact]
    public void DiagnosticSessionStore_RecordSnapshot_WhenReadDeniedWithDeleteShare_DoesNotOverwriteBaseline()
    {
        var baseline = CreateHealthyNvidiaWifiSnapshot() with { MachineName = "PC-BASELINE" };
        var baselineSession = DiagnosticSessionStore.RecordSnapshot(baseline, _sessionPath);

        var duringLock = baseline with
        {
            CapturedAtUtc = baseline.CapturedAtUtc.AddMinutes(5),
            MachineName = "PC-OVERWRITE-ATTEMPT",
        };
        using (new FileStream(_sessionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
        {
            Assert.Null(DiagnosticSessionStore.Load(_sessionPath));
            var recorded = DiagnosticSessionStore.RecordSnapshot(duringLock, _sessionPath);
            Assert.Equal(duringLock, recorded.Before);
            Assert.Null(recorded.After);
        }

        var reloadedAfterUnlock = DiagnosticSessionStore.Load(_sessionPath);
        Assert.NotNull(reloadedAfterUnlock);
        Assert.Equal(baselineSession.SessionId, reloadedAfterUnlock.SessionId);
        AssertSnapshotEqual(baseline, reloadedAfterUnlock.Before);
        Assert.Null(reloadedAfterUnlock.After);
    }

    [Fact]
    public void AnalyzeStorage_IgnoresMountedOpticalIsoVolumes_AndProducesNoLowSpaceFinding()
    {
        var storage = new StorageInfo
        {
            Volumes =
            [
                new StorageVolume
                {
                    DriveLetter = "C:",
                    IsSystemDrive = true,
                    FileSystem = "NTFS",
                    IsRemovable = false,
                    TotalBytes = 1_000_000_000_000L,
                    FreeBytes = 600_000_000_000L,
                    MediaType = StorageMediaType.Nvme,
                },
                new StorageVolume
                {
                    DriveLetter = "D:",
                    IsSystemDrive = false,
                    FileSystem = "CDFS",
                    IsRemovable = false,
                    TotalBytes = 5_000_000_000L,
                    FreeBytes = 0L,
                    MediaType = StorageMediaType.Unknown,
                },
                new StorageVolume
                {
                    DriveLetter = "E:",
                    IsSystemDrive = false,
                    FileSystem = "UDF",
                    IsRemovable = false,
                    TotalBytes = 5_000_000_000L,
                    FreeBytes = 0L,
                    MediaType = StorageMediaType.Unknown,
                },
                new StorageVolume
                {
                    DriveLetter = "F:",
                    IsSystemDrive = false,
                    FileSystem = " cdfs ",
                    IsRemovable = false,
                    TotalBytes = 5_000_000_000L,
                    FreeBytes = 0L,
                    MediaType = StorageMediaType.Unknown,
                },
            ],
        };

        var (systemFree, lowestFree, hasLowSpaceHdd) =
            SystemHealthScannerService.AnalyzeStorage(storage);

        Assert.Equal(60.0, systemFree);
        Assert.Equal(60.0, lowestFree);
        Assert.False(hasLowSpaceHdd);

        var snapshot = CreateHealthyNvidiaWifiSnapshot() with
        {
            SystemDriveFreePercent = systemFree,
            LowestFixedDriveFreePercent = lowestFree,
            HasMechanicalHddWithLowSpace = hasLowSpaceHdd,
            ShaderCacheTotalBytes = 100_000_000L,
        };
        var evaluation = HealthScoreCalculator.Evaluate(snapshot);
        Assert.DoesNotContain(evaluation.Findings, f => f.Pillar == HealthPillar.Storage);
        Assert.Equal(15, evaluation.Pillars.Single(p => p.Pillar == HealthPillar.Storage).Score);
    }

    private static void AssertSnapshotEqual(
        DiagnosticSnapshot expected,
        DiagnosticSnapshot actual
    )
    {
        Assert.Equal(
            expected with
            {
                VisualApps = actual.VisualApps,
                ActiveCpuHogs = actual.ActiveCpuHogs,
                DuplicateApps = actual.DuplicateApps,
            },
            actual
        );
        Assert.Equal(expected.VisualApps, actual.VisualApps);
        Assert.Equal(expected.ActiveCpuHogs, actual.ActiveCpuHogs);
        Assert.Equal(expected.DuplicateApps, actual.DuplicateApps);
    }

    private static DiagnosticSnapshot CreateHealthyNvidiaWifiSnapshot() =>
        new(
            CapturedAtUtc: new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.Zero),
            MachineName: "SUD-TEST-PC",
            OsDisplay: "Windows 11 Pro 24H2 (Build 26100)",
            CpuName: "AMD Ryzen 7 7800X3D",
            CpuCoreCount: 8,
            RamTotalGb: 32.0,
            MotherboardName: "ASUS ROG STRIX B650E-F",
            PrimaryGpuName: "NVIDIA GeForce RTX 4080",
            HasNvidiaGpu: true,
            NvidiaReBarStatus: ResizableBarStatus.Active,
            NvidiaBar1MiB: 16384,
            NvidiaPState: "P8",
            NvidiaTempC: 36.0,
            HagsEnabled: true,
            NatTopology: NatTopology.DirectPublic,
            CurrentDnsAvgMs: 18.5,
            HasWifiAdapter: true,
            IsLikelyUsbWifi: false,
            UsbSelectiveSuspendEnabled: false,
            WifiPowerSavingMode: WifiPowerSavingMode.MaximumPerformance,
            IsVbsEnabled: false,
            ActivePowerPlanName: "High performance",
            IsDesktop: true,
            UptimeDays: 0.5,
            AutomaticManagedPagefile: true,
            SystemDriveFreePercent: 52.0,
            LowestFixedDriveFreePercent: 41.0,
            HasMechanicalHddWithLowSpace: false,
            ShaderCacheTotalBytes: 262_144_000L,
            VisualApps: [],
            ActiveCpuHogs: [],
            DuplicateApps: []
        );

    private static CpuHogItem CreateActiveHog(string id, string displayName) =>
        new(
            Id: id,
            DisplayName: displayName,
            Kind: CpuHogTargetKind.WindowsService,
            TargetName: id,
            Category: "Telemetria",
            Reason: "Teste",
            IsActive: true,
            HasUndoBaseline: false
        );
}
