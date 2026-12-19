using optimizerDuck.SudModules.Nvidia.Models;
using optimizerDuck.SudModules.Nvidia.Services;

namespace optimizerDuck.Test.SudModules.Nvidia;

public class NvidiaProfileServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public NvidiaProfileServiceTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            $"sud-nvidia-profile-tests-{Guid.NewGuid():N}"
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

    [Fact]
    public void ParseSteamLibraryPaths_ExtractsEscapedWindowsFoldersFromVdf()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                    "label"     ""
                }
                "1"
                {
                    "path"      "D:\\SteamLibrary"
                    "label"     "Games"
                }
            }
            """;

        var paths = NvidiaProfileService.ParseSteamLibraryPaths(vdf);

        Assert.Equal(
            [@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"],
            paths
        );
    }

    [Fact]
    public void DiscoverInstalledGames_FindsLeagueOfLegendsAndCs2Executables()
    {
        var lolPath = CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var cs2Path = CreateDummyExe(
            Path.Combine(
                _tempRoot,
                "steamapps",
                "common",
                "Counter-Strike Global Offensive",
                "game",
                "bin",
                "win64",
                "cs2.exe"
            )
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient();
        var service = new NvidiaProfileService(fakeClient);

        var detected = service.DiscoverInstalledGames([_tempRoot], undoPath);

        Assert.Equal(2, detected.Count);

        var lol = Assert.Single(detected, g => g.GameId == "LeagueOfLegends");
        Assert.Equal(@"Game\League of Legends.exe", lol.ExecutableName);
        Assert.Equal(lolPath, lol.ExecutablePath);
        Assert.Equal(NvDrsPowerMode.Unknown, lol.CurrentPowerMode);
        Assert.False(lol.HasUndoBaseline);

        var cs2 = Assert.Single(detected, g => g.GameId == "CounterStrike2");
        Assert.Equal("cs2.exe", cs2.ExecutableName);
        Assert.Equal(cs2Path, cs2.ExecutablePath);
        Assert.Equal(NvDrsPowerMode.Unknown, cs2.CurrentPowerMode);
        Assert.False(cs2.HasUndoBaseline);
    }

    [Fact]
    public void ApplyGameMaxPerformance_KeepsGlobalNormalAndSetsGameToPreferMax()
    {
        var lolPath = CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            ),
        };
        var service = new NvidiaProfileService(fakeClient);

        var games = service.DiscoverInstalledGames([_tempRoot], undoPath);
        var lol = Assert.Single(games);
        Assert.Equal(lolPath, lol.ExecutablePath);

        var applied = service.ApplyGameMaxPerformance(lol, out var error, undoPath);

        Assert.True(applied, error);
        Assert.Null(error);
        Assert.Equal(
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstateOptimalPower),
            fakeClient.GlobalPreferredPstate
        );
        Assert.Equal(
            new NvDrsDwordReadResult(true, false, NvApiDrsConstants.PreferredPstatePreferMax),
            fakeClient.ReadAppDwordSetting(
                lol.ProfileName,
                lol.ExecutableName,
                NvApiDrsConstants.PreferredPstateId
            )
        );

        var undoState = NvidiaUndoStore.Load(undoPath);
        Assert.True(
            undoState.GlobalSettings.TryGetValue(
                NvApiDrsConstants.PreferredPstateId,
                out var globalBackup
            )
        );
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstatePreferMax),
            globalBackup
        );

        Assert.True(undoState.GameProfiles.TryGetValue(lol.GameId, out var gameBackup));
        Assert.Equal(lol.ProfileName, gameBackup.ProfileName);
        Assert.Equal(lol.ExecutableName, gameBackup.ExecutableName);
        Assert.Equal(new NvDrsSettingBackup(Existed: false, Value: 0u), gameBackup.PreviousPowerSetting);
    }

    [Fact]
    public void ApplyTwiceThenRevert_RestoresOriginalBaselineNotSecondValue()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            ),
        };
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));

        Assert.True(service.ApplyGameMaxPerformance(lol, out var firstError, undoPath), firstError);
        Assert.True(service.ApplyGameMaxPerformance(lol, out var secondError, undoPath), secondError);

        var stateBeforeRevert = NvidiaUndoStore.Load(undoPath);
        Assert.True(stateBeforeRevert.GameProfiles.TryGetValue(lol.GameId, out var storedBackup));
        Assert.False(storedBackup.PreviousPowerSetting.Existed);
        Assert.Equal(0u, storedBackup.PreviousPowerSetting.Value);

        var reverted = service.RevertGamePowerMode(lol.GameId, out var revertError, undoPath);

        Assert.True(reverted, revertError);
        Assert.Null(revertError);
        Assert.NotNull(fakeClient.LastRevertPreviousSetting);
        Assert.False(fakeClient.LastRevertPreviousSetting.Found);

        var afterRead = fakeClient.ReadAppDwordSetting(
            lol.ProfileName,
            lol.ExecutableName,
            NvApiDrsConstants.PreferredPstateId
        );
        Assert.False(afterRead.Found);

        var stateAfterRevert = NvidiaUndoStore.Load(undoPath);
        Assert.False(stateAfterRevert.GameProfiles.ContainsKey(lol.GameId));
    }

    [Fact]
    public void CreateCustomGameProfile_ValidExe_BuildsProfileAndAppliesReversibly()
    {
        var customExe = CreateDummyExe(Path.Combine(_tempRoot, "CustomGames", "MyEsportGame.exe"));
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetAppSetting(
            "MyEsportGame",
            "MyEsportGame.exe",
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateAdaptive
            )
        );
        var service = new NvidiaProfileService(fakeClient);

        var profile = service.CreateCustomGameProfile(customExe, undoPath);

        Assert.Equal("MyEsportGame.exe", profile.ExecutableName);
        Assert.Equal(customExe, profile.ExecutablePath);
        Assert.Equal(NvDrsPowerMode.Adaptive, profile.CurrentPowerMode);
        Assert.False(profile.HasUndoBaseline);

        Assert.True(service.ApplyGameMaxPerformance(profile, out var applyError, undoPath), applyError);
        Assert.Equal(
            NvApiDrsConstants.PreferredPstatePreferMax,
            fakeClient.ReadAppDwordSetting(
                profile.ProfileName,
                profile.ExecutableName,
                NvApiDrsConstants.PreferredPstateId
            ).Value
        );

        Assert.True(
            service.RevertGamePowerMode(profile.GameId, out var revertError, undoPath),
            revertError
        );
        Assert.NotNull(fakeClient.LastRevertPreviousSetting);
        Assert.True(fakeClient.LastRevertPreviousSetting.Found);
        Assert.Equal(
            NvApiDrsConstants.PreferredPstateAdaptive,
            fakeClient.LastRevertPreviousSetting.Value
        );
        Assert.Equal(
            NvApiDrsConstants.PreferredPstateAdaptive,
            fakeClient.ReadAppDwordSetting(
                profile.ProfileName,
                profile.ExecutableName,
                NvApiDrsConstants.PreferredPstateId
            ).Value
        );
    }

    [Fact]
    public void ApplyGameMaxPerformance_WhenGlobalEnsureFails_DoesNotMutateGameOrPersistUndo()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            FailGlobalWrites = true,
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            ),
        };
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));

        var applied = service.ApplyGameMaxPerformance(lol, out var error, undoPath);

        Assert.False(applied);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(0, fakeClient.AppApplyCalls);
        var state = NvidiaUndoStore.Load(undoPath);
        Assert.Empty(state.GlobalSettings);
        Assert.Empty(state.GameProfiles);
    }

    [Fact]
    public void RevertGamePowerMode_WhenRevertFails_PreservesUndoBaseline()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient();
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));

        Assert.True(service.ApplyGameMaxPerformance(lol, out var applyError, undoPath), applyError);

        fakeClient.FailAppReverts = true;
        var reverted = service.RevertGamePowerMode(lol.GameId, out var revertError, undoPath);

        Assert.False(reverted);
        Assert.False(string.IsNullOrWhiteSpace(revertError));
        var state = NvidiaUndoStore.Load(undoPath);
        Assert.True(state.GameProfiles.ContainsKey(lol.GameId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureGlobalPowerNormal_WhenUndoStoreLocked_RollsBackGlobalSettingAndReturnsFalse(
        bool previouslyExisted
    )
    {
        var undoPath = Path.Combine(_tempRoot, $"locked-global-{previouslyExisted}.json");
        File.WriteAllText(undoPath, "{}");

        var originalGlobal = previouslyExisted
            ? new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstatePreferMax
            )
            : new NvDrsDwordReadResult(Found: false, IsPredefined: false, Value: 0u);

        var fakeClient = new FakeNvApiDrsClient { GlobalPreferredPstate = originalGlobal };
        var service = new NvidiaProfileService(fakeClient);

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            var succeeded = service.EnsureGlobalPowerNormal(out var error, undoPath);

            Assert.False(succeeded);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Contains("rolled back", error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalGlobal, fakeClient.GlobalPreferredPstate);
        }
    }

    [Fact]
    public void ApplyGameMaxPerformance_WhenUndoStoreLocked_RollsBackGameProfileAndReturnsFalse()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "locked-game.json");
        File.WriteAllText(undoPath, "{}");

        var originalAppSetting = new NvDrsDwordReadResult(
            Found: true,
            IsPredefined: false,
            Value: NvApiDrsConstants.PreferredPstateAdaptive
        );
        var fakeClient = new FakeNvApiDrsClient
        {
            // Keep global already at Normal so EnsureGlobalPowerNormal returns early and
            // persistence fails specifically on PersistGameBaseline.
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            ),
        };
        fakeClient.SetAppSetting(
            "League of Legends",
            @"Game\League of Legends.exe",
            originalAppSetting
        );

        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            var applied = service.ApplyGameMaxPerformance(lol, out var error, undoPath);

            Assert.False(applied);
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Contains("rolled back", error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, fakeClient.AppApplyCalls);
            Assert.Equal(originalAppSetting, fakeClient.LastRevertPreviousSetting);
            Assert.Equal(
                originalAppSetting,
                fakeClient.ReadAppDwordSetting(
                    lol.ProfileName,
                    lol.ExecutableName,
                    NvApiDrsConstants.PreferredPstateId
                )
            );
        }
    }

    [Fact]
    public void RevertGamePowerMode_WhenUndoStoreLocked_ReturnsStoreErrorInsteadOfMissingBaseline()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "locked-revert.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            ),
        };
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));
        Assert.True(service.ApplyGameMaxPerformance(lol, out var applyError, undoPath), applyError);

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            var reverted = service.RevertGamePowerMode(lol.GameId, out var revertError, undoPath);

            Assert.False(reverted);
            Assert.False(string.IsNullOrWhiteSpace(revertError));
            Assert.Contains("undo store", revertError, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "No persisted undo baseline",
                revertError,
                StringComparison.OrdinalIgnoreCase
            );
            Assert.Null(fakeClient.LastRevertPreviousSetting);
        }

        var state = NvidiaUndoStore.Load(undoPath);
        Assert.True(state.GameProfiles.ContainsKey(lol.GameId));
    }

    [Fact]
    public void RevertGamePowerMode_WhenRemoveGameKeyFailsAfterDrsRevert_ReturnsFailureError()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "locked-after-revert.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            ),
        };
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));
        Assert.True(service.ApplyGameMaxPerformance(lol, out var applyError, undoPath), applyError);

        FileStream? lockHeldDuringRemove = null;
        try
        {
            fakeClient.OnRevertAppDwordSetting = () =>
                lockHeldDuringRemove = new FileStream(
                    undoPath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None
                );

            var reverted = service.RevertGamePowerMode(lol.GameId, out var revertError, undoPath);

            Assert.False(reverted);
            Assert.False(string.IsNullOrWhiteSpace(revertError));
            Assert.Contains("undo store", revertError, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            lockHeldDuringRemove?.Dispose();
        }
    }

    [Fact]
    public void NvidiaUndoStore_CorruptJson_ReturnsEmptyStateWithoutThrowing()
    {
        var undoPath = Path.Combine(_tempRoot, "corrupt-undo.json");
        File.WriteAllText(undoPath, "{ not valid json");

        var state = NvidiaUndoStore.Load(undoPath);

        Assert.Empty(state.GlobalSettings);
        Assert.Empty(state.GameProfiles);
    }

    [Fact]
    public void PredefinedPowerSetting_MapsToExistedFalseAndRestoresDefaultOnRevert()
    {
        CreateDummyExe(
            Path.Combine(_tempRoot, "Riot Games", "League of Legends", "Game", "League of Legends.exe")
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient();
        fakeClient.SetAppSetting(
            "League of Legends",
            @"Game\League of Legends.exe",
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: true,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            )
        );
        var service = new NvidiaProfileService(fakeClient);
        var lol = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));

        Assert.True(service.ApplyGameMaxPerformance(lol, out var applyError, undoPath), applyError);
        var saved = NvidiaUndoStore.Load(undoPath);
        Assert.False(saved.GameProfiles[lol.GameId].PreviousPowerSetting.Existed);

        Assert.True(service.RevertGamePowerMode(lol.GameId, out var revertError, undoPath), revertError);
        Assert.NotNull(fakeClient.LastRevertPreviousSetting);
        Assert.False(fakeClient.LastRevertPreviousSetting.Found);
    }

    [Fact]
    public void NvidiaUndoStore_GlobalFirstWriteWinsAndRemoveGlobalKeys_WorksAtomically()
    {
        var undoPath = Path.Combine(_tempRoot, "global-undo.json");

        var first = NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstateAdaptive)
        );
        var second = NvidiaUndoStore.PersistGlobalBaseline(
            undoPath,
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstatePreferMax)
        );

        Assert.Equal(first, second);
        Assert.Equal(NvApiDrsConstants.PreferredPstateAdaptive, second.Value);

        NvidiaUndoStore.RemoveGlobalKeys(undoPath, [NvApiDrsConstants.PreferredPstateId]);
        var state = NvidiaUndoStore.Load(undoPath);
        Assert.Empty(state.GlobalSettings);
    }

    [Fact]
    public void NvidiaUndoStore_CorruptStoreOnMutation_PreservesCorruptBackupBeforeWriting()
    {
        var undoPath = Path.Combine(_tempRoot, "sud-nvidia-undo.json");
        const string corruptPayload = "{ broken json payload";
        File.WriteAllText(undoPath, corruptPayload);

        var candidate = new NvDrsGameProfileBackup(
            "Counter-Strike 2",
            "cs2.exe",
            new NvDrsSettingBackup(Existed: false, Value: 0u)
        );
        NvidiaUndoStore.PersistGameBaseline(undoPath, "CounterStrike2", candidate);

        var backups = Directory.GetFiles(_tempRoot, "sud-nvidia-undo.json.corrupt-*.bak");
        var backupFile = Assert.Single(backups);
        Assert.Equal(corruptPayload, File.ReadAllText(backupFile));

        var loaded = NvidiaUndoStore.Load(undoPath);
        Assert.True(loaded.GameProfiles.ContainsKey("CounterStrike2"));
    }

    [Fact]
    public void NvidiaUndoStore_LockedStoreOnMutation_ThrowsAndDoesNotClobberExistingFile()
    {
        var undoPath = Path.Combine(_tempRoot, "locked-undo.json");
        var original = new NvDrsGameProfileBackup(
            "League of Legends",
            @"Game\League of Legends.exe",
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstateAdaptive)
        );
        NvidiaUndoStore.PersistGameBaseline(undoPath, "LeagueOfLegends", original);

        using (
            var exclusiveLock = new FileStream(
                undoPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None
            )
        )
        {
            Assert.Throws<IOException>(() =>
                NvidiaUndoStore.PersistGameBaseline(
                    undoPath,
                    "CounterStrike2",
                    new NvDrsGameProfileBackup(
                        "Counter-Strike 2",
                        "cs2.exe",
                        new NvDrsSettingBackup(Existed: false, Value: 0u)
                    )
                )
            );
        }

        var loaded = NvidiaUndoStore.Load(undoPath);
        Assert.Single(loaded.GameProfiles);
        Assert.Equal(original, loaded.GameProfiles["LeagueOfLegends"]);
    }

    [Fact]
    public void CreateCustomGameProfile_KnownExecutableCs2_ReusesKnownGameIdAndPreservesFirstWriteWins()
    {
        var cs2Path = CreateDummyExe(
            Path.Combine(
                _tempRoot,
                "steamapps",
                "common",
                "Counter-Strike Global Offensive",
                "game",
                "bin",
                "win64",
                "cs2.exe"
            )
        );
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var fakeClient = new FakeNvApiDrsClient
        {
            GlobalPreferredPstate = new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateOptimalPower
            ),
        };
        fakeClient.SetAppSetting(
            "Counter-Strike 2",
            "cs2.exe",
            new NvDrsDwordReadResult(
                Found: true,
                IsPredefined: false,
                Value: NvApiDrsConstants.PreferredPstateAdaptive
            )
        );

        var service = new NvidiaProfileService(fakeClient);
        var discovered = Assert.Single(service.DiscoverInstalledGames([_tempRoot], undoPath));
        Assert.True(service.ApplyGameMaxPerformance(discovered, out var apply1Error, undoPath), apply1Error);

        var customProfile = service.CreateCustomGameProfile(cs2Path, undoPath);
        Assert.Equal("CounterStrike2", customProfile.GameId);
        Assert.Equal("Counter-Strike 2", customProfile.DisplayName);
        Assert.Equal("Counter-Strike 2", customProfile.ProfileName);
        Assert.Equal("cs2.exe", customProfile.ExecutableName);
        Assert.True(customProfile.HasUndoBaseline);

        Assert.True(
            service.ApplyGameMaxPerformance(customProfile, out var apply2Error, undoPath),
            apply2Error
        );

        var undoState = NvidiaUndoStore.Load(undoPath);
        var entry = Assert.Single(undoState.GameProfiles);
        Assert.Equal("CounterStrike2", entry.Key);
        Assert.Equal(
            new NvDrsSettingBackup(Existed: true, Value: NvApiDrsConstants.PreferredPstateAdaptive),
            entry.Value.PreviousPowerSetting
        );
    }

    [Fact]
    public void DiscoverInstalledGames_CustomEpicRocketLeagueRoot_FindsBinariesWin64RocketLeagueExe()
    {
        var epicRlRoot = Path.Combine(_tempRoot, "Games", "RL");
        var rlExe = CreateDummyExe(Path.Combine(epicRlRoot, "Binaries", "Win64", "RocketLeague.exe"));
        var undoPath = Path.Combine(_tempRoot, "undo.json");

        var service = new NvidiaProfileService(new FakeNvApiDrsClient());
        var detected = service.DiscoverInstalledGames([epicRlRoot], undoPath);

        var rl = Assert.Single(detected, g => g.GameId == "RocketLeague");
        Assert.Equal("RocketLeague.exe", rl.ExecutableName);
        Assert.Equal(rlExe, rl.ExecutablePath);
    }

    private static string CreateDummyExe(string fullPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, string.Empty);
        return Path.GetFullPath(fullPath);
    }

    private sealed class FakeNvApiDrsClient : INvApiDrsClient
    {
        private readonly Dictionary<string, NvDrsDwordReadResult> _appSettings = new(
            StringComparer.OrdinalIgnoreCase
        );

        public bool IsAvailable { get; set; } = true;
        public bool FailGlobalWrites { get; set; }
        public bool FailAppReverts { get; set; }
        public int AppApplyCalls { get; private set; }
        public NvDrsDwordReadResult? LastRevertPreviousSetting { get; private set; }
        public Action? OnRevertAppDwordSetting { get; set; }

        public NvDrsDwordReadResult GlobalPreferredPstate { get; set; } = new(false, false, 0u);

        public void SetAppSetting(
            string profileName,
            string executableName,
            NvDrsDwordReadResult value
        )
        {
            _appSettings[executableName] = value;
            _ = profileName;
        }

        public NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId) =>
            settingId == NvApiDrsConstants.PreferredPstateId
                ? GlobalPreferredPstate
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

            if (settings.TryGetValue(NvApiDrsConstants.PreferredPstateId, out var value))
            {
                GlobalPreferredPstate = new NvDrsDwordReadResult(true, false, value);
            }

            error = null;
            return true;
        }

        public bool RestoreGlobalSettingsDefault(
            IReadOnlyCollection<uint> settingIds,
            out string? error
        )
        {
            if (settingIds.Contains(NvApiDrsConstants.PreferredPstateId))
            {
                GlobalPreferredPstate = new NvDrsDwordReadResult(false, false, 0u);
            }

            error = null;
            return true;
        }

        public NvDrsDwordReadResult ReadAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId
        )
        {
            _ = profileName;
            if (
                settingId == NvApiDrsConstants.PreferredPstateId
                && _appSettings.TryGetValue(executableName, out var result)
            )
            {
                return result;
            }

            return new NvDrsDwordReadResult(false, false, 0u);
        }

        public NvDrsAppMutationResult ApplyAppDwordSetting(
            string profileName,
            string executableName,
            string friendlyName,
            uint settingId,
            uint value
        )
        {
            _ = profileName;
            _ = friendlyName;
            AppApplyCalls++;

            var previous = ReadAppDwordSetting(profileName, executableName, settingId);
            _appSettings[executableName] = new NvDrsDwordReadResult(true, false, value);

            return new NvDrsAppMutationResult(true, false, false, previous, null);
        }

        public bool RevertAppDwordSetting(
            string profileName,
            string executableName,
            uint settingId,
            NvDrsDwordReadResult previousSetting,
            out string? error
        )
        {
            _ = profileName;
            _ = settingId;
            LastRevertPreviousSetting = previousSetting;
            OnRevertAppDwordSetting?.Invoke();

            if (FailAppReverts)
            {
                error = "Simulated app revert failure.";
                return false;
            }

            if (previousSetting.Found && !previousSetting.IsPredefined)
            {
                _appSettings[executableName] = previousSetting;
            }
            else
            {
                _appSettings.Remove(executableName);
            }

            error = null;
            return true;
        }
    }
}
