using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;

namespace optimizerDuck.Test.SudModules.Nvidia;

public class GsyncWizardServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public GsyncWizardServiceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"sud-nvidia-gsync-tests-{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }

    [Theory]
    [InlineData(144, 140, true)]
    [InlineData(165, 161, true)]
    [InlineData(240, 236, true)]
    [InlineData(360, 356, true)]
    [InlineData(60, 56, false)]
    public void BuildPresetPlan_ComputesRefreshMinus4AndFlagsHighHz(
        int refreshHz,
        int expectedMaxFps,
        bool expectedHighHz
    )
    {
        var plan = GsyncWizardService.BuildPresetPlan(refreshHz);

        Assert.NotNull(plan);
        Assert.Equal(refreshHz, plan.MonitorRefreshHz);
        Assert.Equal(expectedMaxFps, plan.TargetMaxFps);
        Assert.Equal(30, plan.BackgroundMaxFps);
        Assert.Equal(NvDrsShaderCachePreset.Size10Gb, plan.ShaderCachePreset);
        Assert.Equal(NvApiDrsConstants.ShaderCache10GbMb, plan.ShaderCacheSizeMb);
        Assert.Equal(expectedHighHz, plan.IsHighRefreshMonitor);

        if (expectedHighHz)
        {
            Assert.Null(plan.AdvisoryNote);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(plan.AdvisoryNote));
        }
    }

    [Fact]
    public void BuildPresetPlan_UnlimitedAndDriverDefaultShaderPresets_MapsExactConstants()
    {
        var unlimitedPlan = GsyncWizardService.BuildPresetPlan(
            144,
            NvDrsShaderCachePreset.Unlimited
        );
        var defaultPlan = GsyncWizardService.BuildPresetPlan(
            144,
            NvDrsShaderCachePreset.DriverDefault
        );

        Assert.NotNull(unlimitedPlan);
        Assert.Equal(NvDrsShaderCachePreset.Unlimited, unlimitedPlan.ShaderCachePreset);
        Assert.Equal(NvApiDrsConstants.ShaderCacheUnlimited, unlimitedPlan.ShaderCacheSizeMb);

        Assert.NotNull(defaultPlan);
        Assert.Equal(NvDrsShaderCachePreset.DriverDefault, defaultPlan.ShaderCachePreset);
        Assert.Equal(NvApiDrsConstants.ShaderCacheDriverDefault, defaultPlan.ShaderCacheSizeMb);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    public void BuildPresetPlan_InvalidOrUnknownRefreshRate_ReturnsNull(int refreshHz)
    {
        var plan = GsyncWizardService.BuildPresetPlan(refreshHz);

        Assert.Null(plan);
    }

    [Fact]
    public void ApplyPresetAndRevert_WritesAllFiveGlobalSettingsAndRestoresExactBaseline()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.VSyncModeId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.VSyncUse3DApp
            )
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.ShaderDiskCacheMaxSizeId,
            new NvDrsDwordReadResult(Found: true, IsPredefined: false, Value: 4096u)
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            )
        );

        var service = new GsyncWizardService(fakeClient);
        var plan144 = GsyncWizardService.BuildPresetPlan(144, NvDrsShaderCachePreset.Unlimited)!;

        var firstApply = service.ApplyPreset(plan144, undoPath);

        Assert.True(firstApply.Succeeded, firstApply.Error);
        Assert.Null(firstApply.Error);
        Assert.Equal(
            NvApiDrsConstants.VSyncForceOn,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.VSyncModeId).Value
        );
        Assert.Equal(
            140u,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.FrameRateLimiterV3Id).Value
        );
        Assert.Equal(
            30u,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.BackgroundAppMaxFpsId).Value
        );
        Assert.Equal(
            NvApiDrsConstants.ShaderCacheUnlimited,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.ShaderDiskCacheMaxSizeId).Value
        );
        Assert.Equal(
            NvApiDrsConstants.PreferredPstateOptimalPower,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
        );

        var plan165 = GsyncWizardService.BuildPresetPlan(165, NvDrsShaderCachePreset.Size10Gb)!;
        var secondApply = service.ApplyPreset(plan165, undoPath);

        Assert.True(secondApply.Succeeded, secondApply.Error);
        Assert.Equal(
            161u,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.FrameRateLimiterV3Id).Value
        );
        Assert.Equal(
            NvApiDrsConstants.ShaderCache10GbMb,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.ShaderDiskCacheMaxSizeId).Value
        );

        var baselineState = NvidiaUndoStore.Load(undoPath);
        Assert.Equal(5, baselineState.GlobalSettings.Count);
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.VSyncUse3DApp),
            baselineState.GlobalSettings[NvApiDrsConstants.VSyncModeId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: false, Value: 0u),
            baselineState.GlobalSettings[NvApiDrsConstants.FrameRateLimiterV3Id]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: false, Value: 0u),
            baselineState.GlobalSettings[NvApiDrsConstants.BackgroundAppMaxFpsId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: 4096u),
            baselineState.GlobalSettings[NvApiDrsConstants.ShaderDiskCacheMaxSizeId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(
                Existed: true,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            ),
            baselineState.GlobalSettings[NvApiDrsConstants.PreferredPstateId]
        );

        var revert = service.RevertPreset(undoPath);

        Assert.True(revert.Succeeded, revert.Error);
        Assert.Null(revert.Error);

        Assert.Equal(
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.VSyncUse3DApp),
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.VSyncModeId)
        );
        Assert.Equal(
            new NvDrsDwordReadResult(true, false, 4096u),
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.ShaderDiskCacheMaxSizeId)
        );
        Assert.Equal(
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstatePreferMax),
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId)
        );

        Assert.False(fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.FrameRateLimiterV3Id).Found);
        Assert.False(
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.BackgroundAppMaxFpsId).Found
        );
        Assert.Contains(
            NvApiDrsConstants.FrameRateLimiterV3Id,
            fakeClient.RestoredDefaultSettingIds
        );
        Assert.Contains(
            NvApiDrsConstants.BackgroundAppMaxFpsId,
            fakeClient.RestoredDefaultSettingIds
        );

        var afterRevertState = NvidiaUndoStore.Load(undoPath);
        Assert.Empty(afterRevertState.GlobalSettings);
    }

    [Fact]
    public void ApplyPreset_WhenDrsWriteFails_DoesNotPersistUndoBaseline()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        var fakeClient = new FakeNvApiDrsClient { FailGlobalWrites = true };
        var service = new GsyncWizardService(fakeClient);
        var plan = GsyncWizardService.BuildPresetPlan(144)!;

        var result = service.ApplyPreset(plan, undoPath);

        Assert.False(result.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        var state = NvidiaUndoStore.Load(undoPath);
        Assert.Empty(state.GlobalSettings);
    }

    [Fact]
    public void ReadCurrentStatus_IgnoresStandalonePowerModeUndoAndTracksGsyncState()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstatePreferMax)
        );

        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            )
        );

        var service = new GsyncWizardService(fakeClient);

        var statusBeforeApply = service.ReadCurrentStatus(undoPath);
        Assert.False(statusBeforeApply.IsVSyncForcedOn);
        Assert.Null(statusBeforeApply.CurrentMaxFps);
        Assert.Null(statusBeforeApply.CurrentBackgroundMaxFps);
        Assert.Null(statusBeforeApply.CurrentShaderCacheMb);
        Assert.Equal(NvDrsPowerMode.Normal, statusBeforeApply.GlobalPowerMode);
        Assert.False(statusBeforeApply.HasUndoBaseline);

        var plan = GsyncWizardService.BuildPresetPlan(240, NvDrsShaderCachePreset.Size10Gb)!;
        Assert.True(service.ApplyPreset(plan, undoPath).Succeeded);

        var statusAfterApply = service.ReadCurrentStatus(undoPath);
        Assert.True(statusAfterApply.IsVSyncForcedOn);
        Assert.Equal(236, statusAfterApply.CurrentMaxFps);
        Assert.Equal(30, statusAfterApply.CurrentBackgroundMaxFps);
        Assert.Equal(10240u, statusAfterApply.CurrentShaderCacheMb);
        Assert.Equal(NvDrsPowerMode.Normal, statusAfterApply.GlobalPowerMode);
        Assert.True(statusAfterApply.HasUndoBaseline);
    }

    [Fact]
    public void RevertPreset_WhenOnlyStandalonePowerModeBaselineExists_ReturnsFalseWithoutMutating()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstatePreferMax)
        );

        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            )
        );

        var service = new GsyncWizardService(fakeClient);
        var revert = service.RevertPreset(undoPath);

        Assert.False(revert.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(revert.Error));
        Assert.Equal(
            NvApiDrsConstants.PreferredPstateOptimalPower,
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId).Value
        );
        var state = NvidiaUndoStore.Load(undoPath);
        Assert.True(state.GlobalSettings.ContainsKey(NvApiDrsConstants.PreferredPstateId));
    }

    [Fact]
    public void RevertPreset_OnPartialFailure_RemovesOnlySucceededKeysAndKeepsRemainingUndo()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.VSyncModeId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.VSyncUse3DApp
            )
        );

        var service = new GsyncWizardService(fakeClient);
        var plan = GsyncWizardService.BuildPresetPlan(144)!;
        Assert.True(service.ApplyPreset(plan, undoPath).Succeeded);

        fakeClient.FailGlobalRestores = true;
        var revert = service.RevertPreset(undoPath);

        Assert.False(revert.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(revert.Error));

        var remainingState = NvidiaUndoStore.Load(undoPath);
        Assert.False(remainingState.GlobalSettings.ContainsKey(NvApiDrsConstants.VSyncModeId));
        Assert.True(
            remainingState.GlobalSettings.ContainsKey(NvApiDrsConstants.FrameRateLimiterV3Id)
        );
        Assert.True(
            remainingState.GlobalSettings.ContainsKey(NvApiDrsConstants.BackgroundAppMaxFpsId)
        );
        Assert.True(
            remainingState.GlobalSettings.ContainsKey(NvApiDrsConstants.ShaderDiskCacheMaxSizeId)
        );
        Assert.True(remainingState.GlobalSettings.ContainsKey(NvApiDrsConstants.PreferredPstateId));
    }

    [Fact]
    public void RevertPreset_WhenOnlyPreferredPstateWriteFails_RetainsGsyncUndoSoRetryCompletes()
    {
        var undoPath = Path.Combine(_tempRoot, "undo.json");
        var fakeClient = new FakeNvApiDrsClient();
        // All 4 G-Sync-specific settings have no prior user override (Existed == false),
        // while PreferredPstateId has an explicit user override (Existed == true).
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            )
        );

        var service = new GsyncWizardService(fakeClient);
        var plan = GsyncWizardService.BuildPresetPlan(144)!;
        Assert.True(service.ApplyPreset(plan, undoPath).Succeeded);

        fakeClient.FailGlobalWrites = true;
        var firstRevert = service.RevertPreset(undoPath);

        Assert.False(firstRevert.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(firstRevert.Error));

        // HasUndoBaseline must stay true so PreferredPstateId is not stranded.
        var statusAfterPartialRevert = service.ReadCurrentStatus(undoPath);
        Assert.True(statusAfterPartialRevert.HasUndoBaseline);

        fakeClient.FailGlobalWrites = false;
        var retryRevert = service.RevertPreset(undoPath);

        Assert.True(retryRevert.Succeeded, retryRevert.Error);
        Assert.Equal(
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstatePreferMax),
            fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId)
        );
        Assert.False(service.ReadCurrentStatus(undoPath).HasUndoBaseline);
        Assert.Empty(NvidiaUndoStore.Load(undoPath).GlobalSettings);
    }

    [Fact]
    public void GetPrimaryDisplayRefresh_UsesInjectedProbeAndHandlesNativeSessionGracefully()
    {
        var injectedService = new GsyncWizardService(
            new FakeNvApiDrsClient(),
            () => new DisplayRefreshInfo(@"\\.\DISPLAY1", 165, true)
        );

        var injected = injectedService.GetPrimaryDisplayRefresh();
        Assert.NotNull(injected);
        Assert.Equal(@"\\.\DISPLAY1", injected.DeviceName);
        Assert.Equal(165, injected.RefreshRateHz);
        Assert.True(injected.IsPrimary);

        var nativeService = new GsyncWizardService(new FakeNvApiDrsClient());
        var nativeResult = nativeService.GetPrimaryDisplayRefresh();
        if (nativeResult is not null)
        {
            Assert.True(nativeResult.RefreshRateHz > 1);
            Assert.False(string.IsNullOrWhiteSpace(nativeResult.DeviceName));
        }
    }

    [Fact]
    public void ApplyAndRevert_WhenUndoStoreLocked_ReturnFailureWithoutThrowing()
    {
        var undoPath = Path.Combine(_tempRoot, "locked-undo.json");
        File.WriteAllText(undoPath, "{}");
        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.VSyncModeId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.VSyncUse3DApp
            )
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.ShaderDiskCacheMaxSizeId,
            new NvDrsDwordReadResult(Found: true, IsPredefined: false, Value: 4096u)
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            )
        );

        var service = new GsyncWizardService(fakeClient);
        var plan = GsyncWizardService.BuildPresetPlan(144)!;

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            var applyResult = service.ApplyPreset(plan, undoPath);
            Assert.False(applyResult.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(applyResult.Error));

            // NVDRS must be rolled back to pre-G-Sync state on persistence failure.
            Assert.Equal(
                new NvDrsDwordReadResult(true, false, NvApiDrsConstants.VSyncUse3DApp),
                fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.VSyncModeId)
            );
            Assert.False(
                fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.FrameRateLimiterV3Id).Found
            );
            Assert.False(
                fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.BackgroundAppMaxFpsId).Found
            );
            Assert.Equal(
                new NvDrsDwordReadResult(true, false, 4096u),
                fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.ShaderDiskCacheMaxSizeId)
            );
            Assert.Equal(
                new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstatePreferMax),
                fakeClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId)
            );
        }

        // Retrying after the lock clears must persist the true original pre-G-Sync baseline.
        Assert.True(service.ApplyPreset(plan, undoPath).Succeeded);
        var savedBaseline = NvidiaUndoStore.Load(undoPath);
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.VSyncUse3DApp),
            savedBaseline.GlobalSettings[NvApiDrsConstants.VSyncModeId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: false, Value: 0u),
            savedBaseline.GlobalSettings[NvApiDrsConstants.FrameRateLimiterV3Id]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: false, Value: 0u),
            savedBaseline.GlobalSettings[NvApiDrsConstants.BackgroundAppMaxFpsId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: 4096u),
            savedBaseline.GlobalSettings[NvApiDrsConstants.ShaderDiskCacheMaxSizeId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(
                Existed: true,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            ),
            savedBaseline.GlobalSettings[NvApiDrsConstants.PreferredPstateId]
        );

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            var revertResult = service.RevertPreset(undoPath);
            Assert.False(revertResult.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(revertResult.Error));
            Assert.Contains("undo store", revertResult.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "No persisted G-Sync undo baseline was found.",
                revertResult.Error,
                StringComparison.OrdinalIgnoreCase
            );
        }

        var state = NvidiaUndoStore.Load(undoPath);
        Assert.Equal(5, state.GlobalSettings.Count);
    }

    [Fact]
    public void PersistGlobalBaselines_MergesMissingKeysFirstWriteWinsAndSkipsNoOpWrite()
    {
        var undoPath = Path.Combine(_tempRoot, "batch-global-undo.json");
        var originalPstate = new NvDrsSettingBackup(
            Existed: true,
            Value: NvApiDrsConstants.PreferredPstatePreferMax
        );
        NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            originalPstate
        );

        var candidates = new Dictionary<uint, NvDrsSettingBackup>
        {
            [NvApiDrsConstants.VSyncModeId] = new(true, NvApiDrsConstants.VSyncUse3DApp),
            [NvApiDrsConstants.FrameRateLimiterV3Id] = new(false, 0u),
            [NvApiDrsConstants.BackgroundAppMaxFpsId] = new(false, 0u),
            [NvApiDrsConstants.ShaderDiskCacheMaxSizeId] = new(true, 4096u),
            [NvApiDrsConstants.PreferredPstateId] = new(
                true,
                NvApiDrsConstants.PreferredPstateAdaptive
            ),
        };

        var merged = NvidiaUndoStore.PersistGlobalBaselines(undoPath, candidates);

        Assert.Equal(5, merged.Count);
        Assert.Equal(originalPstate, merged[NvApiDrsConstants.PreferredPstateId]);
        Assert.Equal(
            new NvDrsSettingBackup(true, NvApiDrsConstants.VSyncUse3DApp),
            merged[NvApiDrsConstants.VSyncModeId]
        );

        var persisted = NvidiaUndoStore.Load(undoPath);
        Assert.Equal(5, persisted.GlobalSettings.Count);
        Assert.Equal(originalPstate, persisted.GlobalSettings[NvApiDrsConstants.PreferredPstateId]);

        var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(undoPath, sentinelTime);

        var secondCall = NvidiaUndoStore.PersistGlobalBaselines(undoPath, candidates);
        Assert.Equal(5, secondCall.Count);
        Assert.Equal(originalPstate, secondCall[NvApiDrsConstants.PreferredPstateId]);
        Assert.Equal(sentinelTime, File.GetLastWriteTimeUtc(undoPath));
    }

    [Fact]
    public void LoadStrict_DoesNotBackupCorruptFileAndThrowsWhenLocked()
    {
        var corruptPath = Path.Combine(_tempRoot, "corrupt-strict.json");
        File.WriteAllText(corruptPath, "{ invalid json");

        var corruptState = NvidiaUndoStore.LoadStrict(corruptPath);
        Assert.Empty(corruptState.GlobalSettings);
        Assert.Empty(corruptState.GameProfiles);
        Assert.Empty(Directory.GetFiles(_tempRoot, "corrupt-strict.json.corrupt-*.bak"));

        var lockedPath = Path.Combine(_tempRoot, "locked-strict.json");
        File.WriteAllText(lockedPath, "{}");
        using var exclusiveLock = new FileStream(
            lockedPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None
        );
        Assert.Throws<IOException>(() => NvidiaUndoStore.LoadStrict(lockedPath));
    }

    [Fact]
    public void ApplyPreset_PreservesExistingPowerBaselineAndPersistsAllFiveKeysAtomically()
    {
        var undoPath = Path.Combine(_tempRoot, "atomic-preset-undo.json");
        var originalPstate = new NvDrsSettingBackup(
            Existed: true,
            Value: NvApiDrsConstants.PreferredPstatePreferMax
        );
        NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            originalPstate
        );

        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.VSyncModeId,
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.VSyncUse3DApp)
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.ShaderDiskCacheMaxSizeId,
            new NvDrsDwordReadResult(true, false, 4096u)
        );
        fakeClient.SetGlobalSetting(
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstateAdaptive)
        );

        var service = new GsyncWizardService(fakeClient);
        var plan = GsyncWizardService.BuildPresetPlan(144)!;

        var applyResult = service.ApplyPreset(plan, undoPath);

        Assert.True(applyResult.Succeeded, applyResult.Error);
        var saved = NvidiaUndoStore.Load(undoPath);
        Assert.Equal(5, saved.GlobalSettings.Count);
        Assert.Equal(originalPstate, saved.GlobalSettings[NvApiDrsConstants.PreferredPstateId]);
        Assert.Equal(
            new NvDrsSettingBackup(true, NvApiDrsConstants.VSyncUse3DApp),
            saved.GlobalSettings[NvApiDrsConstants.VSyncModeId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(false, 0u),
            saved.GlobalSettings[NvApiDrsConstants.FrameRateLimiterV3Id]
        );
        Assert.Equal(
            new NvDrsSettingBackup(false, 0u),
            saved.GlobalSettings[NvApiDrsConstants.BackgroundAppMaxFpsId]
        );
        Assert.Equal(
            new NvDrsSettingBackup(true, 4096u),
            saved.GlobalSettings[NvApiDrsConstants.ShaderDiskCacheMaxSizeId]
        );
    }

    private sealed class FakeNvApiDrsClient : INvApiDrsClient
    {
        private readonly Dictionary<uint, NvDrsDwordReadResult> _globalSettings = new();

        public bool IsAvailable { get; set; } = true;
        public bool FailGlobalWrites { get; set; }
        public bool FailGlobalRestores { get; set; }
        public List<uint> RestoredDefaultSettingIds { get; } = [];

        public void SetGlobalSetting(uint settingId, NvDrsDwordReadResult value) =>
            _globalSettings[settingId] = value;

        public NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId) =>
            _globalSettings.TryGetValue(settingId, out var result)
                ? result
                : new NvDrsDwordReadResult(false, false, 0u);

        public bool WriteGlobalDwordSettings(
            IReadOnlyDictionary<uint, uint> settings,
            out string? error
        )
        {
            if (FailGlobalWrites)
            {
                error = "Simulated global write failure.";
                return false;
            }

            foreach (var (settingId, value) in settings)
            {
                _globalSettings[settingId] = new NvDrsDwordReadResult(true, false, value);
            }

            error = null;
            return true;
        }

        public bool RestoreGlobalSettingsDefault(
            IReadOnlyCollection<uint> settingIds,
            out string? error
        )
        {
            if (FailGlobalRestores)
            {
                error = "Simulated global restore default failure.";
                return false;
            }

            foreach (var settingId in settingIds)
            {
                _globalSettings.Remove(settingId);
                RestoredDefaultSettingIds.Add(settingId);
            }

            error = null;
            return true;
        }

        public NvDrsDwordReadResult ReadAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId
        ) => new(false, false, 0u);

        public NvDrsAppMutationResult ApplyAppDwordSetting(
            string profileName,
            string executableName,
            string friendlyName,
            uint settingId,
            uint value
        ) => new(false, false, false, new NvDrsDwordReadResult(false, false, 0u), "Not used.");

        public bool RevertAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId,
            NvDrsDwordReadResult previousSetting,
            out string? error
        )
        {
            error = "Not used.";
            return false;
        }
    }
}
