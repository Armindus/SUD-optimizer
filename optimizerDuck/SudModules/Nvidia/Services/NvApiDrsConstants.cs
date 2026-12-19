namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>
/// Verified NVAPI Driver Settings (NVDRS) identifiers, values, query-interface hashes, and status codes
/// from <c>NvApiDriverSettings.h</c> and <c>nvapi.h</c>.
/// </summary>
public static class NvApiDrsConstants
{
    public const string DefaultLibraryName = "nvapi64.dll";
    public const int UnicodeStringLength = 2048;
    public const uint SettingTypeDword = 0u;

    // Setting IDs and values (NvApiDriverSettings.h)
    public const uint PreferredPstateId = 0x1057EB71u;
    public const uint PreferredPstateAdaptive = 0x00000000u;
    public const uint PreferredPstatePreferMax = 0x00000001u;
    public const uint PreferredPstateOptimalPower = 0x00000005u;

    public const uint VSyncModeId = 0x00A879CFu;
    public const uint VSyncForceOff = 0x08416747u;
    public const uint VSyncForceOn = 0x47814940u;
    public const uint VSyncUse3DApp = 0x60925292u;

    public const uint FrameRateLimiterV3Id = 0x10835002u;
    public const uint BackgroundAppMaxFpsId = 0x10835016u;

    public const uint ShaderDiskCacheMaxSizeId = 0x00AC8497u;
    public const uint ShaderCacheDriverDefault = 0u;
    public const uint ShaderCache10GbMb = 10240u;
    public const uint ShaderCacheUnlimited = 0xFFFFFFFFu;

    // nvapi_QueryInterface function IDs (nvapi.h)
    public const uint NvApiInitialize = 0x0150E828u;
    public const uint NvApiUnload = 0xD22BDD7Eu;
    public const uint DrsCreateSession = 0x0694D52Eu;
    public const uint DrsDestroySession = 0xDAD9CFF8u;
    public const uint DrsLoadSettings = 0x375DBD6Bu;
    public const uint DrsSaveSettings = 0xFCBC7E14u;
    public const uint DrsGetBaseProfile = 0xDA8466A0u;
    public const uint DrsFindProfileByName = 0x7E4A9A0Bu;
    public const uint DrsFindApplicationByName = 0xEEE566B2u;
    public const uint DrsCreateProfile = 0xCC176068u;
    public const uint DrsCreateApplication = 0x4347A9DEu;
    public const uint DrsGetSetting = 0x73BF8338u;
    public const uint DrsSetSetting = 0x577DD202u;
    public const uint DrsRestoreProfileDefaultSetting = 0x53F0381Eu;

    // Status codes (nvapi_lite_common.h / nvapi.h)
    public const int NvApiOk = 0;
    public const int NvApiSettingNotFound = -160;
    public const int NvApiProfileNotFound = -163;
    public const int NvApiExecutableNotFound = -164;
    public const int NvApiExecutableAlreadyInUse = -165;
}
