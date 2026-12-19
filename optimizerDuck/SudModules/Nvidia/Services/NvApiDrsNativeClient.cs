using System.Runtime.InteropServices;

namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>
/// Safe native wrapper over <c>nvapi64.dll</c> Driver Settings (NVDRS) APIs using
/// <see cref="NativeLibrary.TryLoad"/> and unmanaged cdecl function pointers.
/// </summary>
public sealed unsafe class NvApiDrsNativeClient : INvApiDrsClient, IDisposable
{
    private const string UnavailableError = "NVIDIA Driver Settings (NVAPI) is not available.";

    private readonly Lock _drsLock = new();
    private nint _libraryHandle;
    private bool _initialized;
    private bool _disposed;

    private delegate* unmanaged[Cdecl]<int> _initialize;
    private delegate* unmanaged[Cdecl]<int> _unload;
    private delegate* unmanaged[Cdecl]<nint*, int> _drsCreateSession;
    private delegate* unmanaged[Cdecl]<nint, int> _drsDestroySession;
    private delegate* unmanaged[Cdecl]<nint, int> _drsLoadSettings;
    private delegate* unmanaged[Cdecl]<nint, int> _drsSaveSettings;
    private delegate* unmanaged[Cdecl]<nint, nint*, int> _drsGetBaseProfile;
    private delegate* unmanaged[Cdecl]<nint, ushort*, nint*, int> _drsFindProfileByName;
    private delegate* unmanaged[Cdecl]<
        nint,
        ushort*,
        nint*,
        NvDrsApplicationV1*,
        int> _drsFindApplicationByName;
    private delegate* unmanaged[Cdecl]<nint, NvDrsProfileV1*, nint*, int> _drsCreateProfile;
    private delegate* unmanaged[Cdecl]<nint, nint, NvDrsApplicationV1*, int> _drsCreateApplication;
    private delegate* unmanaged[Cdecl]<nint, nint, uint, NvDrsSettingV1*, int> _drsGetSetting;
    private delegate* unmanaged[Cdecl]<nint, nint, NvDrsSettingV1*, int> _drsSetSetting;
    private delegate* unmanaged[Cdecl]<nint, nint, uint, int> _drsRestoreProfileDefaultSetting;

    /// <summary>Size in bytes of <c>NVDRS_SETTING_V1</c>.</summary>
    public static int SettingStructSize => sizeof(NvDrsSettingV1);

    /// <summary>NVAPI version field for <c>NVDRS_SETTING_V1</c>.</summary>
    public static uint SettingStructVersion => MakeVersion(SettingStructSize, 1);

    /// <summary>Size in bytes of <c>NVDRS_PROFILE_V1</c>.</summary>
    public static int ProfileStructSize => sizeof(NvDrsProfileV1);

    /// <summary>NVAPI version field for <c>NVDRS_PROFILE_V1</c>.</summary>
    public static uint ProfileStructVersion => MakeVersion(ProfileStructSize, 1);

    /// <summary>Size in bytes of <c>NVDRS_APPLICATION_V1</c>.</summary>
    public static int ApplicationStructSize => sizeof(NvDrsApplicationV1);

    /// <summary>NVAPI version field for <c>NVDRS_APPLICATION_V1</c>.</summary>
    public static uint ApplicationStructVersion => MakeVersion(ApplicationStructSize, 1);

    /// <inheritdoc />
    public bool IsAvailable { get; private set; }

    /// <summary>Initializes a client targeting the system <c>nvapi64.dll</c>.</summary>
    public NvApiDrsNativeClient()
        : this(NvApiDrsConstants.DefaultLibraryName) { }

    internal NvApiDrsNativeClient(string libraryName)
    {
        if (string.IsNullOrWhiteSpace(libraryName))
        {
            return;
        }

        try
        {
            if (
                !NativeLibrary.TryLoad(
                    libraryName,
                    typeof(NvApiDrsNativeClient).Assembly,
                    DllImportSearchPath.System32,
                    out _libraryHandle
                )
            )
            {
                return;
            }

            if (
                !NativeLibrary.TryGetExport(
                    _libraryHandle,
                    "nvapi_QueryInterface",
                    out var queryInterfaceAddress
                )
                || queryInterfaceAddress == 0
            )
            {
                ReleaseLibraryUnsafe();
                return;
            }

            var queryInterface = (delegate* unmanaged[Cdecl]<uint, nint>)queryInterfaceAddress;
            if (!ResolveExports(queryInterface))
            {
                ReleaseLibraryUnsafe();
                return;
            }

            if (_initialize() != NvApiDrsConstants.NvApiOk)
            {
                ReleaseLibraryUnsafe();
                return;
            }

            _initialized = true;
            IsAvailable = true;
        }
        catch
        {
            ReleaseLibraryUnsafe();
        }
    }

    /// <summary>Computes an NVAPI struct version header from struct size and version number.</summary>
    public static uint MakeVersion(int size, int version) => (uint)size | ((uint)version << 16);

    /// <inheritdoc />
    public NvDrsDwordReadResult ReadGlobalDwordSetting(uint settingId) =>
        ReadGlobalDwordSettingWithStatus(settingId, out _);

    internal NvDrsDwordReadResult ReadGlobalDwordSettingWithStatus(uint settingId, out int status)
    {
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                status = -1;
                return new NvDrsDwordReadResult(false, false, 0u);
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out status))
                {
                    return new NvDrsDwordReadResult(false, false, 0u);
                }

                nint baseProfile = 0;
                status = _drsGetBaseProfile(session, &baseProfile);
                if (status != NvApiDrsConstants.NvApiOk || baseProfile == 0)
                {
                    return new NvDrsDwordReadResult(false, false, 0u);
                }

                return ReadProfileSetting(session, baseProfile, settingId, out status);
            }
            catch
            {
                status = -1;
                return new NvDrsDwordReadResult(false, false, 0u);
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public bool WriteGlobalDwordSettings(IReadOnlyDictionary<uint, uint> settings, out string? error)
    {
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                error = UnavailableError;
                return false;
            }

            if (settings is null)
            {
                error = "No NVDRS settings were provided.";
                return false;
            }

            if (settings.Count == 0)
            {
                error = null;
                return true;
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out var openStatus))
                {
                    error = $"Failed to open NVDRS session (status {openStatus}).";
                    return false;
                }

                nint baseProfile = 0;
                var profileStatus = _drsGetBaseProfile(session, &baseProfile);
                if (profileStatus != NvApiDrsConstants.NvApiOk || baseProfile == 0)
                {
                    error = $"Failed to resolve NVDRS base profile (status {profileStatus}).";
                    return false;
                }

                foreach (var (settingId, value) in settings)
                {
                    var setStatus = WriteProfileDwordSetting(session, baseProfile, settingId, value);
                    if (setStatus != NvApiDrsConstants.NvApiOk)
                    {
                        error =
                            $"Failed to write NVDRS setting 0x{settingId:X8} (status {setStatus}).";
                        return false;
                    }
                }

                var saveStatus = _drsSaveSettings(session);
                if (saveStatus != NvApiDrsConstants.NvApiOk)
                {
                    error = $"Failed to save NVDRS settings (status {saveStatus}).";
                    return false;
                }

                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public bool RestoreGlobalSettingsDefault(IReadOnlyCollection<uint> settingIds, out string? error)
    {
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                error = UnavailableError;
                return false;
            }

            if (settingIds is null)
            {
                error = "No NVDRS setting IDs were provided.";
                return false;
            }

            if (settingIds.Count == 0)
            {
                error = null;
                return true;
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out var openStatus))
                {
                    error = $"Failed to open NVDRS session (status {openStatus}).";
                    return false;
                }

                nint baseProfile = 0;
                var profileStatus = _drsGetBaseProfile(session, &baseProfile);
                if (profileStatus != NvApiDrsConstants.NvApiOk || baseProfile == 0)
                {
                    error = $"Failed to resolve NVDRS base profile (status {profileStatus}).";
                    return false;
                }

                var anyRestored = false;
                foreach (var settingId in settingIds)
                {
                    var restoreStatus = _drsRestoreProfileDefaultSetting(
                        session,
                        baseProfile,
                        settingId
                    );
                    if (restoreStatus == NvApiDrsConstants.NvApiOk)
                    {
                        anyRestored = true;
                        continue;
                    }

                    if (restoreStatus == NvApiDrsConstants.NvApiSettingNotFound)
                    {
                        continue;
                    }

                    error =
                        $"Failed to restore NVDRS setting 0x{settingId:X8} (status {restoreStatus}).";
                    return false;
                }

                if (anyRestored)
                {
                    var saveStatus = _drsSaveSettings(session);
                    if (saveStatus != NvApiDrsConstants.NvApiOk)
                    {
                        error = $"Failed to save NVDRS settings (status {saveStatus}).";
                        return false;
                    }
                }

                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public NvDrsDwordReadResult ReadAppDwordSetting(
        string profileName,
        string executableName,
        uint settingId
    )
    {
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                return new NvDrsDwordReadResult(false, false, 0u);
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out _))
                {
                    return new NvDrsDwordReadResult(false, false, 0u);
                }

                if (
                    !TryFindExistingProfile(
                        session,
                        profileName,
                        executableName,
                        out var profile,
                        out _
                    )
                )
                {
                    return new NvDrsDwordReadResult(false, false, 0u);
                }

                return ReadProfileSetting(session, profile, settingId, out _);
            }
            catch
            {
                return new NvDrsDwordReadResult(false, false, 0u);
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public NvDrsAppMutationResult ApplyAppDwordSetting(
        string profileName,
        string executableName,
        string friendlyName,
        uint settingId,
        uint value
    )
    {
        var emptyPrevious = new NvDrsDwordReadResult(false, false, 0u);
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                return new NvDrsAppMutationResult(false, false, false, emptyPrevious, UnavailableError);
            }

            if (string.IsNullOrWhiteSpace(profileName) || string.IsNullOrWhiteSpace(executableName))
            {
                return new NvDrsAppMutationResult(
                    false,
                    false,
                    false,
                    emptyPrevious,
                    "Profile name and executable name are required."
                );
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out var openStatus))
                {
                    return new NvDrsAppMutationResult(
                        false,
                        false,
                        false,
                        emptyPrevious,
                        $"Failed to open NVDRS session (status {openStatus})."
                    );
                }

                var profileCreated = false;
                var applicationCreated = false;

                var appStatus = FindApplicationByName(session, executableName, out var profile);
                if (appStatus != NvApiDrsConstants.NvApiOk || profile == 0)
                {
                    if (
                        appStatus
                        is not NvApiDrsConstants.NvApiExecutableNotFound
                            and not NvApiDrsConstants.NvApiProfileNotFound
                    )
                    {
                        return new NvDrsAppMutationResult(
                            false,
                            false,
                            false,
                            emptyPrevious,
                            $"Failed to query NVDRS application '{executableName}' (status {appStatus})."
                        );
                    }

                    var profileStatus = FindProfileByName(session, profileName, out profile);
                    if (profileStatus == NvApiDrsConstants.NvApiProfileNotFound)
                    {
                        var createProfileStatus = CreateProfile(session, profileName, out profile);
                        if (createProfileStatus != NvApiDrsConstants.NvApiOk || profile == 0)
                        {
                            return new NvDrsAppMutationResult(
                                false,
                                false,
                                false,
                                emptyPrevious,
                                $"Failed to create NVDRS profile '{profileName}' (status {createProfileStatus})."
                            );
                        }

                        profileCreated = true;
                    }
                    else if (profileStatus != NvApiDrsConstants.NvApiOk || profile == 0)
                    {
                        return new NvDrsAppMutationResult(
                            false,
                            false,
                            false,
                            emptyPrevious,
                            $"Failed to query NVDRS profile '{profileName}' (status {profileStatus})."
                        );
                    }

                    var resolvedFriendlyName = string.IsNullOrWhiteSpace(friendlyName)
                        ? executableName
                        : friendlyName;
                    var createAppStatus = CreateApplication(
                        session,
                        profile,
                        executableName,
                        resolvedFriendlyName
                    );
                    if (createAppStatus == NvApiDrsConstants.NvApiExecutableAlreadyInUse)
                    {
                        return new NvDrsAppMutationResult(
                            false,
                            false,
                            false,
                            emptyPrevious,
                            $"Executable '{executableName}' is already bound to another NVDRS profile."
                        );
                    }

                    if (createAppStatus != NvApiDrsConstants.NvApiOk)
                    {
                        return new NvDrsAppMutationResult(
                            false,
                            false,
                            false,
                            emptyPrevious,
                            $"Failed to attach '{executableName}' to NVDRS profile '{profileName}' (status {createAppStatus})."
                        );
                    }

                    applicationCreated = true;
                }

                // Capture pre-change state before mutating so callers can persist exact undo metadata.
                var previous = ReadProfileSetting(session, profile, settingId, out var readStatus);
                if (
                    readStatus
                    is not NvApiDrsConstants.NvApiOk
                        and not NvApiDrsConstants.NvApiSettingNotFound
                )
                {
                    return new NvDrsAppMutationResult(
                        false,
                        false,
                        false,
                        emptyPrevious,
                        $"Failed to read previous NVDRS setting 0x{settingId:X8} (status {readStatus})."
                    );
                }

                var setStatus = WriteProfileDwordSetting(session, profile, settingId, value);
                if (setStatus != NvApiDrsConstants.NvApiOk)
                {
                    return new NvDrsAppMutationResult(
                        false,
                        false,
                        false,
                        previous,
                        $"Failed to write NVDRS setting 0x{settingId:X8} (status {setStatus})."
                    );
                }

                var saveStatus = _drsSaveSettings(session);
                if (saveStatus != NvApiDrsConstants.NvApiOk)
                {
                    return new NvDrsAppMutationResult(
                        false,
                        false,
                        false,
                        previous,
                        $"Failed to save NVDRS settings (status {saveStatus})."
                    );
                }

                return new NvDrsAppMutationResult(
                    true,
                    profileCreated,
                    applicationCreated,
                    previous,
                    null
                );
            }
            catch (Exception ex)
            {
                return new NvDrsAppMutationResult(false, false, false, emptyPrevious, ex.Message);
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public bool RevertAppDwordSetting(
        string profileName,
        string executableName,
        uint settingId,
        NvDrsDwordReadResult previousSetting,
        out string? error
    )
    {
        lock (_drsLock)
        {
            if (_disposed || !IsAvailable)
            {
                error = UnavailableError;
                return false;
            }

            nint session = 0;
            try
            {
                if (!TryOpenSession(out session, out var openStatus))
                {
                    error = $"Failed to open NVDRS session (status {openStatus}).";
                    return false;
                }

                if (
                    !TryFindExistingProfile(
                        session,
                        profileName,
                        executableName,
                        out var profile,
                        out var lookupStatus
                    )
                )
                {
                    error =
                        $"NVDRS profile '{profileName}' for '{executableName}' was not found (status {lookupStatus}).";
                    return false;
                }

                var shouldSave = true;
                int revertStatus;
                if (previousSetting.Found && !previousSetting.IsPredefined)
                {
                    revertStatus = WriteProfileDwordSetting(
                        session,
                        profile,
                        settingId,
                        previousSetting.Value
                    );
                }
                else
                {
                    revertStatus = _drsRestoreProfileDefaultSetting(session, profile, settingId);
                    if (revertStatus == NvApiDrsConstants.NvApiSettingNotFound)
                    {
                        shouldSave = false;
                        revertStatus = NvApiDrsConstants.NvApiOk;
                    }
                }

                if (revertStatus != NvApiDrsConstants.NvApiOk)
                {
                    error =
                        $"Failed to revert NVDRS setting 0x{settingId:X8} (status {revertStatus}).";
                    return false;
                }

                if (shouldSave)
                {
                    var saveStatus = _drsSaveSettings(session);
                    if (saveStatus != NvApiDrsConstants.NvApiOk)
                    {
                        error = $"Failed to save NVDRS settings (status {saveStatus}).";
                        return false;
                    }
                }

                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                CloseSession(session);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_drsLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            IsAvailable = false;

            if (_initialized && _unload != null)
            {
                try
                {
                    _ = _unload();
                }
                catch
                {
                    // Best-effort native shutdown.
                }
            }

            _initialized = false;
            ReleaseLibraryUnsafe();
        }
    }

    private bool ResolveExports(delegate* unmanaged[Cdecl]<uint, nint> queryInterface)
    {
        _initialize = (delegate* unmanaged[Cdecl]<int>)queryInterface(NvApiDrsConstants.NvApiInitialize);
        _unload = (delegate* unmanaged[Cdecl]<int>)queryInterface(NvApiDrsConstants.NvApiUnload);
        _drsCreateSession = (delegate* unmanaged[Cdecl]<nint*, int>)
            queryInterface(NvApiDrsConstants.DrsCreateSession);
        _drsDestroySession = (delegate* unmanaged[Cdecl]<nint, int>)
            queryInterface(NvApiDrsConstants.DrsDestroySession);
        _drsLoadSettings = (delegate* unmanaged[Cdecl]<nint, int>)
            queryInterface(NvApiDrsConstants.DrsLoadSettings);
        _drsSaveSettings = (delegate* unmanaged[Cdecl]<nint, int>)
            queryInterface(NvApiDrsConstants.DrsSaveSettings);
        _drsGetBaseProfile = (delegate* unmanaged[Cdecl]<nint, nint*, int>)
            queryInterface(NvApiDrsConstants.DrsGetBaseProfile);
        _drsFindProfileByName = (delegate* unmanaged[Cdecl]<nint, ushort*, nint*, int>)
            queryInterface(NvApiDrsConstants.DrsFindProfileByName);
        _drsFindApplicationByName = (delegate* unmanaged[Cdecl]<
            nint,
            ushort*,
            nint*,
            NvDrsApplicationV1*,
            int>)queryInterface(NvApiDrsConstants.DrsFindApplicationByName);
        _drsCreateProfile = (delegate* unmanaged[Cdecl]<nint, NvDrsProfileV1*, nint*, int>)
            queryInterface(NvApiDrsConstants.DrsCreateProfile);
        _drsCreateApplication = (delegate* unmanaged[Cdecl]<nint, nint, NvDrsApplicationV1*, int>)
            queryInterface(NvApiDrsConstants.DrsCreateApplication);
        _drsGetSetting = (delegate* unmanaged[Cdecl]<nint, nint, uint, NvDrsSettingV1*, int>)
            queryInterface(NvApiDrsConstants.DrsGetSetting);
        _drsSetSetting = (delegate* unmanaged[Cdecl]<nint, nint, NvDrsSettingV1*, int>)
            queryInterface(NvApiDrsConstants.DrsSetSetting);
        _drsRestoreProfileDefaultSetting = (delegate* unmanaged[Cdecl]<nint, nint, uint, int>)
            queryInterface(NvApiDrsConstants.DrsRestoreProfileDefaultSetting);

        return _initialize != null
            && _unload != null
            && _drsCreateSession != null
            && _drsDestroySession != null
            && _drsLoadSettings != null
            && _drsSaveSettings != null
            && _drsGetBaseProfile != null
            && _drsFindProfileByName != null
            && _drsFindApplicationByName != null
            && _drsCreateProfile != null
            && _drsCreateApplication != null
            && _drsGetSetting != null
            && _drsSetSetting != null
            && _drsRestoreProfileDefaultSetting != null;
    }

    private void ReleaseLibraryUnsafe()
    {
        _initialize = null;
        _unload = null;
        _drsCreateSession = null;
        _drsDestroySession = null;
        _drsLoadSettings = null;
        _drsSaveSettings = null;
        _drsGetBaseProfile = null;
        _drsFindProfileByName = null;
        _drsFindApplicationByName = null;
        _drsCreateProfile = null;
        _drsCreateApplication = null;
        _drsGetSetting = null;
        _drsSetSetting = null;
        _drsRestoreProfileDefaultSetting = null;
        _initialized = false;
        IsAvailable = false;

        if (_libraryHandle != 0)
        {
            NativeLibrary.Free(_libraryHandle);
            _libraryHandle = 0;
        }
    }

    private bool TryOpenSession(out nint session, out int status)
    {
        session = 0;
        nint localSession = 0;
        status = _drsCreateSession(&localSession);
        if (status != NvApiDrsConstants.NvApiOk || localSession == 0)
        {
            return false;
        }

        status = _drsLoadSettings(localSession);
        if (status != NvApiDrsConstants.NvApiOk)
        {
            _ = _drsDestroySession(localSession);
            return false;
        }

        session = localSession;
        return true;
    }

    private void CloseSession(nint session)
    {
        if (session != 0 && _drsDestroySession != null)
        {
            _ = _drsDestroySession(session);
        }
    }

    private bool TryFindExistingProfile(
        nint session,
        string profileName,
        string executableName,
        out nint profile,
        out int status
    )
    {
        profile = 0;
        status = NvApiDrsConstants.NvApiProfileNotFound;

        if (!string.IsNullOrWhiteSpace(executableName))
        {
            status = FindApplicationByName(session, executableName, out profile);
            if (status == NvApiDrsConstants.NvApiOk && profile != 0)
            {
                return true;
            }

            if (
                status
                is not NvApiDrsConstants.NvApiExecutableNotFound
                    and not NvApiDrsConstants.NvApiProfileNotFound
            )
            {
                profile = 0;
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(profileName))
        {
            status = FindProfileByName(session, profileName, out profile);
            if (status == NvApiDrsConstants.NvApiOk && profile != 0)
            {
                return true;
            }
        }

        profile = 0;
        return false;
    }

    private int FindApplicationByName(nint session, string executableName, out nint profile)
    {
        profile = 0;
        // Allocate large NVDRS buffers on the unmanaged heap to avoid stack pressure.
        ushort* appNameBuffer = null;
        NvDrsApplicationV1* application = null;
        try
        {
            appNameBuffer = AllocZeroedUnicodeBuffer();
            application = AllocZeroed<NvDrsApplicationV1>();
            CopyUtf16String(appNameBuffer, executableName);
            application->Version = ApplicationStructVersion;

            nint foundProfile = 0;
            var status = _drsFindApplicationByName(session, appNameBuffer, &foundProfile, application);
            if (status == NvApiDrsConstants.NvApiOk)
            {
                profile = foundProfile;
            }

            return status;
        }
        finally
        {
            NativeMemory.Free(application);
            NativeMemory.Free(appNameBuffer);
        }
    }

    private int FindProfileByName(nint session, string profileName, out nint profile)
    {
        profile = 0;
        var profileNameBuffer = AllocZeroedUnicodeBuffer();
        try
        {
            CopyUtf16String(profileNameBuffer, profileName);
            nint foundProfile = 0;
            var status = _drsFindProfileByName(session, profileNameBuffer, &foundProfile);
            if (status == NvApiDrsConstants.NvApiOk)
            {
                profile = foundProfile;
            }

            return status;
        }
        finally
        {
            NativeMemory.Free(profileNameBuffer);
        }
    }

    private int CreateProfile(nint session, string profileName, out nint profile)
    {
        profile = 0;
        var profileInfo = AllocZeroed<NvDrsProfileV1>();
        try
        {
            profileInfo->Version = ProfileStructVersion;
            CopyUtf16String(profileInfo->ProfileName, profileName);

            nint createdProfile = 0;
            var status = _drsCreateProfile(session, profileInfo, &createdProfile);
            if (status == NvApiDrsConstants.NvApiOk)
            {
                profile = createdProfile;
            }

            return status;
        }
        finally
        {
            NativeMemory.Free(profileInfo);
        }
    }

    private int CreateApplication(
        nint session,
        nint profile,
        string executableName,
        string friendlyName
    )
    {
        var application = AllocZeroed<NvDrsApplicationV1>();
        try
        {
            application->Version = ApplicationStructVersion;
            application->IsPredefined = 0;
            CopyUtf16String(application->AppName, executableName);
            CopyUtf16String(application->UserFriendlyName, friendlyName);
            return _drsCreateApplication(session, profile, application);
        }
        finally
        {
            NativeMemory.Free(application);
        }
    }

    private NvDrsDwordReadResult ReadProfileSetting(
        nint session,
        nint profile,
        uint settingId,
        out int status
    )
    {
        var setting = AllocZeroed<NvDrsSettingV1>();
        try
        {
            setting->Version = SettingStructVersion;
            status = _drsGetSetting(session, profile, settingId, setting);
            if (status != NvApiDrsConstants.NvApiOk)
            {
                return new NvDrsDwordReadResult(false, false, 0u);
            }

            return new NvDrsDwordReadResult(
                true,
                setting->IsCurrentPredefined != 0,
                setting->U32CurrentValue
            );
        }
        finally
        {
            NativeMemory.Free(setting);
        }
    }

    private int WriteProfileDwordSetting(nint session, nint profile, uint settingId, uint value)
    {
        var setting = AllocZeroed<NvDrsSettingV1>();
        try
        {
            setting->Version = SettingStructVersion;
            setting->SettingId = settingId;
            setting->SettingType = NvApiDrsConstants.SettingTypeDword;
            setting->U32CurrentValue = value;
            return _drsSetSetting(session, profile, setting);
        }
        finally
        {
            NativeMemory.Free(setting);
        }
    }

    private static T* AllocZeroed<T>()
        where T : unmanaged => (T*)NativeMemory.AllocZeroed(1, (nuint)sizeof(T));

    private static ushort* AllocZeroedUnicodeBuffer() =>
        (ushort*)NativeMemory.AllocZeroed(NvApiDrsConstants.UnicodeStringLength, sizeof(ushort));

    private static void CopyUtf16String(ushort* destination, string value)
    {
        var length = Math.Min(value.Length, NvApiDrsConstants.UnicodeStringLength - 1);
        var destSpan = new Span<char>(destination, NvApiDrsConstants.UnicodeStringLength);
        value.AsSpan(0, length).CopyTo(destSpan);
        destSpan[length] = '\0';
    }

    [StructLayout(LayoutKind.Explicit, Size = 12320)]
    private struct NvDrsSettingV1
    {
        [FieldOffset(0)]
        public uint Version;

        [FieldOffset(4)]
        public fixed ushort SettingName[NvApiDrsConstants.UnicodeStringLength];

        [FieldOffset(4100)]
        public uint SettingId;

        [FieldOffset(4104)]
        public uint SettingType;

        [FieldOffset(4108)]
        public uint SettingLocation;

        [FieldOffset(4112)]
        public uint IsCurrentPredefined;

        [FieldOffset(4116)]
        public uint IsPredefinedValid;

        [FieldOffset(4120)]
        public uint U32PredefinedValue;

        [FieldOffset(8220)]
        public uint U32CurrentValue;
    }

    [StructLayout(LayoutKind.Explicit, Size = 4116)]
    private struct NvDrsProfileV1
    {
        [FieldOffset(0)]
        public uint Version;

        [FieldOffset(4)]
        public fixed ushort ProfileName[NvApiDrsConstants.UnicodeStringLength];

        [FieldOffset(4100)]
        public uint GpuSupport;

        [FieldOffset(4104)]
        public uint IsPredefined;

        [FieldOffset(4108)]
        public uint NumOfApps;

        [FieldOffset(4112)]
        public uint NumOfSettings;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12296)]
    private struct NvDrsApplicationV1
    {
        [FieldOffset(0)]
        public uint Version;

        [FieldOffset(4)]
        public uint IsPredefined;

        [FieldOffset(8)]
        public fixed ushort AppName[NvApiDrsConstants.UnicodeStringLength];

        [FieldOffset(4104)]
        public fixed ushort UserFriendlyName[NvApiDrsConstants.UnicodeStringLength];

        [FieldOffset(8200)]
        public fixed ushort Launcher[NvApiDrsConstants.UnicodeStringLength];
    }
}
