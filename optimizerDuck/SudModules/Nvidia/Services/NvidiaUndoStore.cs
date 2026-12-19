using System.IO;
using System.Text;
using System.Text.Json;
using optimizerDuck.Common.Helpers;

namespace optimizerDuck.SudModules.Nvidia.Services;

/// <summary>Captured NVDRS DWORD baseline before optimizerDuck modifies a setting.</summary>
public sealed record NvDrsSettingBackup(bool Existed, uint Value);

/// <summary>Captured per-game NVDRS baseline required to revert a power profile change.</summary>
public sealed record NvDrsGameProfileBackup(
    string ProfileName,
    string ExecutableName,
    NvDrsSettingBackup PreviousPowerSetting
);

/// <summary>Persisted NVDRS undo state stored in <c>sud-nvidia-undo.json</c>.</summary>
public sealed record NvidiaUndoState(
    Dictionary<uint, NvDrsSettingBackup> GlobalSettings,
    Dictionary<string, NvDrsGameProfileBackup> GameProfiles
);

/// <summary>
/// Thread-safe, atomic JSON persistence for NVDRS global and per-game undo baselines using
/// first-write-wins semantics so repeated applies never overwrite the original baseline.
/// </summary>
public static class NvidiaUndoStore
{
    private static readonly Lock _storeLock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    /// <summary>Default path for the persisted NVDRS undo store.</summary>
    public static string DefaultStorePath =>
        Path.Combine(Shared.RevertDirectory, "sud-nvidia-undo.json");

    /// <summary>
    /// Persists the original global NVDRS setting baseline if no baseline is currently stored
    /// for <paramref name="settingId"/> (first-write-wins).
    /// </summary>
    public static NvDrsSettingBackup PersistGlobalBaseline(
        string storePath,
        uint settingId,
        NvDrsSettingBackup candidate
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        ArgumentNullException.ThrowIfNull(candidate);

        lock (_storeLock)
        {
            var state = LoadForMutationUnsafe(storePath);
            if (state.GlobalSettings.TryGetValue(settingId, out var existing))
            {
                return existing;
            }

            state.GlobalSettings[settingId] = candidate;
            WriteUnsafe(storePath, state);
            return candidate;
        }
    }

    /// <summary>
    /// Persists multiple global NVDRS setting baselines in a single atomic write, preserving any
    /// keys that are already stored (first-write-wins), and returns the resulting entries for the
    /// requested keys.
    /// </summary>
    public static IReadOnlyDictionary<uint, NvDrsSettingBackup> PersistGlobalBaselines(
        string storePath,
        IReadOnlyDictionary<uint, NvDrsSettingBackup> candidates
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        ArgumentNullException.ThrowIfNull(candidates);

        var result = new Dictionary<uint, NvDrsSettingBackup>(candidates.Count);
        if (candidates.Count == 0)
        {
            return result;
        }

        foreach (var candidate in candidates.Values)
        {
            ArgumentNullException.ThrowIfNull(candidate);
        }

        lock (_storeLock)
        {
            var state = LoadForMutationUnsafe(storePath);
            var added = false;
            foreach (var (settingId, candidate) in candidates)
            {
                if (state.GlobalSettings.TryGetValue(settingId, out var existing))
                {
                    result[settingId] = existing;
                }
                else
                {
                    state.GlobalSettings[settingId] = candidate;
                    result[settingId] = candidate;
                    added = true;
                }
            }

            if (added)
            {
                WriteUnsafe(storePath, state);
            }

            return result;
        }
    }

    /// <summary>
    /// Persists the original per-game NVDRS power baseline if no baseline is currently stored
    /// for <paramref name="gameKey"/> (first-write-wins).
    /// </summary>
    public static NvDrsGameProfileBackup PersistGameBaseline(
        string storePath,
        string gameKey,
        NvDrsGameProfileBackup candidate
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameKey);
        ArgumentNullException.ThrowIfNull(candidate);

        lock (_storeLock)
        {
            var state = LoadForMutationUnsafe(storePath);
            if (state.GameProfiles.TryGetValue(gameKey, out var existing))
            {
                return existing;
            }

            state.GameProfiles[gameKey] = candidate;
            WriteUnsafe(storePath, state);
            return candidate;
        }
    }

    /// <summary>
    /// Loads the persisted NVDRS undo state, returning empty dictionaries when the file is
    /// missing, empty, or unreadable.
    /// </summary>
    public static NvidiaUndoState Load(string storePath)
    {
        if (string.IsNullOrWhiteSpace(storePath))
        {
            return CreateEmptyState();
        }

        lock (_storeLock)
        {
            return LoadForReadUnsafe(storePath);
        }
    }

    /// <summary>
    /// Loads the persisted NVDRS undo state without creating corrupt-file backups and without
    /// swallowing <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>. Returns
    /// empty dictionaries when the file is missing, empty, or contains invalid JSON.
    /// </summary>
    public static NvidiaUndoState LoadStrict(string storePath)
    {
        if (string.IsNullOrWhiteSpace(storePath))
        {
            return CreateEmptyState();
        }

        lock (_storeLock)
        {
            return LoadNoBackupUnsafe(storePath);
        }
    }

    /// <summary>Removes the specified global setting keys from the persisted undo state.</summary>
    public static void RemoveGlobalKeys(string storePath, IEnumerable<uint> settingIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        ArgumentNullException.ThrowIfNull(settingIds);

        lock (_storeLock)
        {
            if (!File.Exists(storePath))
            {
                return;
            }

            var state = LoadForMutationUnsafe(storePath);
            var removed = false;
            foreach (var settingId in settingIds)
            {
                if (state.GlobalSettings.Remove(settingId))
                {
                    removed = true;
                }
            }

            if (removed)
            {
                WriteUnsafe(storePath, state);
            }
        }
    }

    /// <summary>Removes the specified game baseline key from the persisted undo state.</summary>
    public static void RemoveGameKey(string storePath, string gameKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        if (string.IsNullOrWhiteSpace(gameKey))
        {
            return;
        }

        lock (_storeLock)
        {
            if (!File.Exists(storePath))
            {
                return;
            }

            var state = LoadForMutationUnsafe(storePath);
            if (state.GameProfiles.Remove(gameKey))
            {
                WriteUnsafe(storePath, state);
            }
        }
    }

    private static NvidiaUndoState CreateEmptyState() =>
        new(
            new Dictionary<uint, NvDrsSettingBackup>(),
            new Dictionary<string, NvDrsGameProfileBackup>(StringComparer.OrdinalIgnoreCase)
        );

    private static NvidiaUndoState LoadForReadUnsafe(string storePath)
    {
        try
        {
            return LoadNoBackupUnsafe(storePath);
        }
        catch
        {
            return CreateEmptyState();
        }
    }

    private static NvidiaUndoState LoadNoBackupUnsafe(string storePath)
    {
        if (!File.Exists(storePath))
        {
            return CreateEmptyState();
        }

        var json = File.ReadAllText(storePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            return CreateEmptyState();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<NvidiaUndoState>(json, _jsonOptions);
            return parsed is null ? CreateEmptyState() : NormalizeState(parsed);
        }
        catch (JsonException)
        {
            return CreateEmptyState();
        }
    }

    private static NvidiaUndoState LoadForMutationUnsafe(string storePath)
    {
        if (!File.Exists(storePath))
        {
            return CreateEmptyState();
        }

        var json = File.ReadAllText(storePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            return CreateEmptyState();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<NvidiaUndoState>(json, _jsonOptions);
            if (parsed is not null)
            {
                return NormalizeState(parsed);
            }
        }
        catch (JsonException)
        {
            // Preserve the corrupt file before starting a fresh store below.
        }

        PreserveCorruptStoreBackupUnsafe(storePath);
        return CreateEmptyState();
    }

    private static NvidiaUndoState NormalizeState(NvidiaUndoState parsed)
    {
        var global =
            parsed.GlobalSettings is null
                ? new Dictionary<uint, NvDrsSettingBackup>()
                : new Dictionary<uint, NvDrsSettingBackup>(parsed.GlobalSettings);

        var games =
            parsed.GameProfiles is null
                ? new Dictionary<string, NvDrsGameProfileBackup>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, NvDrsGameProfileBackup>(
                    parsed.GameProfiles,
                    StringComparer.OrdinalIgnoreCase
                );

        return new NvidiaUndoState(global, games);
    }

    private static void PreserveCorruptStoreBackupUnsafe(string storePath)
    {
        var fullPath = Path.GetFullPath(storePath);
        var backupPath = $"{fullPath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
        if (File.Exists(backupPath))
        {
            backupPath = $"{fullPath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.bak";
        }

        File.Copy(fullPath, backupPath, overwrite: false);
    }

    private static void WriteUnsafe(string storePath, NvidiaUndoState state)
    {
        var fullPath = Path.GetFullPath(storePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(state, _jsonOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
