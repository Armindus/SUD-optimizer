using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;

namespace optimizerDuck.Test.SudModules.Maintenance;

public sealed class WingetCatalogServiceTests
{
    [Fact]
    public void Catalog_AllPackageIdsAreValidAndUnique()
    {
        var harness = new WingetHarness();
        var service = harness.CreateService();

        Assert.NotEmpty(service.Catalog);
        Assert.Equal(19, service.Catalog.Count);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in service.Catalog)
        {
            Assert.True(
                WingetCatalogService.IsValidPackageId(app.PackageId),
                $"Catalog package ID '{app.PackageId}' failed validation."
            );
            Assert.True(ids.Add(app.PackageId), $"Duplicate package ID '{app.PackageId}'.");
            Assert.False(string.IsNullOrWhiteSpace(app.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(app.Category));
            Assert.False(string.IsNullOrWhiteSpace(app.Description));
        }

        Assert.Equal(
            ["Browsers", "Essenciais", "Gaming & Hardware", "Runtimes"],
            service.Catalog.Select(a => a.Category).Distinct(StringComparer.Ordinal).Order()
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("; calc")]
    [InlineData("--force")]
    [InlineData("-id")]
    [InlineData("foo & bar")]
    [InlineData("a b")]
    [InlineData("pkg|calc")]
    [InlineData("pkg>out.txt")]
    [InlineData("pkg<in.txt")]
    [InlineData("$env:PATH")]
    [InlineData("`whoami`")]
    [InlineData("pkg\"quote")]
    [InlineData("pkg'quote")]
    [InlineData("pkg.name\n")]
    [InlineData("pkg.name\r\n")]
    [InlineData("vendor..pkg")]
    [InlineData("a")]
    [InlineData(
        "A1234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901"
    )]
    public void IsValidPackageId_RejectsShellMetacharactersFlagsSpacesAndEmpty(string? packageId)
    {
        Assert.False(WingetCatalogService.IsValidPackageId(packageId));
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenWingetMissing_ReturnsUnavailableWithoutThrowing()
    {
        var harness = new WingetHarness
        {
            RunHandler = (_, _, _) =>
                Task.FromResult<(bool, int, string, string, string?)>(
                    (false, -1, string.Empty, string.Empty, "File not found")
                ),
        };
        var service = harness.CreateService();

        var status = await service.CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        Assert.False(status.IsAvailable);
        Assert.Null(status.Version);
        Assert.Contains("App Installer", status.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(harness.Calls);
        Assert.Equal(["--version"], harness.Calls[0]);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenWingetPresent_ReturnsVersion()
    {
        var harness = new WingetHarness
        {
            RunHandler = (_, _, _) =>
                Task.FromResult((true, 0, "   - \r\x1b[32mv1.10.340\x1b[0m\r\n", string.Empty, (string?)null)),
        };
        var service = harness.CreateService();

        var status = await service.CheckAvailabilityAsync(TestContext.Current.CancellationToken);

        Assert.True(status.IsAvailable);
        Assert.Equal("v1.10.340", status.Version);
        Assert.Contains("v1.10.340", status.Message, StringComparison.Ordinal);
        Assert.Single(harness.Calls);
        Assert.Equal(["--version"], harness.Calls[0]);
    }

    [Fact]
    public void ParseUpgradeTable_EnglishWithSpinnersAndFooter_ParsesAllRows()
    {
        const string output =
            "   - \r   \\ \r   | \r   / \r   \r\n"
            + "\x1b[0mName                                    Id                                   Version       Available     Source\r\n"
            + "---------------------------------------------------------------------------------------------------------------\r\n"
            + "7-Zip 23.01 (x64)                       7zip.7zip                            23.01         24.09         winget\r\n"
            + "Visual Studio Code                      Microsoft.VisualStudioCode           1.85.0        1.96.2        winget\r\n"
            + "Mozilla Firefox (en-US)                 Mozilla.Firefox                      120.0         133.0         winget\r\n"
            + "3 upgrades available.\r\n";

        var items = WingetCatalogService.ParseUpgradeTable(output);

        Assert.Equal(3, items.Count);
        Assert.Equal(
            new WingetUpgradeItem("7-Zip 23.01 (x64)", "7zip.7zip", "23.01", "24.09", "winget"),
            items[0]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Visual Studio Code",
                "Microsoft.VisualStudioCode",
                "1.85.0",
                "1.96.2",
                "winget"
            ),
            items[1]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Mozilla Firefox (en-US)",
                "Mozilla.Firefox",
                "120.0",
                "133.0",
                "winget"
            ),
            items[2]
        );
    }

    [Fact]
    public void ParseUpgradeTable_PortugueseWithSpecialVersionsAndExplicitSection_ParsesCleanly()
    {
        const string output =
            "   - \r   \\ \r\n"
            + "Nome                                    ID                                   Versão        Disponível    Origem\r\n"
            + "---------------------------------------------------------------------------------------------------------------\r\n"
            + "Algum Programa Com Nome Muito Longo…    Vendor.LongApp                       < 2.0         2.1.0         winget\r\n"
            + "Ferramenta Sem Versão                   Example.Tool                         Desconhecido  1.5.0         winget\r\n"
            + "Linha Inválida Sem Id                   --bad-flag                           1.0           2.0           winget\r\n"
            + "3 atualizações disponíveis.\r\n"
            + "\r\n"
            + "Os pacotes a seguir têm uma atualização disponível, mas exigem um direcionamento explícito para atualização:\r\n"
            + "Nome                                    ID                                   Versão        Disponível    Origem\r\n"
            + "---------------------------------------------------------------------------------------------------------------\r\n"
            + "Microsoft Teams                         Microsoft.Teams                      1.6.0         2.0.0         winget\r\n"
            + "1 pacote(s) exige(m) atualização explícita.\r\n";

        var items = WingetCatalogService.ParseUpgradeTable(output);

        Assert.Equal(3, items.Count);
        Assert.Equal(
            new WingetUpgradeItem(
                "Algum Programa Com Nome Muito Longo…",
                "Vendor.LongApp",
                "< 2.0",
                "2.1.0",
                "winget"
            ),
            items[0]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Ferramenta Sem Versão",
                "Example.Tool",
                "Desconhecido",
                "1.5.0",
                "winget"
            ),
            items[1]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Microsoft Teams",
                "Microsoft.Teams",
                "1.6.0",
                "2.0.0",
                "winget"
            ),
            items[2]
        );
    }

    [Fact]
    public async Task InstallPackageAsync_ValidId_PassesExactArgumentList()
    {
        var reported = new List<string>();
        var progress = new SyncProgress(reported.Add);
        var harness = new WingetHarness
        {
            RunHandler = (_, lineProgress, _) =>
            {
                lineProgress?.Report("Found 7-Zip [7zip.7zip]");
                lineProgress?.Report("Successfully installed");
                return Task.FromResult((true, 0, string.Empty, string.Empty, (string?)null));
            },
        };
        var service = harness.CreateService();

        var result = await service.InstallPackageAsync(
            "7zip.7zip",
            progress,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("7zip.7zip", result.PackageId);
        var args = Assert.Single(harness.Calls);
        Assert.Equal(
            [
                "install",
                "--id",
                "7zip.7zip",
                "--exact",
                "--silent",
                "--accept-package-agreements",
                "--accept-source-agreements",
                "--disable-interactivity",
            ],
            args
        );
        Assert.Equal(["Found 7-Zip [7zip.7zip]", "Successfully installed"], reported);
        Assert.Equal(reported, result.LogLines);
    }

    [Fact]
    public async Task InstallPackageAsync_InvalidId_RefusesWithoutInvokingProcess()
    {
        var harness = new WingetHarness();
        var service = harness.CreateService();

        var result = await service.InstallPackageAsync(
            "7zip.7zip; calc.exe",
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.False(result.WasCancelled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Empty(harness.Calls);
        Assert.NotEmpty(result.LogLines);
    }

    [Fact]
    public async Task UpgradePackageAsync_ValidId_PassesExactArgumentListAndHandlesCancellation()
    {
        using var cts = new CancellationTokenSource();
        var harness = new WingetHarness
        {
            RunHandler = (_, _, ct) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(ct);
            },
        };
        var service = harness.CreateService();

        var result = await service.UpgradePackageAsync(
            "Mozilla.Firefox",
            progress: null,
            cts.Token
        );

        Assert.False(result.Succeeded);
        Assert.True(result.WasCancelled);
        Assert.Equal("Mozilla.Firefox", result.PackageId);
        var args = Assert.Single(harness.Calls);
        Assert.Equal(
            [
                "upgrade",
                "--id",
                "Mozilla.Firefox",
                "--exact",
                "--silent",
                "--accept-package-agreements",
                "--accept-source-agreements",
                "--disable-interactivity",
            ],
            args
        );
        Assert.Contains("Operação cancelada pelo utilizador.", result.Summary);
        Assert.Contains("Operação cancelada pelo utilizador.", result.LogLines);
    }

    [Theory]
    [InlineData(-1978335189)] // 0x8A15002B APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE
    [InlineData(-1978335135)] // 0x8A150061 PACKAGE_ALREADY_INSTALLED
    public async Task InstallPackageAsync_WhenAlreadyInstalledOrNoUpdateApplicable_ReturnsSucceeded(
        int exitCode
    )
    {
        var harness = new WingetHarness
        {
            RunHandler = (_, _, _) =>
                Task.FromResult((true, exitCode, "No applicable update found.", string.Empty, (string?)null)),
        };
        var service = harness.CreateService();

        var result = await service.InstallPackageAsync(
            "Microsoft.VCRedist.2015+.x64",
            progress: null,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Summary);
        Assert.False(result.WasCancelled);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Single(result.LogLines);
    }

    [Fact]
    public async Task ListUpgradesAsync_WhenCalled_UsesExactArgumentsAndReturnsParsedItems()
    {
        const string output =
            "Name        Id              Version  Available  Source\r\n"
            + "------------------------------------------------------\r\n"
            + "7-Zip       7zip.7zip       23.01    24.09      winget\r\n"
            + "1 upgrade available.\r\n";
        var harness = new WingetHarness
        {
            RunHandler = (_, _, _) =>
                Task.FromResult((true, 0, output, string.Empty, (string?)null)),
        };
        var service = harness.CreateService();

        var (succeeded, items, message) = await service.ListUpgradesAsync(
            TestContext.Current.CancellationToken
        );

        Assert.True(succeeded, message);
        Assert.Single(items);
        Assert.Equal("7zip.7zip", items[0].PackageId);
        Assert.Equal(
            ["upgrade", "--accept-source-agreements", "--disable-interactivity"],
            Assert.Single(harness.Calls)
        );
    }

    [Fact]
    public async Task ExecuteAndQueryMethods_WhenPostStartErrorOccurs_SurfaceStartError()
    {
        const string postStartError = "pipe error";
        var harness = new WingetHarness
        {
            RunHandler = (_, _, _) =>
                Task.FromResult<(bool, int, string, string, string?)>(
                    (true, -1, string.Empty, string.Empty, postStartError)
                ),
        };
        var service = harness.CreateService();
        var ct = TestContext.Current.CancellationToken;

        var availability = await service.CheckAvailabilityAsync(ct);
        Assert.False(availability.IsAvailable);
        Assert.Contains(postStartError, availability.Message, StringComparison.Ordinal);

        var (succeeded, items, listMessage) = await service.ListUpgradesAsync(ct);
        Assert.False(succeeded);
        Assert.Empty(items);
        Assert.Contains(postStartError, listMessage, StringComparison.Ordinal);

        var installResult = await service.InstallPackageAsync("7zip.7zip", progress: null, ct);
        Assert.False(installResult.Succeeded);
        Assert.False(installResult.WasCancelled);
        Assert.Equal(-1, installResult.ExitCode);
        Assert.Contains(postStartError, installResult.Summary, StringComparison.Ordinal);
        Assert.Contains(
            installResult.LogLines,
            line => line.Contains(postStartError, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ParseUpgradeTable_OverflowedAndCjkShiftedRows_UsesRightAnchorFallback()
    {
        const string output =
            "Name                    Id               Version  Available  Source\r\n"
            + "-------------------------------------------------------------------\r\n"
            + "日本語アプリの長い名前テキストテスト Vendor.CjkApp < 2.0 2.1.0 winget\r\n"
            + "Very Long App Name OverflowingColumn 9WZDNCRFJ3TJ 1.2.3 1.3.0 msstore\r\n"
            + "2 upgrades available.\r\n";

        var items = WingetCatalogService.ParseUpgradeTable(output);

        Assert.Equal(2, items.Count);
        Assert.Equal(
            new WingetUpgradeItem(
                "日本語アプリの長い名前テキストテスト",
                "Vendor.CjkApp",
                "< 2.0",
                "2.1.0",
                "winget"
            ),
            items[0]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Very Long App Name OverflowingColumn",
                "9WZDNCRFJ3TJ",
                "1.2.3",
                "1.3.0",
                "msstore"
            ),
            items[1]
        );
    }

    [Fact]
    public void ParseUpgradeTable_FourColumnsWithoutSource_ParsesWithEmptySource()
    {
        const string output =
            "Name                  Id                  Version  Available\r\n"
            + "------------------------------------------------------------\r\n"
            + "7-Zip 23.01 (x64)     7zip.7zip           23.01    24.09\r\n"
            + "Shifted App Name BeyondColumnLimit Example.App < 1.0 1.2.0\r\n"
            + "2 upgrades available.\r\n";

        var items = WingetCatalogService.ParseUpgradeTable(output);

        Assert.Equal(2, items.Count);
        Assert.Equal(
            new WingetUpgradeItem("7-Zip 23.01 (x64)", "7zip.7zip", "23.01", "24.09", string.Empty),
            items[0]
        );
        Assert.Equal(
            new WingetUpgradeItem(
                "Shifted App Name BeyondColumnLimit",
                "Example.App",
                "< 1.0",
                "1.2.0",
                string.Empty
            ),
            items[1]
        );
    }

    [Fact]
    public async Task DrainStreamTasksAsync_WhenStreamNeverCompletes_ReturnsPromptlyWithoutThrowing()
    {
        var neverCompleting = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var exception = await Record.ExceptionAsync(() =>
            WingetCatalogService
                .DrainStreamTasksAsync(
                    Task.CompletedTask,
                    neverCompleting.Task,
                    TimeSpan.FromMilliseconds(50)
                )
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)
        );

        Assert.Null(exception);
    }

    [Fact]
    public async Task DrainStreamTasksAsync_WhenStreamFaultsWithUnexpectedException_CompletesWithoutThrowing()
    {
        var faulted = Task.FromException(new InvalidOperationException("boom"));

        var exception = await Record.ExceptionAsync(() =>
            WingetCatalogService
                .DrainStreamTasksAsync(Task.CompletedTask, faulted, TimeSpan.FromSeconds(1))
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken)
        );

        Assert.Null(exception);
    }

    private sealed class SyncProgress(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }

    private sealed class WingetHarness
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Func<
            IReadOnlyList<string>,
            IProgress<string>?,
            CancellationToken,
            Task<(bool Started, int ExitCode, string StdOut, string StdErr, string? StartError)>
        > RunHandler { get; init; } =
            (_, _, _) =>
                Task.FromResult((true, 0, string.Empty, string.Empty, (string?)null));

        public WingetCatalogService CreateService() =>
            new(
                (args, progress, ct) =>
                {
                    Calls.Add(args);
                    return RunHandler(args, progress, ct);
                },
                NullLogger<WingetCatalogService>.Instance
            );
    }
}
