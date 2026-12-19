namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>Result of reading a DWORD setting from an NVIDIA Driver Settings (NVDRS) profile.</summary>
public sealed record NvDrsDwordReadResult(bool Found, bool IsPredefined, uint Value);

/// <summary>Result of applying a DWORD setting to an application-specific NVDRS profile.</summary>
public sealed record NvDrsAppMutationResult(
    bool Succeeded,
    bool ProfileCreated,
    bool ApplicationCreated,
    NvDrsDwordReadResult PreviousPowerSetting,
    string? ErrorMessage
);

/// <summary>Abstraction over native NVIDIA Driver Settings (NVDRS) operations.</summary>
public interface INvApiDrsClient
{
    /// <summary>Gets whether <c>nvapi64.dll</c> loaded and initialized successfully.</summary>
    bool IsAvailable { get; }

    /// <summary>Reads a DWORD setting from the global (base) NVDRS profile.</summary>
    NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId);

    /// <summary>Writes one or more DWORD settings to the global (base) NVDRS profile and saves them.</summary>
    bool WriteGlobalDwordSettings(IReadOnlyDictionary<uint, uint> settings, out string? error);

    /// <summary>Restores the specified settings in the global (base) NVDRS profile to driver defaults.</summary>
    bool RestoreGlobalSettingsDefault(IReadOnlyCollection<uint> settingIds, out string? error);

    /// <summary>Reads a DWORD setting from the NVDRS profile matching an executable or profile name.</summary>
    NvDrsDwordReadResult ReadAppDwordSetting(
        string profileName,
        string executableName,
        uint settingId
    );

    /// <summary>
    /// Ensures a profile and executable mapping exist, captures the previous setting value,
    /// writes the new DWORD value, and saves DRS settings.
    /// </summary>
    NvDrsAppMutationResult ApplyAppDwordSetting(
        string profileName,
        string executableName,
        string friendlyName,
        uint settingId,
        uint value
    );

    /// <summary>Reverts an application profile setting to its captured prior value or driver default.</summary>
    bool RevertAppDwordSetting(
        string profileName,
        string executableName,
        uint settingId,
        NvDrsDwordReadResult previousSetting,
        out string? error
    );
}
