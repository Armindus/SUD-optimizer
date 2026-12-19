using optimizerDuck.SudModules.Nvidia.Services;

namespace optimizerDuck.Test.SudModules.Nvidia;

public class NvApiDrsNativeTests
{
    [Fact]
    public void NativeStructLayouts_MatchOfficialNvApiAbiSizesAndVersions()
    {
        Assert.Equal(12320, NvApiDrsNativeClient.SettingStructSize);
        Assert.Equal(0x00013020u, NvApiDrsNativeClient.SettingStructVersion);
        Assert.Equal(4116, NvApiDrsNativeClient.ProfileStructSize);
        Assert.Equal(0x00011014u, NvApiDrsNativeClient.ProfileStructVersion);
        Assert.Equal(12296, NvApiDrsNativeClient.ApplicationStructSize);
        Assert.Equal(0x00013008u, NvApiDrsNativeClient.ApplicationStructVersion);
        Assert.Equal(0x00013020u, NvApiDrsNativeClient.MakeVersion(12320, 1));
    }

    [Fact]
    public void SettingConstants_MatchVerifiedNvApiDriverSettingsIds()
    {
        Assert.Equal(0x1057EB71u, NvApiDrsConstants.PreferredPstateId);
        Assert.Equal(0x00000005u, NvApiDrsConstants.PreferredPstateOptimalPower);
        Assert.Equal(0x00000001u, NvApiDrsConstants.PreferredPstatePreferMax);
        Assert.Equal(0x00000000u, NvApiDrsConstants.PreferredPstateAdaptive);

        Assert.Equal(0x00A879CFu, NvApiDrsConstants.VSyncModeId);
        Assert.Equal(0x47814940u, NvApiDrsConstants.VSyncForceOn);
        Assert.Equal(0x08416747u, NvApiDrsConstants.VSyncForceOff);
        Assert.Equal(0x60925292u, NvApiDrsConstants.VSyncUse3DApp);

        Assert.Equal(0x10835002u, NvApiDrsConstants.FrameRateLimiterV3Id);
        Assert.Equal(0x10835016u, NvApiDrsConstants.BackgroundAppMaxFpsId);

        Assert.Equal(0x00AC8497u, NvApiDrsConstants.ShaderDiskCacheMaxSizeId);
        Assert.Equal(0u, NvApiDrsConstants.ShaderCacheDriverDefault);
        Assert.Equal(10240u, NvApiDrsConstants.ShaderCache10GbMb);
        Assert.Equal(0xFFFFFFFFu, NvApiDrsConstants.ShaderCacheUnlimited);
    }

    [Fact]
    public void MissingLibraryPath_ReturnsUnavailableWithoutThrowing()
    {
        using var client = new NvApiDrsNativeClient("nonexistent_nvapi_test_999.dll");

        Assert.False(client.IsAvailable);

        var globalRead = client.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);
        Assert.Equal(new NvDrsDwordReadResult(false, false, 0u), globalRead);

        var writeOk = client.WriteGlobalDwordSettings(
            new Dictionary<uint, uint>
            {
                [NvApiDrsConstants.PreferredPstateId] = NvApiDrsConstants.PreferredPstatePreferMax,
            },
            out var writeError
        );
        Assert.False(writeOk);
        Assert.False(string.IsNullOrWhiteSpace(writeError));

        var emptyWriteOk = client.WriteGlobalDwordSettings(
            new Dictionary<uint, uint>(),
            out var emptyWriteError
        );
        Assert.False(emptyWriteOk);
        Assert.False(string.IsNullOrWhiteSpace(emptyWriteError));

        var restoreOk = client.RestoreGlobalSettingsDefault(
            [NvApiDrsConstants.PreferredPstateId],
            out var restoreError
        );
        Assert.False(restoreOk);
        Assert.False(string.IsNullOrWhiteSpace(restoreError));

        var appRead = client.ReadAppDwordSetting(
            "Test Profile",
            "nonexistent_app.exe",
            NvApiDrsConstants.PreferredPstateId
        );
        Assert.Equal(new NvDrsDwordReadResult(false, false, 0u), appRead);

        var applyResult = client.ApplyAppDwordSetting(
            "Test Profile",
            "nonexistent_app.exe",
            "Test App",
            NvApiDrsConstants.PreferredPstateId,
            NvApiDrsConstants.PreferredPstatePreferMax
        );
        Assert.False(applyResult.Succeeded);
        Assert.False(applyResult.ProfileCreated);
        Assert.False(applyResult.ApplicationCreated);
        Assert.Equal(new NvDrsDwordReadResult(false, false, 0u), applyResult.PreviousPowerSetting);
        Assert.False(string.IsNullOrWhiteSpace(applyResult.ErrorMessage));

        var revertOk = client.RevertAppDwordSetting(
            "Test Profile",
            "nonexistent_app.exe",
            NvApiDrsConstants.PreferredPstateId,
            new NvDrsDwordReadResult(false, false, 0u),
            out var revertError
        );
        Assert.False(revertOk);
        Assert.False(string.IsNullOrWhiteSpace(revertError));

        client.Dispose();
    }

    [Fact]
    public void LiveReadOnlySmoke_WhenNvApiPresent_ReadsGlobalProfileWithoutError()
    {
        using var client = new NvApiDrsNativeClient();
        if (!client.IsAvailable)
        {
            Assert.Skip("nvapi64.dll / NVAPI is not available on this host.");
        }

        uint[] settingIds =
        [
            NvApiDrsConstants.PreferredPstateId,
            NvApiDrsConstants.VSyncModeId,
            NvApiDrsConstants.FrameRateLimiterV3Id,
        ];

        foreach (var settingId in settingIds)
        {
            var result = client.ReadGlobalDwordSettingWithStatus(settingId, out var status);
            Assert.True(
                status is NvApiDrsConstants.NvApiOk or NvApiDrsConstants.NvApiSettingNotFound,
                $"Unexpected NVAPI status {status} reading setting 0x{settingId:X8}."
            );
            if (status == NvApiDrsConstants.NvApiOk)
            {
                Assert.True(result.Found);
            }
            else
            {
                Assert.False(result.Found);
            }
        }
    }
}
