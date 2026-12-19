using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using optimizerDuck.Common.Helpers;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.Services;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.Test.SudModules.Diagnostics;

public sealed partial class DiagnosticReportExporterTests : IDisposable
{
    private readonly string _tempDir;

    public DiagnosticReportExporterTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "sud-report-exporter-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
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
    public void BuildHtml_EmbedsBase64Logo_HasNoExternalCdns_AndShowsBeforeAfterScores()
    {
        var exporter = new DiagnosticReportExporter();
        var session = CreateBeforeAfterSession();
        var comparison = HealthScoreCalculator.Compare(session.Before, session.After!);

        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        string html;
        try
        {
            var ptCulture = CultureInfo.GetCultureInfo("pt-PT");
            CultureInfo.CurrentCulture = ptCulture;
            CultureInfo.CurrentUICulture = ptCulture;
            html = exporter.BuildHtml(session);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }

        Assert.Contains("data:image/png;base64,", html, StringComparison.Ordinal);

        var imgMatch = Base64PngRegex().Match(html);
        Assert.True(imgMatch.Success, "Expected embedded data:image/png;base64 image in HTML.");
        var logoBytes = Convert.FromBase64String(imgMatch.Groups["payload"].Value);
        Assert.True(logoBytes.Length > 1000, "Embedded logo payload should be larger than 1 KB.");
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, logoBytes[..4]);

        Assert.Contains(
            comparison.BeforeEvaluation.TotalScore.ToString(CultureInfo.InvariantCulture),
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            comparison.AfterEvaluation.TotalScore.ToString(CultureInfo.InvariantCulture),
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"+{comparison.ScoreDelta.ToString(CultureInfo.InvariantCulture)}",
            html,
            StringComparison.Ordinal
        );

        Assert.DoesNotContain("https://cdn", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://cdn", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "<link rel=\"stylesheet\" href=\"http",
            html,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.DoesNotContain("fonts.googleapis.com", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(ExternalAssetUrlRegex(), html);

        var widthMatches = CssPercentWidthRegex().Matches(html);
        Assert.NotEmpty(widthMatches);
        foreach (Match match in widthMatches)
        {
            var value = match.Groups["value"].Value;
            Assert.DoesNotContain(",", value, StringComparison.Ordinal);
        }

        // Storage pillar in Before snapshot is 11/15 = 73.3% (or After is 15/15 = 100.0%).
        // After snapshot with LowSpace (4 pt deduction) gives 11/15 = 73.3%, verifying dot decimal.
        var decimalSession = CreateBeforeAfterSession() with
        {
            After = CreateHealthySnapshot() with
            {
                CapturedAtUtc = new DateTimeOffset(2026, 12, 19, 19, 0, 0, TimeSpan.Zero),
                LowestFixedDriveFreePercent = 20.0,
            },
        };
        string decimalHtml;
        try
        {
            var ptCulture = CultureInfo.GetCultureInfo("pt-PT");
            CultureInfo.CurrentCulture = ptCulture;
            CultureInfo.CurrentUICulture = ptCulture;
            decimalHtml = exporter.BuildHtml(decimalSession);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }

        Assert.Contains("width: 73.3%", decimalHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("width: 73,3%", decimalHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildHtml_EscapesSpecialHtmlCharactersInHardwareAndFindingNames()
    {
        const string hostile = "<script>alert(1)</script> & \"test\"";
        var encoded = WebUtility.HtmlEncode(hostile);

        var snapshot = CreateHealthySnapshot() with
        {
            MachineName = hostile,
            CpuName = hostile,
            MotherboardName = hostile,
            ActivePowerPlanName = "Power saver " + hostile,
            VisualApps =
            [
                new VisualAppMatch(hostile, "visapp.exe", true, true, "Impact " + hostile),
            ],
            ActiveCpuHogs =
            [
                new CpuHogItem(
                    "svc:hostile",
                    hostile,
                    CpuHogTargetKind.WindowsService,
                    "hostileSvc",
                    "Cat " + hostile,
                    "Reason " + hostile,
                    true,
                    false
                ),
            ],
            DuplicateApps =
            [
                new DuplicateAppGroup(
                    hostile,
                    ["v1 " + hostile, "v2 " + hostile],
                    "Keep one " + hostile
                ),
            ],
        };

        var session = new DiagnosticSession(
            SessionId: "sess-" + hostile,
            StartedAtUtc: snapshot.CapturedAtUtc,
            Before: snapshot,
            After: null
        );

        var html = new DiagnosticReportExporter().BuildHtml(session);

        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(encoded, html, StringComparison.Ordinal);

        // Expect encoded payload across session ID, header/hardware fields, finding measured value,
        // visual app, CPU hog, and duplicate app sections.
        var occurrences = CountOccurrences(html, encoded);
        Assert.True(
            occurrences >= 12,
            $"Expected at least 12 encoded occurrences of hostile payload, found {occurrences}."
        );
    }

    [Fact]
    public void BuildMarkdown_ContainsSummaryTableFindingsAndRevertPath()
    {
        var session = CreateBeforeAfterSession();
        var hostileBefore = session.Before with
        {
            MotherboardName = "ASUS | ROG\r\nSTRIX B650E-F",
            CpuName = "AMD Ryzen | 7\n7800X3D",
        };
        var hostileAfter = session.After! with
        {
            MotherboardName = "ASUS | ROG\r\nSTRIX B650E-F",
            CpuName = "AMD Ryzen | 7\n7800X3D",
        };
        session = session with { Before = hostileBefore, After = hostileAfter };

        var comparison = HealthScoreCalculator.Compare(session.Before, session.After!);
        var markdown = new DiagnosticReportExporter().BuildMarkdown(session);

        Assert.Contains("SUD Optimizer", markdown, StringComparison.Ordinal);
        Assert.Contains(session.SessionId, markdown, StringComparison.Ordinal);
        Assert.Contains(
            comparison.BeforeEvaluation.TotalScore.ToString(CultureInfo.InvariantCulture),
            markdown,
            StringComparison.Ordinal
        );
        Assert.Contains(
            comparison.AfterEvaluation.TotalScore.ToString(CultureInfo.InvariantCulture),
            markdown,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"+{comparison.ScoreDelta.ToString(CultureInfo.InvariantCulture)}",
            markdown,
            StringComparison.Ordinal
        );

        Assert.Contains("GPU & Gráficos", markdown, StringComparison.Ordinal);
        Assert.Contains("Latência DNS", markdown, StringComparison.Ordinal);
        Assert.Contains("Resizable BAR", markdown, StringComparison.Ordinal);
        Assert.Contains(Shared.RevertDirectory, markdown, StringComparison.Ordinal);
        Assert.Contains(DiagnosticSessionStore.DefaultSessionPath, markdown, StringComparison.Ordinal);
        Assert.Contains(CpuHogRadarService.DefaultUndoStorePath, markdown, StringComparison.Ordinal);
        Assert.Contains("Revert", markdown, StringComparison.Ordinal);

        Assert.DoesNotContain("ASUS | ROG\r\nSTRIX", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("AMD Ryzen | 7\n7800X3D", markdown, StringComparison.Ordinal);

        var lines = markdown.Split('\n');
        var moboLine = Assert.Single(lines, l => l.StartsWith("| Motherboard |", StringComparison.Ordinal));
        var cpuLine = Assert.Single(lines, l => l.StartsWith("| CPU |", StringComparison.Ordinal));
        Assert.Equal(3, CountUnescapedPipes(moboLine));
        Assert.Equal(3, CountUnescapedPipes(cpuLine));
        Assert.Contains(@"ASUS \| ROG STRIX B650E-F", moboLine, StringComparison.Ordinal);
        Assert.Contains(@"AMD Ryzen \| 7 7800X3D", cpuLine, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildHtml_And_BuildMarkdown_WhenAfterIsNull_RendersSingleBaselineCleanly()
    {
        var exporter = new DiagnosticReportExporter();
        var healthy = CreateHealthySnapshot();
        var session = new DiagnosticSession(
            SessionId: "baseline-only-123",
            StartedAtUtc: healthy.CapturedAtUtc,
            Before: healthy,
            After: null
        );

        var html = exporter.BuildHtml(session);
        var markdown = exporter.BuildMarkdown(session);

        Assert.Contains("100", html, StringComparison.Ordinal);
        Assert.Contains("Score Atual (Antes)", html, StringComparison.Ordinal);
        Assert.Contains("re-scan", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("class=\"delta-badge\"", html, StringComparison.Ordinal);
        Assert.Contains("Sem problemas críticos ou avisos detetados", html, StringComparison.Ordinal);

        Assert.Contains("100", markdown, StringComparison.Ordinal);
        Assert.Contains("Antes", markdown, StringComparison.Ordinal);
        Assert.Contains("re-scan", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Antes vs Depois", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "Sem problemas críticos ou avisos detetados",
            markdown,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExportToFilesAsync_WritesUtf8HtmlAndMarkdownFiles_AndSanitizesMachineName()
    {
        var exporter = new DiagnosticReportExporter();
        var baseSession = CreateBeforeAfterSession();
        var session = baseSession with
        {
            Before = baseSession.Before with { MachineName = "PC<>:\"/\\|?*Name" },
            After = baseSession.After! with { MachineName = "PC<>:\"/\\|?*Name" },
        };

        var (htmlPath, markdownPath) = await exporter.ExportToFilesAsync(
            session,
            _tempDir,
            TestContext.Current.CancellationToken
        );

        var expectedDir = Path.GetFullPath(_tempDir);
        Assert.Equal(expectedDir, Path.GetDirectoryName(Path.GetFullPath(htmlPath)));
        Assert.Equal(expectedDir, Path.GetDirectoryName(Path.GetFullPath(markdownPath)));
        Assert.True(File.Exists(htmlPath));
        Assert.True(File.Exists(markdownPath));

        var htmlFileName = Path.GetFileName(htmlPath);
        var mdFileName = Path.GetFileName(markdownPath);
        Assert.StartsWith("SUD-Optimizer-Relatorio-", htmlFileName, StringComparison.Ordinal);
        Assert.EndsWith(".html", htmlFileName, StringComparison.Ordinal);
        Assert.StartsWith("SUD-Optimizer-Relatorio-", mdFileName, StringComparison.Ordinal);
        Assert.EndsWith(".md", mdFileName, StringComparison.Ordinal);

        var invalidChars = Path.GetInvalidFileNameChars();
        Assert.DoesNotContain(htmlFileName, c => invalidChars.Contains(c));
        Assert.DoesNotContain(mdFileName, c => invalidChars.Contains(c));

        var htmlBytes = await File.ReadAllBytesAsync(htmlPath, TestContext.Current.CancellationToken);
        var mdBytes = await File.ReadAllBytesAsync(
            markdownPath,
            TestContext.Current.CancellationToken
        );
        Assert.False(HasUtf8Bom(htmlBytes));
        Assert.False(HasUtf8Bom(mdBytes));

        Assert.Equal(exporter.BuildHtml(session), Encoding.UTF8.GetString(htmlBytes));
        Assert.Equal(exporter.BuildMarkdown(session), Encoding.UTF8.GetString(mdBytes));

        var cancelledDir = Path.Combine(_tempDir, "cancelled");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => exporter.ExportToFilesAsync(session, cancelledDir, cts.Token)
        );
        Assert.False(Directory.Exists(cancelledDir));
    }

    [Fact]
    public async Task GuardClauses_ThrowOnNullOrBlankArguments()
    {
        var exporter = new DiagnosticReportExporter();
        var session = CreateBeforeAfterSession();

        Assert.Throws<ArgumentNullException>(() => exporter.BuildHtml(null!));
        Assert.Throws<ArgumentNullException>(() => exporter.BuildMarkdown(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => exporter.ExportToFilesAsync(null!, _tempDir, TestContext.Current.CancellationToken)
        );
        await Assert.ThrowsAsync<ArgumentException>(
            () => exporter.ExportToFilesAsync(session, "   ", TestContext.Current.CancellationToken)
        );
    }

    private static DiagnosticSession CreateBeforeAfterSession()
    {
        var before = CreateHealthySnapshot() with
        {
            NvidiaReBarStatus = ResizableBarStatus.Inactive,
            NvidiaBar1MiB = 256,
            NvidiaPState = "P0",
            NvidiaTempC = 58.0,
            NatTopology = NatTopology.DoubleNat,
            CurrentDnsAvgMs = 420.0,
            SystemDriveFreePercent = 18.0,
            LowestFixedDriveFreePercent = 18.0,
            ShaderCacheTotalBytes = 2_147_483_648L,
            VisualApps =
            [
                new VisualAppMatch(
                    "Wallpaper Engine",
                    "wallpaper32.exe",
                    true,
                    true,
                    "Preserva efeitos de área de trabalho"
                ),
            ],
            ActiveCpuHogs =
            [
                new CpuHogItem(
                    "svc:ESRV_SVC_QUEENCREEK",
                    "Intel Energy Server",
                    CpuHogTargetKind.WindowsService,
                    "ESRV_SVC_QUEENCREEK",
                    "Telemetria Intel",
                    "Consumo de CPU em repouso",
                    true,
                    false
                ),
            ],
            DuplicateApps =
            [
                new DuplicateAppGroup(
                    "Suítes RGB / Periféricos",
                    ["Razer Synapse", "iCUE"],
                    "Mantenha apenas uma suíte."
                ),
            ],
        };

        var after = before with
        {
            CapturedAtUtc = before.CapturedAtUtc.AddMinutes(20),
            NvidiaReBarStatus = ResizableBarStatus.Active,
            NvidiaBar1MiB = 16384,
            NvidiaPState = "P8",
            NvidiaTempC = 36.0,
            NatTopology = NatTopology.DirectPublic,
            CurrentDnsAvgMs = 24.0,
            SystemDriveFreePercent = 40.0,
            LowestFixedDriveFreePercent = 40.0,
            ShaderCacheTotalBytes = 128_000_000L,
            ActiveCpuHogs = [],
            DuplicateApps = [],
        };

        return new DiagnosticSession(
            SessionId: "sess-20261219-abc123",
            StartedAtUtc: before.CapturedAtUtc,
            Before: before,
            After: after
        );
    }

    private static DiagnosticSnapshot CreateHealthySnapshot() =>
        new(
            CapturedAtUtc: new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.Zero),
            MachineName: "SUD-GAMING-PC",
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

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static int CountUnescapedPipes(string line)
    {
        var count = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '|' && (i == 0 || line[i - 1] != '\\'))
                count++;
        }

        return count;
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    [GeneratedRegex("src=\"data:image/png;base64,(?<payload>[A-Za-z0-9+/=]+)\"")]
    private static partial Regex Base64PngRegex();

    [GeneratedRegex(
        @"(?:href|src)\s*=\s*[""']https?://|@import\s+[""']?https?://|url\(\s*[""']?https?://",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex ExternalAssetUrlRegex();

    [GeneratedRegex(@"width:\s*(?<value>[0-9.,]+)%")]
    private static partial Regex CssPercentWidthRegex();
}
