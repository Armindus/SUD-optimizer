using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using optimizerDuck.Domain.Execution;
using optimizerDuck.Domain.Optimizations.Models.Power;
using optimizerDuck.SudModules.Maintenance.Models;
using optimizerDuck.SudModules.Maintenance.Services;

namespace optimizerDuck.Test.SudModules.Maintenance;

public sealed class SudPowerPlanServiceTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _tempDir;
    private readonly string _undoStorePath;

    public SudPowerPlanServiceTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "sud-powerplan-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_tempDir);
        _undoStorePath = Path.Combine(_tempDir, "sud-powerplan-undo.json");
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
    public async Task ApplySudUltimateAsync_Desktop_CreatesSchemeConfiguresAcAndDcOffAndPersistsUndo()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var service = env.CreateService();

        var result = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Message);
        Assert.NotNull(env.CreatedSchemeId);
        Assert.Equal([SudPowerPlanService.UltimatePerformanceGuid], env.DuplicateAttempts);
        Assert.Equal(env.CreatedSchemeId, env.ActiveSchemeId);

        var pcie = env.GetSetting(
            env.CreatedSchemeId.Value,
            SudPowerPlanService.SubgroupPciExpressGuid,
            SudPowerPlanService.SettingPcieAspmGuid
        );
        Assert.Equal((0u, 0u), pcie);

        var usb = env.GetSetting(
            env.CreatedSchemeId.Value,
            SudPowerPlanService.SubgroupUsbGuid,
            SudPowerPlanService.SettingUsbSelectiveSuspendGuid
        );
        Assert.Equal((0u, 0u), usb);

        Assert.True(File.Exists(_undoStorePath));
        var undo = JsonSerializer.Deserialize<SudPowerPlanUndoState>(
            File.ReadAllText(_undoStorePath, Encoding.UTF8),
            JsonOptions
        );
        Assert.NotNull(undo);
        Assert.Equal(SudPowerPlanService.BalancedGuid, undo.PreviousActiveSchemeId);
        Assert.Equal(env.CreatedSchemeId.Value, undo.SudSchemeId);
        Assert.True(undo.CreatedBySud);

        var status = service.GetStatus(_undoStorePath);
        Assert.True(status.IsSudUltimateActive);
        Assert.True(status.HasUndoBaseline);
        Assert.Equal(SudPowerPlanService.BalancedGuid, status.PreviousSchemeId);
        Assert.False(status.IsLaptop);
        Assert.Equal(0u, status.PcieAspmAc);
        Assert.Equal(0u, status.PcieAspmDc);
        Assert.Equal(0u, status.UsbSuspendAc);
        Assert.Equal(0u, status.UsbSuspendDc);
    }

    [Fact]
    public async Task ApplySudUltimateAsync_Laptop_KeepsDcBatterySavingsEnabled()
    {
        var env = new FakePowerEnvironment(isLaptop: true);
        var service = env.CreateService();

        var result = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Message);
        Assert.NotNull(env.CreatedSchemeId);
        Assert.Equal(env.CreatedSchemeId, env.ActiveSchemeId);

        var pcie = env.GetSetting(
            env.CreatedSchemeId.Value,
            SudPowerPlanService.SubgroupPciExpressGuid,
            SudPowerPlanService.SettingPcieAspmGuid
        );
        Assert.Equal((0u, 1u), pcie);

        var usb = env.GetSetting(
            env.CreatedSchemeId.Value,
            SudPowerPlanService.SubgroupUsbGuid,
            SudPowerPlanService.SettingUsbSelectiveSuspendGuid
        );
        Assert.Equal((0u, 1u), usb);

        var status = service.GetStatus(_undoStorePath);
        Assert.True(status.IsLaptop);
        Assert.True(status.IsSudUltimateActive);
        Assert.Equal(0u, status.PcieAspmAc);
        Assert.Equal(1u, status.PcieAspmDc);
        Assert.Equal(0u, status.UsbSuspendAc);
        Assert.Equal(1u, status.UsbSuspendDc);
    }

    [Fact]
    public async Task ApplySudUltimateAsync_FallsBackFromUltimateToHighPerformanceWhenHidden()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        env.HiddenTemplateSchemes.Add(SudPowerPlanService.UltimatePerformanceGuid);
        var service = env.CreateService();

        var result = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(
            [
                SudPowerPlanService.UltimatePerformanceGuid,
                SudPowerPlanService.HighPerformanceGuid,
            ],
            env.DuplicateAttempts
        );
        Assert.NotNull(env.CreatedSchemeId);
        Assert.Equal(env.CreatedSchemeId, env.ActiveSchemeId);
    }

    [Fact]
    public async Task ApplySudUltimateAsync_CalledTwice_ReusesExistingSudSchemeAndPreservesOriginalUndoBaseline()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var service = env.CreateService();

        var firstResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(firstResult.Succeeded, firstResult.Message);
        var firstSchemeId = env.CreatedSchemeId;
        Assert.NotNull(firstSchemeId);
        var firstUndo = JsonSerializer.Deserialize<SudPowerPlanUndoState>(
            File.ReadAllText(_undoStorePath, Encoding.UTF8),
            JsonOptions
        );
        Assert.NotNull(firstUndo);

        // Simulate switching temporarily to High Performance before clicking Apply a second time.
        env.ActiveSchemeId = SudPowerPlanService.HighPerformanceGuid;

        var secondResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(secondResult.Succeeded, secondResult.Message);
        Assert.Single(env.DuplicateAttempts);
        Assert.Equal(firstSchemeId, env.ActiveSchemeId);

        var secondUndo = JsonSerializer.Deserialize<SudPowerPlanUndoState>(
            File.ReadAllText(_undoStorePath, Encoding.UTF8),
            JsonOptions
        );
        Assert.NotNull(secondUndo);
        Assert.Equal(firstUndo.PreviousActiveSchemeId, secondUndo.PreviousActiveSchemeId);
        Assert.Equal(SudPowerPlanService.BalancedGuid, secondUndo.PreviousActiveSchemeId);
        Assert.Equal(firstUndo.SudSchemeId, secondUndo.SudSchemeId);
        Assert.Equal(firstUndo.CreatedBySud, secondUndo.CreatedBySud);
        Assert.Equal(firstUndo.AppliedAtUtc, secondUndo.AppliedAtUtc);
    }

    [Fact]
    public async Task ApplySudUltimateAsync_WhenTrackedSudSchemeWasDeleted_CreatesNewSchemePreservesPreviousBaselineAndUpdatesUndo()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var originalPreviousId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        env.Schemes[originalPreviousId] = "Plano Original";
        env.ActiveSchemeId = originalPreviousId;
        var service = env.CreateService();

        var firstResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(firstResult.Succeeded, firstResult.Message);
        var firstSudId = env.CreatedSchemeId!.Value;
        var firstUndo = JsonSerializer.Deserialize<SudPowerPlanUndoState>(
            File.ReadAllText(_undoStorePath, Encoding.UTF8),
            JsonOptions
        );
        Assert.NotNull(firstUndo);

        // Simulate user manually deleting the SUD scheme and switching to High Performance.
        env.Schemes.Remove(firstSudId);
        env.ActiveSchemeId = SudPowerPlanService.HighPerformanceGuid;

        var secondResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(secondResult.Succeeded, secondResult.Message);
        var newSudId = env.CreatedSchemeId!.Value;
        Assert.NotEqual(firstSudId, newSudId);
        Assert.Equal(2, env.DuplicateAttempts.Count);
        Assert.Equal(newSudId, env.ActiveSchemeId);

        var updatedUndo = JsonSerializer.Deserialize<SudPowerPlanUndoState>(
            File.ReadAllText(_undoStorePath, Encoding.UTF8),
            JsonOptions
        );
        Assert.NotNull(updatedUndo);
        Assert.Equal(originalPreviousId, updatedUndo.PreviousActiveSchemeId);
        Assert.Equal(firstUndo.AppliedAtUtc, updatedUndo.AppliedAtUtc);
        Assert.Equal(newSudId, updatedUndo.SudSchemeId);
        Assert.True(updatedUndo.CreatedBySud);

        var revertResult = await service.RevertSudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(revertResult.Succeeded, revertResult.Message);
        Assert.Equal(originalPreviousId, env.ActiveSchemeId);
        Assert.False(env.Schemes.ContainsKey(newSudId));
        Assert.Equal([newSudId], env.DeletedSchemes);
        Assert.False(File.Exists(_undoStorePath));
    }

    [Fact]
    public async Task RevertSudUltimateAsync_RestoresPreviousSchemeDeletesCreatedSudSchemeAndClearsUndo()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var customPreviousId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        env.Schemes[customPreviousId] = "Plano OEM";
        env.ActiveSchemeId = customPreviousId;
        var service = env.CreateService();

        var applyResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(applyResult.Succeeded, applyResult.Message);
        var sudId = env.CreatedSchemeId!.Value;
        Assert.True(env.Schemes.ContainsKey(sudId));

        var revertResult = await service.RevertSudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(revertResult.Succeeded, revertResult.Message);
        Assert.Equal(customPreviousId, env.ActiveSchemeId);
        Assert.False(env.Schemes.ContainsKey(sudId));
        Assert.Equal([sudId], env.DeletedSchemes);
        Assert.False(File.Exists(_undoStorePath));

        var status = service.GetStatus(_undoStorePath);
        Assert.False(status.IsSudUltimateActive);
        Assert.False(status.HasUndoBaseline);
        Assert.Null(status.SudSchemeId);
    }

    [Fact]
    public async Task RevertSudUltimateAsync_WhenPreviousSchemeDeleted_FallsBackToBalanced()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var removedPreviousId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        env.Schemes[removedPreviousId] = "Plano Temporário";
        env.ActiveSchemeId = removedPreviousId;
        var service = env.CreateService();

        var applyResult = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );
        Assert.True(applyResult.Succeeded, applyResult.Message);
        var sudId = env.CreatedSchemeId!.Value;

        // Remove the originally active scheme before reverting.
        env.Schemes.Remove(removedPreviousId);

        var revertResult = await service.RevertSudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(revertResult.Succeeded, revertResult.Message);
        Assert.Equal(SudPowerPlanService.BalancedGuid, env.ActiveSchemeId);
        Assert.False(env.Schemes.ContainsKey(sudId));
        Assert.False(File.Exists(_undoStorePath));
    }

    [Fact]
    public async Task ApplySudUltimateAsync_WhenSudAlreadyActiveAndUndoMissing_DoesNotPersistSelfReferentialUndo()
    {
        var env = new FakePowerEnvironment(isLaptop: false);
        var sudSchemeId = Guid.Parse("77777777-8888-9999-aaaa-bbbbbbbbbbbb");
        env.Schemes[sudSchemeId] = SudPowerPlanService.SchemeDisplayName;
        env.ActiveSchemeId = sudSchemeId;
        var service = env.CreateService();

        var result = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Message);
        Assert.False(File.Exists(_undoStorePath));
        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        Assert.Contains("reaplicad", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reversão", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplySudUltimateAsync_WhenSudAlreadyActiveAndUndoCorrupt_BacksUpCorruptFileAndSkipsSelfReferentialWrite()
    {
        const string corruptContent = "{ corrupt-json ";
        File.WriteAllText(
            _undoStorePath,
            corruptContent,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );
        var env = new FakePowerEnvironment(isLaptop: false);
        var sudSchemeId = Guid.Parse("77777777-8888-9999-aaaa-bbbbbbbbbbbb");
        env.Schemes[sudSchemeId] = SudPowerPlanService.SchemeDisplayName;
        env.ActiveSchemeId = sudSchemeId;
        var service = env.CreateService();

        var result = await service.ApplySudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded, result.Message);
        var backups = Directory.GetFiles(_tempDir, "sud-powerplan-undo.json.corrupt-*.bak");
        var backupFile = Assert.Single(backups);
        Assert.Equal(corruptContent, File.ReadAllText(backupFile, Encoding.UTF8));
        Assert.Equal(corruptContent, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.False(service.GetStatus(_undoStorePath).HasUndoBaseline);
        Assert.Contains("reaplicad", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RevertSudUltimateAsync_WhenUndoJsonCorrupt_FailsGracefullyWithoutDeletingFile()
    {
        const string corruptContent = "{ not-valid-json ";
        File.WriteAllText(
            _undoStorePath,
            corruptContent,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );
        var env = new FakePowerEnvironment(isLaptop: false);
        var service = env.CreateService();

        var status = service.GetStatus(_undoStorePath);
        Assert.False(status.HasUndoBaseline);

        var revertResult = await service.RevertSudUltimateAsync(
            _undoStorePath,
            TestContext.Current.CancellationToken
        );

        Assert.False(revertResult.Succeeded);
        Assert.True(File.Exists(_undoStorePath));
        Assert.Equal(corruptContent, File.ReadAllText(_undoStorePath, Encoding.UTF8));
        Assert.Equal(SudPowerPlanService.BalancedGuid, env.ActiveSchemeId);
        Assert.Empty(env.DeletedSchemes);
    }

    [Theory]
    [InlineData(
        "Power Scheme GUID: 12345678-90ab-cdef-1234-567890abcdef  (Ultimate Performance)",
        "12345678-90ab-cdef-1234-567890abcdef"
    )]
    [InlineData(
        "GUID do Esquema de Energia: AABBCCDD-1122-3344-5566-77889900AABB  (Desempenho Máximo)",
        "aabbccdd-1122-3344-5566-77889900aabb"
    )]
    [InlineData(
        "Esquema de Energia GUID: {99887766-5544-3322-1100-ffeeddccbbaa}  (SUD Ultimate)",
        "99887766-5544-3322-1100-ffeeddccbbaa"
    )]
    [InlineData("Unable to create a new power scheme", null)]
    [InlineData("", null)]
    public void ParseDuplicatedSchemeGuid_HandlesEnglishAndPortuguesePowercfgOutput(
        string output,
        string? expectedGuid
    )
    {
        var parsed = SudPowerPlanService.ParseDuplicatedSchemeGuid(output);

        if (expectedGuid is null)
            Assert.Null(parsed);
        else
            Assert.Equal(Guid.Parse(expectedGuid), parsed);
    }

    private sealed class FakePowerEnvironment
    {
        private readonly bool _isLaptop;
        private readonly Dictionary<(Guid Scheme, Guid Subgroup, Guid Setting), (uint Ac, uint Dc)>
            _settings = [];

        public FakePowerEnvironment(bool isLaptop)
        {
            _isLaptop = isLaptop;
            Schemes[SudPowerPlanService.BalancedGuid] = "Equilibrado";
            Schemes[SudPowerPlanService.HighPerformanceGuid] = "Elevado desempenho";
            ActiveSchemeId = SudPowerPlanService.BalancedGuid;
        }

        public Dictionary<Guid, string> Schemes { get; } = [];
        public HashSet<Guid> HiddenTemplateSchemes { get; } = [];
        public List<Guid> DuplicateAttempts { get; } = [];
        public List<Guid> DeletedSchemes { get; } = [];
        public Guid? ActiveSchemeId { get; set; }
        public Guid? CreatedSchemeId { get; private set; }

        public (uint Ac, uint Dc)? GetSetting(Guid schemeId, Guid subgroupId, Guid settingId) =>
            _settings.TryGetValue((schemeId, subgroupId, settingId), out var value) ? value : null;

        public SudPowerPlanService CreateService() =>
            new(
                getActiveSchemeId: () => ActiveSchemeId,
                listSchemes: () => Schemes.Select(kvp => (kvp.Key, kvp.Value)).ToList(),
                schemeExists: id => Schemes.ContainsKey(id),
                getSettingValue: (schemeId, subgroupId, settingId, source) =>
                {
                    if (!_settings.TryGetValue((schemeId, subgroupId, settingId), out var values))
                        return null;
                    return source == PowerSource.Ac ? values.Ac : values.Dc;
                },
                setSetting: (schemeId, subgroupId, settingId, acValue, dcValue) =>
                {
                    var key = (schemeId, subgroupId, settingId);
                    var current = _settings.TryGetValue(key, out var existing)
                        ? existing
                        : (99u, 99u);
                    _settings[key] = (acValue ?? current.Item1, dcValue ?? current.Item2);
                    return OpResult.Success();
                },
                setActiveScheme: schemeId =>
                {
                    if (!Schemes.ContainsKey(schemeId))
                        return OpResult.Fail($"Scheme {schemeId} not found.");
                    ActiveSchemeId = schemeId;
                    return OpResult.Success();
                },
                deleteScheme: schemeId =>
                {
                    if (ActiveSchemeId == schemeId)
                        return OpResult.Fail("Cannot delete active scheme.");
                    if (!Schemes.Remove(schemeId))
                        return OpResult.Fail($"Scheme {schemeId} not found.");
                    DeletedSchemes.Add(schemeId);
                    return OpResult.Success();
                },
                duplicateAndRenameScheme: (baseGuid, name, _, _) =>
                {
                    DuplicateAttempts.Add(baseGuid);
                    if (HiddenTemplateSchemes.Contains(baseGuid))
                    {
                        return Task.FromResult<(bool, Guid?, string?)>(
                            (false, null, $"Template {baseGuid} is hidden.")
                        );
                    }

                    var newId = Guid.NewGuid();
                    Schemes[newId] = name;
                    CreatedSchemeId = newId;
                    return Task.FromResult<(bool, Guid?, string?)>((true, newId, null));
                },
                isLaptop: () => _isLaptop,
                logger: NullLogger<SudPowerPlanService>.Instance
            );
    }
}
