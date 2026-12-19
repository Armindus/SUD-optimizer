using System.IO;
using System.Text;
using System.Text.Json;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Diagnostics.Services;

namespace optimizerDuck.Test.SudModules.Diagnostics;

public sealed class CpuHogRadarServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _undoStorePath;

    public CpuHogRadarServiceTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "sud-radar-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
        _undoStorePath = Path.Combine(_tempDir, "sud-radar-undo.json");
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
    public void ScanCpuHogs_ReturnsOnlyExistingItemsAndIncludesReversibleDisabledItems()
    {
        var services = new Dictionary<string, (bool Exists, bool IsActive, string? StartupState)>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            ["ESRV_SVC_QUEENCREEK"] = (true, true, "Automatic"),
            ["Razer Chroma SDK Server"] = (true, false, "Disabled"),
        };

        var tasks = new Dictionary<string, (bool Exists, bool IsEnabled)>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            ["P508PowerAgent_sdk"] = (true, true),
        };

        var service = CreateService(
            readServiceState: name =>
                services.TryGetValue(name, out var state) ? state : (false, false, null),
            readTaskState: name =>
                tasks.TryGetValue(name, out var state) ? state : (false, false)
        );

        var initialScan = service.ScanCpuHogs(_undoStorePath);
        Assert.Equal(3, initialScan.Count);
        Assert.Contains(
            initialScan,
            i =>
                i.TargetName == "ESRV_SVC_QUEENCREEK"
                && i.Kind == CpuHogTargetKind.WindowsService
                && i.IsActive
                && !i.HasUndoBaseline
        );
        Assert.Contains(
            initialScan,
            i =>
                i.TargetName == "Razer Chroma SDK Server"
                && i.Kind == CpuHogTargetKind.WindowsService
                && !i.IsActive
                && !i.HasUndoBaseline
        );
        Assert.Contains(
            initialScan,
            i =>
                i.TargetName == "P508PowerAgent_sdk"
                && i.Kind == CpuHogTargetKind.ScheduledTask
                && i.IsActive
                && !i.HasUndoBaseline
        );

        // Seed an undo baseline for a task that no longer exists on the host so it stays revertible.
        var removedTaskEntry = new Dictionary<string, CpuHogUndoEntry>(
            StringComparer.OrdinalIgnoreCase
        )
        {
            ["task:USER_ESRV_SVC_QUEENCREEK"] = new(
                "task:USER_ESRV_SVC_QUEENCREEK",
                CpuHogTargetKind.ScheduledTask,
                "USER_ESRV_SVC_QUEENCREEK",
                bool.TrueString
            ),
        };
        File.WriteAllText(
            _undoStorePath,
            JsonSerializer.Serialize(removedTaskEntry),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        var scanWithBaseline = service.ScanCpuHogs(_undoStorePath);
        Assert.Equal(4, scanWithBaseline.Count);
        var reversibleMissing = Assert.Single(
            scanWithBaseline,
            i => i.TargetName == "USER_ESRV_SVC_QUEENCREEK"
        );
        Assert.False(reversibleMissing.IsActive);
        Assert.True(reversibleMissing.HasUndoBaseline);
    }

    [Fact]
    public void DetectDuplicateApps_FlagsMultipleRevoVersionsConflictingAntivirusAndOverlappingRgbSuites()
    {
        var service = CreateService();

        var installedApps = new[]
        {
            "Revo Uninstaller 2.4.5",
            "Revo Uninstaller Pro 5.2.0",
            "7-Zip 24.09",
            "7-Zip 24.09",
            "Windows Defender",
            "Kaspersky Standard",
            "Malwarebytes version 5.1",
            "Norton 360",
            "Razer Synapse 3",
            "ASUS Armoury Crate",
            "Corsair iCUE 5",
            "Reset Tool 1.0",
            "Average Joe Notes",
        };

        var groups = service.DetectDuplicateApps(installedApps);

        var revo = Assert.Single(groups, g => g.FamilyName.Contains("Revo Uninstaller"));
        Assert.Equal(2, revo.InstalledVersions.Count);
        Assert.Contains("Revo Uninstaller 2.4.5", revo.InstalledVersions);
        Assert.Contains("Revo Uninstaller Pro 5.2.0", revo.InstalledVersions);
        Assert.False(string.IsNullOrWhiteSpace(revo.Recommendation));

        Assert.DoesNotContain(groups, g => g.FamilyName.Contains("7-Zip"));

        var avConflict = Assert.Single(
            groups,
            g => g.FamilyName.Contains("Antivírus", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(3, avConflict.InstalledVersions.Count);
        Assert.DoesNotContain(
            avConflict.InstalledVersions,
            v => v.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(
            avConflict.InstalledVersions,
            v => v.Contains("Reset Tool", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(
            avConflict.InstalledVersions,
            v => v.Contains("Average Joe", StringComparison.OrdinalIgnoreCase)
        );

        var rgbConflict = Assert.Single(
            groups,
            g => g.FamilyName.Contains("RGB", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(3, rgbConflict.InstalledVersions.Count);
        Assert.Contains("Razer Synapse 3", rgbConflict.InstalledVersions);
        Assert.Contains("ASUS Armoury Crate", rgbConflict.InstalledVersions);
        Assert.Contains("Corsair iCUE 5", rgbConflict.InstalledVersions);
    }

    [Fact]
    public async Task DisableAndRevertCpuHog_PreservesFirstWriteWinsBaselineAndRestoresOriginalMode()
    {
        var currentStartup = "Automatic";
        var setCalls = new List<(string Target, string Mode)>();

        var service = CreateService(
            readServiceState: name =>
                name == "ESRV_SVC_QUEENCREEK"
                    ? (true, currentStartup != "Disabled", currentStartup)
                    : (false, false, null),
            setServiceState: (name, mode, _) =>
            {
                setCalls.Add((name, mode));
                currentStartup = mode;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        var item = Assert.Single(service.ScanCpuHogs(_undoStorePath));
        Assert.Equal("ESRV_SVC_QUEENCREEK", item.TargetName);
        Assert.True(item.IsActive);

        var firstDisable = await service.DisableCpuHogAsync(
            item,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(firstDisable.Succeeded);
        Assert.Null(firstDisable.ErrorMessage);
        Assert.Equal("Disabled", currentStartup);

        // Disable a second time while already Disabled: baseline MUST remain "Automatic".
        var secondDisable = await service.DisableCpuHogAsync(
            item,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(secondDisable.Succeeded);

        var persistedAfterSecond = ReadUndoStore();
        Assert.True(persistedAfterSecond.TryGetValue(item.Id, out var entry));
        Assert.Equal("Automatic", entry.PreviousState);

        var revertResult = await service.RevertCpuHogAsync(
            item.Id,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(revertResult.Succeeded);
        Assert.Null(revertResult.ErrorMessage);
        Assert.Equal("Automatic", currentStartup);
        Assert.Empty(ReadUndoStore());
        Assert.Equal(
            [("ESRV_SVC_QUEENCREEK", "Disabled"), ("ESRV_SVC_QUEENCREEK", "Automatic")],
            setCalls
        );
    }

    [Fact]
    public async Task DisableCpuHog_WhenAccessDeniedOrMissing_DoesNotPersistUndoBaseline()
    {
        var service = CreateService(
            readServiceState: name =>
                name switch
                {
                    "ESRV_SVC_QUEENCREEK" => (true, true, "Automatic"),
                    _ => (false, false, null),
                },
            setServiceState: (_, _, _) =>
                Task.FromResult<(bool, string?)>((false, "Access denied")),
            readTaskState: _ => (false, false)
        );

        var existingServiceItem = new CpuHogItem(
            "svc:ESRV_SVC_QUEENCREEK",
            "Intel Energy Server / Telemetry",
            CpuHogTargetKind.WindowsService,
            "ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Reason",
            true,
            false
        );

        var deniedResult = await service.DisableCpuHogAsync(
            existingServiceItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.False(deniedResult.Succeeded);
        Assert.Contains("Access denied", deniedResult.ErrorMessage);
        Assert.False(File.Exists(_undoStorePath));

        var missingServiceItem = existingServiceItem with
        {
            Id = "svc:IntelCollectorService",
            TargetName = "IntelCollectorService",
        };
        var missingServiceResult = await service.DisableCpuHogAsync(
            missingServiceItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.False(missingServiceResult.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(missingServiceResult.ErrorMessage));
        Assert.False(File.Exists(_undoStorePath));

        var missingTaskItem = new CpuHogItem(
            "task:USER_ESRV_SVC_QUEENCREEK",
            "Tarefa Intel Telemetry",
            CpuHogTargetKind.ScheduledTask,
            "USER_ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Reason",
            true,
            false
        );
        var missingTaskResult = await service.DisableCpuHogAsync(
            missingTaskItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.False(missingTaskResult.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(missingTaskResult.ErrorMessage));
        Assert.False(File.Exists(_undoStorePath));
    }

    [Fact]
    public async Task DisableCpuHog_WhenUndoStoreLocked_RollsBackAndReturnsError()
    {
        var currentStartup = "Automatic";
        var setCalls = new List<string>();

        File.WriteAllText(_undoStorePath, "{}");

        var service = CreateService(
            readServiceState: name =>
                name == "ESRV_SVC_QUEENCREEK"
                    ? (true, currentStartup != "Disabled", currentStartup)
                    : (false, false, null),
            setServiceState: (_, mode, _) =>
            {
                setCalls.Add(mode);
                currentStartup = mode;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        var item = new CpuHogItem(
            "svc:ESRV_SVC_QUEENCREEK",
            "Intel Energy Server / Telemetry",
            CpuHogTargetKind.WindowsService,
            "ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Reason",
            true,
            false
        );

        CpuHogActionResult result;
        using (new FileStream(_undoStorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = await service.DisableCpuHogAsync(
                item,
                _undoStorePath,
                TestContext.Current.CancellationToken
            );
        }

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(["Disabled", "Automatic"], setCalls);
        Assert.Equal("Automatic", currentStartup);
    }

    [Fact]
    public async Task RevertCpuHog_WhenUndoStoreLocked_ReturnsStoreErrorNotMissingBaseline()
    {
        var seeded = new Dictionary<string, CpuHogUndoEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["svc:ESRV_SVC_QUEENCREEK"] = new(
                "svc:ESRV_SVC_QUEENCREEK",
                CpuHogTargetKind.WindowsService,
                "ESRV_SVC_QUEENCREEK",
                "Automatic"
            ),
        };
        File.WriteAllText(_undoStorePath, JsonSerializer.Serialize(seeded));

        var setterInvoked = false;
        var service = CreateService(
            setServiceState: (_, _, _) =>
            {
                setterInvoked = true;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        CpuHogActionResult result;
        using (new FileStream(_undoStorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = await service.RevertCpuHogAsync(
                "svc:ESRV_SVC_QUEENCREEK",
                _undoStorePath,
                TestContext.Current.CancellationToken
            );
        }

        Assert.False(result.Succeeded);
        Assert.False(setterInvoked);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(
            "Nenhum ponto de reversão",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task DisableAndRevertScheduledTask_WorksReversibly()
    {
        var taskEnabled = true;
        var taskCalls = new List<(string Target, bool Enabled)>();

        var service = CreateService(
            readTaskState: name =>
                name == "P508PowerAgent_sdk" ? (true, taskEnabled) : (false, false),
            setTaskEnabled: (name, enabled, _) =>
            {
                taskCalls.Add((name, enabled));
                taskEnabled = enabled;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        var item = Assert.Single(service.ScanCpuHogs(_undoStorePath));
        Assert.Equal(CpuHogTargetKind.ScheduledTask, item.Kind);
        Assert.Equal("P508PowerAgent_sdk", item.TargetName);
        Assert.True(item.IsActive);

        var disableResult = await service.DisableCpuHogAsync(
            item,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(disableResult.Succeeded);
        Assert.False(taskEnabled);

        var afterDisable = ReadUndoStore();
        Assert.True(afterDisable.TryGetValue(item.Id, out var entry));
        Assert.Equal(bool.TrueString, entry.PreviousState);

        var revertResult = await service.RevertCpuHogAsync(
            item.Id,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(revertResult.Succeeded);
        Assert.True(taskEnabled);
        Assert.Empty(ReadUndoStore());
        Assert.Equal(
            [("P508PowerAgent_sdk", false), ("P508PowerAgent_sdk", true)],
            taskCalls
        );
    }

    [Fact]
    public async Task RevertCpuHog_WhenRestoreFails_KeepsUndoBaseline()
    {
        var seeded = new Dictionary<string, CpuHogUndoEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["svc:ESRV_SVC_QUEENCREEK"] = new(
                "svc:ESRV_SVC_QUEENCREEK",
                CpuHogTargetKind.WindowsService,
                "ESRV_SVC_QUEENCREEK",
                "Automatic"
            ),
        };
        File.WriteAllText(_undoStorePath, JsonSerializer.Serialize(seeded));

        var service = CreateService(
            setServiceState: (_, _, _) =>
                Task.FromResult<(bool, string?)>((false, "Restore denied"))
        );

        var result = await service.RevertCpuHogAsync(
            "svc:ESRV_SVC_QUEENCREEK",
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.Contains("Restore denied", result.ErrorMessage);
        Assert.True(ReadUndoStore().ContainsKey("svc:ESRV_SVC_QUEENCREEK"));
    }

    [Fact]
    public async Task RevertCpuHog_WhenUndoStoreContainsCorruptJson_ReturnsStoreErrorNotMissingBaseline()
    {
        File.WriteAllText(_undoStorePath, "{ invalid json", Encoding.UTF8);

        var setterInvoked = false;
        var service = CreateService(
            readServiceState: name =>
                name == "ESRV_SVC_QUEENCREEK"
                    ? (true, true, "Automatic")
                    : (false, false, null),
            setServiceState: (_, _, _) =>
            {
                setterInvoked = true;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        // Scan must stay non-throwing even when the store is malformed.
        var scan = service.ScanCpuHogs(_undoStorePath);
        Assert.Single(scan);

        var result = await service.RevertCpuHogAsync(
            "svc:ESRV_SVC_QUEENCREEK",
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.False(result.Succeeded);
        Assert.False(setterInvoked);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain(
            "Nenhum ponto de reversão",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Contains(
            "Não foi possível ler o arquivo de reversão",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
        // LoadStrict must not create corrupt backup files.
        Assert.Empty(Directory.GetFiles(_tempDir, "*.corrupt-*.bak"));
    }

    [Fact]
    public async Task DisableCpuHog_WhenAlreadyDisabled_ReturnsSuccessWithoutCallingSetterOrWritingUndoBaseline()
    {
        var serviceSetterCalled = false;
        var taskSetterCalled = false;

        var service = CreateService(
            readServiceState: name =>
                name == "ESRV_SVC_QUEENCREEK"
                    ? (true, false, "Disabled")
                    : (false, false, null),
            setServiceState: (_, _, _) =>
            {
                serviceSetterCalled = true;
                return Task.FromResult<(bool, string?)>((true, null));
            },
            readTaskState: name =>
                name == "P508PowerAgent_sdk" ? (true, false) : (false, false),
            setTaskEnabled: (_, _, _) =>
            {
                taskSetterCalled = true;
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        var serviceItem = new CpuHogItem(
            "svc:ESRV_SVC_QUEENCREEK",
            "Intel Energy Server / Telemetry",
            CpuHogTargetKind.WindowsService,
            "ESRV_SVC_QUEENCREEK",
            "Telemetria Intel",
            "Reason",
            false,
            false
        );
        var taskItem = new CpuHogItem(
            "task:P508PowerAgent_sdk",
            "ASUS Armoury Power Agent",
            CpuHogTargetKind.ScheduledTask,
            "P508PowerAgent_sdk",
            "Bloatware Fabricante",
            "Reason",
            false,
            false
        );

        var serviceResult = await service.DisableCpuHogAsync(
            serviceItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        var taskResult = await service.DisableCpuHogAsync(
            taskItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(serviceResult.Succeeded);
        Assert.Null(serviceResult.ErrorMessage);
        Assert.True(taskResult.Succeeded);
        Assert.Null(taskResult.ErrorMessage);
        Assert.False(serviceSetterCalled);
        Assert.False(taskSetterCalled);
        Assert.False(File.Exists(_undoStorePath));
    }

    [Fact]
    public void DetectDuplicateApps_ExcludesAvastAndAvgCompanionAppsFromAntivirusConflict()
    {
        var service = CreateService();

        var installedApps = new[]
        {
            "Norton 360",
            "Avast Secure Browser",
            "AVG Secure Browser",
            "Avast Cleanup Premium",
            "AVG Driver Updater",
            "Norton Password Manager",
            "Avast BreachGuard",
            "Kaspersky VPN",
        };

        var groups = service.DetectDuplicateApps(installedApps);

        Assert.DoesNotContain(
            groups,
            g => g.FamilyName.Contains("Antivírus", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task RevertAndScan_WhenUndoStoreContainsNullEntry_HandlesSafelyWithoutThrowing()
    {
        File.WriteAllText(
            _undoStorePath,
            """{"svc:ESRV_SVC_QUEENCREEK": null}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        var serviceState = (Exists: true, IsActive: true, StartupState: (string?)"Automatic");
        var setterInvoked = false;
        var service = CreateService(
            readServiceState: name =>
                name == "ESRV_SVC_QUEENCREEK" ? serviceState : (false, false, null),
            setServiceState: (_, mode, _) =>
            {
                setterInvoked = true;
                serviceState = (true, mode != "Disabled", mode);
                return Task.FromResult<(bool, string?)>((true, null));
            }
        );

        var scan = service.ScanCpuHogs(_undoStorePath);
        var scannedItem = Assert.Single(scan);
        Assert.False(scannedItem.HasUndoBaseline);

        var revertResult = await service.RevertCpuHogAsync(
            "svc:ESRV_SVC_QUEENCREEK",
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.False(revertResult.Succeeded);
        Assert.False(setterInvoked);
        Assert.False(string.IsNullOrWhiteSpace(revertResult.ErrorMessage));
        Assert.Contains(
            "Não foi possível ler o arquivo de reversão",
            revertResult.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Empty(Directory.GetFiles(_tempDir, "*.corrupt-*.bak"));

        // Mutation path backs up the corrupt file with null entry and persists the fresh baseline.
        var disableResult = await service.DisableCpuHogAsync(
            scannedItem,
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(disableResult.Succeeded);
        Assert.Single(Directory.GetFiles(_tempDir, "*.corrupt-*.bak"));
        var persisted = ReadUndoStore();
        Assert.True(persisted.TryGetValue("svc:ESRV_SVC_QUEENCREEK", out var entry));
        Assert.NotNull(entry);
        Assert.Equal("Automatic", entry.PreviousState);
    }

    private Dictionary<string, CpuHogUndoEntry> ReadUndoStore()
    {
        var json = File.ReadAllText(_undoStorePath, Encoding.UTF8);
        var parsed = JsonSerializer.Deserialize<Dictionary<string, CpuHogUndoEntry>>(json);
        Assert.NotNull(parsed);
        return new Dictionary<string, CpuHogUndoEntry>(parsed, StringComparer.OrdinalIgnoreCase);
    }

    private static CpuHogRadarService CreateService(
        Func<string, (bool Exists, bool IsActive, string? StartupState)>? readServiceState = null,
        Func<string, string, CancellationToken, Task<(bool Succeeded, string? Error)>>? setServiceState = null,
        Func<string, (bool Exists, bool IsEnabled)>? readTaskState = null,
        Func<string, bool, CancellationToken, Task<(bool Succeeded, string? Error)>>? setTaskEnabled = null,
        Func<IReadOnlyList<string>>? readInstalledAppNames = null
    ) =>
        new(
            readServiceState ?? (_ => (false, false, null)),
            setServiceState ?? ((_, _, _) => Task.FromResult<(bool, string?)>((true, null))),
            readTaskState ?? (_ => (false, false)),
            setTaskEnabled ?? ((_, _, _) => Task.FromResult<(bool, string?)>((true, null))),
            readInstalledAppNames ?? (() => [])
        );
}
