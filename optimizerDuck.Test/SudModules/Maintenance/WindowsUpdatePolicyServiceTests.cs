using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using optimizerDuck.Services.System;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;

namespace optimizerDuck.Test.SudModules.Maintenance;

public sealed class WindowsUpdatePolicyServiceTests : IDisposable
{
    private const string AuSubKeyName = "AU";

    private readonly string _policyBaseSubKey;
    private readonly string _tempDir;
    private readonly string _undoStorePath;

    public WindowsUpdatePolicyServiceTests()
    {
        var token = Guid.NewGuid().ToString("N");
        _policyBaseSubKey = $@"Software\TestOptimizerDuck_WuPolicy_{token}";
        _tempDir = Path.Combine(Path.GetTempPath(), $"sud-wu-policy-tests-{token}");
        Directory.CreateDirectory(_tempDir);
        _undoStorePath = Path.Combine(_tempDir, "sud-wu-policy-undo.json");
    }

    public void Dispose()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(
                RegistryHive.CurrentUser,
                RegistryView.Registry64
            );
            baseKey.DeleteSubKeyTree(_policyBaseSubKey, throwOnMissingSubKey: false);
        }
        catch
        {
            // Best-effort registry cleanup.
        }

        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp directory cleanup.
        }
    }

    [Fact]
    public void ApplySecurityOnlyPolicy_OnWindowsHome_RefusesWithZeroPlaceboWarningAndTouchesNothing()
    {
        var service = CreateService(WindowsEdition.Home, "Windows Home (Core)");

        var statusBefore = service.GetStatus(_undoStorePath);
        Assert.False(statusBefore.IsEditionSupported);
        Assert.Contains("Home", statusBefore.EditionSupportMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "placebo",
            statusBefore.EditionSupportMessage,
            StringComparison.OrdinalIgnoreCase
        );

        var result = service.ApplySecurityOnlyPolicy(_undoStorePath);

        Assert.False(result.Succeeded);
        Assert.Equal(statusBefore.EditionSupportMessage, result.Message);
        Assert.False(File.Exists(_undoStorePath));
        Assert.False(SubKeyExists(""));
        Assert.False(SubKeyExists(AuSubKeyName));
    }

    [Fact]
    public void ApplySecurityOnlyPolicy_OnUnknownEdition_FailsClosedAndTouchesNothing()
    {
        var service = CreateService(WindowsEdition.Unknown, "Desconhecida");

        var statusBefore = service.GetStatus(_undoStorePath);
        Assert.False(statusBefore.IsEditionSupported);
        Assert.False(string.IsNullOrWhiteSpace(statusBefore.EditionSupportMessage));

        var result = service.ApplySecurityOnlyPolicy(_undoStorePath);

        Assert.False(result.Succeeded);
        Assert.Equal(statusBefore.EditionSupportMessage, result.Message);
        Assert.False(File.Exists(_undoStorePath));
        Assert.False(SubKeyExists(""));
        Assert.False(SubKeyExists(AuSubKeyName));
    }

    [Fact]
    public void ApplyAndRevert_WhenNoPriorValuesExisted_WritesAll5DwordsAndDeletesOnRevert()
    {
        var service = CreateService(WindowsEdition.Pro, "Windows Pro");

        var applyResult = service.ApplySecurityOnlyPolicy(_undoStorePath);

        Assert.True(applyResult.Succeeded, applyResult.Message);
        Assert.False(applyResult.RequiresRestart);
        Assert.True(File.Exists(_undoStorePath));

        AssertDwordValue("", "DeferFeatureUpdates", 1);
        AssertDwordValue("", "DeferFeatureUpdatesPeriodInDays", 365);
        AssertDwordValue("", "DeferQualityUpdates", 1);
        AssertDwordValue("", "DeferQualityUpdatesPeriodInDays", 4);
        AssertDwordValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 1);

        var activeStatus = service.GetStatus(_undoStorePath);
        Assert.True(activeStatus.IsEditionSupported);
        Assert.Equal(WindowsUpdatePolicyState.Active, activeStatus.State);
        Assert.True(activeStatus.HasUndoBaseline);
        Assert.Equal(365, activeStatus.DeferFeatureUpdatesDays);
        Assert.Equal(4, activeStatus.DeferQualityUpdatesDays);
        Assert.True(activeStatus.NoAutoRebootWithLoggedOnUsers);

        var revertResult = service.RevertPolicy(_undoStorePath);

        Assert.True(revertResult.Succeeded, revertResult.Message);
        Assert.False(File.Exists(_undoStorePath));
        AssertValueMissing("", "DeferFeatureUpdates");
        AssertValueMissing("", "DeferFeatureUpdatesPeriodInDays");
        AssertValueMissing("", "DeferQualityUpdates");
        AssertValueMissing("", "DeferQualityUpdatesPeriodInDays");
        AssertValueMissing(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers");

        var revertedStatus = service.GetStatus(_undoStorePath);
        Assert.Equal(WindowsUpdatePolicyState.Off, revertedStatus.State);
        Assert.False(revertedStatus.HasUndoBaseline);
        Assert.Null(revertedStatus.DeferFeatureUpdatesDays);
        Assert.Null(revertedStatus.DeferQualityUpdatesDays);
        Assert.Null(revertedStatus.NoAutoRebootWithLoggedOnUsers);
    }

    [Fact]
    public void ApplyAndRevert_WhenPriorCustomValuesExisted_RestoresExactPreviousValues()
    {
        SetValue("", "DeferFeatureUpdates", 0, RegistryValueKind.DWord);
        SetValue("", "DeferFeatureUpdatesPeriodInDays", 30, RegistryValueKind.DWord);
        SetValue("", "DeferQualityUpdates", 1, RegistryValueKind.DWord);
        SetValue("", "DeferQualityUpdatesPeriodInDays", 14, RegistryValueKind.DWord);
        SetValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 0, RegistryValueKind.DWord);

        var service = CreateService(WindowsEdition.Enterprise, "Windows Enterprise");

        var applyResult = service.ApplySecurityOnlyPolicy(_undoStorePath);
        Assert.True(applyResult.Succeeded, applyResult.Message);

        AssertDwordValue("", "DeferFeatureUpdates", 1);
        AssertDwordValue("", "DeferFeatureUpdatesPeriodInDays", 365);
        AssertDwordValue("", "DeferQualityUpdates", 1);
        AssertDwordValue("", "DeferQualityUpdatesPeriodInDays", 4);
        AssertDwordValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 1);

        var revertResult = service.RevertPolicy(_undoStorePath);
        Assert.True(revertResult.Succeeded, revertResult.Message);
        Assert.False(File.Exists(_undoStorePath));

        AssertDwordValue("", "DeferFeatureUpdates", 0);
        AssertDwordValue("", "DeferFeatureUpdatesPeriodInDays", 30);
        AssertDwordValue("", "DeferQualityUpdates", 1);
        AssertDwordValue("", "DeferQualityUpdatesPeriodInDays", 14);
        AssertDwordValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 0);
    }

    [Fact]
    public void ApplyTwice_PreservesOriginalFirstWriteWinsBaseline()
    {
        SetValue("", "DeferFeatureUpdates", 1, RegistryValueKind.DWord);
        SetValue("", "DeferFeatureUpdatesPeriodInDays", 60, RegistryValueKind.DWord);

        var service = CreateService(WindowsEdition.Education, "Windows Education");

        var firstApply = service.ApplySecurityOnlyPolicy(_undoStorePath);
        Assert.True(firstApply.Succeeded, firstApply.Message);

        var firstUndoJson = File.ReadAllText(_undoStorePath, Encoding.UTF8);
        var firstUndo = JsonSerializer.Deserialize<WindowsUpdatePolicyUndoState>(firstUndoJson);
        Assert.NotNull(firstUndo);

        // Simulate external drift before re-applying.
        SetValue("", "DeferFeatureUpdatesPeriodInDays", 180, RegistryValueKind.DWord);
        SetValue("", "DeferQualityUpdatesPeriodInDays", 7, RegistryValueKind.DWord);
        SetValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 0, RegistryValueKind.DWord);

        var secondApply = service.ApplySecurityOnlyPolicy(_undoStorePath);
        Assert.True(secondApply.Succeeded, secondApply.Message);

        var secondUndoJson = File.ReadAllText(_undoStorePath, Encoding.UTF8);
        var secondUndo = JsonSerializer.Deserialize<WindowsUpdatePolicyUndoState>(secondUndoJson);
        Assert.NotNull(secondUndo);
        Assert.Equal(firstUndo.AppliedAtUtc, secondUndo.AppliedAtUtc);
        Assert.Equal(firstUndo.Backups, secondUndo.Backups);

        var revertResult = service.RevertPolicy(_undoStorePath);
        Assert.True(revertResult.Succeeded, revertResult.Message);

        AssertDwordValue("", "DeferFeatureUpdates", 1);
        AssertDwordValue("", "DeferFeatureUpdatesPeriodInDays", 60);
        AssertValueMissing("", "DeferQualityUpdates");
        AssertValueMissing("", "DeferQualityUpdatesPeriodInDays");
        AssertValueMissing(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers");
    }

    [Fact]
    public void GetStatus_DistinguishesOffPartialAndActiveStates()
    {
        var service = CreateService(WindowsEdition.Server, "Windows Server");

        var offStatus = service.GetStatus(_undoStorePath);
        Assert.True(offStatus.IsEditionSupported);
        Assert.Equal(WindowsUpdatePolicyState.Off, offStatus.State);
        Assert.False(offStatus.HasUndoBaseline);
        Assert.Null(offStatus.DeferFeatureUpdatesDays);
        Assert.Null(offStatus.DeferQualityUpdatesDays);
        Assert.Null(offStatus.NoAutoRebootWithLoggedOnUsers);

        // Partial: only some target values exist.
        SetValue("", "DeferFeatureUpdates", 1, RegistryValueKind.DWord);
        SetValue("", "DeferFeatureUpdatesPeriodInDays", 120, RegistryValueKind.DWord);

        var partialStatus = service.GetStatus(_undoStorePath);
        Assert.Equal(WindowsUpdatePolicyState.Partial, partialStatus.State);
        Assert.Equal(120, partialStatus.DeferFeatureUpdatesDays);
        Assert.Null(partialStatus.DeferQualityUpdatesDays);
        Assert.Null(partialStatus.NoAutoRebootWithLoggedOnUsers);

        // Active: all 5 exact target DWORD values match.
        SetValue("", "DeferFeatureUpdatesPeriodInDays", 365, RegistryValueKind.DWord);
        SetValue("", "DeferQualityUpdates", 1, RegistryValueKind.DWord);
        SetValue("", "DeferQualityUpdatesPeriodInDays", 4, RegistryValueKind.DWord);
        SetValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 1, RegistryValueKind.DWord);

        var activeStatus = service.GetStatus(_undoStorePath);
        Assert.Equal(WindowsUpdatePolicyState.Active, activeStatus.State);
        Assert.Equal(365, activeStatus.DeferFeatureUpdatesDays);
        Assert.Equal(4, activeStatus.DeferQualityUpdatesDays);
        Assert.True(activeStatus.NoAutoRebootWithLoggedOnUsers);

        // Existing value with non-target data drops back to Partial.
        SetValue(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", 0, RegistryValueKind.DWord);

        var driftedStatus = service.GetStatus(_undoStorePath);
        Assert.Equal(WindowsUpdatePolicyState.Partial, driftedStatus.State);
        Assert.False(driftedStatus.NoAutoRebootWithLoggedOnUsers);
    }

    [Fact]
    public void RevertPolicy_WhenUndoFileCorruptOrMissing_FailsGracefullyWithoutDeletingCorruptFile()
    {
        var service = CreateService(WindowsEdition.Pro, "Windows Pro");

        var missingResult = service.RevertPolicy(_undoStorePath);
        Assert.False(missingResult.Succeeded);
        Assert.False(File.Exists(_undoStorePath));

        const string corruptContent = "{ invalid-json ";
        File.WriteAllText(
            _undoStorePath,
            corruptContent,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        var status = service.GetStatus(_undoStorePath);
        Assert.False(status.HasUndoBaseline);

        var corruptResult = service.RevertPolicy(_undoStorePath);
        Assert.False(corruptResult.Succeeded);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(corruptContent, File.ReadAllText(_undoStorePath, Encoding.UTF8));
    }

    [Fact]
    public void RevertPolicy_WhenUndoJsonIsTruncatedOrTargetsUnmanagedValue_FailsAsCorruptWithoutTouchingRegistry()
    {
        var service = CreateService(WindowsEdition.Pro, "Windows Pro");

        // Case 1: Truncated backup containing only 1 of the 5 managed targets.
        var truncatedState = new WindowsUpdatePolicyUndoState(
            DateTimeOffset.UtcNow,
            [new RegistryValueBackup("", "DeferFeatureUpdates", false, null, null)]
        );
        var truncatedJson = JsonSerializer.Serialize(truncatedState);
        File.WriteAllText(
            _undoStorePath,
            truncatedJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        var truncatedResult = service.RevertPolicy(_undoStorePath);
        Assert.False(truncatedResult.Succeeded);
        Assert.Contains("corrompido", truncatedResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(truncatedJson, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.False(SubKeyExists(""));

        // Case 2: 5 entries where one targets an unmanaged value name.
        var unmanagedState = new WindowsUpdatePolicyUndoState(
            DateTimeOffset.UtcNow,
            [
                new RegistryValueBackup("", "DeferFeatureUpdates", false, null, null),
                new RegistryValueBackup("", "DeferFeatureUpdatesPeriodInDays", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdates", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdatesPeriodInDays", false, null, null),
                new RegistryValueBackup("", "TargetReleaseVersionInfo", true, "String", "24H2"),
            ]
        );
        var unmanagedJson = JsonSerializer.Serialize(unmanagedState);
        File.WriteAllText(
            _undoStorePath,
            unmanagedJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        var unmanagedResult = service.RevertPolicy(_undoStorePath);
        Assert.False(unmanagedResult.Succeeded);
        Assert.Contains("corrompido", unmanagedResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(unmanagedJson, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.False(SubKeyExists(""));

        // Case 3: 5 entries with a duplicate target (missing AU\NoAutoRebootWithLoggedOnUsers).
        var duplicateState = new WindowsUpdatePolicyUndoState(
            DateTimeOffset.UtcNow,
            [
                new RegistryValueBackup("", "DeferFeatureUpdates", false, null, null),
                new RegistryValueBackup("", "DeferFeatureUpdates", false, null, null),
                new RegistryValueBackup("", "DeferFeatureUpdatesPeriodInDays", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdates", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdatesPeriodInDays", false, null, null),
            ]
        );
        var duplicateJson = JsonSerializer.Serialize(duplicateState);
        File.WriteAllText(
            _undoStorePath,
            duplicateJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        var duplicateResult = service.RevertPolicy(_undoStorePath);
        Assert.False(duplicateResult.Succeeded);
        Assert.Contains("corrompido", duplicateResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(duplicateJson, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.False(SubKeyExists(""));
    }

    [Fact]
    public void RevertPolicy_WhenUndoJsonHasNullMultiStringElement_FailsAsCorruptWithoutThrowing()
    {
        var service = CreateService(WindowsEdition.Pro, "Windows Pro");

        var nullMultiState = new WindowsUpdatePolicyUndoState(
            DateTimeOffset.UtcNow,
            [
                new RegistryValueBackup("", "DeferFeatureUpdates", true, "MultiString", "[\"a\", null]"),
                new RegistryValueBackup("", "DeferFeatureUpdatesPeriodInDays", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdates", false, null, null),
                new RegistryValueBackup("", "DeferQualityUpdatesPeriodInDays", false, null, null),
                new RegistryValueBackup(AuSubKeyName, "NoAutoRebootWithLoggedOnUsers", false, null, null),
            ]
        );
        var json = JsonSerializer.Serialize(nullMultiState);
        File.WriteAllText(
            _undoStorePath,
            json,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );

        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        var result = service.RevertPolicy(_undoStorePath);
        Assert.False(result.Succeeded);
        Assert.Contains("corrompido", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(json, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.False(SubKeyExists(""));
    }

    private WindowsUpdatePolicyService CreateService(
        WindowsEdition edition,
        string editionDisplay
    ) =>
        new(
            getWindowsEdition: () => edition,
            getEditionDisplay: () => editionDisplay,
            registryHive: RegistryHive.CurrentUser,
            policyBaseSubKey: _policyBaseSubKey,
            logger: NullLogger<WindowsUpdatePolicyService>.Instance
        );

    private string FullSubKeyPath(string relativeSubKey) =>
        string.IsNullOrEmpty(relativeSubKey)
            ? _policyBaseSubKey
            : $@"{_policyBaseSubKey}\{relativeSubKey}";

    private bool SubKeyExists(string relativeSubKey)
    {
        using var baseKey = RegistryKey.OpenBaseKey(
            RegistryHive.CurrentUser,
            RegistryView.Registry64
        );
        using var subKey = baseKey.OpenSubKey(FullSubKeyPath(relativeSubKey), writable: false);
        return subKey is not null;
    }

    private void SetValue(
        string relativeSubKey,
        string valueName,
        object value,
        RegistryValueKind kind
    )
    {
        using var baseKey = RegistryKey.OpenBaseKey(
            RegistryHive.CurrentUser,
            RegistryView.Registry64
        );
        using var subKey = baseKey.CreateSubKey(FullSubKeyPath(relativeSubKey), writable: true);
        Assert.NotNull(subKey);
        subKey.SetValue(valueName, value, kind);
    }

    private void AssertDwordValue(string relativeSubKey, string valueName, int expected)
    {
        using var baseKey = RegistryKey.OpenBaseKey(
            RegistryHive.CurrentUser,
            RegistryView.Registry64
        );
        using var subKey = baseKey.OpenSubKey(FullSubKeyPath(relativeSubKey), writable: false);
        Assert.NotNull(subKey);
        Assert.Equal(RegistryValueKind.DWord, subKey.GetValueKind(valueName));
        var actual = subKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        Assert.Equal(expected, actual);
    }

    private void AssertValueMissing(string relativeSubKey, string valueName)
    {
        using var baseKey = RegistryKey.OpenBaseKey(
            RegistryHive.CurrentUser,
            RegistryView.Registry64
        );
        using var subKey = baseKey.OpenSubKey(FullSubKeyPath(relativeSubKey), writable: false);
        if (subKey is null)
            return;

        Assert.Null(
            subKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
        );
    }
}
