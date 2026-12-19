using System.IO;
using System.Runtime.InteropServices;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>Primary display refresh rate metadata read from Win32 display settings.</summary>
public sealed record DisplayRefreshInfo(string DeviceName, int RefreshRateHz, bool IsPrimary);

/// <summary>Calculated G-Sync / High-Hz global NVDRS configuration plan.</summary>
public sealed record GsyncPresetPlan(
    int MonitorRefreshHz,
    int TargetMaxFps,
    int BackgroundMaxFps,
    NvDrsShaderCachePreset ShaderCachePreset,
    uint ShaderCacheSizeMb,
    bool IsHighRefreshMonitor,
    string? AdvisoryNote
);

/// <summary>Live global NVDRS settings snapshot relevant to the G-Sync High-Hz preset.</summary>
public sealed record GsyncPresetStatus(
    bool IsVSyncForcedOn,
    int? CurrentMaxFps,
    int? CurrentBackgroundMaxFps,
    uint? CurrentShaderCacheMb,
    NvDrsPowerMode GlobalPowerMode,
    bool HasUndoBaseline
);

/// <summary>
/// Reads the primary display refresh rate, computes safe G-Sync / VRR global presets
/// (<c>Hz - 4</c> cap, V-Sync On, 30 FPS background cap, Shader Cache, Normal global power),
/// and applies or reverts those 5 NVDRS global settings with atomic first-write-wins undo.
/// </summary>
public sealed partial class GsyncWizardService
{
    private const string UnavailableError = "NVIDIA Driver Settings (NVAPI) is not available.";
    private const int EnumCurrentSettings = -1;
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001u;
    private const uint DisplayDevicePrimaryDevice = 0x00000004u;

    private static readonly uint[] _gsyncSpecificSettingIds =
    [
        NvApiDrsConstants.VSyncModeId,
        NvApiDrsConstants.FrameRateLimiterV3Id,
        NvApiDrsConstants.BackgroundAppMaxFpsId,
        NvApiDrsConstants.ShaderDiskCacheMaxSizeId,
    ];

    private readonly INvApiDrsClient _drsClient;
    private readonly Func<DisplayRefreshInfo?> _readPrimaryDisplay;

    /// <summary>All five global NVDRS DWORD setting IDs managed by the G-Sync preset.</summary>
    public static IReadOnlyList<uint> ManagedGlobalSettingIds { get; } =
    [
        NvApiDrsConstants.VSyncModeId,
        NvApiDrsConstants.FrameRateLimiterV3Id,
        NvApiDrsConstants.BackgroundAppMaxFpsId,
        NvApiDrsConstants.ShaderDiskCacheMaxSizeId,
        NvApiDrsConstants.PreferredPstateId,
    ];

    /// <summary>Initializes the wizard service using Win32 display probing.</summary>
    public GsyncWizardService(INvApiDrsClient drsClient)
        : this(drsClient, ReadPrimaryDisplayNative) { }

    internal GsyncWizardService(
        INvApiDrsClient drsClient,
        Func<DisplayRefreshInfo?> readPrimaryDisplay
    )
    {
        ArgumentNullException.ThrowIfNull(drsClient);
        ArgumentNullException.ThrowIfNull(readPrimaryDisplay);

        _drsClient = drsClient;
        _readPrimaryDisplay = readPrimaryDisplay;
    }

    /// <summary>
    /// Reads the current refresh rate of the primary display via Win32
    /// <c>EnumDisplaySettingsW</c>, returning <see langword="null"/> when unavailable or unknown.
    /// </summary>
    public DisplayRefreshInfo? GetPrimaryDisplayRefresh() => _readPrimaryDisplay();

    /// <summary>
    /// Builds a G-Sync / High-Hz configuration plan for <paramref name="monitorRefreshHz"/>,
    /// returning <see langword="null"/> when the refresh rate is invalid or non-positive.
    /// </summary>
    public static GsyncPresetPlan? BuildPresetPlan(
        int monitorRefreshHz,
        NvDrsShaderCachePreset shaderCachePreset = NvDrsShaderCachePreset.Size10Gb
    )
    {
        if (monitorRefreshHz <= 0)
        {
            return null;
        }

        var targetMaxFps = Math.Clamp(monitorRefreshHz - 4, 20, 1000);
        var shaderCacheSizeMb = shaderCachePreset switch
        {
            NvDrsShaderCachePreset.DriverDefault => NvApiDrsConstants.ShaderCacheDriverDefault,
            NvDrsShaderCachePreset.Size10Gb => NvApiDrsConstants.ShaderCache10GbMb,
            NvDrsShaderCachePreset.Unlimited => NvApiDrsConstants.ShaderCacheUnlimited,
            _ => throw new ArgumentOutOfRangeException(
                nameof(shaderCachePreset),
                shaderCachePreset,
                "Unsupported shader cache preset."
            ),
        };

        var isHighRefresh = monitorRefreshHz >= 75;
        string? advisoryNote = isHighRefresh
            ? null
            : $"Monitor detected at {monitorRefreshHz} Hz (< 75 Hz). Target cap set to {targetMaxFps} FPS; G-Sync / VRR benefits are most noticeable on 75 Hz+ displays.";

        return new GsyncPresetPlan(
            monitorRefreshHz,
            targetMaxFps,
            BackgroundMaxFps: 30,
            shaderCachePreset,
            shaderCacheSizeMb,
            isHighRefresh,
            advisoryNote
        );
    }

    /// <summary>Reads current global NVDRS values and whether a G-Sync undo baseline exists.</summary>
    public GsyncPresetStatus ReadCurrentStatus(string? undoStorePath = null)
    {
        var storePath = ResolveUndoStorePath(undoStorePath);
        var undoState = NvidiaUndoStore.Load(storePath);

        var vsync = _drsClient.ReadGlobalDwordSetting(NvApiDrsConstants.VSyncModeId);
        var maxFps = _drsClient.ReadGlobalDwordSetting(NvApiDrsConstants.FrameRateLimiterV3Id);
        var backgroundFps = _drsClient.ReadGlobalDwordSetting(
            NvApiDrsConstants.BackgroundAppMaxFpsId
        );
        var shaderCache = _drsClient.ReadGlobalDwordSetting(
            NvApiDrsConstants.ShaderDiskCacheMaxSizeId
        );
        var powerMode = _drsClient.ReadGlobalDwordSetting(NvApiDrsConstants.PreferredPstateId);

        var hasUndoBaseline = _gsyncSpecificSettingIds.Any(undoState.GlobalSettings.ContainsKey);

        return new GsyncPresetStatus(
            IsVSyncForcedOn: vsync.Found && vsync.Value == NvApiDrsConstants.VSyncForceOn,
            CurrentMaxFps: ReadPositiveFps(maxFps),
            CurrentBackgroundMaxFps: ReadPositiveFps(backgroundFps),
            CurrentShaderCacheMb: shaderCache.Found ? shaderCache.Value : null,
            GlobalPowerMode: NvidiaProfileService.MapDwordToPowerMode(powerMode),
            HasUndoBaseline: hasUndoBaseline
        );
    }

    /// <summary>
    /// Captures all five current global NVDRS baselines before mutating them, applies the
    /// G-Sync preset, and persists the baselines first-write-wins only if the NVDRS write succeeds.
    /// </summary>
    public (bool Succeeded, string? Error) ApplyPreset(
        GsyncPresetPlan plan,
        string? undoStorePath = null
    )
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!_drsClient.IsAvailable)
        {
            return (false, UnavailableError);
        }

        if (plan.TargetMaxFps <= 0 || plan.BackgroundMaxFps <= 0)
        {
            return (false, "Invalid G-Sync preset plan frame rate limits.");
        }

        var baselines = new Dictionary<uint, NvDrsSettingBackup>(ManagedGlobalSettingIds.Count);
        foreach (var settingId in ManagedGlobalSettingIds)
        {
            var current = _drsClient.ReadGlobalDwordSetting(settingId);
            baselines[settingId] = ToBackup(current);
        }

        var settingsToWrite = new Dictionary<uint, uint>
        {
            [NvApiDrsConstants.VSyncModeId] = NvApiDrsConstants.VSyncForceOn,
            [NvApiDrsConstants.FrameRateLimiterV3Id] = (uint)plan.TargetMaxFps,
            [NvApiDrsConstants.BackgroundAppMaxFpsId] = (uint)plan.BackgroundMaxFps,
            [NvApiDrsConstants.ShaderDiskCacheMaxSizeId] = plan.ShaderCacheSizeMb,
            [NvApiDrsConstants.PreferredPstateId] = NvApiDrsConstants.PreferredPstateOptimalPower,
        };

        if (!_drsClient.WriteGlobalDwordSettings(settingsToWrite, out var writeError))
        {
            return (false, writeError ?? "Failed to write global G-Sync NVDRS settings.");
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        try
        {
            NvidiaUndoStore.PersistGlobalBaselines(storePath, baselines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var rollback = RestoreBaselinesToDrs(baselines);
            var errorMessage =
                rollback.Errors.Count == 0
                    ? $"Failed to persist G-Sync undo baseline ({ex.Message}); NVDRS settings were rolled back to their prior values."
                    : $"Failed to persist G-Sync undo baseline ({ex.Message}), and NVDRS rollback failed ({string.Join(" ", rollback.Errors)}).";
            return (false, errorMessage);
        }

        return (true, null);
    }

    /// <summary>
    /// Reverts the persisted G-Sync global NVDRS settings and removes only the keys whose
    /// NVDRS restoration succeeded from the undo store.
    /// </summary>
    public (bool Succeeded, string? Error) RevertPreset(string? undoStorePath = null)
    {
        if (!_drsClient.IsAvailable)
        {
            return (false, UnavailableError);
        }

        var storePath = ResolveUndoStorePath(undoStorePath);
        NvidiaUndoState undoState;
        try
        {
            undoState = NvidiaUndoStore.LoadStrict(storePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"Failed to read NVIDIA undo store: {ex.Message}");
        }

        if (!_gsyncSpecificSettingIds.Any(undoState.GlobalSettings.ContainsKey))
        {
            return (false, "No persisted G-Sync undo baseline was found.");
        }

        var managedBaselines = new Dictionary<uint, NvDrsSettingBackup>();
        foreach (var settingId in ManagedGlobalSettingIds)
        {
            if (undoState.GlobalSettings.TryGetValue(settingId, out var backup))
            {
                managedBaselines[settingId] = backup;
            }
        }

        if (managedBaselines.Count == 0)
        {
            return (false, "No persisted G-Sync undo baseline was found.");
        }

        var outcome = RestoreBaselinesToDrs(managedBaselines);

        var preferredPstateFailed =
            managedBaselines.TryGetValue(NvApiDrsConstants.PreferredPstateId, out var pstateBackup)
            && !(pstateBackup.Existed ? outcome.WriteSucceeded : outcome.RestoreSucceeded);

        var anyGsyncKeyFailed = _gsyncSpecificSettingIds.Any(
            id => managedBaselines.ContainsKey(id) && !outcome.SucceededKeys.Contains(id)
        );

        if (preferredPstateFailed && !anyGsyncKeyFailed)
        {
            // Keep G-Sync keys in the store so HasUndoBaseline stays true and a retry can
            // complete the PreferredPstateId revert instead of stranding it.
            outcome.SucceededKeys.RemoveAll(id => _gsyncSpecificSettingIds.Contains(id));
        }

        if (outcome.SucceededKeys.Count > 0)
        {
            try
            {
                NvidiaUndoStore.RemoveGlobalKeys(storePath, outcome.SucceededKeys);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                outcome.Errors.Add($"Failed to update undo store after revert: {ex.Message}");
                return (false, string.Join(" ", outcome.Errors));
            }
        }

        return outcome.Errors.Count == 0
            ? (true, null)
            : (false, string.Join(" ", outcome.Errors));
    }

    private DrsRestoreOutcome RestoreBaselinesToDrs(
        IReadOnlyDictionary<uint, NvDrsSettingBackup> baselines
    )
    {
        var toWrite = new Dictionary<uint, uint>();
        var toRestoreDefault = new List<uint>();

        foreach (var (settingId, backup) in baselines)
        {
            if (backup.Existed)
            {
                toWrite[settingId] = backup.Value;
            }
            else
            {
                toRestoreDefault.Add(settingId);
            }
        }

        var succeededKeys = new List<uint>();
        var errors = new List<string>();
        var writeSucceeded = true;
        var restoreSucceeded = true;

        if (toWrite.Count > 0)
        {
            writeSucceeded = _drsClient.WriteGlobalDwordSettings(toWrite, out var writeError);
            if (writeSucceeded)
            {
                succeededKeys.AddRange(toWrite.Keys);
            }
            else
            {
                errors.Add(writeError ?? "Failed to restore prior global NVDRS DWORD values.");
            }
        }

        if (toRestoreDefault.Count > 0)
        {
            restoreSucceeded = _drsClient.RestoreGlobalSettingsDefault(
                toRestoreDefault,
                out var restoreError
            );
            if (restoreSucceeded)
            {
                succeededKeys.AddRange(toRestoreDefault);
            }
            else
            {
                errors.Add(
                    restoreError ?? "Failed to restore global NVDRS settings to driver defaults."
                );
            }
        }

        return new DrsRestoreOutcome(writeSucceeded, restoreSucceeded, succeededKeys, errors);
    }

    private sealed record DrsRestoreOutcome(
        bool WriteSucceeded,
        bool RestoreSucceeded,
        List<uint> SucceededKeys,
        List<string> Errors
    );

    private static int? ReadPositiveFps(NvDrsDwordReadResult readResult) =>
        readResult.Found && readResult.Value > 0 && readResult.Value <= int.MaxValue
            ? (int)readResult.Value
            : null;

    private static NvDrsSettingBackup ToBackup(NvDrsDwordReadResult readResult) =>
        new(readResult.Found && !readResult.IsPredefined, readResult.Value);

    private static string ResolveUndoStorePath(string? undoStorePath) =>
        string.IsNullOrWhiteSpace(undoStorePath) ? NvidiaUndoStore.DefaultStorePath : undoStorePath;

    private static unsafe DisplayRefreshInfo? ReadPrimaryDisplayNative()
    {
        var primaryDeviceName = FindPrimaryDisplayDeviceName();

        var devMode = new DevModeW { DmSize = (ushort)Marshal.SizeOf<DevModeW>() };
        if (
            primaryDeviceName is not null
            && EnumDisplaySettingsW(primaryDeviceName, EnumCurrentSettings, &devMode)
        )
        {
            return CreateRefreshInfo(primaryDeviceName, &devMode);
        }

        devMode = new DevModeW { DmSize = (ushort)Marshal.SizeOf<DevModeW>() };
        if (EnumDisplaySettingsW(null, EnumCurrentSettings, &devMode))
        {
            var fallbackName = ReadFixedUtf16(devMode.DmDeviceName, 32);
            return CreateRefreshInfo(
                string.IsNullOrWhiteSpace(fallbackName) ? "Primary Display" : fallbackName,
                &devMode
            );
        }

        return null;
    }

    private static unsafe DisplayRefreshInfo? CreateRefreshInfo(
        string deviceName,
        DevModeW* devMode
    )
    {
        var refreshRate = devMode->DmDisplayFrequency;
        if (refreshRate <= 1 || refreshRate > int.MaxValue)
        {
            return null;
        }

        return new DisplayRefreshInfo(deviceName, (int)refreshRate, IsPrimary: true);
    }

    private static unsafe string? FindPrimaryDisplayDeviceName()
    {
        const uint maxAdapters = 32;
        for (uint index = 0; index < maxAdapters; index++)
        {
            var device = new DisplayDeviceW { Cb = (uint)Marshal.SizeOf<DisplayDeviceW>() };
            if (!EnumDisplayDevicesW(null, index, &device, 0))
            {
                break;
            }

            if (
                (device.StateFlags & DisplayDeviceAttachedToDesktop) != 0
                && (device.StateFlags & DisplayDevicePrimaryDevice) != 0
            )
            {
                var name = ReadFixedUtf16(device.DeviceName, 32);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }
        }

        return null;
    }

    private static unsafe string ReadFixedUtf16(ushort* buffer, int maxLength)
    {
        var length = 0;
        while (length < maxLength && buffer[length] != 0)
        {
            length++;
        }

        return length == 0 ? string.Empty : new string((char*)buffer, 0, length);
    }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDisplaySettingsW(
        string? lpszDeviceName,
        int iModeNum,
        DevModeW* lpDevMode
    );

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        DisplayDeviceW* lpDisplayDevice,
        uint dwFlags
    );

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private unsafe struct DevModeW
    {
        [FieldOffset(0)]
        public fixed ushort DmDeviceName[32];

        [FieldOffset(68)]
        public ushort DmSize;

        [FieldOffset(184)]
        public uint DmDisplayFrequency;
    }

    [StructLayout(LayoutKind.Explicit, Size = 840)]
    private unsafe struct DisplayDeviceW
    {
        [FieldOffset(0)]
        public uint Cb;

        [FieldOffset(4)]
        public fixed ushort DeviceName[32];

        [FieldOffset(324)]
        public uint StateFlags;
    }
}
